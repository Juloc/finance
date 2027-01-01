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
    public const int MaxDismissals = 50_000;
}

/// <summary>A booking asked about alone: its other side was never answered for this account and direction.</summary>
public sealed record TransferQuestion(TransferLeg Booking, Guid? Account = null);

/// <summary>A pair (the leaving leg first) or a single booking to ask about.</summary>
public sealed record TransferItem(TransferLeg First, TransferLeg? Second);

/// <summary>Equal questions as one; <see cref="Account"/> is the account a "Ja" goes to where it is recognised.</summary>
public sealed record TransferGroup(IReadOnlyList<TransferItem> Items, Guid? Account)
{
    /// <summary>What the card shows, as one text: its bookings with their partners. A "Ja" to another card changes nothing.</summary>
    public string Card => TransfersLogic.CardOf(Items.Select(i => (i.First.Id, i.Second?.Id)));
}

/// <summary>What the run through the history took off one month's income and spending.</summary>
public sealed record TransferMonth(DateOnly Month, string Currency, string Income, string Spending);

/// <summary>Which part of the linked moves the page shows: those that hold <see cref="Q"/> (a name, a text, an amount, a day), from <see cref="After"/> on.</summary>
public sealed record TransferQuery(string? Q = null, string? After = null);

/// <summary>What the review of transfers reads: the pairs that are offered (sure ones first), each with both legs, the one-sided questions, what the run through the history linked and is still linked, and the names of the accounts.</summary>
public sealed record TransferOffers(IReadOnlyList<TransferOffer> Offers, IReadOnlyDictionary<Guid, string> Accounts)
{
    public IReadOnlyList<TransferQuestion> Questions { get; init; } = [];
    public IReadOnlyList<TransferGroup> Groups { get; init; } = [];
    /// <summary>The day of the update: the linked list holds links made from then on.</summary>
    public DateOnly? Since { get; init; }
    public IReadOnlyList<TransferOffer> Linked { get; init; } = [];
    public IReadOnlyList<TransferMonth> Months { get; init; } = [];
    /// <summary>How many moves the run linked that still are; <see cref="Linked"/> is one page of them, and <see cref="Next"/> says where the next one starts.</summary>
    public int LinkedCount { get; init; }
    public string? Next { get; init; }
}

/// <summary>A booking that could be the other leg: the booking, its account's name, the days apart and whether something beside amount and day speaks for it.</summary>
public sealed record TransferMatch(TransferLeg Booking, string Account, int Days, bool Evidence);

/// <summary>The counterparts of one booking, the best first; <paramref name="Why"/> says why there is none (a text key), or is null.</summary>
public sealed record TransferMatches(IReadOnlyList<TransferMatch> Matches, string? Why);

/// <summary>
/// Transfers between a person's own accounts (ARCHITECTURE 13.2, 13.3, 16.11): what is offered, linking and unlinking by hand, "Keine Umbuchung", and marking a booking as a transfer to an account that is not kept here. Linking takes
/// <b>two</b> accounts' locks, always <b>in the order of their ids</b>, and checks again inside that both legs are still unpaired. Reads take the request's connection, writes the call's transaction.
/// </summary>
public static class TransfersLogic
{
    /// <summary>The days a counterpart chosen by hand may be apart.</summary>
    public const int MatchDays = 14;

    public static bool IsDismissed(IReadOnlyCollection<(Guid A, Guid B)> dismissed, TransferPair p) => dismissed.Contains((p.First, p.Second)) || dismissed.Contains((p.Second, p.First));

    private const string LegSql = "select id, account_id, day, amount, currency, counterparty from bookings where user_id = $1 and id = any($2)";

    private static TransferLeg ReadLeg(NpgsqlDataReader r) => ReadLeg(r, 0);

    private static TransferLeg ReadLeg(NpgsqlDataReader r, int at) =>
        new(r.GetGuid(at), r.GetGuid(at + 1), r.IsDBNull(at + 2) ? null : r.GetFieldValue<DateOnly>(at + 2), MoneyJson.Text(r.GetDecimal(at + 3)), r.GetString(at + 4), r.GetString(at + 5));

    /// <summary>Linked moves on one page.</summary>
    public const int LinkedRows = 50;

