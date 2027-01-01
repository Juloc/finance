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
    /// <summary>The refused pairs of a person (<c>$1</c>).</summary>
    public const string RefusedSql = "select a_booking_id, b_booking_id from transfer_dismissals where user_id = $1";

    /// <summary>The pairs among the unpaired bookings of the person (those touching <paramref name="accounts"/>, or all), and, with <paramref name="apply"/>, the ones that link by themselves linked.</summary>
    public async Task<(DetectSummary Summary, IReadOnlyList<TransferPair> Pairs)> DetectAsync(Guid userId, Guid[]? accounts, bool apply, CancellationToken ct = default, bool run = false)
    {
        var (evaluated, pairs) = await db.InTransactionAsync<(int, IReadOnlyList<TransferPair>)>(async (conn, tx) =>
        {
            var q = new Finance.Logic.ConnDb(conn, tx);
            var rules = await TransferRuleStore.LoadMemoryAsync(q, userId, ct);
            var facts = await TransferFacts.LoadAsync(q, userId, ct);
            var refused = await q.QueryAsync(RefusedSql, r => (r.GetGuid(0), r.GetGuid(1)), ct, userId);
            var free = await q.QueryAsync(TransferCandidates.Sql, TransferCandidates.Read, ct, userId, null);
            return (free.Count, facts.Pairs(free, rules, refused, accounts));
        }, ct);
        var linked = 0;
        if (apply)
        {
            foreach (var pair in pairs.Where(p => p.Confidence == TransferPair.Auto))
                if (await LinkAsync(userId, pair.First, pair.Second, "auto", ct, run) is { Ok: true }) linked++;
            // after the near pairs, which come first: the debits to PayPal that are paid later
            await PayLaterAsync(userId, ct);
        }
        return (new(evaluated, linked, apply), pairs);
    }

    /// <summary>
    /// The one look through the whole history after the update (ARCHITECTURE 13.2), for everyone who has not had it: links what is certain and remembers the pairs as one run, so they can be shown and taken back. What a person unmarked
    /// or refused stays as it is. A run that stopped halfway is taken up again; the pairs it linked are kept.
    /// </summary>
    public async Task HistoryForAllAsync(CancellationToken ct)
    {
        var people = await db.QueryAsync("select u.id from users u where not access_halted(u.id) and exists (select 1 from bookings b where b.user_id = u.id) and not exists (select 1 from transfer_runs r where r.user_id = u.id and r.ran_at is not null)", r => r.GetGuid(0), ct);
        var failed = 0;
        foreach (var person in people)
        {
            try { await HistoryAsync(person, ct); }
            catch (Exception e) when (e is NpgsqlException or InvalidOperationException) { failed++; log.LogWarning("Looking through the history for transfers failed for a person: {Kind}", e.GetType().Name); }
        }
        if (failed > 0) throw new InvalidOperationException("transfer_history.failed");
    }

    // every pair the app linked by itself since the update that brought the run (its transfer id carries the moment), into the person's run: older links are only taken apart one by one
    private const string RecordSql =
        """
        insert into transfer_run_pairs (user_id, transfer_id, out_booking_id, in_booking_id)
        select a.user_id, a.transfer_id, a.id, b.id from bookings a join bookings b on b.user_id = a.user_id and b.transfer_id = a.transfer_id and b.amount > 0
        where a.user_id = $1 and a.amount < 0 and (a.transfer_source = 'auto' or b.transfer_source = 'auto') and exists (select 1 from transfer_runs r where r.user_id = $1)
          and a.transfer_id >= (select (substr(h, 1, 8) || '-' || substr(h, 9, 4) || '-0000-0000-000000000000')::uuid from (select lpad(to_hex(floor(extract(epoch from at) * 1000)::bigint), 12, '0') as h from transfer_since) x)
        on conflict do nothing
        """;

    public async Task HistoryAsync(Guid userId, CancellationToken ct = default)
    {
        await db.ExecAsync("insert into transfer_runs (user_id) values ($1) on conflict do nothing", ct, userId);
        // what the app linked by itself before the run (a bank's sync since the update) is taken back with it
        await db.ExecAsync(RecordSql, ct, userId);
        await DetectAsync(userId, null, true, ct, run: true);
        // and what pay later linked after the near pairs
        await db.ExecAsync(RecordSql, ct, userId);
        await db.ExecAsync("update transfer_runs set ran_at = $2 where user_id = $1", ct, userId, time.GetUtcNow());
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
        var people = await db.QueryAsync($"select distinct a.user_id from accounts a where not access_halted(a.user_id) and ({PaymentProviders.AccountSql("a")})", r => r.GetGuid(0), ct);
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

    /// <summary>How many questions are open (the hint of the start page): equal ones count once.</summary>
    public async Task<int> OfferCountAsync(Guid userId, CancellationToken ct = default)
    {
        await using var conn = await db.OpenConnectionAsync(ct);
        var q = new Finance.Logic.ConnDb(conn, null);
        var rules = await TransferRuleStore.LoadMemoryAsync(q, userId, ct);
        var facts = await TransferFacts.LoadAsync(q, userId, ct);
        var refused = await q.QueryAsync(RefusedSql, r => (r.GetGuid(0), r.GetGuid(1)), ct, userId);
        var answered = await q.QueryAsync(AnsweredSql, ReadAnswered, ct, userId);
        return Questions(facts, await q.QueryAsync(TransferCandidates.Sql, TransferCandidates.Read, ct, userId, null), rules, refused, [.. answered]);
    }

    /// <summary>The same count as <see cref="OfferCountAsync"/> from statements of a batch of the caller's (call the answer after the batch ran); <paramref name="userId"/> owns every row read.</summary>
    public Func<int> AddOffers(SqlBatch batch, Guid userId)
    {
        var memory = batch.Add(TransferRuleStore.MemorySql, TransferRuleStore.ReadMemory, userId);
        var facts = TransferFacts.Add(batch, userId);
        var free = batch.Add(TransferCandidates.Sql, TransferCandidates.Read, userId, null);
        var refused = batch.Add(RefusedSql, r => (r.GetGuid(0), r.GetGuid(1)), userId);
        var answered = batch.Add(AnsweredSql, ReadAnswered, userId);
        return () => Questions(facts(), free.Items, memory.Items.ToDictionary(m => (m.Account, m.Counterparty, m.Income), m => m.Target), refused.Items, [.. answered.Items]);
    }

    /// <summary>The open questions as a write reads them, in its own transaction.</summary>
    public static async Task<IReadOnlyList<IReadOnlyList<(TransferCandidate First, TransferCandidate? Second)>>> GroupsAsync(Finance.Logic.IWriteDb q, Guid userId, CancellationToken ct)
    {
        var rules = await TransferRuleStore.LoadMemoryAsync(q, userId, ct);
        var facts = await TransferFacts.LoadAsync(q, userId, ct);
        var refused = await q.QueryAsync(RefusedSql, r => (r.GetGuid(0), r.GetGuid(1)), ct, userId);
        var answered = await q.QueryAsync(AnsweredSql, ReadAnswered, ct, userId);
        return facts.Groups(await q.QueryAsync(TransferCandidates.Sql, TransferCandidates.Read, ct, userId, null), rules, refused, answered.ToHashSet());
    }

    /// <summary>What was asked and answered already (<c>$1</c>).</summary>
    public const string AnsweredSql = "select account_id, counterparty_norm, direction from transfer_rules where user_id = $1";
    public static (Guid, string, bool) ReadAnswered(NpgsqlDataReader r) => (r.GetGuid(0), r.GetString(1), r.GetString(2) == "in");

    private static int Questions(TransferFacts facts, IReadOnlyList<TransferCandidate> free, IReadOnlyDictionary<(Guid Account, string Counterparty, bool Income), Guid?> rules, IReadOnlyCollection<(Guid, Guid)> refused, HashSet<(Guid, string, bool)> answered)
    {
        return facts.Groups(free, rules, refused, answered).Count;
    }

    /// <summary>Links two bookings as the two legs of one transfer, in a transaction of its own (<see cref="TransfersLogic.LinkAsync"/>): the app's own finding (<c>auto</c>) or the person's (<c>manual</c>).</summary>
    public async Task<Result> LinkAsync(Guid userId, Guid firstId, Guid secondId, string source, CancellationToken ct = default, bool run = false)
    {
        await using var tx = await SqlTx.BeginAsync(db, ct);
        var done = await TransfersLogic.LinkAsync(tx, time, userId, firstId, secondId, source, ct);
        // the pair and its line in the run are written together, or neither
        if (done.Ok && run) await tx.ExecAsync(RecordSql, ct, userId);
        if (done.Ok) await tx.CommitAsync(ct);
        return done;
    }
}
