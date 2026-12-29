using Base.Core;
using Base.Data;
using Finance.Accounts;
using Finance.Audit;
using Finance.Bookings;
using Finance.Logic;
using Npgsql;

namespace Finance.Transfers;

public static class TransferLimits
{
    /// <summary>The most "Keine Umbuchung" a person keeps (counted under the person's lock); a restore that would go past it is refused whole.</summary>
    public const int MaxDismissals = 5_000;
}

/// <summary>What the review of transfers reads: the pairs that are offered (sure ones first), each with both legs, and the names of the accounts.</summary>
public sealed record TransferOffers(IReadOnlyList<TransferOffer> Offers, IReadOnlyDictionary<Guid, string> Accounts);

/// <summary>
/// Transfers between a person's own accounts (ARCHITECTURE 13.2, 13.3, 16.11): what is offered, linking and unlinking by hand, "Keine Umbuchung", and marking a booking as a transfer to an account that is not kept here. Linking takes
/// <b>two</b> accounts' locks, always <b>in the order of their ids</b>, and checks again inside that both legs are still unpaired. Reads take the request's connection, writes the call's transaction.
/// </summary>
public static class TransfersLogic
{
    /// <summary>The months an offer may reach back: the review page and the hint of the start page look at the same window, so the number in the hint is the number of rows on the page. Older unpaired bookings are linked by hand.</summary>
    public const int OfferMonths = 6;

    public static bool IsDismissed(IReadOnlyCollection<(Guid A, Guid B)> dismissed, TransferPair p) => dismissed.Contains((p.First, p.Second)) || dismissed.Contains((p.Second, p.First));

    /// <summary>The pairs that are offered but not linked and not dismissed, with both legs, for the review; sure ones first. Two trips (what the pairs are made of, then the legs of the offered ones).</summary>
    public static async Task<TransferOffers> OffersAsync(SqlScope sql, Guid userId, DateOnly today, CancellationToken ct)
    {
        var batch = sql.Batch();
        var candidates = batch.Add(TransferCandidates.Sql, TransferCandidates.Read, userId, null, today.AddMonths(-OfferMonths));
        var memory = batch.Add("select account_id, counterparty_norm, direction, target_account_id from transfer_rules where user_id = $1",
            r => (Account: r.GetGuid(0), Counterparty: r.GetString(1), Income: r.GetString(2) == "in", Target: r.IsDBNull(3) ? (Guid?)null : r.GetGuid(3)), userId);
        var dismissed = batch.Add("select a_booking_id, b_booking_id from transfer_dismissals where user_id = $1", r => (r.GetGuid(0), r.GetGuid(1)), userId);
        var accounts = batch.Add("select id, name from accounts where user_id = $1", r => (r.GetGuid(0), r.GetString(1)), userId);
        await batch.RunAsync(ct);
        var rules = memory.Items.ToDictionary(m => (m.Account, m.Counterparty, m.Income), m => m.Target);
        // a booking whose rule says "to an account that is not kept here" has no partner to find
        var legs = candidates.Items.Where(c => !(rules.TryGetValue((c.AccountId, c.CounterpartyNorm, c.Amount > 0), out var t) && t is null)).ToList();
        var offered = TransferDetection.Find(legs, rules).Where(p => p.Confidence != TransferPair.Auto && !IsDismissed(dismissed.Items, p)).ToList();
        var names = accounts.Items.ToDictionary(a => a.Item1, a => a.Item2);
        if (offered.Count == 0) return new([], names);
        var ids = offered.SelectMany(p => new[] { p.First, p.Second }).ToArray();
        var found = (await sql.QueryAsync("select id, account_id, day, amount, currency, counterparty from bookings where user_id = $1 and id = any($2)",
            r => new TransferLeg(r.GetGuid(0), r.GetGuid(1), r.IsDBNull(2) ? null : r.GetFieldValue<DateOnly>(2), MoneyJson.Text(r.GetDecimal(3)), r.GetString(4), r.GetString(5)), ct, userId, ids)).ToDictionary(l => l.Id);
        static int Rank(string c) => c switch { TransferPair.High => 0, TransferPair.Medium => 1, _ => 2 };
        return new([.. offered.Where(p => found.ContainsKey(p.First) && found.ContainsKey(p.Second)).OrderBy(p => Rank(p.Confidence)).ThenBy(p => found[p.First].Day).Select(p => new TransferOffer(found[p.First], found[p.Second], p.Confidence))], names);
    }

