using Base.Core;
using Base.Service;
using Finance.Categories;
using Finance.Collections;
using Finance.Hints;

namespace Finance.Services;

/// <summary>Which page of the hints: the rows after a cursor (the "next" of the page before), at most <see cref="Limit"/>; with <see cref="Answered"/> the ones the person answered or hid whose reason still stands, instead of the open ones.</summary>
public sealed record HintsQuery(int? Limit = null, string? Cursor = null, bool Answered = false);

/// <summary>One page of the hints, the most important first; <see cref="Incomplete"/> says a family of hints could not be worked out (the list is then not a whole one).</summary>
public sealed record HintsPage(IReadOnlyList<Hint> Items, string? Next, bool Incomplete);

/// <summary>A hint, as <see cref="Hint.Key"/> names it, and the person's answer to it: <c>done</c> or <c>ignored</c>.</summary>
public sealed record HintAnswer(string? Key, string? Answer);

/// <summary>The key of the hint to hide or to bring back, as <see cref="Hint.Key"/> gave it.</summary>
public sealed record HintDismiss(string? Key);

/// <summary>
/// What needs the person's attention (a bank that wants them, a budget that is near or over, a contract to cancel in time, the forecast, spending that rose, data to check, the tax year), computed when asked from what is stored,
/// the most important first, a page at a time. The hints the person hid are left out until their day has passed, the ones answered as done or ignored until that is taken back (UndoHint) or a new reason makes a new hint. Nothing here takes the id of a thing: the key of a hint is its own.
/// </summary>
// stopgap (move to base 1.0): HintService opens its own connections (0.x stores); the reads move onto the request's connection in M7
[Tool]
public sealed class ReadHints(HintService hints) : StoreRead<HintsQuery, HintsPage>
{
    public override ServiceInfo Info => new(Op.Read, FinanzenHost.Perm.Read) { ForeignText = true };

    protected override async ValueTask<Result<HintsPage>> Run(Call<HintsQuery> c)
    {
        var list = await hints.AllAsync(c.UserId, c.Ct, answered: c.In.Answered);
        var all = list.Items;
        var page = PageRequest.From(c.In.Limit, c.In.Cursor);
        if (Cursor.TryDecode(page.Cursor, 2, out var parts) && int.TryParse(parts[0], out var rank)) all = [.. all.Where(h => h.Rank > rank || h.Rank == rank && string.CompareOrdinal(h.Key, parts[1]) > 0)];
        var shown = Page<Hint>.From(all.Take(page.Limit + 1).ToList(), page.Limit, h => Cursor.Encode(h.Rank.ToString(), h.Key));
        return new HintsPage(shown.Items, shown.Next, list.Incomplete);
    }
}

/// <summary>Hides one hint for 30 days (the key names the specific thing, so the next period's hint is a new one). Hiding it again only moves the day; at most 500 hints are hidden at a time.</summary>
[Tool]
public sealed class DismissHint(TimeProvider time) : Service<HintDismiss, None>
{
    public override ServiceInfo Info => new(Op.Write, FinanzenHost.Perm.Write) { GoesOut = false };

    protected override Error? Validate(HintDismiss input)
    {
        var v = new Validator();
        v.Text("key", input.Key, 200);
        return v.Error;
    }

    protected override async ValueTask<Result<None>> Run(Call<HintDismiss> c)
    {
        var key = c.In.Key!.Trim();
        var db = new Finance.Logic.TxDb(c.Tx);
        await Finance.Accounts.PersonLock.TakeAsync(db, c.UserId, c.Ct);
        var others = await db.QueryAsync("select count(*) from hint_dismissals where user_id = $1 and key <> $2", r => r.GetInt64(0), c.Ct, c.UserId, key);
        if (others[0] >= Finance.Hints.HintStore.MaxDismissals) return Error.Conflict("hint.too_many", "Too many hints are hidden.");
        var until = DateOnly.FromDateTime(time.GetLocalNow().DateTime).AddDays(Finance.Hints.HintStore.HiddenDays);
        await db.ExecAsync("insert into hint_dismissals (user_id, key, until) values ($1, $2, $3) on conflict (user_id, key) do update set until = excluded.until", c.Ct, c.UserId, key, until);
        return new None();
    }
}