    /// <summary>The open questions and the run through the history, for the review; sure ones first. Two trips (what the questions are made of, then the bookings they name).</summary>
    public static async Task<TransferOffers> OffersAsync(SqlScope sql, Guid userId, CancellationToken ct, TransferQuery? query = null)
    {
        var batch = sql.Batch();
        var free = batch.Add(TransferCandidates.Sql, TransferCandidates.Read, userId, null);
        var memory = batch.Add(TransferRuleStore.MemorySql, TransferRuleStore.ReadMemory, userId);
        var facts = TransferFacts.Add(batch, userId);
        var refused = batch.Add(TransferService.RefusedSql, r => (r.GetGuid(0), r.GetGuid(1)), userId);
        var answered = batch.Add(TransferService.AnsweredSql, TransferService.ReadAnswered, userId);
        var accounts = batch.Add("select id, name from accounts where user_id = $1", r => (r.GetGuid(0), r.GetString(1)), userId);
        // every linked move of the run: the months are of all of them, the page shows one part
        var run = batch.Add(
            """
            select a.id, a.account_id, a.day, a.amount, a.currency, a.counterparty, b.id, b.account_id, b.day, b.amount, b.currency, b.counterparty from transfer_run_pairs p
            join bookings a on a.user_id = p.user_id and a.id = p.out_booking_id and a.transfer_id = p.transfer_id
            join bookings b on b.user_id = p.user_id and b.id = p.in_booking_id and b.transfer_id = p.transfer_id
            where p.user_id = $1 order by a.day desc, a.id desc
            """, r => new TransferOffer(ReadLeg(r), ReadLeg(r, 6), TransferPair.Auto), userId);
        var since = batch.Add("select at from transfer_since", r => DateOnly.FromDateTime(r.GetDateTime(0)));
        await batch.RunAsync(ct);
        var rules = memory.Items.ToDictionary(m => (m.Account, m.Counterparty, m.Income), m => m.Target);
        var known = facts();
        var offered = known.Pairs(free.Items, rules, refused.Items).Where(p => p.Confidence != TransferPair.Auto).ToList();
        var alone = known.OneSided(free.Items, answered.Items.ToHashSet(), offered.SelectMany(p => new[] { p.First, p.Second }).ToHashSet());
        var groups = known.Groups(free.Items, rules, refused.Items, answered.Items.ToHashSet());
        var names = accounts.Items.ToDictionary(a => a.Item1, a => a.Item2);
        var ids = offered.SelectMany(p => new[] { p.First, p.Second }).Concat(groups.SelectMany(g => g).SelectMany(i => i.Second is { } s ? new[] { i.First.Id, s.Id } : [i.First.Id])).Distinct().ToArray();
        if (ids.Length == 0 && run.Items.Count == 0) return new([], names);
        var found = (await sql.QueryAsync(LegSql, ReadLeg, ct, userId, ids)).ToDictionary(l => l.Id);
        static int Rank(string c) => c switch { TransferPair.High => 0, TransferPair.Medium => 1, _ => 2 };
        // newest first; the search looks at both sides, their accounts, amounts and days
        var shown = run.Items.AsEnumerable();
        if (query?.Q?.Trim() is { Length: > 0 } q)
            shown = shown.Where(p => new[] { p.First, p.Second }.Any(l => string.Join(' ', names.GetValueOrDefault(l.AccountId), l.Counterparty, l.Amount, l.Amount.Replace('.', ','), l.Day?.ToString("dd.MM.yyyy", System.Globalization.CultureInfo.InvariantCulture))
                .Contains(q, StringComparison.CurrentCultureIgnoreCase)));
        var (afterDay, afterId) = Finance.Bookings.BookingCursor.Parse(query?.After);
        if (afterId is { } last) shown = shown.SkipWhile(p => p.First.Id != last).Skip(1);
        var page = shown.Take(LinkedRows + 1).ToList();
        var next = page.Count > LinkedRows ? Finance.Bookings.BookingCursor.Of(page[LinkedRows - 1].First.Day, page[LinkedRows - 1].First.Id) : null;
        return new([.. offered.Where(p => found.ContainsKey(p.First) && found.ContainsKey(p.Second)).OrderBy(p => Rank(p.Confidence)).ThenByDescending(p => found[p.First].Day).Select(p => new TransferOffer(found[p.First], found[p.Second], p.Confidence))], names)
        {
            Questions = [.. alone.Where(c => found.ContainsKey(c.Id)).Select(c => new TransferQuestion(found[c.Id], TransferFacts.Recognised(c)))],
            Groups = [.. groups.Select(g => new TransferGroup([.. g.Where(i => found.ContainsKey(i.First.Id)).Select(i => new TransferItem(found[i.First.Id], i.Second is { } s ? found.GetValueOrDefault(s.Id) : null))],
                g[0].Second is null ? TransferFacts.Recognised(g[0].First) : null)).Where(g => g.Items.Count > 0)],
            Since = since.Items.Count > 0 ? since.Items[0] : null,
            Linked = [.. page.Take(LinkedRows)],
            LinkedCount = run.Items.Count,
            Next = next,
            Months = Months(run.Items),
        };
    }

