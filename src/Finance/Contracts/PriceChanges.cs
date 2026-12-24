namespace Finance.Contracts;

/// <summary>A change of price a contract's latest payment shows (ported from FullWorth's price changes, ARCHITECTURE 14.2).</summary>
public sealed record PriceChange(decimal NewAmount, decimal Percent, Guid EvidenceId, DateOnly DetectedOn);

public static class PriceChanges
{
    public const int LookbackDays = 180;
    public const decimal ThresholdPercent = 5m;

    /// <summary>
    /// Among the booked payments of the last 180 days linked to the contract, the newest one's amount (the magnitude, to the cent) against the contract's: a
    /// difference of 5 % or more is a change. Null when they agree, or when there is no payment in the window. <paramref name="since"/> is the day from which a price the
    /// person set holds: a payment before it says nothing about that price.
    /// </summary>
    public static PriceChange? Find(decimal contractAmount, IReadOnlyCollection<(Guid Id, DateOnly Day, decimal Amount)> booked, DateOnly today, DateOnly? since = null)
    {
        var newest = booked.Where(b => b.Day >= today.AddDays(-LookbackDays) && b.Day <= today && !(b.Day < since)).OrderByDescending(b => b.Day).ThenByDescending(b => b.Id).Cast<(Guid Id, DateOnly Day, decimal Amount)?>().FirstOrDefault();
        if (newest is not { } latest || contractAmount <= 0) return null;
        var amount = Math.Abs(latest.Amount);
        var percent = (amount - contractAmount) / contractAmount * 100m;
        return Math.Abs(percent) >= ThresholdPercent ? new PriceChange(amount, Math.Round(percent, 2, MidpointRounding.AwayFromZero), latest.Id, latest.Day) : null;
    }
}