/// <summary>
/// "Erledigt" (<c>done</c>) or "Ignorieren" (<c>ignored</c>) of one hint about contracts (<see cref="Finance.Contracts.ContractHints.Answerable"/>), or the answer to "is this the same payment?" (<see cref="SamePayment"/>: <c>done</c> "it is", which hides one of the two bookings from every sum, <c>ignored</c> "they are two"). It stays away until the answer is taken back (UndoHint); only a new reason, which has a key of its own, shows again: the next deadline, another missed payment,
/// another price. It changes nothing but the hint: the contract, its amount and its bookings stay as they are. The answer to a contract that was found is the "no" to its proposal. Another answer to the same hint replaces the first.
/// </summary>
[Tool]
public sealed class AnswerHint(Finance.Contracts.ContractStore contracts, TimeProvider time) : Service<HintAnswer, None>
{
    /// <summary>The key of a found contract holds its provider's text, so it may be longer than the others.</summary>
    internal const int MaxKey = 200, MaxProposalKey = 300;

    public override ServiceInfo Info => new(Op.Write, FinanzenHost.Perm.Write) { GoesOut = false };

    internal static void CheckKey(Validator v, string? key) => v.Text("key", key, Finance.Contracts.ContractHints.Proposal(key?.Trim() ?? "") is null ? MaxKey : MaxProposalKey);

    /// <summary>What is wrong with the key of a found contract, or null (also for every other key).</summary>
    internal static Error? Proposed(string key)
    {
        Error? error = null;
        if (Finance.Contracts.ContractHints.Proposal(key) is { } p) Finance.Contracts.ContractInput.Proposal(p, true, out error);
        return error;
    }

    protected override Error? Validate(HintAnswer input)
    {
        var v = new Validator();
        CheckKey(v, input.Key);
        v.OneOf("answer", input.Answer, HintStore.Answers);
        var key = input.Key?.Trim() ?? "";
        if (key.Length > 0 && !Finance.Contracts.ContractHints.Answerable(key) && !SamePayment.TryKey(key, out _, out _) && !Finance.Transfers.TransferOutlook.TryKey(key, out _, out _, out _)) v.Fail("key", Validator.NotValid);
        return v.Error ?? Proposed(key);
    }

    protected override async ValueTask<Result<None>> Run(Call<HintAnswer> c)
    {
        var (key, answer) = (c.In.Key!.Trim(), c.In.Answer!);
        var db = new Finance.Logic.TxDb(c.Tx);
        if (SamePayment.TryKey(key, out var older, out var younger))
            return await SamePaymentAnswers.AnswerAsync(c.Tx, time, c.UserId, older, younger, answer, c.Ct) is { } refused ? refused : new None();
        if (Finance.Contracts.ContractHints.Proposal(key) is { } p)
        {
            var done = await contracts.DismissProposalAsync(db, c.UserId, p.ProviderKey!, p.Currency!, p.Amount, c.Ct, answer);
            return done.Ok ? new None() : done.Error!;
        }
        await Finance.Accounts.PersonLock.TakeAsync(db, c.UserId, c.Ct);
        // an answer about a planned transfer is about a plan of the person's own
        if (Finance.Transfers.TransferOutlook.TryKey(key, out var plan, out _, out _) && (await db.QueryAsync("select 1 from transfer_plans where user_id = $1 and id = $2", r => r.GetInt32(0), c.Ct, c.UserId, plan)).Count == 0) return Error.NotFound();
        await SamePaymentAnswers.StoreAsync(db, c.UserId, key, answer, time.GetUtcNow(), c.Ct);
        return new None();
    }
}

/// <summary>"Rückgängig": the answer to a hint is taken back, or its 30 days of being hidden end now, and it shows again while its reason stands. A hint without an answer is "not found".</summary>
[Tool]
public sealed class UndoHint(Finance.Contracts.ContractStore contracts, TimeProvider time) : Service<HintDismiss, None>
{
    public override ServiceInfo Info => new(Op.Write, FinanzenHost.Perm.Write) { GoesOut = false };

    protected override Error? Validate(HintDismiss input)
    {
        var v = new Validator();
        AnswerHint.CheckKey(v, input.Key);
        return v.Error ?? AnswerHint.Proposed(input.Key!.Trim());
    }

