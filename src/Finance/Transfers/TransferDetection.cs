namespace Finance.Transfers;

/// <summary>A booking that could be one leg of a transfer: booked, not paired, not ignored, with a day and an amount (the loader's job, ARCHITECTURE 13.2).</summary>
/// <param name="CounterToken">The token of the account reference the bank or the file named as the counterparty's, if it named one.</param>
/// <param name="ProviderAccount">This booking's own account is a payment provider's (the person's PayPal account, <see cref="PaymentProviders"/>).</param>
/// <param name="AccountToken">The token of this booking's own account's reference, if the account has one.</param>
public sealed record TransferCandidate(
    Guid Id, Guid AccountId, decimal Amount, string Currency, DateOnly Day, string CounterpartyNorm = "", byte[]? CounterToken = null, byte[]? AccountToken = null, string? CounterLast4 = null, string? AccountLast4 = null, bool ProviderAccount = false,
    // what TransferFacts adds: the other side is the person's own name; the own accounts it names (by account or bank name); a card's account; words of a card settlement or a move; an account reference of a stranger;
    // and the amount stands only once in that month on this account
    bool OwnName = false, IReadOnlyCollection<Guid>? Named = null, bool Card = false, bool Settles = false, bool CardSide = false, bool Stranger = false, bool Alone = false)
{
    /// <summary>The purpose text, read for the words of a settlement or a move only.</summary>
    public string Purpose { get; init; } = "";

    /// <summary>Marked as a transfer already, without a partner.</summary>
    public bool Marked { get; init; }

    /// <summary>The text is only a booking's kind ("Gutschrift", "Dauerauftrag"): it names nobody, and proves nothing.</summary>
    public bool Generic { get; init; }

    /// <summary>The purpose names nobody else either.</summary>
    public bool PlainPurpose { get; init; } = true;

    /// <summary>The own accounts the other side names by the account's own name. A bank's name alone (<see cref="BankOnly"/>) says nothing about which account.</summary>
    public IReadOnlyCollection<Guid>? AccountNamed { get; init; }
    public bool BankOnly { get; init; }

    /// <summary>Cash was drawn or paid in; <see cref="OnCash"/>: the booking's account is a cash account.</summary>
    public bool Cash { get; init; }
    public bool OnCash { get; init; }

    /// <summary>A funding row in a provider's account beside the purchase it paid.</summary>
    public bool Bought { get; init; }

    /// <summary>Split into lines by the person: its parts would vanish from the sums, so it is never linked by itself.</summary>
    public bool Split { get; init; }
}

/// <summary>Two legs and how sure the pairing is: <see cref="Auto"/> is linked by itself, the rest is only offered for review.</summary>
public sealed record TransferPair(Guid First, Guid Second, string Confidence)
{
    public const string Auto = "auto", High = "high", Medium = "medium", Suggested = "suggested";
}

/// <summary>
/// Which bookings are the two legs of a transfer between a person's own accounts (ARCHITECTURE 13.2), pure. Two candidates are counterparts when their accounts differ, the currency is the same, the amounts are exactly
/// opposite and the days are near: <see cref="Window"/>, <see cref="EvidenceWindow"/> with evidence, <see cref="ConfirmedWindow"/> when the person confirmed it from both sides. <b>Linked by itself</b> is only what is
/// <see cref="Certain"/>, with one best counterpart each way (or as many of one amount going out as coming in, matched in order of time). Everything else is only offered: a real expense or income never vanishes silently.
/// </summary>
public static class TransferDetection
{
    public const int Window = 3, EvidenceWindow = 5, ConfirmedWindow = 7;