    /// <summary>What the linked pairs take off each month: the money that left was no spending, the money that arrived no income.</summary>
    private static IReadOnlyList<TransferMonth> Months(IReadOnlyList<TransferOffer> linked) =>
        [.. linked.SelectMany(p => new[] { p.First, p.Second }).Where(l => l.Day is not null)
            .GroupBy(l => (Month: new DateOnly(l.Day!.Value.Year, l.Day.Value.Month, 1), l.Currency)).OrderByDescending(g => g.Key.Month).ThenBy(g => g.Key.Currency, StringComparer.Ordinal)
            .Select(g =>
            {
                var amounts = g.Select(l => global::Finance.ImportNumber.Parse(l.Amount, global::Finance.ImportNumber.ThreeDigitTail.Decimal)).ToList();
                return new TransferMonth(g.Key.Month, g.Key.Currency, MoneyJson.Text(amounts.Where(x => x > 0).Sum()), MoneyJson.Text(-amounts.Where(x => x < 0).Sum()));
            })];

    /// <summary>The bookings of the other accounts that could be this one's other leg, the best first, and why there is none.</summary>
    public static async Task<TransferMatches> MatchesAsync(SqlScope sql, Guid userId, Guid bookingId, CancellationToken ct)
    {
        var batch = sql.Batch();
        var free = batch.Add(TransferCandidates.Sql, TransferCandidates.Read, userId, null);
        var memory = batch.Add(TransferRuleStore.MemorySql, TransferRuleStore.ReadMemory, userId);
        var facts = TransferFacts.Add(batch, userId);
        var accounts = batch.Add("select id, name from accounts where user_id = $1", r => (r.GetGuid(0), r.GetString(1)), userId);
        await batch.RunAsync(ct);
        var of = free.Items.FirstOrDefault(c => c.Id == bookingId);
        if (of is null) return new([], "booking.transfer.none_pending");
        if (accounts.Items.Count < 2) return new([], "booking.transfer.none_accounts");
        var rules = memory.Items.ToDictionary(m => (m.Account, m.Counterparty, m.Income), m => m.Target);
        var found = facts().Matches(of, free.Items, rules, MatchDays).Take(8).ToList();
        if (found.Count == 0) return new([], "booking.transfer.none_amount");
        var legs = (await sql.QueryAsync(LegSql, ReadLeg, ct, userId, found.Select(f => f.Other.Id).ToArray())).ToDictionary(l => l.Id);
        var names = accounts.Items.ToDictionary(a => a.Item1, a => a.Item2);
        return new([.. found.Where(f => legs.ContainsKey(f.Other.Id)).Select(f => new TransferMatch(legs[f.Other.Id], names.GetValueOrDefault(f.Other.AccountId, "?"), f.Gap, f.Score > 0))], null);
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
        await tx.ExecAsync("delete from transfer_marks where user_id = $1 and booking_id = any($2)", ct, userId, new[] { firstId, secondId });
        await tx.ExecAsync("insert into transfer_marks (user_id, booking_id, source) select user_id, id, transfer_source from bookings where user_id = $1 and id = any($2) and transfer_source in ('manual', 'rule', 'import')", ct, userId, new[] { firstId, secondId });
        await tx.ExecAsync(
            """
            update bookings set transfer_id = $3, is_transfer = true, transfer_source = case when transfer_source is null or transfer_source = 'none' then $4 else transfer_source end, updated_at = case when $4 = 'manual' then $5 else updated_at end
            where user_id = $1 and id = any($2)
            """, ct, userId, new[] { firstId, secondId }, transfer, source, now);
        if (source == "manual")
        {
            await ForgetAnswersAsync(tx, userId, [firstId, secondId], ct);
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
        var facts = await TransferFacts.LoadAsync(new TxDb(tx), userId, ct);
        var refused = await tx.QueryAsync(TransferService.RefusedSql, r => (r.GetGuid(0), r.GetGuid(1)), ct, userId);
        var candidates = await tx.QueryAsync(TransferCandidates.Sql, TransferCandidates.Read, ct, userId, null);
        foreach (var pair in facts.Pairs(candidates, rules, refused, accounts).Where(p => p.Confidence == TransferPair.Auto))
            await LinkAsync(tx, time, userId, pair.First, pair.Second, "auto", ct);
        await PayLaterStore.ApplyAsync(tx, time, userId, ct);
    }

    /// <summary>Takes a pair apart: both legs are again what they were before the link (a mark the person had set stays). The rules stay until the person deletes them.</summary>
    public static async Task<Result> UnlinkAsync(SqlTx tx, TimeProvider time, Guid userId, Guid bookingId, CancellationToken ct)
    {
        var found = await tx.QueryAsync("select transfer_id from bookings where user_id = $1 and id = $2", r => r.IsDBNull(0) ? (Guid?)null : r.GetGuid(0), ct, userId, bookingId);
        if (found.Count == 0 || found[0] is not { } transfer) return Error.NotFound();
        foreach (var account in await tx.QueryAsync("select distinct account_id from bookings where user_id = $1 and transfer_id = $2 order by 1", r => r.GetGuid(0), ct, userId, transfer))
            await tx.ExecAsync(AccountLock.Sql, ct, account);
        // taking apart a late pair is the person's "no": the rule of pay later would pair or mark the debit again at once
        var amount = (await tx.QueryAsync("select amount from bookings where user_id = $1 and id = $2", r => r.GetDecimal(0), ct, userId, bookingId))[0];
        var late = await PayLaterStore.LatePairDebitAsync(new TxDb(tx), userId, bookingId, amount, ct);
        await TakeApartAsync(tx, userId, [transfer], time.GetUtcNow(), ct);
        if (late is { } debit) await tx.ExecAsync("update bookings set transfer_source = 'none' where user_id = $1 and id = $2", ct, userId, debit);
        await AuditLog.AddAsync(tx, time, userId, "transfer.unlinked", transfer, null, ct);
        return Result.Success;
    }

    /// <summary>The legs of these transfers are again what they were before they were linked.</summary>
    public static async Task TakeApartAsync(SqlTx tx, Guid userId, Guid[] transfers, DateTimeOffset now, CancellationToken ct)
    {
        await tx.ExecAsync(
            """
            with legs as (
              select b.id, m.source from bookings b left join transfer_marks m on m.user_id = b.user_id and m.booking_id = b.id where b.user_id = $1 and b.transfer_id = any($2)
            ), gone as (delete from transfer_marks m using legs where m.user_id = $1 and m.booking_id = legs.id)
            update bookings b set transfer_id = null, is_transfer = legs.source is not null, transfer_source = legs.source, updated_at = $3 from legs where b.user_id = $1 and b.id = legs.id
            """, ct, userId, transfers, now);
    }

    /// <summary>Linked moves taken back together, in one transaction of the caller's per portion.</summary>
    public const int RunPortion = 500;

    /// <summary>How many linked moves of the run there are still.</summary>
    public const string RunCountSql = "select count(*) from transfer_run_pairs p join bookings a on a.user_id = p.user_id and a.id = p.out_booking_id and a.transfer_id = p.transfer_id where p.user_id = $1";

    /// <summary>"Alle zurücknehmen", one portion: up to <see cref="RunPortion"/> moves of the run are taken apart and refused, so none is linked by itself again. The number taken; 0 when none is left.</summary>
    public static async Task<int> TakeBackRunAsync(SqlTx tx, TimeProvider time, Guid userId, CancellationToken ct)
    {
        var portion = await tx.QueryAsync(
            """
            select p.transfer_id, p.out_booking_id, p.in_booking_id from transfer_run_pairs p join bookings a on a.user_id = p.user_id and a.id = p.out_booking_id and a.transfer_id = p.transfer_id
            where p.user_id = $1 order by p.transfer_id limit $2
            """, r => (Transfer: r.GetGuid(0), Out: r.GetGuid(1), In: r.GetGuid(2)), ct, userId, RunPortion);
        if (portion.Count == 0) return 0;
        foreach (var account in await tx.QueryAsync("select distinct account_id from bookings where user_id = $1 and transfer_id = any($2) order by 1", r => r.GetGuid(0), ct, userId, portion.Select(p => p.Transfer).ToArray()))
            await tx.ExecAsync(AccountLock.Sql, ct, account);
        var transfers = portion.Select(p => p.Transfer).ToArray();
        var now = time.GetUtcNow();
        await TakeApartAsync(tx, userId, transfers, now, ct);
        await tx.ExecAsync("insert into transfer_dismissals (user_id, a_booking_id, b_booking_id, dismissed_at) select $1, least(o, i), greatest(o, i), $4 from unnest($2::uuid[], $3::uuid[]) as x (o, i) on conflict do nothing",
            ct, userId, portion.Select(p => p.Out).ToArray(), portion.Select(p => p.In).ToArray(), now);
        await tx.ExecAsync("delete from transfer_run_pairs where user_id = $1 and transfer_id = any($2)", ct, userId, transfers);
        await AuditLog.AddAsync(tx, time, userId, "transfer.unlinked", transfers[0], null, ct);
        return portion.Count;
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
            await ForgetAnswersAsync(tx, userId, [bookingId], ct);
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

    /// <summary>The digest of a card's bookings and partners, in any order.</summary>
    public static string CardOf(IEnumerable<(Guid First, Guid? Second)> items) =>
        Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.ASCII.GetBytes(string.Join(';', items.Select(i => i.First.ToString("N") + ":" + i.Second?.ToString("N")).Order(StringComparer.Ordinal)))))[..32];