    /// <summary>
    /// Links two bookings as the two legs of one transfer, under both accounts' locks taken in the order of their ids, after checking again inside that both are still unpaired. <paramref name="source"/> is <c>auto</c> (the app, not
    /// audited, <c>updated_at</c> untouched) or <c>manual</c> (the person: audited, remembered as rules, a change of theirs). A booking a file already marked keeps that source. A booking a guest made on a shared account is never linked
    /// by <c>auto</c> (it is offered, and the owner links it, ARCHITECTURE 17.9).
    /// </summary>
    public static async Task<Result> LinkAsync(SqlTx tx, TimeProvider time, Guid userId, Guid firstId, Guid secondId, string source, CancellationToken ct, bool exchange = false)
    {
        var legs = await tx.QueryAsync("select id, account_id, amount, currency, counterparty_norm from bookings where user_id = $1 and id = any($2)",
            r => (Id: r.GetGuid(0), Account: r.GetGuid(1), Amount: r.GetDecimal(2), Currency: r.GetString(3), Norm: r.GetString(4)), ct, userId, new[] { firstId, secondId });
        if (firstId == secondId || legs.Count != 2) return Error.NotFound();
        // the locks, in the order of the ids: two writers that link overlapping pairs cannot wait for each other
        foreach (var account in legs.Select(l => l.Account).Distinct().OrderBy(a => a.ToString("N"), StringComparer.Ordinal)) await tx.ExecAsync(AccountLock.Sql, ct, account);
        var (a, b) = (legs[0], legs[1]);
        // read again inside the locks: nothing may have paired either leg since
        var free = await tx.QueryAsync("select status = 'pending' from bookings where user_id = $1 and id = any($2) and transfer_id is null and (made_by is null or $3 <> 'auto') for update", r => r.GetBoolean(0), ct, userId, new[] { firstId, secondId }, source);
        if (free.Count != 2) return Error.Conflict("transfer.already_linked", "One of the bookings is part of a transfer already.");
        // a pending row may still change or vanish when the bank books it, and a transfer is a pair of two settled legs
        if (free.Any(x => x)) return Error.Conflict("transfer.pending", "A pending booking cannot be part of a transfer yet.");
        if (a.Account == b.Account) return Error.Conflict("transfer.same_account", "The two legs of a transfer are on different accounts.");
        // equal and opposite, in one currency; only a transfer the person has just entered with what leaves and what arrives (exchange) goes into another one
        var one = string.Equals(a.Currency, b.Currency, StringComparison.OrdinalIgnoreCase);
        if (one ? a.Amount != -b.Amount : !exchange || Math.Sign(a.Amount) * Math.Sign(b.Amount) != -1) return Error.Conflict("transfer.mismatch", "The two amounts of a transfer are equal and opposite, in one currency.");
        var now = time.GetUtcNow();
        var transfer = Ids.New();
        await tx.ExecAsync(
            """
            update bookings set transfer_id = $3, is_transfer = true, transfer_source = case when transfer_source is null or transfer_source = 'none' then $4 else transfer_source end, updated_at = case when $4 = 'manual' then $5 else updated_at end
            where user_id = $1 and id = any($2)
            """, ct, userId, new[] { firstId, secondId }, transfer, source, now);
        if (source == "manual")
        {
            await RememberAsync(tx, userId, a.Account, a.Norm, a.Amount, b.Account, now, ct);
            await RememberAsync(tx, userId, b.Account, b.Norm, b.Amount, a.Account, now, ct);
            await AuditLog.AddAsync(tx, time, userId, "transfer.linked", transfer, null, ct);
        }
        // a debit to PayPal is what the PayPal account's payment paid for (ARCHITECTURE 13.2): the bank booking gets its merchant
        await ProviderMerchants.AssignAsync(new TxDb(tx), userId, transfer, ct);
        return Result.Success;
    }

    /// <summary>
    /// After a booking by hand (M7): links what links by itself among the bookings of those accounts and the unpaired ones of the others, in the call's transaction (what <c>TransferService.DetectAfterAsync</c> does after a commit for the
    /// import and the sync). The caller holds the locks of all the person's accounts, taken in the order of their ids, so no lock is taken here that could wait for another writer. A pair that cannot be linked is left for the review.
    /// </summary>
    public static async ValueTask LinkAutoAsync(SqlTx tx, TimeProvider time, Guid userId, Guid[] accounts, CancellationToken ct)
    {
        var rules = await TransferRuleStore.LoadMemoryAsync(new TxDb(tx), userId, ct);
        // a booking whose rule says "to an account that is not kept here" has no partner to find
        var candidates = (await tx.QueryAsync(TransferCandidates.Sql, TransferCandidates.Read, ct, userId, accounts, null)).Where(c => !(rules.TryGetValue((c.AccountId, c.CounterpartyNorm, c.Amount > 0), out var t) && t is null)).ToList();
        foreach (var pair in TransferDetection.Find(candidates, rules).Where(p => p.Confidence == TransferPair.Auto))
            await LinkAsync(tx, time, userId, pair.First, pair.Second, "auto", ct);
        await PayLaterStore.ApplyAsync(tx, time, userId, ct);
    }

