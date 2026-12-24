namespace Finance.Contracts;

/// <summary>A change of price a contract's latest payment shows (ported from FullWorth's price changes, ARCHITECTURE 14.2).</summary>
public sealed record PriceChange(decimal NewAmount, decimal Percent, Guid EvidenceId, DateOnly DetectedOn);

public static class PriceChanges
{
    public const int LookbackDays = 180;
    public const decimal ThresholdPercent = 5m;

    /// <summary>How many payments before the newest one tell what an amount that varies usually is.</summary>
    public const int RangePayments = 6;

    /// <summary>
    /// The newest booked payment linked to the contract, when it is of the last 180 days (the magnitude, to the cent), against the contract's amount. <b>Twice the same</b> amount
    /// at the end that is not the contract's is a change at any size. One payment alone is a change when it differs by 5 % or more and lies outside the range of the six
    /// payments before it: an amount that swings is no new price. <paramref name="since"/> is the day from which a price the person set holds: a payment before it says
    /// nothing about that price.
    /// </summary>
    /// <param name="booked">At least the last <see cref="RangePayments"/> + 1 booked payments, however old.</param>
    public static PriceChange? Find(decimal contractAmount, IReadOnlyCollection<(Guid Id, DateOnly Day, decimal Amount)> booked, DateOnly today, DateOnly? since = null)
    {
        var newest = booked.Where(b => b.Day <= today).OrderByDescending(b => b.Day).ThenByDescending(b => b.Id).Take(RangePayments + 1).ToList();
        if (newest.Count == 0 || contractAmount <= 0) return null;
        var latest = newest[0];
        if (latest.Day < today.AddDays(-LookbackDays) || latest.Day < since) return null;
        var amount = Math.Abs(latest.Amount);
        if (amount == contractAmount) return null;
        var percent = (amount - contractAmount) / contractAmount * 100m;
        var twice = newest.Count > 1 && Math.Abs(newest[1].Amount) == amount && !(newest[1].Day < since);
        if (!twice)
        {
            var before = newest.Skip(1).Select(b => Math.Abs(b.Amount)).ToList();
            if (Math.Abs(percent) < ThresholdPercent || before.Count > 0 && amount >= before.Min() && amount <= before.Max()) return null;
        }
        return new PriceChange(amount, Math.Round(percent, 2, MidpointRounding.AwayFromZero), latest.Id, latest.Day);
    }
}