    /// <param name="rules">What the person's confirmed transfers taught (<see cref="TransferRuleStore"/>): this counterparty on this account in this direction goes to that account (null: to none of theirs).</param>
    /// <param name="refused">Pairs the person said are no transfer: never linked, never offered.</param>
    public static IReadOnlyList<TransferPair> Find(IReadOnlyList<TransferCandidate> candidates, IReadOnlyDictionary<(Guid Account, string Counterparty, bool Income), Guid?> rules, IReadOnlyCollection<(Guid A, Guid B)>? refused = null)
    {
        var byId = candidates.ToDictionary(c => c.Id);
        var options = Counterparts(candidates, rules);
        if (refused is { Count: > 0 }) options = [.. options.Where(o => !refused.Contains((o.Item1, o.Item2)) && !refused.Contains((o.Item2, o.Item1)))];
        var pairs = new List<TransferPair>();
        var used = new HashSet<Guid>();
        void Add(Guid a, Guid b, string confidence) { pairs.Add(new(a, b, confidence)); used.Add(a); used.Add(b); }

        var ordered = candidates.OrderBy(c => Math.Abs(c.Amount)).ThenBy(c => c.Day).ThenBy(c => c.Id).ToList();
        var near = ordered.ToDictionary(c => c.Id, _ => new List<(Guid Id, int Score, int Gap)>());
        var sure = ordered.ToDictionary(c => c.Id, _ => new List<(Guid Id, int Score, int Gap)>());
        foreach (var (a, b) in options)
        {
            var (x, y) = (byId[a], byId[b]);
            var score = Score(x, y, rules);
            var gap = Gap(x, y);
            near[a].Add((b, score, gap));
            near[b].Add((a, score, gap));
            if (!Certain(x, y, rules)) continue;
            sure[a].Add((b, score, gap));
            sure[b].Add((a, score, gap));
        }

        // with evidence: the best is the best of both sides and there is one of it
        foreach (var candidate in ordered)
        {
            if (used.Contains(candidate.Id)) continue;
            var best = Best(sure[candidate.Id], used);
            if (best.Count == 1 && Best(sure[best[0]], used) is { Count: 1 } back && back[0] == candidate.Id) Add(candidate.Id, best[0], TransferPair.Auto);
        }
        // several of one amount: as many going out as coming in, between the same two accounts, each with evidence, are matched in order of time
        foreach (var candidate in ordered)
        {
            if (used.Contains(candidate.Id) || sure[candidate.Id].Count == 0) continue;
            var group = new HashSet<Guid> { candidate.Id };
            var open = new Queue<Guid>(group);
            while (open.TryDequeue(out var next))
                foreach (var (id, _, _) in sure[next])
                    if (!used.Contains(id) && group.Add(id)) open.Enqueue(id);
            var outs = group.Select(id => byId[id]).Where(c => c.Amount < 0).OrderBy(c => c.Day).ThenBy(c => c.Id).ToList();
            var ins = group.Select(id => byId[id]).Where(c => c.Amount > 0).OrderBy(c => c.Day).ThenBy(c => c.Id).ToList();
            // never in a provider's account: which payment a funding covers names the debit, and a crossed pair would name it wrongly
            if (group.Any(id => byId[id].ProviderAccount) || outs.Count != ins.Count || outs.Select(c => c.AccountId).Distinct().Count() != 1 || ins.Select(c => c.AccountId).Distinct().Count() != 1) continue;
            if (outs.Zip(ins).Any(z => !sure[z.First.Id].Any(o => o.Id == z.Second.Id))) continue;
            foreach (var (o, i) in outs.Zip(ins)) Add(o.Id, i.Id, TransferPair.Auto);
        }
        // what is left is offered, each booking once, the best first
        foreach (var candidate in ordered)
        {
            if (used.Contains(candidate.Id)) continue;
            var best = near[candidate.Id].Where(o => !used.Contains(o.Id)).OrderByDescending(o => o.Score).ThenBy(o => o.Gap).ThenByDescending(o => Last4Agrees(candidate, byId[o.Id])).ToList();
            if (best.Count == 0) continue;
            var other = byId[best[0].Id];
            Add(candidate.Id, other.Id, best[0].Score > 0 ? TransferPair.High : Last4Agrees(candidate, other) ? TransferPair.Medium : TransferPair.Suggested);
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

    /// <summary>Both legs' rules name each other's account: the person confirmed this pair, so its days may be further apart.</summary>
    public static bool Confirmed(TransferCandidate a, TransferCandidate b, IReadOnlyDictionary<(Guid Account, string Counterparty, bool Income), Guid?> rules) =>
        Taught(a, b, rules) && Taught(b, a, rules);

    private static bool Taught(TransferCandidate a, TransferCandidate b, IReadOnlyDictionary<(Guid Account, string Counterparty, bool Income), Guid?> rules) =>
        a.CounterpartyNorm.Length > 0 && rules.TryGetValue((a.AccountId, a.CounterpartyNorm, a.Amount > 0), out var to) && to == b.AccountId;

    public static int Gap(TransferCandidate a, TransferCandidate b) => Math.Abs(a.Day.DayNumber - b.Day.DayNumber);

    private static bool IsCounterpart(TransferCandidate a, TransferCandidate b, IReadOnlyDictionary<(Guid Account, string Counterparty, bool Income), Guid?> rules) =>
        a.AccountId != b.AccountId && a.Amount == -b.Amount && string.Equals(a.Currency, b.Currency, StringComparison.OrdinalIgnoreCase)
        && Gap(a, b) <= (Confirmed(a, b, rules) ? ConfirmedWindow : Score(a, b, rules) > 0 ? EvidenceWindow : Window);

    /// <summary>
    /// THE rule for linking by itself: <b>both</b> legs must fit, and at least one must speak for it. A leg speaks with the reference of the other account, the person's earlier link for the same other side, their own name,
    /// the other account's own name, a card settlement or a payment provider. A leg fits when it speaks so, or names nobody else: no text, a word like "Eingang", the own name, an own account's name. Anything else is a
    /// stranger, and a bank's name alone is not enough either. Only the other account's reference and the person's earlier word outweigh that, and only for their own leg.
    /// </summary>
    public static bool Certain(TransferCandidate a, TransferCandidate b, IReadOnlyDictionary<(Guid Account, string Counterparty, bool Income), Guid?> rules) =>
        !a.Split && !b.Split && Fits(a, b, rules) && Fits(b, a, rules) && (Speaks(a, b, rules) || Speaks(b, a, rules));

    private static bool Speaks(TransferCandidate x, TransferCandidate y, IReadOnlyDictionary<(Guid Account, string Counterparty, bool Income), Guid?> rules) =>
        Same(x.CounterToken, y.AccountToken) || Word(x, y, rules) || x.OwnName || x.AccountNamed?.Contains(y.AccountId) == true || CardSettlement(y, x) || (y.ProviderAccount && PaymentProviders.NamesProvider(x.CounterpartyNorm));

    // the person's own word for this leg: a bank's name alone and a shop in a provider's account teach nothing
    private static bool Word(TransferCandidate x, TransferCandidate y, IReadOnlyDictionary<(Guid Account, string Counterparty, bool Income), Guid?> rules) =>
        !x.Marked && !x.BankOnly && !(x.ProviderAccount && x.CounterpartyNorm.Length > 0 && !x.Generic && !PaymentProviders.NamesProvider(x.CounterpartyNorm)) && Taught(x, y, rules);

    private static bool Fits(TransferCandidate x, TransferCandidate y, IReadOnlyDictionary<(Guid Account, string Counterparty, bool Income), Guid?> rules)
    {
        if (Same(x.CounterToken, y.AccountToken) || Word(x, y, rules)) return true;
        // a reference that is a stranger's, or that of another own account than this one's partner
        if (x.Stranger || (x.CounterToken is { Length: > 0 } && y.AccountToken is { Length: > 0 })) return false;
        // cash is no move between accounts of banks
        if (x.Cash && !y.OnCash) return false;
        var nobody = x.Marked || x.OwnName || ((x.Generic || x.CounterpartyNorm.Length == 0) && x.PlainPurpose);
        // the row in a provider's account that a debit to the provider funded: certain when the provider writes nobody else's name on it, or beside the purchase it paid
        if (x.ProviderAccount && PaymentProviders.NamesProvider(y.CounterpartyNorm)) return nobody || x.Bought || x.Named is not null || PaymentProviders.NamesProvider(x.CounterpartyNorm);
        if (y.ProviderAccount && PaymentProviders.NamesProvider(x.CounterpartyNorm)) return true;
        if (nobody || x.AccountNamed is not null) return true;
        // the leg that leaves a current account to settle a card, and the card's note that it arrived
        return CardSettlement(y, x) || (x.Card && x.Amount > 0 && x.CardSide && CardSettlement(x, y));
    }

    /// <summary>One point for each thing that says these two belong together; nothing means "only amount, currency and days".</summary>
    public static int Score(TransferCandidate a, TransferCandidate b, IReadOnlyDictionary<(Guid Account, string Counterparty, bool Income), Guid?> rules) =>
        (Same(a.CounterToken, b.AccountToken) ? 2 : 0) + (Same(b.CounterToken, a.AccountToken) ? 2 : 0) + (a.OwnName || b.OwnName ? 1 : 0)
        + (a.Named?.Contains(b.AccountId) == true || b.Named?.Contains(a.AccountId) == true ? 1 : 0) + (CardSettlement(a, b) || CardSettlement(b, a) ? 1 : 0)
        + (Word(a, b, rules) || Word(b, a, rules) ? 1 : 0) + ProviderEvidence(a, b);

    /// <summary>Money arriving on a card's account from an account whose leg says it settles a card: by a settlement's words, by the card's bank or by its reference. The card's scheme (VISA) stands on every purchase and says nothing.</summary>
    private static bool CardSettlement(TransferCandidate card, TransferCandidate from) =>
        card.Card && card.Amount > 0 && !from.Card && from.Amount < 0 && (from.Settles || from.Named?.Contains(card.AccountId) == true || Same(from.CounterToken, card.AccountToken));

    /// <summary>One point when one leg's counterparty names a payment provider and the other leg is in the person's account at that provider.</summary>
    private static int ProviderEvidence(TransferCandidate a, TransferCandidate b) =>
        (a.ProviderAccount && PaymentProviders.NamesProvider(b.CounterpartyNorm)) || (b.ProviderAccount && PaymentProviders.NamesProvider(a.CounterpartyNorm)) ? 1 : 0;

    private static bool Same(byte[]? x, byte[]? y) => x is { Length: > 0 } && y is { Length: > 0 } && x.AsSpan().SequenceEqual(y);

    private static bool Last4Agrees(TransferCandidate a, TransferCandidate b) =>
        Last4(a.CounterLast4, b.AccountLast4) || Last4(b.CounterLast4, a.AccountLast4);

    private static bool Last4(string? counterparty, string? account) =>
        counterparty is { Length: 4 } && account is { Length: 4 } && string.Equals(counterparty, account, StringComparison.OrdinalIgnoreCase);

    /// <summary>The best counterparts: the highest score, and of those the fewest days apart.</summary>
    private static List<Guid> Best(IReadOnlyList<(Guid Id, int Score, int Gap)> options, HashSet<Guid> used)
    {
        var available = options.Where(x => !used.Contains(x.Id)).ToList();
        if (available.Count == 0) return [];
        var top = available.Max(x => x.Score);
        var nearest = available.Where(x => x.Score == top).Min(x => x.Gap);
        return [.. available.Where(x => x.Score == top && x.Gap == nearest).Select(x => x.Id).Distinct()];
    }
}