    protected override async ValueTask<Result<None>> Run(Call<HintDismiss> c)
    {
        var key = c.In.Key!.Trim();
        var db = new Finance.Logic.TxDb(c.Tx);
        if (SamePayment.TryKey(key, out var older, out var younger))
            return await SamePaymentAnswers.UndoAsync(c.Tx, time, c.UserId, older, younger, c.Ct) is { } refused ? refused : new None();
        if (Finance.Contracts.ContractHints.Proposal(key) is { } p)
        {
            var done = await contracts.UndismissProposalAsync(db, c.UserId, p.ProviderKey!, p.Currency!, p.Amount!.Value, c.Ct);
            return done.Ok ? new None() : done.Error!;
        }
        await Finance.Accounts.PersonLock.TakeAsync(db, c.UserId, c.Ct);
        var gone = await db.ExecAsync("delete from hint_answers where user_id = $1 and key = $2", c.Ct, c.UserId, key) + await db.ExecAsync("delete from hint_dismissals where user_id = $1 and key = $2", c.Ct, c.UserId, key);
        return gone == 0 ? Error.NotFound() : new None();
    }
}

/// <summary>One of the two bookings of the question "is this the same payment?": <see cref="Origin"/> is <c>manual</c>, <c>file</c> or <c>bank</c>, <see cref="Kept"/> says it counts on when the answer is "yes".</summary>
public sealed record SamePaymentSide(Guid Id, DateOnly Day, string Amount, string Currency, string Counterparty, string Origin, bool Kept);

/// <summary>The two bookings, the older first. <see cref="Missing"/> are what the one that would be hidden has and the other has not (<c>category</c>, <c>note</c>, <c>split</c>): nothing is taken over.</summary>
public sealed record SamePaymentView(string Key, IReadOnlyList<SamePaymentSide> Sides, IReadOnlyList<string> Missing)
{
    /// <summary>Whether "one payment" on a page puts the two together (a file's and the bank's, nothing contradicts) instead of hiding one.</summary>
    public bool Merges { get; init; }

    public static SamePaymentView Of(PaymentPair pair)
    {
        var (keep, hide) = SamePayment.Keep(pair);
        var missing = SamePayment.Own(hide) & ~SamePayment.Own(keep);
        SamePaymentSide Side(PaymentRow r) => new(r.Id, r.Day!.Value, MoneyJson.Text(r.Amount), r.Currency, r.Counterparty, SamePayment.OriginOf(r.Key).ToString().ToLowerInvariant(), r.Id == keep.Id);
        return new SamePaymentView(SamePayment.Key(pair.Older.Id, pair.Younger.Id), [Side(pair.Older), Side(pair.Younger)],
            [.. new[] { OwnData.Category, OwnData.Note, OwnData.Split }.Where(d => missing.HasFlag(d)).Select(d => d.ToString().ToLowerInvariant())]);
    }
}

/// <summary>The two bookings behind one question "is this the same payment?" (its hint key). A pair that is not asked about (any more) is "not found".</summary>
[Tool]
public sealed class ReadSamePayment(TimeProvider time) : Service<HintDismiss, SamePaymentView>
{
    public override ServiceInfo Info => new(Op.Read, FinanzenHost.Perm.Read) { ForeignText = true };

    protected override Error? Validate(HintDismiss input)
    {
        var v = new Validator();
        v.Text("key", input.Key, AnswerHint.MaxKey);
        return v.Error;
    }

    protected override async ValueTask<Result<SamePaymentView>> Run(Call<HintDismiss> c)
    {
        if (!SamePayment.TryKey(c.In.Key!.Trim(), out var older, out var younger)) return Error.NotFound();
        if (await SamePaymentStore.PairAsync(c.Sql, c.UserId, older, younger, c.Ct) is not { } rows
            || SamePayment.Asked(rows.Older, rows.Younger, DateOnly.FromDateTime(time.GetLocalNow().DateTime)) is not { } pair) return Error.NotFound();
        return SamePaymentView.Of(pair) with { Merges = await MergeReads.SingleAsync(c.Sql, c.UserId, older, younger, DateOnly.FromDateTime(time.GetLocalNow().DateTime), c.Ct) is not null };
    }
}
