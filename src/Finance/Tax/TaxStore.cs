using Base.Core;
using Base.Data;
using Finance.Accounts;
using Finance.Audit;
using Finance.Logic;
using Npgsql;

namespace Finance.Tax;

public sealed record TaxSettings(bool Enabled, bool AutoSuggest)
{
    public static readonly TaxSettings Default = new(true, true);
}

/// <summary>What <see cref="TaxStore.ApplyAsync"/> did to the suggestions of a batch (ARCHITECTURE 20.3).</summary>
public sealed record TaxApplied(int New, int Refreshed, int Removed, bool Capped)
{
    public static TaxApplied operator +(TaxApplied a, TaxApplied b) => new(a.New + b.New, a.Refreshed + b.Refreshed, a.Removed + b.Removed, a.Capped || b.Capped);
}

/// <summary>A candidate with the facts of its booking (or line) as they stand now: the amount is <b>net of the booking's refunds</b>, the others the booking's own.</summary>
public sealed record TaxCandidate(Guid Id, int Year, Guid BookingId, Guid? LineId, string Code, string Status, decimal Percent, string Source, decimal? Confidence, string Reason, string Note,
    DateTimeOffset? ReviewedAt, DateOnly? Day, string Counterparty, string Purpose, Guid? MerchantId, string MerchantName, string CounterpartyNorm, decimal Net, string Currency, bool IsContractPayment, Guid? ContractId);

/// <summary>A mapping with the names of what it is about, for the dialog that lists them.</summary>
public sealed record TaxMappingRow(Guid Id, string Kind, string Name, string Action, string? Code, decimal Percent, DateTimeOffset CreatedAt);

/// <summary>What narrows a list of candidates: the year, a code (and what is below it), the statuses.</summary>
public sealed record TaxFilter(int Year, string? Code = null, string[]? Statuses = null);

/// <summary>
/// The tax sorter's data (ARCHITECTURE 20.1): the person's switches, what they decided about a booking or a line, and what a decision taught. Every statement names the owner (DATA-03). A candidate is one booking, or one line of a
/// split booking, once (the unique indexes), and <b>what a person decided is never touched by anything automatic</b>: <see cref="ApplyAsync"/> writes only <c>suggested</c> rows. The caps are counted under the person's lock.
/// </summary>
public sealed class TaxStore(NpgsqlDataSource db, AppAuditStore audit, TimeProvider time)
{
    public const int MaxCandidates = 20_000, MaxMappings = 500, MaxBulk = 500, Batch = 500;

    private static readonly Guid NoLine = Guid.Empty;

    /// <summary>One thing a run found: the booking (and its line) and what the rules said. Nothing else of the row is kept, so a year of matches costs a few dozen bytes each.</summary>
    public readonly record struct Found(Guid BookingId, Guid? LineId, TaxMatch Match);

    /// <summary>
    /// The refunds a counted row carries, as the <c>with</c> items <c>rf</c> and <c>rl</c> of a statement (<c>$1</c> the person). A refund counts <b>in the year it was paid back in</b>: one of a later year is never taken off the
    /// earlier year, which may be filed (ARCHITECTURE 20.10). The refunds of a booking are in its own currency. A split booking's refund is spread over its outgoing lines, the largest first and the rest onward, so a booking refunded in
    /// full has no case left on any line. <c>rl</c> has one row per booking or line that carries a refund, keyed by the line (the all-zero id for a booking without lines).
    /// </summary>
    private const string RefundItems =
        """
        rf as (select r.refund_of_id, r.currency, sum(r.amount) as refunded
               from bookings r join bookings o on o.id = r.refund_of_id and o.user_id = r.user_id
               where r.user_id = $1 and r.refund_of_id is not null and r.status = 'booked' and not r.is_ignored and not r.is_transfer and r.currency = o.currency
                 and extract(year from coalesce(r.day, o.day)) = extract(year from o.day)
               group by r.refund_of_id, r.currency),
        rl as (select o.id as booking_id, '00000000-0000-0000-0000-000000000000'::uuid as line_key, rf.refunded
               from rf join bookings o on o.id = rf.refund_of_id and o.user_id = $1
               where not exists (select 1 from booking_lines l where l.user_id = $1 and l.booking_id = o.id)
               union all
               select l.booking_id, l.id, least(-l.amount, greatest(0, rf.refunded - coalesce(sum(-l.amount) over (partition by l.booking_id order by abs(l.amount) desc, l.sort, l.id rows between unbounded preceding and 1 preceding), 0)))
               from booking_lines l join rf on rf.refund_of_id = l.booking_id
               where l.user_id = $1 and l.amount < 0)
        """;

    private sealed record Held(Guid Id, string Status, int Year, string Code, decimal Percent, string Source, decimal? Confidence, string Reason, bool Reviewed);

    // ---- the switches

    private const string SettingsSql = "select enabled, auto_suggest from tax_settings where user_id = $1";

    private static TaxSettings ReadSettings(NpgsqlDataReader r) => new(r.GetBoolean(0), r.GetBoolean(1));

    public async Task<TaxSettings> SettingsAsync(Guid userId, CancellationToken ct) => await db.FirstAsync(SettingsSql, ReadSettings, ct, userId) ?? TaxSettings.Default;

