using Finance.Budgets;

namespace Finance.Analysis;

/// <summary>
/// A period the analysis reads (ARCHITECTURE 16.1): <see cref="From"/> to <see cref="To"/> are the whole period, <see cref="Through"/> is the last day that counts (today, while the period has not
/// ended: <see cref="Partial"/>), and the previous period is the one it is compared with, cut to the <b>same number of days</b> when this one is partial, so a month in progress does not look like a collapse.
/// </summary>
public sealed record PeriodRange(string Kind, DateOnly From, DateOnly To, DateOnly Through, bool Partial, DateOnly? PreviousFrom, DateOnly? PreviousThrough)
{
    public int Days => Through.DayNumber - From.DayNumber + 1;
}

/// <summary>The periods of the analysis, pure: no clock and no database (the caller brings today and, for the pay cycle, the pay day).</summary>
public static class Periods
{
    public static readonly string[] Kinds = ["day", "week", "month", "quarter", "year", "last12", "custom", "pay_cycle", "all"];

    /// <summary>
    /// The period of <paramref name="kind"/> that holds <paramref name="at"/> (today when none). <c>custom</c> takes <paramref name="from"/> and <paramref name="to"/>, <c>all</c> starts at
    /// <paramref name="firstDay"/> and has no previous period, <c>pay_cycle</c> needs <paramref name="payDay"/>: without one it is null. A <c>custom</c> range that ends before it begins is null too.
    /// </summary>
    public static PeriodRange? Resolve(string kind, DateOnly? at, DateOnly today, DateOnly? from = null, DateOnly? to = null, int? payDay = null, DateOnly? firstDay = null)
    {
        var day = at ?? today;
        DateOnly start, end, previousStart, previousEnd;
        switch (kind)
        {
            case "day": (start, end) = (day, day); (previousStart, previousEnd) = (day.AddDays(-1), day.AddDays(-1)); break;
            case "week":
                start = day.AddDays(-(((int)day.DayOfWeek + 6) % 7));
                (end, previousStart, previousEnd) = (start.AddDays(6), start.AddDays(-7), start.AddDays(-1));
                break;
            case "month":
                start = new DateOnly(day.Year, day.Month, 1);
                (end, previousStart, previousEnd) = (start.AddMonths(1).AddDays(-1), start.AddMonths(-1), start.AddDays(-1));
                break;
            case "quarter":
                start = new DateOnly(day.Year, (day.Month - 1) / 3 * 3 + 1, 1);
                (end, previousStart, previousEnd) = (start.AddMonths(3).AddDays(-1), start.AddMonths(-3), start.AddDays(-1));
                break;
            case "year":
                start = new DateOnly(day.Year, 1, 1);
                (end, previousStart, previousEnd) = (new DateOnly(day.Year, 12, 31), start.AddYears(-1), start.AddDays(-1));
                break;
            case "last12":
                (start, end) = (today.AddYears(-1).AddDays(1), today);
                (previousStart, previousEnd) = (start.AddYears(-1), start.AddDays(-1));
                break;
            case "custom":
                if (from is not { } f || to is not { } t || t < f) return null;
                (start, end) = (f, t);
                (previousStart, previousEnd) = (start.AddDays(-(end.DayNumber - start.DayNumber + 1)), start.AddDays(-1));
                break;
            case "pay_cycle":
                if (payDay is not { } pay) return null;
                // January 2000 has 31 days: the anchor only carries the day of the month, which the cycle clamps to each month's length
                var cycle = BudgetCycle.Resolve("pay_cycle", new DateOnly(2000, 1, Math.Clamp(pay, 1, 31)), null);
                var current = cycle.Current(day);
                (start, end) = (current.Start, current.End);
                var previous = cycle.Current(start.AddDays(-1));
                (previousStart, previousEnd) = (previous.Start, previous.End);
                break;
            case "all":
                (start, end) = (firstDay ?? today, today);
                return new(kind, start, end, end, false, null, null);
            default: return null;
        }
        var through = end > today ? today : end;
        var partial = end > today;
        if (through < start) through = start;      // a period that lies in the future has no day yet: the first day, which holds nothing
        var days = through.DayNumber - start.DayNumber + 1;
        var previousThrough = partial && previousStart.AddDays(days - 1) < previousEnd ? previousStart.AddDays(days - 1) : previousEnd;
        return new(kind, start, end, through, partial, previousStart, previousThrough);
    }
}
