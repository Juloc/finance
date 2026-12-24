using Finance.Bookings;

namespace Finance.Contracts;

/// <summary>
/// An active contract as the matcher needs it. <see cref="ProviderKey"/> is <see cref="Counterparty.ProviderKey"/> of its match text; a contract with aliases ("Gehört zu") has one ref per key.
/// <see cref="Anchor"/> (the one of <see cref="ContractSchedule.DueAnchor"/>), <see cref="Cycle"/> and <see cref="Interval"/> are its due days, <see cref="AccountId"/> its usual account.
/// </summary>
public sealed record ContractRef(Guid Id, string ProviderKey, string Direction, string Currency, decimal Amount, DateOnly? EndsOn, Guid? CategoryId, Guid? AccountId, DateOnly Anchor, string Cycle, int Interval)
{
    /// <summary>The days of the payments already linked to it: only read for contracts that share their amount with another one (payments are spread over them).</summary>
    public IReadOnlyList<DateOnly> Paid { get; init; } = [];
}

/// <summary>
/// Which contract a booking is a payment of (ARCHITECTURE 14.2): the active contracts of the same currency and direction whose provider matches and whose end is not
/// before the booking's day, with an amount within 35 % of the contract's; one that differs by 5 % or more only near a due day of the contract (within its window), so a
/// one-off purchase at the same provider is no payment. One candidate is the contract; of several (two phone lines of one provider) the one that
/// equals the amount to the cent, else the strictly nearest. Contracts of the same amount share the payments (<see cref="Spread"/>): a tie never unlinks.
/// Pure; the writer and the assigner hold one index per page of rows, and it remembers what it gave to whom.
/// </summary>
public sealed class ContractIndex
{
    public static readonly ContractIndex Empty = new([]);

    private readonly IReadOnlyList<ContractRef> contracts;
    private readonly HashSet<Guid> ids;
    private readonly Dictionary<Guid, Guid?> categories;
    // how many payments each contract has for each of its due days
    private readonly Dictionary<(Guid Contract, DateOnly Due), int> taken = [];
    private readonly Dictionary<Guid, ContractRef> byId;

    public ContractIndex(IReadOnlyList<ContractRef> contracts)
    {
        this.contracts = contracts;
        byId = contracts.GroupBy(c => c.Id).ToDictionary(g => g.Key, g => g.First());
        ids = [.. byId.Keys];
        categories = byId.ToDictionary(c => c.Key, c => c.Value.CategoryId);
        foreach (var c in byId.Values)
            foreach (var day in c.Paid)
                Count(c, day, 1);
    }

    /// <summary>The category of an active contract (null: it has none, or it is not one of those the index knows).</summary>
    public Guid? CategoryOf(Guid contractId) => categories.GetValueOrDefault(contractId);

    public bool IsEmpty => contracts.Count == 0;

    /// <summary>Whether the contract is one of those the index matches against (an active one): a link to any other is history and is left as it is.</summary>
    public bool Has(Guid contractId) => ids.Contains(contractId);

    private static DateOnly Due(ContractRef c, DateOnly day) => ContractCycle.Nearest(c.Anchor, c.Cycle, c.Interval, day);

    private static int Away(ContractRef c, DateOnly day) => Math.Abs(Due(c, day).DayNumber - day.DayNumber);

    private static bool Near(ContractRef c, DateOnly day) => Away(c, day) <= ContractSchedule.Window(c.Cycle, c.Interval);

    // a difference below the one that counts as another price: such a payment belongs to the contract on any day
    private static bool NearlyExact(ContractRef c, decimal magnitude) => Math.Abs(magnitude - c.Amount) * 100m < c.Amount * PriceChanges.ThresholdPercent;

    private void Count(ContractRef c, DateOnly day, int by)
    {
        var slot = (c.Id, Due(c, day));
        taken[slot] = Math.Max(0, taken.GetValueOrDefault(slot) + by);
    }

    /// <summary>The contract of a booking, or null. <paramref name="amount"/> is signed; a booking of 0 is no payment.</summary>
    /// <param name="account">The booking's account: a contract whose usual account it is comes first.</param>
    /// <param name="current">The contract the booking is linked to now: it keeps it when nothing tells the candidates apart.</param>
    /// <param name="counts">False when the booking only asks (a category) or is no payment (ignored, ended): nothing is remembered.</param>
    public Guid? Match(string counterparty, decimal amount, string currency, DateOnly? day, Guid? account = null, Guid? current = null, bool counts = true)
    {
        if (contracts.Count == 0 || amount == 0) return null;
        var (direction, magnitude, key) = (amount > 0 ? "income" : "expense", Math.Abs(amount), Counterparty.ProviderKey(counterparty));
        if (key.Length == 0) return null;
        var candidates = contracts.Where(c => c.Currency == currency && c.Direction == direction && (c.EndsOn is not { } end || day is null || end >= day)
            && Counterparty.SameKey(c.ProviderKey, key) && Math.Abs(magnitude - c.Amount) <= c.Amount * ContractDetection.MaxVariation
            && (NearlyExact(c, magnitude) || day is { } on && Near(c, on))).DistinctBy(c => c.Id).ToList();   // a contract with aliases is listed once per key
        // what the booking holds now is free again while it is judged
        if (counts && day is { } held && current is { } now && byId.TryGetValue(now, out var mine)) Count(mine, held, -1);
        var picked = Pick(candidates, magnitude, day, account, current);
        if (counts && day is { } paid && picked is { } to) Count(byId[to], paid, 1);
        return picked;
    }

    private Guid? Pick(List<ContractRef> candidates, decimal magnitude, DateOnly? day, Guid? account, Guid? current)
    {
        if (candidates.Count <= 1) return candidates.Count == 1 ? candidates[0].Id : null;
        var nearest = candidates.Min(c => Math.Abs(magnitude - c.Amount));
        var best = candidates.Where(c => Math.Abs(magnitude - c.Amount) == nearest).ToList();
        if (best.Count == 1) return best[0].Id;
        // two different amounts as far from this one: nothing says which, and a link that is there stays
        if (best.Any(c => c.Amount != best[0].Amount)) return best.Any(c => c.Id == current) ? current : null;
        return Spread(best, day, account, current);
    }

    /// <summary>
    /// Contracts of the same amount: the one whose usual account it is, then the one due near the day, then the one that has no payment for that day yet (one each), then
    /// the one that ends (up to its end the provider is its), then the nearest due day, then the one it is linked to, then the older contract.
    /// </summary>
    private Guid Spread(List<ContractRef> same, DateOnly? day, Guid? account, Guid? current)
    {
        return same.OrderBy(c => account is not null && c.AccountId == account ? 0 : 1)
            .ThenBy(c => day is not { } d || Near(c, d) ? 0 : 1)
            .ThenBy(c => day is { } d ? taken.GetValueOrDefault((c.Id, Due(c, d))) : 0)
            .ThenBy(c => c.EndsOn is null ? 1 : 0)
            .ThenBy(c => day is { } d ? Away(c, d) : 0)
            .ThenBy(c => c.Id == current ? 0 : 1)
            .ThenBy(c => c.Id)
            .First().Id;
    }
}