    public async Task<TaxSettings> SetSettingsAsync(IWriteDb w, Guid userId, bool? enabled, bool? autoSuggest, CancellationToken ct)
    {
        await PersonLock.TakeAsync(w, userId, ct);
        var before = (await w.QueryAsync(SettingsSql, ReadSettings, ct, userId)).FirstOrDefault() ?? TaxSettings.Default;
        var after = new TaxSettings(enabled ?? before.Enabled, autoSuggest ?? before.AutoSuggest);
        await w.ExecAsync("insert into tax_settings (user_id, enabled, auto_suggest, updated_at) values ($1, $2, $3, $4) on conflict (user_id) do update set enabled = $2, auto_suggest = $3, updated_at = $4", ct,
            userId, after.Enabled, after.AutoSuggest, time.GetUtcNow());
        if (after.Enabled != before.Enabled) await audit.AddAsync(w, userId, after.Enabled ? "tax.enabled" : "tax.disabled", null, null, ct);
        return after;
    }

    /// <summary>The people the daily job looks at: those with bookings who did not switch the assistant or its suggestions off (a person with no row has both on).</summary>
    public Task<List<Guid>> PeopleDueAsync(CancellationToken ct) =>
        db.QueryAsync("""
            select u.id from users u
            where exists (select 1 from bookings b where b.user_id = u.id) and not access_halted(u.id)
              and not exists (select 1 from tax_settings s where s.user_id = u.id and not (s.enabled and s.auto_suggest))
            order by u.id
            """, r => r.GetGuid(0), ct);

    // ---- the rules' input

    public async Task<TaxMappings> MappingsAsync(Guid userId, CancellationToken ct) =>
        new(await db.QueryAsync("select id, match_kind, merchant_id, counterparty_norm, category_id, action, tax_code, eligible_percent from tax_mappings where user_id = $1",
            r => new TaxMapping(r.GetGuid(0), r.GetString(1), r.IsDBNull(2) ? null : r.GetGuid(2), r.TextOrNull(3), r.IsDBNull(4) ? null : r.GetGuid(4), r.GetString(5), r.TextOrNull(6), r.GetDecimal(7)), ct, userId));

    /// <summary>
    /// The counted rows of a tax year, streamed to <paramref name="each"/> from one statement (ARCHITECTURE 20.3): nothing is kept here, so a year of 100 000 bookings costs one read and the memory of what the caller keeps. <c>all_counted_rows</c> leaves
    /// out ignored bookings and transfers and has a split booking as its lines; what is read is booked, outgoing and <b>net of the booking's refunds</b> (in its own currency, paid back in the year of the booking; a split booking's refund is spread over its lines, largest first).
    /// </summary>
    public async Task ReadRowsAsync(Guid userId, int year, Action<TaxRow> each, CancellationToken ct)
    {
        await using var cmd = db.Cmd($"""
            with {RefundItems}
            select cr.booking_id, cr.line_id, cr.day, cr.amount + coalesce(rl.refunded, 0), cr.currency, cr.category_id, c.key, cr.merchant_id, coalesce(m.name, ''), b.counterparty, b.counterparty_norm, b.purpose, b.contract_id is not null
            from all_counted_rows cr
            join bookings b on b.id = cr.booking_id and b.user_id is not distinct from cr.user_id
            left join categories c on c.id = cr.category_id and c.user_id = cr.user_id
            left join merchants m on m.id = cr.merchant_id and m.user_id = cr.user_id
            left join rl on rl.booking_id = cr.booking_id and rl.line_key = coalesce(cr.line_id, '00000000-0000-0000-0000-000000000000'::uuid)
            where cr.user_id = $1 and cr.status = 'booked' and cr.amount < 0 and cr.day >= make_date($2, 1, 1) and cr.day < make_date($2 + 1, 1, 1)
            """, userId, year);
        await using var r = await cmd.ExecuteReaderAsync(ct);
        while (await r.ReadAsync(ct))
            each(new TaxRow(r.GetGuid(0), r.IsDBNull(1) ? null : r.GetGuid(1), r.GetFieldValue<DateOnly>(2), r.GetDecimal(3), r.GetString(4), r.IsDBNull(5) ? null : r.GetGuid(5), r.TextOrNull(6),
                r.IsDBNull(7) ? null : r.GetGuid(7), r.GetString(8), r.GetString(9), r.GetString(10), r.GetString(11), r.GetBoolean(12)));
    }

    // ---- what a run writes

