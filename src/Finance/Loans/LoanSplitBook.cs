namespace Finance.Loans;

/// <summary>
/// The splits of all loans of one person that have a plan and a contract (ARCHITECTURE 15.12), by contract: what the analysis and Start ask for each loan payment they sum. Pure once made; <see cref="LoanStore.SplitBookAsync"/> makes it.
/// <see cref="Contracts"/> are the contracts whose bookings are loan payments, so a read of the rows can limit itself to them.
/// </summary>
public sealed class LoanSplitBook(IReadOnlyDictionary<Guid, LoanSplit> byContract)
{
    public static readonly LoanSplitBook Empty = new(new Dictionary<Guid, LoanSplit>());

    public bool Any => byContract.Count > 0;

    public Guid[] Contracts => [.. byContract.Keys];

    /// <summary>The split of a payment of <paramref name="amount"/> on <paramref name="day"/> for a booking of <paramref name="contractId"/>; null when that contract is no loan's or the payment has no split.</summary>
    public PaymentSplit? Of(Guid? contractId, DateOnly day, decimal amount) => contractId is { } id && byContract.TryGetValue(id, out var split) ? split.Of(day, amount) : null;
}
