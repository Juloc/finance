using Base.Core;
using Base.Data;
using Npgsql;

namespace Finance.Transfers;

/// <summary>One leg of a pair for the page: the booking and its account.</summary>
public sealed record TransferLeg(Guid Id, Guid AccountId, DateOnly? Day, string Amount, string Currency, string Counterparty);

public sealed record TransferOffer(TransferLeg First, TransferLeg Second, string Confidence);
public sealed record DetectSummary(int Evaluated, int Linked, bool Applied);

/// <summary>
/// The flow of transfers that runs outside a request of a page (ARCHITECTURE 13.2, 13.3): after an import, a sync or a booking by hand it looks for the pairs that link by themselves and links them, and it counts what is only offered
/// (the hint of the start page). The pages read and change transfers through <see cref="TransfersLogic"/>; linking takes <b>two</b> accounts' locks, always <b>in the order of their ids</b> and never inside another account's lock.
/// </summary>
public sealed class TransferService(NpgsqlDataSource db, TimeProvider time, ILogger<TransferService> log)
{
    private static async Task<List<TransferCandidate>> LoadAsync(NpgsqlConnection conn, NpgsqlTransaction? tx, Guid userId, Guid[]? accounts, DateOnly? since, CancellationToken ct)
    {
        var list = new List<TransferCandidate>();
        await using var cmd = conn.Cmd(tx, TransferCandidates.Sql, userId, accounts, since);
        await using var r = await cmd.ExecuteReaderAsync(ct);
        while (await r.ReadAsync(ct)) list.Add(TransferCandidates.Read(r));
        return list;
    }

    /// <summary>The pairs among the unpaired bookings of the person (those touching <paramref name="accounts"/>, or all; from <paramref name="since"/> on when given: the hint of the start page looks at the recent months only, the review page at the same), and, with <paramref name="apply"/>, the ones that link by themselves linked.</summary>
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
        {
            foreach (var pair in pairs.Where(p => p.Confidence == TransferPair.Auto))
                if (await LinkAsync(userId, pair.First, pair.Second, "auto", ct) is { Ok: true }) linked++;
            // after the near pairs, which come first: the debits to PayPal that are paid later
            await PayLaterAsync(userId, ct);
        }
        return (new(candidates.Count, linked, apply), pairs);
    }

    /// <summary>The debits of PayPal "pay later" of one person, judged again in a transaction of its own under the locks of the accounts (<see cref="PayLaterStore"/>).</summary>
    public async Task PayLaterAsync(Guid userId, CancellationToken ct = default)
    {
        await using var tx = await SqlTx.BeginAsync(db, ct);
        await PayLaterStore.ApplyAsync(tx, time, userId, ct);
        await tx.CommitAsync(ct);
    }

    /// <summary>The same for everyone with a PayPal account: what was there before the rule, and whatever a write that does not look has changed (the daily job).</summary>
    public async Task PayLaterForAllAsync(CancellationToken ct)
    {
        var people = await db.QueryAsync($"select distinct a.user_id from accounts a where {PaymentProviders.AccountSql("a")}", r => r.GetGuid(0), ct);
        var failed = 0;
        foreach (var person in people)
        {
            try { await PayLaterAsync(person, ct); }
            catch (Exception e) when (e is NpgsqlException or InvalidOperationException) { failed++; log.LogWarning("Pay later failed for a person: {Kind}", e.GetType().Name); }
        }
        if (failed > 0) throw new InvalidOperationException("pay_later.failed");
    }

    /// <summary>
    /// After a write (an apply, a page of a sync, a booking by hand): links what links by itself among the bookings of those accounts and the unpaired ones of the others, and the planned payments that came. Best effort: the write has happened, and a failure of the
    /// detection must never undo or fail it; the person can run it again.
    /// </summary>
    public async Task DetectAfterAsync(Guid userId, Guid[] accounts)
    {
        try { await DetectAsync(userId, accounts, true); }
        catch (Exception e) when (e is NpgsqlException or InvalidOperationException) { log.LogWarning("Looking for transfers failed: {Kind}", e.GetType().Name); }
        // after the transfers, which are never a planned payment (ARCHITECTURE 14.13)
        try { await Finance.Planned.PlannedStore.MatchAsync(db, time, userId); }
        catch (Exception e) when (e is NpgsqlException or InvalidOperationException) { log.LogWarning("Looking for planned payments failed: {Kind}", e.GetType().Name); }
    }

    /// <summary>How many pairs are offered (the hint of the start page): the pairs the app is not sure of, that the person did not dismiss, among the bookings of the last <see cref="TransfersLogic.OfferMonths"/> months.</summary>
    public async Task<int> OfferCountAsync(Guid userId, CancellationToken ct = default)
    {
        var (_, pairs) = await DetectAsync(userId, null, false, ct, DateOnly.FromDateTime(time.GetLocalNow().DateTime).AddMonths(-TransfersLogic.OfferMonths));
        var offered = pairs.Where(p => p.Confidence != TransferPair.Auto).ToList();
        if (offered.Count == 0) return 0;
        var dismissed = await db.QueryAsync("select a_booking_id, b_booking_id from transfer_dismissals where user_id = $1", r => (r.GetGuid(0), r.GetGuid(1)), ct, userId);
        return offered.Count(p => !TransfersLogic.IsDismissed(dismissed, p));
    }

    /// <summary>The same count as <see cref="OfferCountAsync"/> from statements of a batch of the caller's (call the answer after the batch ran); <paramref name="userId"/> owns every row read.</summary>
    public Func<int> AddOffers(SqlBatch batch, Guid userId)
    {
        var since = DateOnly.FromDateTime(time.GetLocalNow().DateTime).AddMonths(-TransfersLogic.OfferMonths);
        var memory = batch.Add(TransferRuleStore.MemorySql, TransferRuleStore.ReadMemory, userId);
        var candidates = batch.Add(TransferCandidates.Sql, TransferCandidates.Read, userId, null, since);
        var dismissed = batch.Add("select a_booking_id, b_booking_id from transfer_dismissals where user_id = $1", r => (r.GetGuid(0), r.GetGuid(1)), userId);
        return () =>
        {
            var rules = memory.Items.ToDictionary(m => (m.Account, m.Counterparty, m.Income), m => m.Target);
            var pairs = TransferDetection.Find([.. candidates.Items.Where(c => !(rules.TryGetValue((c.AccountId, c.CounterpartyNorm, c.Amount > 0), out var t) && t is null))], rules);
            return pairs.Count(p => p.Confidence != TransferPair.Auto && !TransfersLogic.IsDismissed(dismissed.Items, p));
        };
    }

    /// <summary>Links two bookings as the two legs of one transfer, in a transaction of its own (<see cref="TransfersLogic.LinkAsync"/>): the app's own finding (<c>auto</c>) or the person's (<c>manual</c>).</summary>
    public async Task<Result> LinkAsync(Guid userId, Guid firstId, Guid secondId, string source, CancellationToken ct = default)
    {
        await using var tx = await SqlTx.BeginAsync(db, ct);
        var done = await TransfersLogic.LinkAsync(tx, time, userId, firstId, secondId, source, ct);
        if (done.Ok) await tx.CommitAsync(ct);
        return done;
    }
}