    /// <summary>
    /// One batch of a run (ARCHITECTURE 20.3), in one transaction: what the rules found. A new match becomes <c>suggested</c> (up to the cap, counted under the person's lock); an existing <c>suggested</c> is refreshed only when something differs,
    /// so a second run moves no <c>updated_at</c>; <b>a confirmed or a rejected case is never touched</b>. What no longer matches is <see cref="PruneAsync"/>'s.
    /// </summary>
    public async Task<TaxApplied> ApplyAsync(Guid userId, int year, IReadOnlyList<Found> found, CancellationToken ct) =>
        await db.InTransactionAsync(async (conn, tx) =>
        {
            if (found.Count == 0) return new TaxApplied(0, 0, 0, false);
            await PersonLock.TakeAsync(conn, tx, userId, ct);
            var now = time.GetUtcNow();
            var existing = new Dictionary<(Guid, Guid), Held>();
            await using (var cmd = conn.Cmd(tx, "select id, booking_id, coalesce(line_id, $3), status, tax_year, tax_code, eligible_percent, source, confidence, reason, reviewed_at is not null from tax_candidates where user_id = $1 and booking_id = any($2)",
                userId, found.Select(f => f.BookingId).Distinct().ToArray(), NoLine))
            await using (var r = await cmd.ExecuteReaderAsync(ct))
                while (await r.ReadAsync(ct)) existing[(r.GetGuid(1), r.GetGuid(2))] = new(r.GetGuid(0), r.GetString(3), r.GetInt32(4), r.GetString(5), r.GetDecimal(6), r.GetString(7), r.IsDBNull(8) ? null : r.GetDecimal(8), r.GetString(9), r.GetBoolean(10));
            var room = MaxCandidates - Convert.ToInt32(await conn.Cmd(tx, "select count(*) from tax_candidates where user_id = $1", userId).ExecuteScalarAsync(ct));
            var version = GermanyTax.RuleVersion(year);
            var capped = false;
            var add = new List<Found>();
            var follow = new List<Guid>();            // a touched suggestion keeps what the person set; only its year follows its booking
            var change = new List<(Guid Id, Found Now)>();
            foreach (var f in found)
            {
                var match = f.Match;
                if (!existing.TryGetValue((f.BookingId, f.LineId ?? NoLine), out var have)) { if (add.Count >= room) capped = true; else add.Add(f); }
                else if (have.Status != "suggested") continue;
                else if (have.Reviewed ? have.Year != year : have.Year != year || have.Code != match.Code || have.Percent != match.EligiblePercent || have.Source != match.Source || have.Confidence != match.Confidence || have.Reason != match.Reason)
                {
                    if (have.Reviewed) follow.Add(have.Id); else change.Add((have.Id, f));
                }
            }
            // one statement per kind of write, not one per row
            var added = 0;
            if (add.Count > 0)
                added = await conn.ExecAsync(tx, """
                    insert into tax_candidates (id, user_id, tax_year, booking_id, line_id, tax_code, status, eligible_percent, source, confidence, reason, rule_version, note, created_at, updated_at)
                    select n.id, $1, $2, n.booking_id, nullif(n.line_id, $4), n.code, 'suggested', n.percent, n.source, n.confidence, n.reason, $3, '', $5, $5
                    from unnest($6::uuid[], $7::uuid[], $8::uuid[], $9::text[], $10::numeric[], $11::text[], $12::numeric[], $13::text[]) n (id, booking_id, line_id, code, percent, source, confidence, reason)
                    on conflict do nothing
                    """, ct, userId, year, version, NoLine, now, add.Select(_ => Ids.New()).ToArray(), add.Select(f => f.BookingId).ToArray(), add.Select(f => f.LineId ?? NoLine).ToArray(), add.Select(f => f.Match.Code).ToArray(),
                    add.Select(f => f.Match.EligiblePercent).ToArray(), add.Select(f => f.Match.Source).ToArray(), add.Select(f => f.Match.Confidence).ToArray(), add.Select(f => f.Match.Reason).ToArray());
            var refreshed = 0;
            if (follow.Count > 0)
                refreshed += await conn.ExecAsync(tx, "update tax_candidates set tax_year = $3, rule_version = $4, updated_at = $5 where user_id = $1 and id = any($2) and status = 'suggested'", ct, userId, follow.ToArray(), year, version, now);
            if (change.Count > 0)
                refreshed += await conn.ExecAsync(tx, """
                    update tax_candidates tc set tax_year = $2, tax_code = n.code, eligible_percent = n.percent, source = n.source, confidence = n.confidence, reason = n.reason, rule_version = $3, updated_at = $4
                    from unnest($5::uuid[], $6::text[], $7::numeric[], $8::text[], $9::numeric[], $10::text[]) n (id, code, percent, source, confidence, reason)
                    where tc.user_id = $1 and tc.id = n.id and tc.status = 'suggested'
                    """, ct, userId, year, version, now, change.Select(c => c.Id).ToArray(), change.Select(c => c.Now.Match.Code).ToArray(), change.Select(c => c.Now.Match.EligiblePercent).ToArray(),
                    change.Select(c => c.Now.Match.Source).ToArray(), change.Select(c => c.Now.Match.Confidence).ToArray(), change.Select(c => c.Now.Match.Reason).ToArray());
            return new TaxApplied(added, refreshed, 0, capped);
        }, ct);

    /// <summary>The end of a run: a <c>suggested</c> candidate of the year whose booking was not among the rows seen (it was ignored, became a transfer, was refunded in full, or moved to another year) goes. Decided rows stay.</summary>
    public Task<int> PruneAsync(Guid userId, int year, IReadOnlyCollection<(Guid Booking, Guid? Line)> seen, CancellationToken ct) =>
        db.ExecAsync("""
            delete from tax_candidates tc where tc.user_id = $1 and tc.tax_year = $2 and tc.status = 'suggested'
              and not exists (select 1 from unnest($3::uuid[], $4::uuid[]) s (b, l) where s.b = tc.booking_id and s.l = coalesce(tc.line_id, $5))
            """, ct, userId, year, seen.Select(s => s.Booking).ToArray(), seen.Select(s => s.Line ?? NoLine).ToArray(), NoLine);

    // ---- reading candidates

    private const string CandidateSelect =
        $"""
        with {RefundItems}
        select tc.id, tc.tax_year, tc.booking_id, tc.line_id, tc.tax_code, tc.status, tc.eligible_percent, tc.source, tc.confidence, tc.reason, tc.note, tc.reviewed_at,
               b.day, b.counterparty, b.purpose, b.merchant_id, coalesce(m.name, ''), b.counterparty_norm, coalesce(l.amount, b.amount) + coalesce(rl.refunded, 0), b.currency, b.contract_id is not null, b.contract_id
        from tax_candidates tc
        join bookings b on b.id = tc.booking_id and b.user_id = tc.user_id
        left join booking_lines l on l.id = tc.line_id and l.user_id = tc.user_id
        left join merchants m on m.id = b.merchant_id and m.user_id = b.user_id
        left join rl on rl.booking_id = b.id and rl.line_key = coalesce(tc.line_id, '00000000-0000-0000-0000-000000000000'::uuid)
        """;