    /// <summary>Takes a pair apart: the transfer id and the transfer mark of both legs go. The rules stay until the person deletes them.</summary>
    public static async Task<Result> UnlinkAsync(SqlTx tx, TimeProvider time, Guid userId, Guid bookingId, CancellationToken ct)
    {
        var found = await tx.QueryAsync("select transfer_id from bookings where user_id = $1 and id = $2", r => r.IsDBNull(0) ? (Guid?)null : r.GetGuid(0), ct, userId, bookingId);
        if (found.Count == 0 || found[0] is not { } transfer) return Error.NotFound();
        foreach (var account in await tx.QueryAsync("select distinct account_id from bookings where user_id = $1 and transfer_id = $2 order by 1", r => r.GetGuid(0), ct, userId, transfer))
            await tx.ExecAsync(AccountLock.Sql, ct, account);
        // taking apart a late pair is the person's "no": the rule of pay later would pair or mark the debit again at once
        var amount = (await tx.QueryAsync("select amount from bookings where user_id = $1 and id = $2", r => r.GetDecimal(0), ct, userId, bookingId))[0];
        var late = await PayLaterStore.LatePairDebitAsync(new TxDb(tx), userId, bookingId, amount, ct);
        await tx.ExecAsync("update bookings set transfer_id = null, is_transfer = false, transfer_source = null, updated_at = $3 where user_id = $1 and transfer_id = $2", ct, userId, transfer, time.GetUtcNow());
        if (late is { } debit) await tx.ExecAsync("update bookings set transfer_source = 'none' where user_id = $1 and id = $2", ct, userId, debit);
        await AuditLog.AddAsync(tx, time, userId, "transfer.unlinked", transfer, null, ct);
        return Result.Success;
    }

    /// <summary>
    /// "Ist eine Umbuchung" / "Konto nicht hier geführt": the person says this booking is a transfer (to <paramref name="target"/>, an account of theirs, or to none that is kept here) or that it is not. It is remembered as a rule, so later
    /// bookings of this counterparty are marked by themselves (to none) or found a partner (to an account). A booking that is linked is unlinked, not marked.
    /// </summary>
    public static async Task<Result> MarkAsync(SqlTx tx, TimeProvider time, Guid userId, Guid bookingId, bool mark, Guid? target, CancellationToken ct)
    {
        try
        {
            var account = (await tx.QueryAsync("select account_id from bookings where user_id = $1 and id = $2", r => r.GetGuid(0), ct, userId, bookingId)).Select(a => (Guid?)a).FirstOrDefault();
            if (account is not { } own) return Error.NotFound();
            // the account's lock first, then the state is read (and held) under it: a link made in between would otherwise be marked over
            await tx.ExecAsync(AccountLock.Sql, ct, own);
            var facts = await tx.QueryAsync("select counterparty_norm, amount, transfer_id is not null from bookings where user_id = $1 and id = $2 for update", r => (Norm: r.GetString(0), Amount: r.GetDecimal(1), Linked: r.GetBoolean(2)), ct, userId, bookingId);
            if (facts.Count == 0) return Error.NotFound();
            var (norm, amount, linked) = facts[0];
            if (linked) return Error.Conflict("transfer.already_linked", "The booking is part of a transfer; take the transfer apart first.");
            if (target == own) return Error.Conflict("transfer.same_account", "The two legs of a transfer are on different accounts.");
            var now = time.GetUtcNow();
            if (mark)
            {
                await tx.ExecAsync("update bookings set is_transfer = true, transfer_source = 'manual', updated_at = $3 where user_id = $1 and id = $2", ct, userId, bookingId, now);
                await RememberAsync(tx, userId, own, norm, amount, target, now, ct);
            }
            else
            {
                await tx.ExecAsync("update bookings set is_transfer = false, transfer_source = 'none', updated_at = $3 where user_id = $1 and id = $2", ct, userId, bookingId, now);
                if (norm.Length > 0 && amount != 0) await tx.ExecAsync("delete from transfer_rules where user_id = $1 and account_id = $2 and counterparty_norm = $3 and direction = $4", ct, userId, own, norm, amount > 0 ? "in" : "out");
            }
            return Result.Success;
        }
        catch (PostgresException e) when (e.SqlState == PostgresErrorCodes.ForeignKeyViolation) { return Error.NotFound(); }
    }

