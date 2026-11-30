using Base.Core;
using Base.Data;
using Finance.Accounts;
using Finance.Audit;
using Npgsql;

namespace Finance.Transfers;

/// <summary>One leg of a pair for the page: the booking and its account.</summary>
public sealed record TransferLeg(Guid Id, Guid AccountId, DateOnly? Day, string Amount, string Currency, string Counterparty);

public sealed record TransferOffer(TransferLeg First, TransferLeg Second, string Confidence);
public sealed record DetectSummary(int Evaluated, int Linked, bool Applied);

/// <summary>
/// The flow of transfers between a person's own accounts (ARCHITECTURE 13.2, 13.3): detecting and linking, offering what it is not sure of, linking and
/// unlinking by hand, and marking a booking as a transfer to an account that is not kept here. Linking takes <b>two</b> accounts' locks, always <b>in the order
/// of their ids</b> and never inside another account's lock (an apply holds only its own), and checks again inside that both legs are still unpaired.
/// </summary>
public sealed class TransferService(NpgsqlDataSource db, AppAuditStore audit, TimeProvider time, ILogger<TransferService> log)
{
    /// <summary>
    /// The unpaired booked bookings that could be a leg: those whose currency and amount occur with both signs on more than one account, and (for a scope) on one of
    /// the touched accounts. The rest (the days, the evidence, "exactly one") is the pure <see cref="TransferDetection"/>'s, which sees every counterpart of an
    /// amount, so what it judges unique is unique in the whole history. A window function and not a self-join: right after an import a table has no statistics, a
    /// planner then expects one row and nests two loops of a hundred thousand (found by <c>TransferCostTests</c>).
    /// </summary>
    private const string CandidatesSql =
        """
        select id, account_id, amount, currency, day, counterparty_norm, counter_iban_token, counter_iban_last4, iban_token, iban_last4 from (
          select b.id, b.account_id, b.amount, b.currency, b.day, b.counterparty_norm, b.counter_iban_token, b.counter_iban_last4, a.iban_token, a.iban_last4,
            bool_or(b.amount < 0) over w as outgoing, bool_or(b.amount > 0) over w as incoming,
            min(b.account_id::text) over w <> max(b.account_id::text) over w as several,
            ($2::uuid[] is null or bool_or(b.account_id = any($2)) over w) as touched
          from bookings b join accounts a on a.user_id = b.user_id and a.id = b.account_id
          where b.user_id = $1 and b.status = 'booked' and b.transfer_id is null and not b.is_ignored and b.amount <> 0 and b.day is not null and coalesce(b.transfer_source, '') <> 'rule' and ($3::date is null or b.day >= $3)
          window w as (partition by b.currency, abs(b.amount))
        ) legs where outgoing and incoming and several and touched
        """;

    private static async Task<List<TransferCandidate>> LoadAsync(NpgsqlConnection conn, NpgsqlTransaction? tx, Guid userId, Guid[]? accounts, DateOnly? since, CancellationToken ct)
    {
        var list = new List<TransferCandidate>();
        await using var cmd = conn.Cmd(tx, CandidatesSql, userId, accounts, since);
        await using var r = await cmd.ExecuteReaderAsync(ct);
        while (await r.ReadAsync(ct))
            list.Add(new(r.GetGuid(0), r.GetGuid(1), r.GetDecimal(2), r.GetString(3), r.GetFieldValue<DateOnly>(4), r.GetString(5), r.IsDBNull(6) ? null : r.GetFieldValue<byte[]>(6),
                r.IsDBNull(8) ? null : r.GetFieldValue<byte[]>(8), r.TextOrNull(7), r.TextOrNull(9)));
        return list;
    }