    private static TaxCandidate Read(NpgsqlDataReader r) => new(r.GetGuid(0), r.GetInt32(1), r.GetGuid(2), r.IsDBNull(3) ? null : r.GetGuid(3), r.GetString(4), r.GetString(5), r.GetDecimal(6), r.GetString(7),
        r.IsDBNull(8) ? null : r.GetDecimal(8), r.GetString(9), r.GetString(10), r.IsDBNull(11) ? null : r.Time(11), r.IsDBNull(12) ? null : r.GetFieldValue<DateOnly>(12), r.GetString(13), r.GetString(14),
        r.IsDBNull(15) ? null : r.GetGuid(15), r.GetString(16), r.GetString(17), r.GetDecimal(18), r.GetString(19), r.GetBoolean(20), r.IsDBNull(21) ? null : r.GetGuid(21));

    private const string Where = " where tc.user_id = $1 and tc.tax_year = $2 and ($3::text is null or tc.tax_code = $3 or tc.tax_code like $3 || '.%') and ($4::text[] is null or tc.status = any($4))";

    /// <summary>A page of the list, newest day first (a candidate whose booking has no day last), <paramref name="after"/> being the key of the last row of the page before.</summary>
    public async Task<List<TaxCandidate>> ListAsync(Guid userId, TaxFilter f, (DateOnly Day, Guid Id)? after, int limit, CancellationToken ct) =>
        await db.QueryAsync(CandidateSelect + Where + " and ($5::date is null or (coalesce(b.day, '0001-01-01'), tc.id) < ($5, $6)) order by coalesce(b.day, '0001-01-01') desc, tc.id desc limit $7", Read, ct,
            userId, f.Year, f.Code, f.Statuses, after?.Day, after?.Id, limit);

    /// <summary>Every candidate of the filter, for a sum or a file (at most <see cref="MaxCandidates"/> exist).</summary>
    public Task<List<TaxCandidate>> AllAsync(Guid userId, TaxFilter f, CancellationToken ct) =>
        db.QueryAsync(CandidateSelect + Where + " order by coalesce(b.day, '0001-01-01'), tc.id", Read, ct, userId, f.Year, f.Code, f.Statuses);

    public Task<TaxCandidate?> GetAsync(Guid userId, Guid id, CancellationToken ct) =>
        db.FirstAsync(CandidateSelect + " where tc.user_id = $1 and tc.id = $2", Read, ct, userId, id);

    /// <summary>
    /// For each candidate of a page: how many other cases of its year "Immer so zuordnen" would change, the same merchant (else the same counterparty). For a case that is not rejected that is every other counted, booked expense of the year with no
    /// decided case (it gets a suggestion, or a suggestion it has is made over); for a rejected one ("do not suggest again") it is the other open suggestions, the only thing an exclusion takes away (ARCHITECTURE 20.2).
    /// </summary>
    public async Task<Dictionary<Guid, int>> SimilarAsync(Guid userId, IReadOnlyCollection<Guid> ids, CancellationToken ct)
    {
        if (ids.Count == 0) return [];
        await using var conn = await db.OpenConnectionAsync(ct);
        return await SimilarAsync(new ConnDb(conn, null), userId, ids, ct);
    }

    /// <summary>The same inside a transaction, so that what it just changed is counted.</summary>
    public async Task<Dictionary<Guid, int>> SimilarAsync(IWriteDb w, Guid userId, IReadOnlyCollection<Guid> ids, CancellationToken ct) =>
        (await w.QueryAsync("""
            with cand as (               -- the page's cases with their match key: the merchant, else the normalised counterparty (null: nothing matches)
              select tc.id, tc.user_id, tc.tax_year, tc.booking_id, tc.line_id, tc.status = 'rejected' as rej, b.merchant_id as mid,
                     case when b.merchant_id is null and b.counterparty_norm <> '' then b.counterparty_norm end as cn
              from tax_candidates tc join bookings b on b.id = tc.booking_id and b.user_id = tc.user_id
              where tc.user_id = $1 and tc.id = any($2)),
            keys as (select distinct tax_year, rej, mid, cn from cand where mid is not null or cn is not null),
            hits as materialized (       -- the year's booked bookings of each key, once per key and not once per case (offset 0 keeps the lookup per key, through the index, whatever the statistics say)
              select k.tax_year, k.rej, k.mid, k.cn, ob.id as booking_id
              from keys k cross join lateral (select ob.id from bookings ob where ob.user_id = $1 and ob.merchant_id = k.mid and ob.status = 'booked' and ob.day >= make_date(k.tax_year, 1, 1) and ob.day < make_date(k.tax_year + 1, 1, 1) offset 0) ob where k.mid is not null
              union all
              select k.tax_year, k.rej, k.mid, k.cn, ob.id
              from keys k cross join lateral (select ob.id from bookings ob where ob.user_id = $1 and ob.merchant_id is null and ob.counterparty_norm <> '' and ob.counterparty_norm = k.cn and ob.status = 'booked' and ob.day >= make_date(k.tax_year, 1, 1) and ob.day < make_date(k.tax_year + 1, 1, 1) offset 0) ob where k.cn is not null),
            counted as materialized (    -- how many counted rows of the year each key has, the status condition by the kind of case; the rows of a booking are looked up one booking at a time
              select h.tax_year, h.rej, h.mid, h.cn, count(*) as n
              from hits h cross join lateral (select o.user_id, o.booking_id, o.line_id from all_counted_rows o where o.user_id = $1 and o.booking_id = h.booking_id
                                                 and o.status = 'booked' and o.amount < 0 and o.day >= make_date(h.tax_year, 1, 1) and o.day < make_date(h.tax_year + 1, 1, 1)
                                                 offset 0) o      -- offset 0: the planner keeps the lookup per booking and does not read the whole view
              left join tax_candidates x on x.user_id = o.user_id and x.booking_id = o.booking_id and coalesce(x.line_id, '00000000-0000-0000-0000-000000000000') = coalesce(o.line_id, '00000000-0000-0000-0000-000000000000')
              where case when h.rej then x.status = 'suggested'                                       -- a rejected case: the other open suggestions
                         else x.id is null or (x.status = 'suggested' and x.reviewed_at is null) end   -- any other: rows with no case, or a suggestion nobody has reviewed (a booking or a line has at most one case)
              group by 1, 2, 3, 4)
            select c.id, coalesce(k.n, 0)::int - (select count(*) from all_counted_rows o       -- the case's own row is not one of the others
                                                  where (c.mid is not null or c.cn is not null) and o.user_id = c.user_id and o.booking_id = c.booking_id and o.line_id is not distinct from c.line_id
                                                    and o.status = 'booked' and o.amount < 0 and o.day >= make_date(c.tax_year, 1, 1) and o.day < make_date(c.tax_year + 1, 1, 1)
                                                    and case when c.rej then exists (select 1 from tax_candidates x where x.id = c.id and x.status = 'suggested')
                                                             else not exists (select 1 from tax_candidates x where x.id = c.id and (x.status <> 'suggested' or x.reviewed_at is not null)) end)::int
            from cand c left join counted k on k.tax_year = c.tax_year and k.rej = c.rej and k.mid is not distinct from c.mid and k.cn is not distinct from c.cn
            """, r => (r.GetGuid(0), r.GetInt32(1)), ct, userId, ids.ToArray())).ToDictionary(x => x.Item1, x => x.Item2);