    /// <summary>Remembers a decision: the younger replaces the older. Nothing is written for a booking without a counterparty text to remember it by.</summary>
    private static async Task RememberAsync(SqlTx tx, Guid userId, Guid accountId, string counterpartyNorm, decimal amount, Guid? target, DateTimeOffset now, CancellationToken ct)
    {
        if (counterpartyNorm.Length == 0 || amount == 0) return;
        await tx.ExecAsync(
            """
            insert into transfer_rules (id, user_id, account_id, counterparty_norm, direction, target_account_id, updated_at) values ($1, $2, $3, $4, $5, $6, $7)
            on conflict (user_id, account_id, counterparty_norm, direction) do update set target_account_id = excluded.target_account_id, updated_at = excluded.updated_at
            """, ct, Ids.New(), userId, accountId, counterpartyNorm, amount > 0 ? "in" : "out", target, now);
    }

    /// <summary>Takes a link of the person back at once: the pair is apart again and what it taught (<see cref="RememberAsync"/>) goes, or the next look for transfers would link it by itself. Not found when the two are not one transfer.</summary>
    public static async Task<Result> UndoLinkAsync(SqlTx tx, TimeProvider time, Guid userId, Guid firstId, Guid secondId, CancellationToken ct)
    {
        var one = (await tx.QueryAsync("select count(*) from bookings a join bookings b on b.user_id = a.user_id and b.transfer_id = a.transfer_id and b.id = $3 where a.user_id = $1 and a.id = $2 and a.id <> b.id", r => r.GetInt64(0), ct, userId, firstId, secondId))[0];
        if (one == 0) return Error.NotFound();
        var done = await UnlinkAsync(tx, time, userId, firstId, ct);
        if (!done.Ok) return done;
        await tx.ExecAsync("""
            delete from transfer_rules r using bookings a, bookings b
            where a.user_id = $1 and b.user_id = $1 and ((a.id = $2 and b.id = $3) or (a.id = $3 and b.id = $2))
              and r.user_id = $1 and r.account_id = a.account_id and r.counterparty_norm = a.counterparty_norm and r.direction = case when a.amount > 0 then 'in' else 'out' end and r.target_account_id = b.account_id
            """, ct, userId, firstId, secondId);
        return Result.Success;
    }

    /// <summary>"Keine Umbuchung": this pair is no transfer, it is not offered again and not counted by the hint (linking it by hand still works). The smaller id is stored first (the database's own order), so a pair is one row whichever leg it was offered from; at most <see cref="TransferLimits.MaxDismissals"/> (counted under the person's lock). Both bookings must be the person's own.</summary>
    public static async Task<Result> DismissAsync(SqlTx tx, TimeProvider time, Guid userId, Guid firstId, Guid secondId, CancellationToken ct)
    {
        if (firstId == secondId) { var v = new Validator(); v.Fail("secondId", Validator.NotValid); return v.Error!; }
        await tx.ExecAsync(PersonLock.Sql, ct, userId);
        var owned = (await tx.QueryAsync("select count(*) from bookings where user_id = $1 and id = any($2)", r => r.GetInt64(0), ct, userId, new[] { firstId, secondId }))[0];
        if (owned != 2) return Error.NotFound();
        if ((await tx.QueryAsync("select count(*) from transfer_dismissals where user_id = $1", r => r.GetInt64(0), ct, userId))[0] >= TransferLimits.MaxDismissals) return Error.Conflict("transfer.too_many_dismissed", "Too many pairs were marked as no transfer.");
        await tx.ExecAsync("insert into transfer_dismissals (user_id, a_booking_id, b_booking_id, dismissed_at) values ($1, least($2::uuid, $3::uuid), greatest($2::uuid, $3::uuid), $4) on conflict do nothing", ct, userId, firstId, secondId, time.GetUtcNow());
        return Result.Success;
    }

    /// <summary>Takes "Keine Umbuchung" back: the pair may be offered again. Not found when nobody said so of it (or it is another person's).</summary>
    public static async Task<Result> OfferAgainAsync(SqlTx tx, Guid userId, Guid firstId, Guid secondId, CancellationToken ct) =>
        await tx.ExecAsync("delete from transfer_dismissals where user_id = $1 and a_booking_id = least($2::uuid, $3::uuid) and b_booking_id = greatest($2::uuid, $3::uuid)", ct, userId, firstId, secondId) == 0 ? Error.NotFound() : Result.Success;
}
