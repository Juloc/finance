namespace Finance.Transfers;

/// <summary>A salary as a plan follows it: the day it comes (really booked, else expected) and what comes.</summary>
public sealed record SalaryDay(DateOnly Day, decimal Amount);

/// <summary>One run of a plan: its day, and for a run after a salary the salary it follows.</summary>
public sealed record TransferDay(DateOnly Day, decimal? Salary = null);

/// <summary>When a planned transfer runs and how much each target gets (ARCHITECTURE 14.17). Pure: no clock, no database.</summary>
public static class TransferPlanMath
{
    /// <summary>Why a part has no amount: nothing is known of the account the money comes from.</summary>
    public const string NoBalance = "no_balance";

    /// <summary>The runs from <paramref name="from"/> to <paramref name="to"/> (both counted), by their day. A paused plan has none.</summary>
    public static List<TransferDay> Days(TransferPlan p, IEnumerable<SalaryDay> salaries, DateOnly from, DateOnly to)
    {
        var days = new List<TransferDay>();
        if (!p.Active) return days;
        if (p.StartsOn > from) from = p.StartsOn;
        if (p.EndsOn is { } end && end < to) to = end;
        if (from > to) return days;
        switch (p.Kind)
        {
            case TransferPlan.AfterIncome:
                // two salaries of one day are one run
                days.AddRange(salaries.GroupBy(s => s.Day).Select(g => new TransferDay(g.Key.AddDays(p.DelayDays), g.Sum(s => s.Amount))).Where(d => d.Day >= from && d.Day <= to).OrderBy(d => d.Day));
                break;
            case TransferPlan.Once:
                if (p.OnceOn is { } once && once >= from && once <= to) days.Add(new(once));
                break;
            case TransferPlan.Weekly:
                // 1 is Monday, 7 is Sunday
                var first = from.AddDays((p.Weekday!.Value % 7 - (int)from.DayOfWeek + 7) % 7);
                for (var d = first; d <= to; d = d.AddDays(7)) days.Add(new(d));
                break;
            default:
                // the 31st of a shorter month is its last day
                for (var month = new DateOnly(from.Year, from.Month, 1); month <= to; month = month.AddMonths(1))
                {
                    var d = month.AddDays(Math.Min(p.DayOfMonth!.Value, DateTime.DaysInMonth(month.Year, month.Month)) - 1);
                    if (d >= from && d <= to) days.Add(new(d));
                }
                break;
        }
        return days;
    }

    /// <summary>
    /// The amount of each part, in the order of the parts. <paramref name="whole"/> is the salary (<paramref name="salary"/>), else the expected balance of the account that day; null when it is not known.
    /// After a salary a percentage is of the salary; else it is of the balance less what stays. The rest is what is left after what stays and the other parts, never below 0, and takes the rounding.
    /// </summary>
    public static decimal?[] Amounts(IReadOnlyList<TransferPart> parts, decimal keep, decimal? whole, bool salary)
    {
        var result = new decimal?[parts.Count];
        var taken = 0m;
        for (var i = 0; i < parts.Count; i++)
        {
            var p = parts[i];
            if (p.Kind == TransferPart.Fixed) result[i] = p.Amount;
            else if (p.Kind == TransferPart.Share && whole is { } w) result[i] = Cent(Math.Max(0, salary ? w : w - keep) * p.Percent!.Value / 100);
            else continue;
            taken += result[i]!.Value;
        }
        for (var i = 0; i < parts.Count; i++)
            if (parts[i].Kind == TransferPart.Rest && whole is { } w) result[i] = Math.Max(0, Cent(w - keep - taken));
        return result;
    }

    private static decimal Cent(decimal v) => decimal.Round(v, 2, MidpointRounding.AwayFromZero);
}