    /// <summary>The years of the person's candidates, newest first.</summary>
    public Task<List<int>> YearsAsync(Guid userId, CancellationToken ct) =>
        db.QueryAsync("select distinct tax_year from tax_candidates where user_id = $1 order by tax_year desc", r => r.GetInt32(0), ct, userId);

    /// <summary>The number of open suggestions of a year (what the December hint says).</summary>
    private const string OpenSql = "select count(*) from tax_candidates where user_id = $1 and tax_year = $2 and status = 'suggested'";

    public async Task<long> OpenSuggestionsAsync(Guid userId, int year, CancellationToken ct) =>
        await db.ScalarAsync<long>(OpenSql, ct, userId, year);

    /// <summary>The switches and the open suggestions of one year, as statements of a batch of the caller's.</summary>
    public static Func<(bool Enabled, long Open)> AddOpen(SqlBatch batch, Guid userId, int year)
    {
        var settings = batch.Add(SettingsSql, ReadSettings, userId);
        var open = batch.Add(OpenSql, r => r.GetInt64(0), userId, year);
        return () => ((settings.Items.FirstOrDefault() ?? TaxSettings.Default).Enabled, open.Items.FirstOrDefault());
    }

    /// <summary>The candidates of a year whose booking is a payment of a contract with an unanswered price change (14.2), for the checklist.</summary>
    public async Task<long> PriceChangedAsync(Guid userId, int year, CancellationToken ct) =>
        await db.ScalarAsync<long>("""
            select count(*) from tax_candidates tc join bookings b on b.id = tc.booking_id and b.user_id = tc.user_id
            where tc.user_id = $1 and tc.tax_year = $2 and tc.status <> 'rejected'
              and exists (select 1 from contract_price_changes p where p.user_id = b.user_id and p.contract_id = b.contract_id and p.status = 'pending')
            """, ct, userId, year);

    /// <summary>Confirmed cases of a year whose booking was ignored or marked a transfer after the decision: the case stays counted (the person decided it), and the checklist says so.</summary>
    public async Task<long> DecidedButIgnoredAsync(Guid userId, int year, CancellationToken ct) =>
        await db.ScalarAsync<long>("""
            select count(*) from tax_candidates tc join bookings b on b.id = tc.booking_id and b.user_id = tc.user_id
            where tc.user_id = $1 and tc.tax_year = $2 and tc.status = 'confirmed' and (b.is_ignored or b.is_transfer)
            """, ct, userId, year);

    /// <summary>Refunds paid in a year for an expense of an earlier year that has a case which counts (not a rejected one): they lower this year, never the earlier one (ARCHITECTURE 20.10).</summary>
    public async Task<long> RefundsOfEarlierYearsAsync(Guid userId, int year, CancellationToken ct) =>
        await db.ScalarAsync<long>("""
            select count(*) from bookings r join bookings o on o.id = r.refund_of_id and o.user_id = r.user_id
            where r.user_id = $1 and r.refund_of_id is not null and r.status = 'booked' and not r.is_ignored and not r.is_transfer and r.day >= make_date($2, 1, 1) and r.day < make_date($2 + 1, 1, 1)
              and o.day < make_date($2, 1, 1)
              and exists (select 1 from tax_candidates tc where tc.user_id = o.user_id and tc.booking_id = o.id and tc.status <> 'rejected')
            """, ct, userId, year);

