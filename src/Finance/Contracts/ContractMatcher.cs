using Finance.Bookings;

namespace Finance.Contracts;

/// <summary>An active contract as the matcher needs it. <see cref="ProviderKey"/> is <see cref="Counterparty.ProviderKey"/> of its match text; a contract with aliases ("Gehört zu") has one ref per key.</summary>
public sealed record ContractRef(Guid Id, string ProviderKey, string Direction, string Currency, decimal Amount, DateOnly? EndsOn, Guid? CategoryId = null);

/// <summary>
/// Which contract a booking is a payment of (ARCHITECTURE 14.2): the active contracts of the same currency and direction whose provider matches and whose end is not
/// before the booking's day, with an amount within 35 % of the contract's. One candidate is the contract; several (two phone lines of one provider): the one that
/// equals the amount to the cent if exactly one does, else the nearest if it is strictly nearer than every other, else none. Pure; the writer and the assigner hold
/// one index per page of rows.
/// </summary>
public sealed class ContractIndex(IReadOnlyList<ContractRef> contracts)
{
    public static readonly ContractIndex Empty = new([]);

    private readonly HashSet<Guid> ids = [.. contracts.Select(c => c.Id)];
    private readonly Dictionary<Guid, Guid?> categories = contracts.GroupBy(c => c.Id).ToDictionary(g => g.Key, g => g.First().CategoryId);

    /// <summary>The category of an active contract (null: it has none, or it is not one of those the index knows).</summary>
    public Guid? CategoryOf(Guid contractId) => categories.GetValueOrDefault(contractId);

    public bool IsEmpty => contracts.Count == 0;

    /// <summary>Whether the contract is one of those the index matches against (an active one): a link to any other is history and is left as it is.</summary>
    public bool Has(Guid contractId) => ids.Contains(contractId);

    /// <summary>The contract of a booking, or null. <paramref name="amount"/> is signed; a booking of 0 is no payment.</summary>
    public Guid? Match(string counterparty, decimal amount, string currency, DateOnly? day)
    {
        if (contracts.Count == 0 || amount == 0) return null;
        var (direction, magnitude, key) = (amount > 0 ? "income" : "expense", Math.Abs(amount), Counterparty.ProviderKey(counterparty));
        if (key.Length == 0) return null;
        var candidates = contracts.Where(c => c.Currency == currency && c.Direction == direction && (c.EndsOn is not { } end || day is null || end >= day)
            && Counterparty.SameKey(c.ProviderKey, key) && Math.Abs(magnitude - c.Amount) <= c.Amount * ContractDetection.MaxVariation).DistinctBy(c => c.Id).ToList();   // a contract with aliases is listed once per key
        if (candidates.Count <= 1) return candidates.Count == 1 ? candidates[0].Id : null;
        var exact = candidates.Where(c => c.Amount == magnitude).ToList();
        if (exact.Count == 1) return exact[0].Id;
        var byDistance = candidates.Select(c => (c.Id, Distance: Math.Abs(magnitude - c.Amount))).OrderBy(c => c.Distance).ToList();
        return byDistance[0].Distance < byDistance[1].Distance ? byDistance[0].Id : null;
    }
}
