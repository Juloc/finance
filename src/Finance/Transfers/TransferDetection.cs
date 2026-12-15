namespace Finance.Transfers;

/// <summary>A booking that could be one leg of a transfer: booked, not paired, not ignored, with a day and an amount (the loader's job, ARCHITECTURE 13.2).</summary>
/// <param name="CounterToken">The token of the account reference the bank or the file named as the counterparty's, if it named one.</param>
/// <param name="ProviderAccount">This booking's own account is a payment provider's (the person's PayPal account, <see cref="PaymentProviders"/>).</param>
/// <param name="AccountToken">The token of this booking's own account's reference, if the account has one.</param>
public sealed record TransferCandidate(
    Guid Id, Guid AccountId, decimal Amount, string Currency, DateOnly Day, string CounterpartyNorm = "", byte[]? CounterToken = null, byte[]? AccountToken = null, string? CounterLast4 = null, string? AccountLast4 = null, bool ProviderAccount = false);

/// <summary>Two legs and how sure the pairing is: <see cref="Auto"/> is linked by itself, the rest is only offered for review.</summary>
public sealed record TransferPair(Guid First, Guid Second, string Confidence)
{
    public const string Auto = "auto", High = "high", Medium = "medium", Suggested = "suggested";
}

/// <summary>
/// Which bookings are the two legs of a transfer between a person's own accounts (ARCHITECTURE 13.2), pure; ported from FullWorth's
/// <c>TransferDetectionService</c> with its tests. Two candidates are counterparts when their accounts differ, the currency is the same, the amounts are exactly
/// opposite and the days are at most <see cref="Window"/> apart. The evidence is the account reference: the counterparty reference of one equals the other's own
/// account (one point each way), or a counterparty that names a payment provider against the person's account at it (<see cref="PaymentProviders"/>, one point). A pair is <b>linked by itself</b> only when there is evidence (or the person confirmed this pair of accounts before, and then
/// the days may be up to <see cref="ConfirmedWindow"/> apart: the case FullWorth's #146 wrote down and its code never reached), both sides name each other as
/// their best, and each has exactly one best. A pair without evidence that is mutual and unique is only offered, as <c>high</c> (the person confirmed it
/// before), <c>medium</c> (the last four characters agree) or <c>suggested</c> (amount, currency and days only).
/// </summary>
public static class TransferDetection
{
    public const int Window = 3, ConfirmedWindow = 7;

    /// <param name="rules">What the person's confirmed transfers taught (<see cref="TransferRuleStore"/>): this counterparty on this account in this direction goes to that account (null: to none of theirs). A pair is confirmed when both legs' rules name each other.</param>
    public static IReadOnlyList<TransferPair> Find(IReadOnlyList<TransferCandidate> candidates, IReadOnlyDictionary<(Guid Account, string Counterparty, bool Income), Guid?> rules)
    {
        var options = Counterparts(candidates, rules);
        var byId = candidates.ToDictionary(c => c.Id);
        var pairs = new List<TransferPair>();
        var used = new HashSet<Guid>();

        // first the pairs that link by themselves: the best by score is unique on both sides
        var ordered = candidates.OrderBy(c => Math.Abs(c.Amount)).ThenBy(c => c.Day).ThenBy(c => c.Id).ToList();
        var scored = ordered.ToDictionary(c => c.Id, _ => new List<(Guid Id, int Score, int Gap)>());
        foreach (var (a, b) in options)
        {
            var score = Score(byId[a], byId[b], rules);
            if (score <= 0) continue;
            var gap = Math.Abs(byId[a].Day.DayNumber - byId[b].Day.DayNumber);
            scored[a].Add((b, score, gap));
            scored[b].Add((a, score, gap));
        }
        foreach (var candidate in ordered)
        {
            if (used.Contains(candidate.Id)) continue;
            var best = Best(scored[candidate.Id], used);
            if (best.Count != 1) continue;
            var other = best[0];
            var back = Best(scored[other], used);
            if (back.Count != 1 || back[0] != candidate.Id) continue;
            pairs.Add(new(candidate.Id, other, TransferPair.Auto));
            used.Add(candidate.Id);
            used.Add(other);
        }

        // then the pairs that are only offered: mutual and unique among the counterparts that are left
        var near = ordered.ToDictionary(c => c.Id, _ => new List<Guid>());
        foreach (var (a, b) in options)
        {
            near[a].Add(b);
            near[b].Add(a);
        }
        var offered = new HashSet<Guid>(used);
        foreach (var candidate in ordered)
        {
            if (offered.Contains(candidate.Id)) continue;
            var mine = near[candidate.Id].Where(id => !offered.Contains(id)).ToList();
            if (mine.Count != 1) continue;
            var other = mine[0];
            if (near[other].Count(id => !offered.Contains(id)) != 1) continue;
            var (x, y) = (byId[candidate.Id], byId[other]);
            var confidence = Score(x, y, rules) > 0 ? TransferPair.High : Last4Agrees(x, y) ? TransferPair.Medium : TransferPair.Suggested;
            pairs.Add(new(candidate.Id, other, confidence));
            offered.Add(candidate.Id);
            offered.Add(other);
        }
        return pairs;
    }