    /// <summary>
    /// The negative cases of a year (ARCHITECTURE 20.10): a refund paid back in this year for an expense of an earlier year whose case counts (not a rejected one) becomes a <c>suggested</c> case on the refund's own booking, with the code and the share
    /// of the original's case; its amount is negative, so it lowers this year's sum and never the earlier one. The refund must be in the original's currency.
    /// </summary>
    public async Task<List<Found>> RefundCasesAsync(Guid userId, int year, CancellationToken ct) =>
        [.. await db.QueryAsync("""
            select distinct on (r.id) r.id, tc.tax_code, tc.eligible_percent
            from bookings r join bookings o on o.id = r.refund_of_id and o.user_id = r.user_id
            join tax_candidates tc on tc.user_id = o.user_id and tc.booking_id = o.id and tc.status <> 'rejected'
            where r.user_id = $1 and r.status = 'booked' and not r.is_ignored and not r.is_transfer and r.amount > 0 and r.currency = o.currency
              and r.day >= make_date($2, 1, 1) and r.day < make_date($2 + 1, 1, 1) and o.day < make_date($2, 1, 1)
            order by r.id, tc.eligible_percent desc, tc.id
            """, r => new Found(r.GetGuid(0), null, new TaxMatch(r.GetString(1), 1m, "mapping", TaxService.RefundReason, r.GetDecimal(2))), ct, userId, year)];

    /// <summary>The person's own tax run holds this while it works: a second one (a request, or the daily job) finds it taken and leaves the person alone. Null when it is taken.</summary>
    public Task<IAsyncDisposable?> TryHoldAsync(Guid userId, CancellationToken ct) => PersonLock.TryHoldScanAsync(db, userId, ct, "tax");

    // ---- what a person decides

    /// <summary>The fields of a change: null is "unchanged". <paramref name="Learn"/> writes a mapping from the decision (confirm: include, reject: exclude).</summary>
    public sealed record Change(string? Status, string? Code, decimal? Percent, string? Note, bool Learn);

    /// <summary>The result of a change: the candidate as it is now, and whether a mapping was written (a booking with neither a merchant nor a counterparty has nothing to learn from).</summary>
    public sealed record Changed(TaxCandidate Candidate, bool Learned);

    public async Task<Result<Changed>> ChangeAsync(IWriteDb w, Guid userId, Guid id, Change c, CancellationToken ct)
    {
        await PersonLock.TakeAsync(w, userId, ct);
        if (await GetInAsync(w, userId, id, ct) is not { } have) return Error.NotFound();
        var now = time.GetUtcNow();
        var status = c.Status ?? have.Status;
        var (code, percent, note) = (c.Code ?? have.Code, c.Percent ?? have.Percent, c.Note ?? have.Note);
        var fields = new List<string>();
        if (code != have.Code) fields.Add("code");
        if (percent != have.Percent) fields.Add("percent");
        if (note != have.Note) fields.Add("note");
        if (status == have.Status && fields.Count == 0 && !c.Learn) return new Changed(have, false);
        // whatever the person touches is stamped: a later run leaves a touched suggestion as it is. A plain reopening hands the case back to the sorter (no stamp), which is also what lets its booking be split again
        DateTimeOffset? reviewed = status == "suggested" && fields.Count == 0 ? null : now;
        await w.ExecAsync("update tax_candidates set status = $3, tax_code = $4, eligible_percent = $5, note = $6, reviewed_at = $7, updated_at = $8 where user_id = $1 and id = $2", ct, userId, id, status, code, percent, note, reviewed, now);
        if (status != have.Status) await audit.AddAsync(w, userId, status == "confirmed" ? "tax.confirmed" : status == "rejected" ? "tax.rejected" : "tax.reopened", id, null, ct);
        foreach (var field in fields) await audit.AddAsync(w, userId, "tax.changed", id, new Dictionary<string, string> { ["field"] = field }, ct);
        var learned = false;
        if (c.Learn && status != "suggested")
        {
            var mapping = await WriteMappingAsync(w, userId, have, status == "confirmed" ? TaxMapping.Include : TaxMapping.Exclude, code, percent, now, ct);
            if (mapping.Error is { } e) return e;
            learned = mapping.Value;
        }
        return new Changed((await GetInAsync(w, userId, id, ct))!, learned);
    }

    private async Task<Result<bool>> WriteMappingAsync(IWriteDb w, Guid userId, TaxCandidate about, string action, string code, decimal percent, DateTimeOffset now, CancellationToken ct)
    {
        // a merchant if there is one, else the normalised counterparty; a booking with neither teaches nothing
        var (kind, merchant, norm) = about.MerchantId is { } m ? (TaxMapping.Merchant, (Guid?)m, (string?)null) : about.CounterpartyNorm.Length > 0 ? (TaxMapping.Counterparty, null, about.CounterpartyNorm) : ("", null, null);
        if (kind.Length == 0) return false;
        var key = merchant?.ToString() ?? norm!;
        var exists = await CountAsync(w, "select count(*) from tax_mappings where user_id = $1 and match_kind = $2 and coalesce(merchant_id::text, counterparty_norm, category_id::text) = $3", ct, userId, kind, key) > 0;
        if (!exists && await CountAsync(w, "select count(*) from tax_mappings where user_id = $1", ct, userId) >= MaxMappings)
            return Error.Conflict("tax.too_many_mappings", "There are too many learned assignments.");
        await w.ExecAsync("""
            insert into tax_mappings (id, user_id, match_kind, merchant_id, counterparty_norm, action, tax_code, eligible_percent, created_at) values ($1, $2, $3, $4, $5, $6, $7, $8, $9)
            on conflict (user_id, match_kind, coalesce(merchant_id::text, counterparty_norm, category_id::text)) do update set action = $6, tax_code = $7, eligible_percent = $8
            """, ct, Ids.New(), userId, kind, merchant, norm, action, action == TaxMapping.Include ? code : null, percent, now);
        await audit.AddAsync(w, userId, "tax.learned", null, new Dictionary<string, string> { ["action"] = action }, ct);
        return true;
    }

