namespace Finance.Balances;

/// <summary>
/// The balance of accounts at the end of a day (ARCHITECTURE 4): from the nearest measured figure on or after the day it walks back through the
/// booked rows, and where no figure follows it walks forward from the latest one before. A measured figure of a past day is therefore what the days
/// before it are counted from, not the newest one: a correction in the past does not rewrite what the bank said later.
/// </summary>
public static class BalanceHistory
{
    /// <summary>The balance of one account at the end of <paramref name="day"/>, or null when it has no figure at all.</summary>
    public static decimal? At(IReadOnlyList<(DateOnly AsOf, decimal Amount)> measured, IReadOnlyList<(DateOnly Day, decimal Sum)> daily, DateOnly day)
    {
        var after = measured.Where(m => m.AsOf >= day).OrderBy(m => m.AsOf).Cast<(DateOnly AsOf, decimal Amount)?>().FirstOrDefault();
        if (after is { } next) return next.Amount - daily.Where(d => d.Day > day && d.Day <= next.AsOf).Sum(d => d.Sum);
        var before = measured.OrderByDescending(m => m.AsOf).Cast<(DateOnly AsOf, decimal Amount)?>().FirstOrDefault();
        return before is { } last ? last.Amount + daily.Where(d => d.Day > last.AsOf && d.Day <= day).Sum(d => d.Sum) : null;
    }
}