    /// <summary>Every pair of candidates that are counterparts, once each, found within groups of the same currency and amount, so many bookings do not mean many comparisons.</summary>
    private static List<(Guid, Guid)> Counterparts(IReadOnlyList<TransferCandidate> candidates, IReadOnlyDictionary<(Guid Account, string Counterparty, bool Income), Guid?> rules)
    {
        var result = new List<(Guid, Guid)>();
        foreach (var group in candidates.GroupBy(c => (c.Currency.ToUpperInvariant(), Math.Abs(c.Amount))))
        {
            var (outgoing, incoming) = (group.Where(c => c.Amount < 0).ToList(), group.Where(c => c.Amount > 0).ToList());
            foreach (var a in outgoing)
                foreach (var b in incoming)
                    if (IsCounterpart(a, b, rules)) result.Add((a.Id, b.Id));
        }
        return result;
    }

    /// <summary>Both legs' rules name each other's account: the person confirmed this pair, so it may link by itself and its days may be further apart.</summary>
    public static bool Confirmed(TransferCandidate a, TransferCandidate b, IReadOnlyDictionary<(Guid Account, string Counterparty, bool Income), Guid?> rules) =>
        a.CounterpartyNorm.Length > 0 && b.CounterpartyNorm.Length > 0
        && rules.TryGetValue((a.AccountId, a.CounterpartyNorm, a.Amount > 0), out var toB) && toB == b.AccountId
        && rules.TryGetValue((b.AccountId, b.CounterpartyNorm, b.Amount > 0), out var toA) && toA == a.AccountId;

    private static bool IsCounterpart(TransferCandidate a, TransferCandidate b, IReadOnlyDictionary<(Guid Account, string Counterparty, bool Income), Guid?> rules) =>
        a.AccountId != b.AccountId && a.Amount == -b.Amount && string.Equals(a.Currency, b.Currency, StringComparison.OrdinalIgnoreCase)
        && Math.Abs(a.Day.DayNumber - b.Day.DayNumber) <= (Confirmed(a, b, rules) ? ConfirmedWindow : Window);

    /// <summary>The evidence of the account reference (up to 2), one for a payment provider, and one more when the person confirmed this pair before: nothing means "only amount, currency and days".</summary>
    private static int Score(TransferCandidate a, TransferCandidate b, IReadOnlyDictionary<(Guid Account, string Counterparty, bool Income), Guid?> rules) =>
        (Same(a.CounterToken, b.AccountToken) ? 1 : 0) + (Same(b.CounterToken, a.AccountToken) ? 1 : 0) + (Confirmed(a, b, rules) ? 1 : 0) + ProviderEvidence(a, b);

    /// <summary>One point when one leg's counterparty names a payment provider and the other leg is in the person's account at that provider (a debit to PayPal and the funding row in the PayPal account): each names the other.</summary>
    private static int ProviderEvidence(TransferCandidate a, TransferCandidate b) =>
        (a.ProviderAccount && PaymentProviders.NamesProvider(b.CounterpartyNorm)) || (b.ProviderAccount && PaymentProviders.NamesProvider(a.CounterpartyNorm)) ? 1 : 0;

    private static bool Same(byte[]? x, byte[]? y) => x is { Length: > 0 } && y is { Length: > 0 } && x.AsSpan().SequenceEqual(y);

    private static bool Last4Agrees(TransferCandidate a, TransferCandidate b) =>
        Last4(a.CounterLast4, b.AccountLast4) || Last4(b.CounterLast4, a.AccountLast4);

    private static bool Last4(string? counterparty, string? account) =>
        counterparty is { Length: 4 } && account is { Length: 4 } && string.Equals(counterparty, account, StringComparison.OrdinalIgnoreCase);

    /// <summary>The best counterparts: the highest score, and of those the fewest days apart (ORDNEN-7: with a standing order of one amount every week, the leg of the same week is the one, not the leg of the next).</summary>
    private static List<Guid> Best(IReadOnlyList<(Guid Id, int Score, int Gap)> options, HashSet<Guid> used)
    {
        var available = options.Where(x => !used.Contains(x.Id)).ToList();
        if (available.Count == 0) return [];
        var top = available.Max(x => x.Score);
        var nearest = available.Where(x => x.Score == top).Min(x => x.Gap);
        return [.. available.Where(x => x.Score == top && x.Gap == nearest).Select(x => x.Id).Distinct()];
    }
}