    private static async Task<long> CountAsync(IWriteDb w, string sql, CancellationToken ct, params object?[] args) => (await w.QueryAsync(sql, r => r.GetInt64(0), ct, args))[0];

    private static async Task<T?> ScalarOrNullAsync<T>(IWriteDb w, string sql, CancellationToken ct, params object?[] args) where T : struct =>
        (await w.QueryAsync(sql, r => r.IsDBNull(0) ? default(T?) : r.GetFieldValue<T>(0), ct, args)).FirstOrDefault();

    private static async Task<TaxCandidate?> GetInAsync(IWriteDb w, Guid userId, Guid id, CancellationToken ct) =>
        (await w.QueryAsync(CandidateSelect + " where tc.user_id = $1 and tc.id = $2", Read, ct, userId, id)).FirstOrDefault();

    /// <summary>
    /// A booking (or line) the rules missed, made a <c>confirmed</c> candidate by hand (source <c>manual</c>, no score). It has to be one the sorter could look at: booked, outgoing, counted. A candidate that exists already (suggested or rejected) is
    /// turned into the confirmed one; a confirmed one is left as it is. A line has to belong to the booking (<c>booking_lines</c> has no owner pair to key on, so it is checked here).
    /// </summary>
    public async Task<Result<TaxCandidate>> AddManualAsync(IWriteDb w, Guid userId, Guid bookingId, Guid? lineId, string code, decimal percent, CancellationToken ct)
    {
        await PersonLock.TakeAsync(w, userId, ct);
        if (await CountAsync(w, "select count(*) from bookings where user_id = $1 and id = $2", ct, userId, bookingId) == 0) return Error.NotFound();
        if (lineId is { } line && await CountAsync(w, "select count(*) from booking_lines where user_id = $1 and id = $2 and booking_id = $3", ct, userId, line, bookingId) == 0) return Error.NotFound();
        // what the sorter looks at: a counted, booked, outgoing row with a day
        var year = await ScalarOrNullAsync<int>(w, "select extract(year from day)::int from all_counted_rows where user_id = $1 and booking_id = $2 and line_id is not distinct from $3 and status = 'booked' and amount < 0 and day is not null", ct, userId, bookingId, lineId);
        if (year is null) return Error.Conflict("tax.not_a_candidate", "Only a booked expense that counts can be a tax case.");
        if (!GermanyTax.Supports(year.Value)) return Error.Conflict("tax.year_unsupported", "There are no rules for this tax year.");
        var now = time.GetUtcNow();
        var have = await ScalarOrNullAsync<Guid>(w, "select id from tax_candidates where user_id = $1 and booking_id = $2 and line_id is not distinct from $3", ct, userId, bookingId, lineId);
        if (have is null)
        {
            if (await CountAsync(w, "select count(*) from tax_candidates where user_id = $1", ct, userId) >= MaxCandidates) return Error.Conflict("tax.too_many", "There are too many tax cases.");
            have = Ids.New();
            await w.ExecAsync("insert into tax_candidates (id, user_id, tax_year, booking_id, line_id, tax_code, status, eligible_percent, source, reason, rule_version, note, created_at, updated_at, reviewed_at) values ($1, $2, $3, $4, $5, $6, 'confirmed', $7, 'manual', 'manual', $8, '', $9, $9, $9)",
                ct, have, userId, year, bookingId, lineId, code, percent, GermanyTax.RuleVersion(year.Value), now);
        }
        else if (await w.ExecAsync("update tax_candidates set status = 'confirmed', tax_code = $3, eligible_percent = $4, source = 'manual', confidence = null, reason = 'manual', tax_year = $5, rule_version = $6, reviewed_at = $7, updated_at = $7 where user_id = $1 and id = $2 and status <> 'confirmed'",
            ct, userId, have, code, percent, year, GermanyTax.RuleVersion(year.Value), now) == 0) return (await GetInAsync(w, userId, have.Value, ct))!;
        await audit.AddAsync(w, userId, "tax.confirmed", have, new Dictionary<string, string> { ["how"] = "manual" }, ct);
        return (await GetInAsync(w, userId, have.Value, ct))!;
    }

    /// <summary>Confirms or rejects several at once (at most <see cref="MaxBulk"/>): how many changed, and how many were not changed (already in that state, or not the person's). No mapping is learned from a bulk act.</summary>
    public async Task<(int Changed, int Unchanged)> BulkAsync(IWriteDb w, Guid userId, IReadOnlyList<Guid> ids, string status, CancellationToken ct)
    {
        await PersonLock.TakeAsync(w, userId, ct);
        var now = time.GetUtcNow();
        var changed = await w.QueryAsync("update tax_candidates set status = $3, reviewed_at = $4, updated_at = $4 where user_id = $1 and id = any($2) and status <> $3 returning id", r => r.GetGuid(0), ct, userId, ids.ToArray(), status, now);
        foreach (var id in changed) await audit.AddAsync(w, userId, status == "confirmed" ? "tax.confirmed" : "tax.rejected", id, new Dictionary<string, string> { ["how"] = "bulk" }, ct);
        return (changed.Count, ids.Count - changed.Count);
    }