    /// <summary>The pairs among the unpaired bookings of the person (those touching <paramref name="accounts"/>, or all; from <paramref name="since"/> on when given: the hint of the start page looks at the recent months only, the review card at everything), and, with <paramref name="apply"/>, the ones that link by themselves linked.</summary>
    public async Task<(DetectSummary Summary, IReadOnlyList<TransferPair> Pairs)> DetectAsync(Guid userId, Guid[]? accounts, bool apply, CancellationToken ct = default, DateOnly? since = null)
    {
        var (candidates, rules) = await db.InTransactionAsync<(List<TransferCandidate>, Dictionary<(Guid Account, string Counterparty, bool Income), Guid?>)>(async (conn, tx) =>
        {
            var rules = await TransferRuleStore.LoadMemoryAsync(conn, tx, userId, ct);
            // a booking whose rule says "to an account that is not kept here" has no partner to find
            return ([.. (await LoadAsync(conn, tx, userId, accounts, since, ct)).Where(c => !(rules.TryGetValue((c.AccountId, c.CounterpartyNorm, c.Amount > 0), out var t) && t is null))], rules);
        }, ct);
        var pairs = TransferDetection.Find(candidates, rules);
        var linked = 0;
        if (apply)
            foreach (var pair in pairs.Where(p => p.Confidence == TransferPair.Auto))
                if (await LinkAsync(userId, pair.First, pair.Second, "auto", ct) is { Ok: true }) linked++;
        return (new(candidates.Count, linked, apply), pairs);
    }

    /// <summary>
    /// After a write (an apply, a page of a sync, a booking by hand): links what links by itself among the bookings of those accounts and the unpaired ones of the
    /// others. Best effort: the write has happened, and a failure of the detection must never undo or fail it; the person can run it again.
    /// </summary>
    public async Task DetectAfterAsync(Guid userId, Guid[] accounts)
    {
        try { await DetectAsync(userId, accounts, true); }
        catch (Exception e) when (e is NpgsqlException or InvalidOperationException) { log.LogWarning("Looking for transfers failed: {Kind}", e.GetType().Name); }
    }

    /// <summary>The months an offer may reach back: the review card and the hint of the start page look at the same window, so the number in the hint is the number of rows on the page. Older unpaired bookings are linked by hand.</summary>
    public const int OfferMonths = 6;

    private async Task<List<TransferPair>> OfferedPairsAsync(Guid userId, CancellationToken ct)
    {
        var (_, pairs) = await DetectAsync(userId, null, false, ct, DateOnly.FromDateTime(time.GetLocalNow().DateTime).AddMonths(-OfferMonths));
        return [.. pairs.Where(p => p.Confidence != TransferPair.Auto)];
    }

    /// <summary>How many pairs are offered (the hint of the start page).</summary>
    public async Task<int> OfferCountAsync(Guid userId, CancellationToken ct = default) => (await OfferedPairsAsync(userId, ct)).Count;

    /// <summary>The pairs that are offered but not linked, with both legs, for the review card; sure ones first.</summary>
    public async Task<List<TransferOffer>> OffersAsync(Guid userId, CancellationToken ct = default)
    {
        var offers = await OfferedPairsAsync(userId, ct);
        if (offers.Count == 0) return [];
        var ids = offers.SelectMany(p => new[] { p.First, p.Second }).ToArray();
        var legs = (await db.QueryAsync("select id, account_id, day, amount, currency, counterparty from bookings where user_id = $1 and id = any($2)",
            r => new TransferLeg(r.GetGuid(0), r.GetGuid(1), r.IsDBNull(2) ? null : r.GetFieldValue<DateOnly>(2), MoneyJson.Text(r.GetDecimal(3)), r.GetString(4), r.GetString(5)), ct, userId, ids)).ToDictionary(l => l.Id);
        int Rank(string c) => c switch { TransferPair.High => 0, TransferPair.Medium => 1, _ => 2 };
        return [.. offers.OrderBy(p => Rank(p.Confidence)).ThenBy(p => legs[p.First].Day).Select(p => new TransferOffer(legs[p.First], legs[p.Second], p.Confidence))];
    }

