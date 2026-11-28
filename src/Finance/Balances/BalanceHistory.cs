using Finance.Bookings;

namespace Finance.Balances;

/// <summary>The balance at the end of a day, and whether every account in scope had a figure to give it (a missing figure is never 0, SCOPE money rules).</summary>
public sealed record DayEnd(DateOnly Day, decimal? Amount, bool Complete);

/// <summary>
/// The balance of accounts at the end of a day (ARCHITECTURE 4): from the nearest measured figure on or after the day it walks back through the
/// booked rows, and where no figure follows it walks forward from the latest one before. A measured figure of a past day is therefore what the days
/// before it are counted from, not the newest one: a correction in the past does not rewrite what the bank said later.
/// </summary>
public sealed class BalanceHistory(BalanceStore balances, BookingStore bookings)
{
    public async Task<IReadOnlyList<DayEnd>> DayEndsAsync(Guid userId, Guid[] accountIds, string currency, IReadOnlyList<DateOnly> days, CancellationToken ct = default)
    {
        var measured = (await balances.MeasuredAsync(userId, accountIds, currency, ct)).ToLookup(m => m.AccountId, m => (m.AsOf, m.Amount));
        var sums = (await bookings.DailySumsAsync(userId, accountIds, currency, ct)).ToLookup(s => s.AccountId, s => (s.Day, s.Sum));
        return [.. days.Select(day =>
        {
            var parts = accountIds.Select(id => At([.. measured[id]], [.. sums[id]], day)).ToArray();
            return new DayEnd(day, parts.Any(p => p is not null) ? parts.Sum(p => p ?? 0) : null, accountIds.Length > 0 && parts.All(p => p is not null));
        })];
    }

    /// <summary>The balance of one account at the end of <paramref name="day"/>, or null when it has no figure at all.</summary>
    public static decimal? At(IReadOnlyList<(DateOnly AsOf, decimal Amount)> measured, IReadOnlyList<(DateOnly Day, decimal Sum)> daily, DateOnly day)
    {
        var after = measured.Where(m => m.AsOf >= day).OrderBy(m => m.AsOf).Cast<(DateOnly AsOf, decimal Amount)?>().FirstOrDefault();
        if (after is { } next) return next.Amount - daily.Where(d => d.Day > day && d.Day <= next.AsOf).Sum(d => d.Sum);
        var before = measured.OrderByDescending(m => m.AsOf).Cast<(DateOnly AsOf, decimal Amount)?>().FirstOrDefault();
        return before is { } last ? last.Amount + daily.Where(d => d.Day > last.AsOf && d.Day <= day).Sum(d => d.Sum) : null;
    }
}