    /// <summary>
    /// Decides the cases of a group together: the status (and the code and the share, when the person set them), all stamped with <paramref name="at"/>, by which <see cref="UndoAsync"/> finds them again. "suggested" hands them back to the sorter.
    /// With <paramref name="learn"/> the decision becomes a rule for the suggestions to come; Replaced says that it took the place of an older rule, which no undo can bring back.
    /// </summary>
    public async Task<Result<(int Changed, bool Learned, bool Replaced)>> DecideAsync(IWriteDb w, Guid userId, IReadOnlyList<Guid> ids, string status, string? code, decimal? percent, bool learn, DateTimeOffset at, CancellationToken ct)
    {
        await PersonLock.TakeAsync(w, userId, ct);
        var changed = await w.QueryAsync("""
            update tax_candidates set status = $3, tax_code = coalesce($4, tax_code), eligible_percent = coalesce($5, eligible_percent), reviewed_at = case when $3 = 'suggested' then null else $6 end, updated_at = $6
            where user_id = $1 and id = any($2) and (status <> $3 or tax_code <> coalesce($4, tax_code) or eligible_percent <> coalesce($5, eligible_percent)) returning id
            """, r => r.GetGuid(0), ct, userId, ids.ToArray(), status, code, percent, at);
        foreach (var id in changed) await audit.AddAsync(w, userId, status == "confirmed" ? "tax.confirmed" : status == "rejected" ? "tax.rejected" : "tax.reopened", id, new Dictionary<string, string> { ["how"] = "bulk" }, ct);
        if (!learn || status == "suggested") return (changed.Count, false, false);
        // the group is one name, which may stand for a merchant and for bookings without one: each of them learns it
        var about = (await w.QueryAsync(CandidateSelect + " where tc.user_id = $1 and tc.id = any($2)", Read, ct, userId, ids.ToArray())).DistinctBy(c => c.MerchantId?.ToString() ?? c.CounterpartyNorm).ToList();
        var learned = 0;
        foreach (var c in about)
        {
            var mapping = await WriteMappingAsync(w, userId, c, status == "confirmed" ? TaxMapping.Include : TaxMapping.Exclude, c.Code, c.Percent, at, ct);
            if (!mapping.Ok) return mapping.Error!;
            if (mapping.Value) learned++;
        }
        return (changed.Count, learned > 0, await CountAsync(w, "select count(*) from tax_mappings where user_id = $1 and created_at = $2", ct, userId, at) < learned);
    }

    /// <summary>
    /// Takes back what was decided together at <paramref name="at"/>: those cases have <paramref name="status"/> again, with the code and the share they had when those were changed too, and the rule learned with it goes. A case touched since then
    /// has another stamp and stays.
    /// </summary>
    public async Task<int> UndoAsync(IWriteDb w, Guid userId, DateTimeOffset at, string status, string? code, decimal? percent, CancellationToken ct)
    {
        await PersonLock.TakeAsync(w, userId, ct);
        var back = await w.QueryAsync("""
            update tax_candidates set status = $3, tax_code = coalesce($4, tax_code), eligible_percent = coalesce($5, eligible_percent), reviewed_at = case when $3 = 'suggested' then null else $6 end, updated_at = $6
            where user_id = $1 and reviewed_at = $2 returning id
            """, r => r.GetGuid(0), ct, userId, at, status, code, percent, time.GetUtcNow());
        foreach (var id in back) await audit.AddAsync(w, userId, status == "confirmed" ? "tax.confirmed" : status == "rejected" ? "tax.rejected" : "tax.reopened", id, new Dictionary<string, string> { ["how"] = "undo" }, ct);
        if (back.Count > 0)
            foreach (var id in await w.QueryAsync("delete from tax_mappings where user_id = $1 and created_at = $2 returning id", r => r.GetGuid(0), ct, userId, at)) await audit.AddAsync(w, userId, "tax.forgot", id, null, ct);
        return back.Count;
    }

    // ---- what was learned

    public Task<List<TaxMappingRow>> MappingRowsAsync(Guid userId, CancellationToken ct) =>
        db.QueryAsync("""
            select t.id, t.match_kind, coalesce(m.name, t.counterparty_norm, c.name, ''), t.action, t.tax_code, t.eligible_percent, t.created_at
            from tax_mappings t left join merchants m on m.id = t.merchant_id and m.user_id = t.user_id left join categories c on c.id = t.category_id and c.user_id = t.user_id
            where t.user_id = $1 order by t.created_at desc, t.id
            """, r => new TaxMappingRow(r.GetGuid(0), r.GetString(1), r.GetString(2), r.GetString(3), r.TextOrNull(4), r.GetDecimal(5), r.Time(6)), ct, userId);

    public async Task<bool> DeleteMappingAsync(IWriteDb w, Guid userId, Guid id, CancellationToken ct)
    {
        if (await w.ExecAsync("delete from tax_mappings where user_id = $1 and id = $2", ct, userId, id) == 0) return false;
        await audit.AddAsync(w, userId, "tax.forgot", id, null, ct);
        return true;
    }

    /// <summary>"Steuerdaten löschen": the person's candidates and mappings, nothing else (the switches stay, so a person who switched the assistant off does not find it on again). Returns what was deleted.</summary>
    public async Task<(long Candidates, long Mappings)> DeleteAllAsync(Guid userId, CancellationToken ct) =>
        await db.InTransactionAsync(async (conn, tx) =>
        {
            await PersonLock.TakeAsync(conn, tx, userId, ct);
            var result = (await conn.ExecAsync(tx, "delete from tax_candidates where user_id = $1", ct, userId), await conn.ExecAsync(tx, "delete from tax_mappings where user_id = $1", ct, userId));
            await audit.AddAsync(conn, tx, userId, "tax.deleted", null, new Dictionary<string, string> { ["candidates"] = result.Item1.ToString(), ["mappings"] = result.Item2.ToString() }, ct);
            return ((long)result.Item1, (long)result.Item2);
        }, ct);

    public Task AuditAsync(Guid userId, string action, Dictionary<string, string> detail, CancellationToken ct) =>
        db.InTransactionAsync((conn, tx) => audit.AddAsync(conn, tx, userId, action, null, detail, ct), ct);
}
