namespace Finance.Overview;

/// <summary>One bar of the chart of months.</summary>
public readonly record struct MonthBar(DateOnly Month, decimal Sum);

/// <summary>A figure against another, as a percent (null when the other is nothing to compare with): <see cref="Percent"/> is of the amounts without their sign, so "more" is always more money moved.</summary>
public readonly record struct Against(decimal Reference, decimal? Percent);

/// <summary>The figures of an overview, pure: the total, the count, the average per month, the bars and the comparison. Money stays decimal; a double is only made where a chart draws.</summary>
public sealed class OverviewMath
{
    private readonly SortedDictionary<DateOnly, (decimal Sum, long Count)> _months = [];

    public OverviewMath(IEnumerable<OverviewMonth> months, string currency)
    {
        Currency = currency;
        foreach (var m in months.Where(m => m.Currency == currency)) _months[m.Month] = _months.TryGetValue(m.Month, out var have) ? (have.Sum + m.Sum, have.Count + m.Count) : (m.Sum, m.Count);
    }

    /// <summary>The currency the figures of an overview are in: the one most rows are in (sums are never added across currencies).</summary>
    public static string MainCurrency(OverviewView view) => view.Months.GroupBy(m => m.Currency).OrderByDescending(g => g.Sum(m => m.Count)).ThenBy(g => g.Key).Select(g => g.Key).FirstOrDefault() ?? view.Rows.FirstOrDefault()?.Currency ?? "EUR";

    public string Currency { get; }
    public decimal Total => _months.Values.Sum(x => x.Sum);
    public long Count => _months.Values.Sum(x => x.Count);
    public bool Any => _months.Count > 0;

    public static DateOnly MonthOf(DateOnly day) => new(day.Year, day.Month, 1);

    /// <summary>The number of months from the first with a booking to <paramref name="today"/>'s month (or the last booking's, when that is later): at least one.</summary>
    public int Span(DateOnly today)
    {
        if (_months.Count == 0) return 1;
        var last = _months.Keys.Last() > MonthOf(today) ? _months.Keys.Last() : MonthOf(today);
        var first = _months.Keys.First();
        return Math.Max(1, (last.Year - first.Year) * 12 + last.Month - first.Month + 1);
    }

    public decimal AveragePerMonth(DateOnly today) => Total / Span(today);

    /// <summary>The sum and the number of the bookings of <paramref name="today"/>'s year.</summary>
    public (decimal Sum, long Count) Year(DateOnly today)
    {
        var year = _months.Where(m => m.Key.Year == today.Year).Select(m => m.Value).ToList();
        return (year.Sum(x => x.Sum), year.Sum(x => x.Count));
    }

    public decimal In(DateOnly month) => _months.TryGetValue(MonthOf(month), out var x) ? x.Sum : 0m;

    /// <summary>The bars: the last twelve months up to <paramref name="today"/>'s, or with <paramref name="all"/> every month from the first booking's (a month without a booking is a bar of nothing).</summary>
    public List<MonthBar> Bars(DateOnly today, bool all)
    {
        var end = MonthOf(today);
        if (_months.Count > 0 && _months.Keys.Last() > end) end = _months.Keys.Last();
        var start = all && _months.Count > 0 ? _months.Keys.First() : end.AddMonths(-11);
        var bars = new List<MonthBar>();
        for (var m = start; m <= end; m = m.AddMonths(1)) bars.Add(new MonthBar(m, In(m)));
        return bars;
    }

    public static Against Compare(decimal now, decimal reference) =>
        new(reference, reference == 0 ? null : decimal.Round((Math.Abs(now) - Math.Abs(reference)) / Math.Abs(reference) * 100m, 0, MidpointRounding.AwayFromZero));

    /// <summary>This month against the average per month, and against the same month a year before.</summary>
    public (Against Average, Against LastYear) Comparison(DateOnly today) =>
        (Compare(In(today), AveragePerMonth(today)), Compare(In(today), In(MonthOf(today).AddYears(-1))));
}