    /// <summary>
    /// Links two bookings as the two legs of one transfer, under both accounts' locks taken in the order of their ids, after checking again inside that both are still
    /// unpaired. <paramref name="source"/> is <c>auto</c> (the app, not audited, <c>updated_at</c> untouched) or <c>manual</c> (the person: audited, remembered as rules, a
    /// change of theirs). A booking a file already marked keeps that source. A booking a guest made on a shared account is never linked by <c>auto</c> (it is offered, and the owner links it, ARCHITECTURE 17.9).
    /// </summary>
    public Task<Result> LinkAsync(Guid userId, Guid firstId, Guid secondId, string source, CancellationToken ct = default) =>
        db.InTransactionAsync<Result>(async (conn, tx) =>
        {
            var legs = new List<(Guid Id, Guid Account, decimal Amount, string Currency, string Norm)>();
            await using (var find = conn.Cmd(tx, "select id, account_id, amount, currency, counterparty_norm from bookings where user_id = $1 and id = any($2)", userId, new[] { firstId, secondId }))
            await using (var r = await find.ExecuteReaderAsync(ct))
                while (await r.ReadAsync(ct)) legs.Add((r.GetGuid(0), r.GetGuid(1), r.GetDecimal(2), r.GetString(3), r.GetString(4)));
            if (firstId == secondId || legs.Count != 2) return Error.NotFound();
            // the locks, in the order of the ids: two writers that link overlapping pairs cannot wait for each other
            foreach (var account in legs.Select(l => l.Account).Distinct().OrderBy(a => a.ToString("N"), StringComparer.Ordinal)) await conn.ExecAsync(tx, AccountLock.Sql, ct, account);
            var (a, b) = (legs[0], legs[1]);
            // read again inside the locks: nothing may have paired either leg since
            var (free, pending) = (0, false);
            await using (var again = conn.Cmd(tx, "select status = 'pending' from bookings where user_id = $1 and id = any($2) and transfer_id is null and (made_by is null or $3 <> 'auto') for update", userId, new[] { firstId, secondId }, source))
            await using (var r = await again.ExecuteReaderAsync(ct))
                while (await r.ReadAsync(ct)) { free++; pending |= r.GetBoolean(0); }
            if (free != 2) return Error.Conflict("transfer.already_linked", "One of the bookings is part of a transfer already.");
            // a pending row may still change or vanish when the bank books it, and a transfer is a pair of two settled legs
            if (pending) return Error.Conflict("transfer.pending", "A pending booking cannot be part of a transfer yet.");
            if (a.Account == b.Account) return Error.Conflict("transfer.same_account", "The two legs of a transfer are on different accounts.");
            if (a.Amount != -b.Amount || !string.Equals(a.Currency, b.Currency, StringComparison.OrdinalIgnoreCase)) return Error.Conflict("transfer.mismatch", "The two amounts of a transfer are equal and opposite, in one currency.");
            var now = time.GetUtcNow();
            var transfer = Ids.New();
            await conn.ExecAsync(tx,
                """
                update bookings set transfer_id = $3, is_transfer = true, transfer_source = coalesce(transfer_source, $4), updated_at = case when $4 = 'manual' then $5 else updated_at end
                where user_id = $1 and id = any($2)
                """, ct, userId, new[] { firstId, secondId }, transfer, source, now);
            if (source == "manual")
            {
                await TransferRuleStore.RememberAsync(conn, tx, userId, a.Account, a.Norm, a.Amount, b.Account, now, ct);
                await TransferRuleStore.RememberAsync(conn, tx, userId, b.Account, b.Norm, b.Amount, a.Account, now, ct);
                await audit.AddAsync(conn, tx, userId, "transfer.linked", transfer, null, ct);
            }
            return Result.Success;
        }, ct);