    /// <summary>
    /// The answer to a question: all its <paramref name="count"/> bookings or pairs (a conflict when that is no longer their number), or the <paramref name="only"/> one. It changes exactly those and notes them under
    /// <paramref name="answer"/> for its undo. For later bookings it teaches only the same other side with the same kind of purpose, and nothing from a bank's name alone.
    /// </summary>
    public static async Task<Result> AnswerAsync(SqlTx tx, IReadOnlyList<IReadOnlyList<(TransferCandidate First, TransferCandidate? Second)>> open, Guid answer, DateTimeOffset now, Guid userId, Guid id, bool yes, long count, string? card, Guid? target, Guid? only, CancellationToken ct)
    {
        var group = open.FirstOrDefault(g => g.Any(i => i.First.Id == id));
        var items = group?.Where(i => only is null || i.First.Id == only).ToList();
        if (items is null || items.Count == 0 || (only is null && (items.Count != count || card != CardOf(items.Select(i => (i.First.Id, i.Second?.Id)))))) return Error.Conflict("transfer.question_changed", "The question is another one now.");
        var at = new Moment(now);
        foreach (var account in items.SelectMany(i => new[] { i.First.AccountId }.Concat(i.Second is { } s ? new[] { s.AccountId } : [])).Distinct().OrderBy(a => a.ToString("N"), StringComparer.Ordinal))
            await tx.ExecAsync(AccountLock.Sql, ct, account);
        const string note = "insert into transfer_answer_rows (user_id, answer, booking_id, partner_id, set_at) values ($1, $2, $3, $4, $5)";
        foreach (var item in items.Where(i => i.Second is not null))
        {
            var done = yes ? await LinkAsync(tx, at, userId, item.First.Id, item.Second!.Id, "manual", ct) : await DismissAsync(tx, at, userId, item.First.Id, item.Second!.Id, ct);
            if (!done.Ok) return done;
            await tx.ExecAsync(note, ct, userId, answer, item.First.Id, item.Second!.Id, now);
        }
        var alone = items.Where(i => i.Second is null).Select(i => i.First.Id).ToArray();
        if (alone.Length == 0) return Result.Success;
        var changed = await tx.ExecAsync("update bookings set is_transfer = $4, transfer_source = case when $4 then 'manual' else 'none' end, updated_at = $3 where user_id = $1 and id = any($2) and transfer_id is null and transfer_source is null", ct, userId, alone, now, yes);
        if (changed != alone.Length) return Error.Conflict("transfer.question_changed", "The question is another one now.");
        foreach (var booking in alone) await tx.ExecAsync(note, ct, userId, answer, booking, null, now);
        if (only is not null) return Result.Success;
        var first = (await tx.QueryAsync("select account_id, counterparty, counterparty_norm, purpose, amount from bookings where user_id = $1 and id = $2",
            r => (Account: r.GetGuid(0), Name: r.GetString(1), Norm: r.GetString(2), Purpose: r.GetString(3), Amount: r.GetDecimal(4)), ct, userId, alone[0]))[0];
        var facts = await TransferFacts.LoadAsync(new TxDb(tx), userId, ct);
        var known = facts.Of(new TransferCandidate(id, first.Account, first.Amount, "", default, first.Norm));
        // a bank's or a provider's name alone is no kind of booking
        if (first.Norm.Length == 0 || ((known.BankOnly || PaymentProviders.IsProviderText(first.Name)) && TransferFacts.PurposeKind(first.Purpose).Length == 0)) return Result.Success;
        try { await RememberAsync(tx, userId, first.Account, TransferFacts.RuleKey(first.Norm, first.Purpose), first.Amount, yes ? target : null, now, ct, yes ? "marks" : "no"); }
        catch (PostgresException e) when (e.SqlState == PostgresErrorCodes.ForeignKeyViolation) { return Error.NotFound(); }
        return Result.Success;
    }

