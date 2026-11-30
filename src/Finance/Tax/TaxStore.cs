using Base.Core;
using Base.Data;
using Finance.Accounts;
using Finance.Audit;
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
    public const int MaxCandidates = 20_000, MaxMappings = 500, MaxBulk = 500, BatchRows = 500;

    private static readonly Guid NoLine = Guid.Empty;

    private sealed record Held(Guid Id, string Status, int Year, string Code, decimal Percent, string Source, decimal? Confidence, string Reason, bool Reviewed);

    // ---- the switches

    public async Task<TaxSettings> SettingsAsync(Guid userId, CancellationToken ct) =>
        await db.FirstAsync("select enabled, auto_suggest from tax_settings where user_id = $1", r => new TaxSettings(r.GetBoolean(0), r.GetBoolean(1)), ct, userId) ?? TaxSettings.Default;

    public async Task<TaxSettings> SetSettingsAsync(Guid userId, bool? enabled, bool? autoSuggest, CancellationToken ct) =>
        await db.InTransactionAsync(async (conn, tx) =>
        {
            await PersonLock.TakeAsync(conn, tx, userId, ct);
            var before = await SettingsAsync(userId, ct);
            var after = new TaxSettings(enabled ?? before.Enabled, autoSuggest ?? before.AutoSuggest);
            await conn.ExecAsync(tx, "insert into tax_settings (user_id, enabled, auto_suggest, updated_at) values ($1, $2, $3, $4) on conflict (user_id) do update set enabled = $2, auto_suggest = $3, updated_at = $4", ct,
                userId, after.Enabled, after.AutoSuggest, time.GetUtcNow());
            if (after.Enabled != before.Enabled) await audit.AddAsync(conn, tx, userId, after.Enabled ? "tax.enabled" : "tax.disabled", null, null, ct);
            return after;
        }, ct);

    /// <summary>The people the daily job looks at: those with bookings who did not switch the assistant or its suggestions off (a person with no row has both on).</summary>
    public Task<List<Guid>> PeopleDueAsync(CancellationToken ct) =>
        db.QueryAsync("""
            select u.id from users u
            where exists (select 1 from bookings b where b.user_id = u.id)
              and not exists (select 1 from tax_settings s where s.user_id = u.id and not (s.enabled and s.auto_suggest))
            order by u.id
            """, r => r.GetGuid(0), ct);

    // ---- the rules' input

    public async Task<TaxMappings> MappingsAsync(Guid userId, CancellationToken ct) =>
        new(await db.QueryAsync("select id, match_kind, merchant_id, counterparty_norm, category_id, action, tax_code, eligible_percent from tax_mappings where user_id = $1",
            r => new TaxMapping(r.GetGuid(0), r.GetString(1), r.IsDBNull(2) ? null : r.GetGuid(2), r.TextOrNull(3), r.IsDBNull(4) ? null : r.GetGuid(4), r.GetString(5), r.TextOrNull(6), r.GetDecimal(7)), ct, userId));

    /// <summary>
    /// The counted rows of a tax year, in the order of their keys, <paramref name="limit"/> of them after the key given (ARCHITECTURE 20.3). <c>counted_rows</c> leaves out ignored bookings and transfers and has a split booking as its lines; what is
    /// read here is booked, outgoing and <b>net of the booking's refunds in its own currency</b> (a refund of a split booking belongs to its largest line, as <c>counted_rows</c> gives its category).
    /// </summary>
    public Task<List<TaxRow>> RowsAsync(Guid userId, int year, Guid afterBooking, Guid afterLine, int limit, CancellationToken ct) =>
        db.QueryAsync("""
            select cr.booking_id, cr.line_id, cr.day, cr.amount + coalesce(rf.refunded, 0), cr.currency, cr.category_id, c.key, cr.merchant_id, coalesce(m.name, ''), b.counterparty, b.counterparty_norm, b.purpose, b.contract_id is not null
            from counted_rows cr
            join bookings b on b.id = cr.booking_id and b.user_id = cr.user_id
            left join categories c on c.id = cr.category_id and c.user_id = cr.user_id
            left join merchants m on m.id = cr.merchant_id and m.user_id = cr.user_id
            left join (select refund_of_id, currency, sum(amount) as refunded from bookings where user_id = $1 and refund_of_id is not null and status = 'booked' and not is_ignored and not is_transfer group by refund_of_id, currency) rf
              on rf.refund_of_id = cr.booking_id and rf.currency = cr.currency
             and (cr.line_id is null or cr.line_id = (select l.id from booking_lines l where l.booking_id = cr.booking_id and l.user_id = cr.user_id order by abs(l.amount) desc, l.sort, l.id limit 1))
            where cr.user_id = $1 and cr.status = 'booked' and cr.amount < 0 and cr.day >= make_date($2, 1, 1) and cr.day < make_date($2 + 1, 1, 1)
              and (cr.booking_id, coalesce(cr.line_id, $4)) > ($3, $4)
            order by cr.booking_id, coalesce(cr.line_id, $4)
            limit $5
            """, r => new TaxRow(r.GetGuid(0), r.IsDBNull(1) ? null : r.GetGuid(1), r.GetFieldValue<DateOnly>(2), r.GetDecimal(3), r.GetString(4), r.IsDBNull(5) ? null : r.GetGuid(5), r.TextOrNull(6),
                r.IsDBNull(7) ? null : r.GetGuid(7), r.GetString(8), r.GetString(9), r.GetString(10), r.GetString(11), r.GetBoolean(12)), ct, userId, year, afterBooking, NoLine, limit);

    // ---- what a run writes

    /// <summary>
    /// One batch of a run (ARCHITECTURE 20.3), in one transaction: <paramref name="rows"/> are what was read, <paramref name="matches"/> what the rules found for some of them. A new match becomes <c>suggested</c> (up to the cap, counted under the
    /// person's lock); an existing <c>suggested</c> is refreshed only when something differs, so a second run moves no <c>updated_at</c>; a row that no longer matches loses its <c>suggested</c> candidate; <b>a confirmed or a rejected row is never touched</b>.
    /// </summary>
    public async Task<TaxApplied> ApplyAsync(Guid userId, int year, IReadOnlyList<TaxRow> rows, IReadOnlyDictionary<(Guid, Guid?), TaxMatch> matches, CancellationToken ct) =>
        await db.InTransactionAsync(async (conn, tx) =>
        {
            if (rows.Count == 0) return new TaxApplied(0, 0, 0, false);
            await PersonLock.TakeAsync(conn, tx, userId, ct);
            var now = time.GetUtcNow();
            var existing = new Dictionary<(Guid, Guid), Held>();
            await using (var cmd = conn.Cmd(tx, "select id, booking_id, coalesce(line_id, $3), status, tax_year, tax_code, eligible_percent, source, confidence, reason, reviewed_at is not null from tax_candidates where user_id = $1 and booking_id = any($2)",
                userId, rows.Select(r => r.BookingId).Distinct().ToArray(), NoLine))
            await using (var r = await cmd.ExecuteReaderAsync(ct))
                while (await r.ReadAsync(ct)) existing[(r.GetGuid(1), r.GetGuid(2))] = new(r.GetGuid(0), r.GetString(3), r.GetInt32(4), r.GetString(5), r.GetDecimal(6), r.GetString(7), r.IsDBNull(8) ? null : r.GetDecimal(8), r.GetString(9), r.GetBoolean(10));
            var room = MaxCandidates - Convert.ToInt32(await conn.Cmd(tx, "select count(*) from tax_candidates where user_id = $1", userId).ExecuteScalarAsync(ct));
            var version = GermanyTax.RuleVersion(year);
            int added = 0, refreshed = 0, removed = 0;
            var capped = false;
            foreach (var row in rows)
            {
                var key = (row.BookingId, row.LineId ?? NoLine);
                matches.TryGetValue((row.BookingId, row.LineId), out var match);
                if (!existing.TryGetValue(key, out var have))
                {
                    if (match is null) continue;
                    if (room <= 0) { capped = true; continue; }
                    added += await conn.ExecAsync(tx, """
                        insert into tax_candidates (id, user_id, tax_year, booking_id, line_id, tax_code, status, eligible_percent, source, confidence, reason, rule_version, note, created_at, updated_at)
                        values ($1, $2, $3, $4, $5, $6, 'suggested', $7, $8, $9, $10, $11, '', $12, $12) on conflict do nothing
                        """, ct, Ids.New(), userId, year, row.BookingId, row.LineId, match.Code, match.EligiblePercent, match.Source, match.Confidence, match.Reason, version, now);
                    room--;
                }
                else if (have.Status != "suggested") continue;
                else if (match is null) removed += await conn.ExecAsync(tx, "delete from tax_candidates where user_id = $1 and id = $2 and status = 'suggested'", ct, userId, have.Id);
                // a suggestion the person has touched (a share or a code changed, a note) keeps what they set; only its year follows its booking
                else if (have.Reviewed ? have.Year != year : have.Year != year || have.Code != match.Code || have.Percent != match.EligiblePercent || have.Source != match.Source || have.Confidence != match.Confidence || have.Reason != match.Reason)
                    refreshed += have.Reviewed
                        ? await conn.ExecAsync(tx, "update tax_candidates set tax_year = $3, rule_version = $4, updated_at = $5 where user_id = $1 and id = $2 and status = 'suggested'", ct, userId, have.Id, year, version, now)
                        : await conn.ExecAsync(tx, "update tax_candidates set tax_year = $3, tax_code = $4, eligible_percent = $5, source = $6, confidence = $7, reason = $8, rule_version = $9, updated_at = $10 where user_id = $1 and id = $2 and status = 'suggested'", ct,
                            userId, have.Id, year, match.Code, match.EligiblePercent, match.Source, match.Confidence, match.Reason, version, now);
            }
            return new TaxApplied(added, refreshed, removed, capped);
        }, ct);

    /// <summary>The end of a run: a <c>suggested</c> candidate of the year whose booking was not among the rows seen (it was ignored, became a transfer, was refunded in full, or moved to another year) goes. Decided rows stay.</summary>
    public Task<int> PruneAsync(Guid userId, int year, IReadOnlyCollection<(Guid Booking, Guid? Line)> seen, CancellationToken ct) =>
        db.ExecAsync("""
            delete from tax_candidates tc where tc.user_id = $1 and tc.tax_year = $2 and tc.status = 'suggested'
              and not exists (select 1 from unnest($3::uuid[], $4::uuid[]) s (b, l) where s.b = tc.booking_id and s.l = coalesce(tc.line_id, $5))
            """, ct, userId, year, seen.Select(s => s.Booking).ToArray(), seen.Select(s => s.Line ?? NoLine).ToArray(), NoLine);

    // ---- reading candidates

    private const string CandidateSelect =
        """
        select tc.id, tc.tax_year, tc.booking_id, tc.line_id, tc.tax_code, tc.status, tc.eligible_percent, tc.source, tc.confidence, tc.reason, tc.note, tc.reviewed_at,
               b.day, b.counterparty, b.purpose, b.merchant_id, coalesce(m.name, ''), b.counterparty_norm, coalesce(l.amount, b.amount) + coalesce(rf.refunded, 0), b.currency, b.contract_id is not null, b.contract_id
        from tax_candidates tc
        join bookings b on b.id = tc.booking_id and b.user_id = tc.user_id
        left join booking_lines l on l.id = tc.line_id and l.user_id = tc.user_id
        left join merchants m on m.id = b.merchant_id and m.user_id = b.user_id
        left join (select refund_of_id, currency, sum(amount) as refunded from bookings where user_id = $1 and refund_of_id is not null and status = 'booked' and not is_ignored and not is_transfer group by refund_of_id, currency) rf
          on rf.refund_of_id = b.id and rf.currency = b.currency
         and (tc.line_id is null or tc.line_id = (select l2.id from booking_lines l2 where l2.booking_id = b.id and l2.user_id = b.user_id order by abs(l2.amount) desc, l2.sort, l2.id limit 1))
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

    /// <summary>For each candidate of a page: how many other <c>suggested</c> ones are about the same merchant (else the same counterparty), what "Immer so zuordnen" would touch (ARCHITECTURE 20.2).</summary>
    public async Task<Dictionary<Guid, int>> SimilarAsync(Guid userId, IReadOnlyCollection<Guid> ids, CancellationToken ct) =>
        ids.Count == 0 ? [] : (await db.QueryAsync("""
            select tc.id, (select count(*) from tax_candidates o join bookings ob on ob.id = o.booking_id and ob.user_id = o.user_id
                           where o.user_id = tc.user_id and o.status = 'suggested' and o.id <> tc.id
                             and case when b.merchant_id is not null then ob.merchant_id = b.merchant_id else ob.merchant_id is null and b.counterparty_norm <> '' and ob.counterparty_norm = b.counterparty_norm end)
            from tax_candidates tc join bookings b on b.id = tc.booking_id and b.user_id = tc.user_id where tc.user_id = $1 and tc.id = any($2)
            """, r => (r.GetGuid(0), r.GetInt32(1)), ct, userId, ids.ToArray())).ToDictionary(x => x.Item1, x => x.Item2);

    /// <summary>The years of the person's candidates, newest first.</summary>
    public Task<List<int>> YearsAsync(Guid userId, CancellationToken ct) =>
        db.QueryAsync("select distinct tax_year from tax_candidates where user_id = $1 order by tax_year desc", r => r.GetInt32(0), ct, userId);

    /// <summary>The number of open suggestions of a year (what the December hint says).</summary>
    public async Task<long> OpenSuggestionsAsync(Guid userId, int year, CancellationToken ct) =>
        await db.ScalarAsync<long>("select count(*) from tax_candidates where user_id = $1 and tax_year = $2 and status = 'suggested'", ct, userId, year);

    /// <summary>The candidates of a year whose booking is a payment of a contract with an unanswered price change (14.2), for the checklist.</summary>
    public async Task<long> PriceChangedAsync(Guid userId, int year, CancellationToken ct) =>
        await db.ScalarAsync<long>("""
            select count(*) from tax_candidates tc join bookings b on b.id = tc.booking_id and b.user_id = tc.user_id
            where tc.user_id = $1 and tc.tax_year = $2 and tc.status <> 'rejected'
              and exists (select 1 from contract_price_changes p where p.user_id = b.user_id and p.contract_id = b.contract_id and p.status = 'pending')
            """, ct, userId, year);

    // ---- what a person decides

    /// <summary>The fields of a change: null is "unchanged". <paramref name="Learn"/> writes a mapping from the decision (confirm: include, reject: exclude).</summary>
    public sealed record Change(string? Status, string? Code, decimal? Percent, string? Note, bool Learn);

    /// <summary>The result of a change: the candidate as it is now, and whether a mapping was written (a booking with neither a merchant nor a counterparty has nothing to learn from).</summary>
    public sealed record Changed(TaxCandidate Candidate, bool Learned);

    public async Task<Result<Changed>> ChangeAsync(Guid userId, Guid id, Change c, CancellationToken ct) =>
        await db.InTransactionAsync<Result<Changed>>(async (conn, tx) =>
        {
            await PersonLock.TakeAsync(conn, tx, userId, ct);
            if (await GetInAsync(conn, tx, userId, id, ct) is not { } have) return Error.NotFound();
            var now = time.GetUtcNow();
            var status = c.Status ?? have.Status;
            var (code, percent, note) = (c.Code ?? have.Code, c.Percent ?? have.Percent, c.Note ?? have.Note);
            var fields = new List<string>();
            if (code != have.Code) fields.Add("code");
            if (percent != have.Percent) fields.Add("percent");
            if (note != have.Note) fields.Add("note");
            if (status == have.Status && fields.Count == 0 && !c.Learn) return new Changed(have, false);
            // whatever the person touches is stamped: a later run leaves a touched suggestion as it is
            await conn.ExecAsync(tx, "update tax_candidates set status = $3, tax_code = $4, eligible_percent = $5, note = $6, reviewed_at = $7, updated_at = $7 where user_id = $1 and id = $2", ct, userId, id, status, code, percent, note, now);
            if (status != have.Status) await audit.AddAsync(conn, tx, userId, status == "confirmed" ? "tax.confirmed" : status == "rejected" ? "tax.rejected" : "tax.reopened", id, null, ct);
            foreach (var field in fields) await audit.AddAsync(conn, tx, userId, "tax.changed", id, new Dictionary<string, string> { ["field"] = field }, ct);
            var learned = false;
            if (c.Learn && status != "suggested")
            {
                var mapping = await WriteMappingAsync(conn, tx, userId, have, status == "confirmed" ? TaxMapping.Include : TaxMapping.Exclude, code, percent, now, ct);
                if (mapping.Error is { } e) return e;
                learned = mapping.Value;
            }
            return new Changed((await GetInAsync(conn, tx, userId, id, ct))!, learned);
        }, ct);

    private async Task<Result<bool>> WriteMappingAsync(NpgsqlConnection conn, NpgsqlTransaction tx, Guid userId, TaxCandidate about, string action, string code, decimal percent, DateTimeOffset now, CancellationToken ct)
    {
        // a merchant if there is one, else the normalised counterparty; a booking with neither teaches nothing
        var (kind, merchant, norm) = about.MerchantId is { } m ? (TaxMapping.Merchant, (Guid?)m, (string?)null) : about.CounterpartyNorm.Length > 0 ? (TaxMapping.Counterparty, null, about.CounterpartyNorm) : ("", null, null);
        if (kind.Length == 0) return false;
        var key = merchant?.ToString() ?? norm!;
        var exists = Convert.ToInt64(await conn.Cmd(tx, "select count(*) from tax_mappings where user_id = $1 and match_kind = $2 and coalesce(merchant_id::text, counterparty_norm, category_id::text) = $3", userId, kind, key).ExecuteScalarAsync(ct)) > 0;
        if (!exists && Convert.ToInt64(await conn.Cmd(tx, "select count(*) from tax_mappings where user_id = $1", userId).ExecuteScalarAsync(ct)) >= MaxMappings)
            return Error.Conflict("tax.too_many_mappings", "There are too many learned assignments.");
        await conn.ExecAsync(tx, """
            insert into tax_mappings (id, user_id, match_kind, merchant_id, counterparty_norm, action, tax_code, eligible_percent, created_at) values ($1, $2, $3, $4, $5, $6, $7, $8, $9)
            on conflict (user_id, match_kind, coalesce(merchant_id::text, counterparty_norm, category_id::text)) do update set action = $6, tax_code = $7, eligible_percent = $8
            """, ct, Ids.New(), userId, kind, merchant, norm, action, action == TaxMapping.Include ? code : null, percent, now);
        await audit.AddAsync(conn, tx, userId, "tax.learned", null, new Dictionary<string, string> { ["action"] = action }, ct);
        return true;
    }

    private static async Task<T?> ScalarOrNullAsync<T>(NpgsqlConnection conn, NpgsqlTransaction tx, string sql, CancellationToken ct, params object?[] args) where T : struct =>
        await conn.Cmd(tx, sql, args).ExecuteScalarAsync(ct) is { } v and not DBNull ? (T)v : null;

    private static async Task<TaxCandidate?> GetInAsync(NpgsqlConnection conn, NpgsqlTransaction tx, Guid userId, Guid id, CancellationToken ct)
    {
        await using var cmd = conn.Cmd(tx, CandidateSelect + " where tc.user_id = $1 and tc.id = $2", userId, id);
        await using var r = await cmd.ExecuteReaderAsync(ct);
        return await r.ReadAsync(ct) ? Read(r) : null;
    }

    /// <summary>
    /// A booking (or line) the rules missed, made a <c>confirmed</c> candidate by hand (source <c>manual</c>, no score). It has to be one the sorter could look at: booked, outgoing, counted. A candidate that exists already (suggested or rejected) is
    /// turned into the confirmed one; a confirmed one is left as it is. A line has to belong to the booking (<c>booking_lines</c> has no owner pair to key on, so it is checked here).
    /// </summary>
    public async Task<Result<TaxCandidate>> AddManualAsync(Guid userId, Guid bookingId, Guid? lineId, string code, decimal percent, CancellationToken ct) =>
        await db.InTransactionAsync<Result<TaxCandidate>>(async (conn, tx) =>
        {
            await PersonLock.TakeAsync(conn, tx, userId, ct);
            if (!(Convert.ToInt64(await conn.Cmd(tx, "select count(*) from bookings where user_id = $1 and id = $2", userId, bookingId).ExecuteScalarAsync(ct)) > 0)) return Error.NotFound();
            if (lineId is { } line && Convert.ToInt64(await conn.Cmd(tx, "select count(*) from booking_lines where user_id = $1 and id = $2 and booking_id = $3", userId, line, bookingId).ExecuteScalarAsync(ct)) == 0) return Error.NotFound();
            // what the sorter looks at: a counted, booked, outgoing row with a day
            var year = await ScalarOrNullAsync<int>(conn, tx, "select extract(year from day)::int from counted_rows where user_id = $1 and booking_id = $2 and line_id is not distinct from $3 and status = 'booked' and amount < 0 and day is not null", ct, userId, bookingId, lineId);
            if (year is null) return Error.Conflict("tax.not_a_candidate", "Only a booked expense that counts can be a tax case.");
            if (!GermanyTax.Supports(year.Value)) return Error.Conflict("tax.year_unsupported", "There are no rules for this tax year.");
            var now = time.GetUtcNow();
            var have = await ScalarOrNullAsync<Guid>(conn, tx, "select id from tax_candidates where user_id = $1 and booking_id = $2 and line_id is not distinct from $3", ct, userId, bookingId, lineId);
            if (have is null)
            {
                if (Convert.ToInt64(await conn.Cmd(tx, "select count(*) from tax_candidates where user_id = $1", userId).ExecuteScalarAsync(ct)) >= MaxCandidates) return Error.Conflict("tax.too_many", "There are too many tax cases.");
                have = Ids.New();
                await conn.ExecAsync(tx, "insert into tax_candidates (id, user_id, tax_year, booking_id, line_id, tax_code, status, eligible_percent, source, reason, rule_version, note, created_at, updated_at, reviewed_at) values ($1, $2, $3, $4, $5, $6, 'confirmed', $7, 'manual', 'manual', $8, '', $9, $9, $9)",
                    ct, have, userId, year, bookingId, lineId, code, percent, GermanyTax.RuleVersion(year.Value), now);
            }
            else if (await conn.ExecAsync(tx, "update tax_candidates set status = 'confirmed', tax_code = $3, eligible_percent = $4, source = 'manual', confidence = null, reason = 'manual', tax_year = $5, rule_version = $6, reviewed_at = $7, updated_at = $7 where user_id = $1 and id = $2 and status <> 'confirmed'",
                ct, userId, have, code, percent, year, GermanyTax.RuleVersion(year.Value), now) == 0) return (await GetInAsync(conn, tx, userId, have.Value, ct))!;
            await audit.AddAsync(conn, tx, userId, "tax.confirmed", have, new Dictionary<string, string> { ["how"] = "manual" }, ct);
            return (await GetInAsync(conn, tx, userId, have.Value, ct))!;
        }, ct);

    /// <summary>Confirms or rejects several at once (at most <see cref="MaxBulk"/>): how many changed, and how many were not changed (already in that state, or not the person's). No mapping is learned from a bulk act.</summary>
    public async Task<(int Changed, int Unchanged)> BulkAsync(Guid userId, IReadOnlyList<Guid> ids, string status, CancellationToken ct) =>
        await db.InTransactionAsync(async (conn, tx) =>
        {
            await PersonLock.TakeAsync(conn, tx, userId, ct);
            var now = time.GetUtcNow();
            var changed = new List<Guid>();
            await using (var cmd = conn.Cmd(tx, "update tax_candidates set status = $3, reviewed_at = $4, updated_at = $4 where user_id = $1 and id = any($2) and status <> $3 returning id", userId, ids.ToArray(), status, now))
            await using (var r = await cmd.ExecuteReaderAsync(ct))
                while (await r.ReadAsync(ct)) changed.Add(r.GetGuid(0));
            foreach (var id in changed) await audit.AddAsync(conn, tx, userId, status == "confirmed" ? "tax.confirmed" : "tax.rejected", id, new Dictionary<string, string> { ["how"] = "bulk" }, ct);
            return (changed.Count, ids.Count - changed.Count);
        }, ct);

    // ---- what was learned

    public Task<List<TaxMappingRow>> MappingRowsAsync(Guid userId, CancellationToken ct) =>
        db.QueryAsync("""
            select t.id, t.match_kind, coalesce(m.name, t.counterparty_norm, c.name, ''), t.action, t.tax_code, t.eligible_percent, t.created_at
            from tax_mappings t left join merchants m on m.id = t.merchant_id and m.user_id = t.user_id left join categories c on c.id = t.category_id and c.user_id = t.user_id
            where t.user_id = $1 order by t.created_at desc, t.id
            """, r => new TaxMappingRow(r.GetGuid(0), r.GetString(1), r.GetString(2), r.GetString(3), r.TextOrNull(4), r.GetDecimal(5), r.Time(6)), ct, userId);

    public async Task<bool> DeleteMappingAsync(Guid userId, Guid id, CancellationToken ct) =>
        await db.InTransactionAsync(async (conn, tx) =>
        {
            if (await conn.ExecAsync(tx, "delete from tax_mappings where user_id = $1 and id = $2", ct, userId, id) == 0) return false;
            await audit.AddAsync(conn, tx, userId, "tax.forgot", id, null, ct);
            return true;
        }, ct);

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