    /// <summary>Takes a pair apart: the transfer id and the transfer mark of both legs go. The rules stay until the person deletes them.</summary>
    public Task<Result> UnlinkAsync(Guid userId, Guid bookingId, CancellationToken ct = default) =>
        db.InTransactionAsync<Result>(async (conn, tx) =>
        {
            var accounts = new List<Guid>();
            Guid? transfer = null;
            await using (var find = conn.Cmd(tx, "select transfer_id from bookings where user_id = $1 and id = $2", userId, bookingId))
                transfer = await find.ExecuteScalarAsync(ct) is Guid t ? t : null;
            if (transfer is null) return Error.NotFound();
            await using (var legs = conn.Cmd(tx, "select distinct account_id from bookings where user_id = $1 and transfer_id = $2 order by 1", userId, transfer))
            await using (var r = await legs.ExecuteReaderAsync(ct))
                while (await r.ReadAsync(ct)) accounts.Add(r.GetGuid(0));
            foreach (var account in accounts.OrderBy(a => a.ToString("N"), StringComparer.Ordinal)) await conn.ExecAsync(tx, AccountLock.Sql, ct, account);
            await conn.ExecAsync(tx, "update bookings set transfer_id = null, is_transfer = false, transfer_source = null, updated_at = $3 where user_id = $1 and transfer_id = $2", ct, userId, transfer, time.GetUtcNow());
            await audit.AddAsync(conn, tx, userId, "transfer.unlinked", transfer, null, ct);
            return Result.Success;
        }, ct);

    /// <summary>
    /// "Ist eine Umbuchung" / "Konto nicht hier geführt": the person says this booking is a transfer (to <paramref name="target"/>, an account of theirs, or to none that is
    /// kept here) or that it is not. It is remembered as a rule, so later bookings of this counterparty are marked by themselves (to none) or found a partner (to an account).
    /// A booking that is linked is unlinked, not marked.
    /// </summary>
    public async Task<Result> MarkAsync(Guid userId, Guid bookingId, bool mark, Guid? target, CancellationToken ct = default)
    {
        Result result;
        try { result = await MarkInAsync(userId, bookingId, mark, target, ct); }
        catch (PostgresException e) when (e.SqlState == PostgresErrorCodes.ForeignKeyViolation) { return Error.NotFound(); }
        // a partner may already be there: look for it, outside the lock
        if (result.Ok && mark && target is { } other) await DetectAfterAsync(userId, [other]);
        return result;
    }

    private Task<Result> MarkInAsync(Guid userId, Guid bookingId, bool mark, Guid? target, CancellationToken ct) =>
        db.InTransactionAsync<Result>(async (conn, tx) =>
        {
            // the account's lock first, then the state is read (and held) under it: a link made in between would otherwise be marked over
            var found = await conn.Cmd(tx, "select account_id from bookings where user_id = $1 and id = $2", userId, bookingId).ExecuteScalarAsync(ct);
            if (found is not Guid account) return Error.NotFound();
            await conn.ExecAsync(tx, AccountLock.Sql, ct, account);
            string norm;
            decimal amount;
            bool linked;
            await using (var find = conn.Cmd(tx, "select counterparty_norm, amount, transfer_id is not null from bookings where user_id = $1 and id = $2 for update", userId, bookingId))
            await using (var r = await find.ExecuteReaderAsync(ct))
            {
                if (!await r.ReadAsync(ct)) return Error.NotFound();
                (norm, amount, linked) = (r.GetString(0), r.GetDecimal(1), r.GetBoolean(2));
            }
            if (linked) return Error.Conflict("transfer.already_linked", "The booking is part of a transfer; take the transfer apart first.");
            if (target == account) return Error.Conflict("transfer.same_account", "The two legs of a transfer are on different accounts.");
            var now = time.GetUtcNow();
            if (mark)
            {
                await conn.ExecAsync(tx, "update bookings set is_transfer = true, transfer_source = 'manual', updated_at = $3 where user_id = $1 and id = $2", ct, userId, bookingId, now);
                await TransferRuleStore.RememberAsync(conn, tx, userId, account, norm, amount, target, now, ct);
            }
            else
            {
                await conn.ExecAsync(tx, "update bookings set is_transfer = false, transfer_source = null, updated_at = $3 where user_id = $1 and id = $2", ct, userId, bookingId, now);
                await TransferRuleStore.ForgetAsync(conn, tx, userId, account, norm, amount, ct);
            }
            return Result.Success;
        }, ct);
}