    private sealed class Moment(DateTimeOffset at) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => at;
    }

    /// <summary>The person has decided anew about these bookings as transfers: an older answer's undo leaves them alone.</summary>
    public static async Task ForgetAnswersAsync(SqlTx tx, Guid userId, Guid[] bookings, CancellationToken ct) =>
        await tx.ExecAsync("delete from transfer_answer_rows where user_id = $1 and (booking_id = any($2) or partner_id = any($2))", ct, userId, bookings);

    /// <summary>Takes a whole answer back: exactly the bookings it changed are as before; one the person decided about as a transfer since keeps that decision (<see cref="ForgetAnswersAsync"/>). The questions are open again.</summary>
    public static async Task<Result> UndoAnswerAsync(SqlTx tx, TimeProvider time, Guid userId, Guid answer, CancellationToken ct)
    {
        var rows = await tx.QueryAsync(
            """
            select r.booking_id, r.partner_id, r.set_at, b.transfer_id is not null
            from transfer_answer_rows r join bookings b on b.user_id = r.user_id and b.id = r.booking_id where r.user_id = $1 and r.answer = $2
            """, r => (Booking: r.GetGuid(0), Partner: r.IsDBNull(1) ? (Guid?)null : r.GetGuid(1), At: r.GetFieldValue<DateTimeOffset>(2), Linked: r.GetBoolean(3)), ct, userId, answer);
        if (rows.Count == 0) return Error.NotFound();
        foreach (var row in rows)
        {
            if (row.Partner is { } partner)
            {
                await tx.ExecAsync("delete from transfer_dismissals where user_id = $1 and a_booking_id = least($2::uuid, $3::uuid) and b_booking_id = greatest($2::uuid, $3::uuid) and dismissed_at = $4", ct, userId, row.Booking, partner, row.At);
                // a link the person changed since has no row any more
                if (row.Linked) await UndoLinkAsync(tx, time, userId, row.Booking, partner, ct);
            }
            else if (!row.Linked)
                await tx.ExecAsync("update bookings set is_transfer = false, transfer_source = null where user_id = $1 and id = $2 and transfer_source in ('manual', 'none')", ct, userId, row.Booking);
        }
        await tx.ExecAsync("delete from transfer_rules where user_id = $1 and updated_at = $2 and answer in ('marks', 'no')", ct, userId, rows[0].At);
        await tx.ExecAsync("delete from transfer_answer_rows where user_id = $1 and answer = $2", ct, userId, answer);
        return Result.Success;
    }

    /// <summary>Remembers a decision: the younger replaces the older. Nothing is written for a booking without a counterparty text to remember it by.</summary>
    private static async Task RememberAsync(SqlTx tx, Guid userId, Guid accountId, string counterpartyNorm, decimal amount, Guid? target, DateTimeOffset now, CancellationToken ct, string? answer = null)
    {
        if (counterpartyNorm.Length == 0 || amount == 0) return;
        await tx.ExecAsync(
            """
            insert into transfer_rules (id, user_id, account_id, counterparty_norm, direction, target_account_id, updated_at, answer) values ($1, $2, $3, $4, $5, $6, $7, $8)
            on conflict (user_id, account_id, counterparty_norm, direction) do update set target_account_id = excluded.target_account_id, updated_at = excluded.updated_at,
              answer = coalesce(excluded.answer, case when transfer_rules.answer = 'marks' then 'marks' end)
            """, ct, Ids.New(), userId, accountId, counterpartyNorm, amount > 0 ? "in" : "out", target, now, answer);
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
