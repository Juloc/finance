namespace Finance.Contracts;

/// <summary>
/// The days of a contract (ARCHITECTURE 14.2): <c>anchor + n × (interval cycles)</c>, each counted <b>from the anchor</b>, so month ends do not drift (31 January,
/// 28 February, 31 March). FullWorth stepped from the previous day instead (31 Jan, 28 Feb, 28 Mar); that is the one deliberate change to the ported function.
/// </summary>
public static class ContractCycle
{
    public static readonly string[] Cycles = ["weekly", "monthly", "quarterly", "yearly"];

    /// <summary>The n-th day of the contract; n may be negative (the anchor is "a day a payment was or will be made", not the first).</summary>
    public static DateOnly Occurrence(DateOnly anchor, string cycle, int interval, int n)
    {
        interval = Math.Max(1, interval);
        return cycle switch
        {
            "weekly" => anchor.AddDays(7 * interval * n),
            "quarterly" => anchor.AddMonths(3 * interval * n),
            "yearly" => anchor.AddYears(interval * n),
            _ => anchor.AddMonths(interval * n),
        };
    }

    /// <summary>Payments a year: weekly 52 / interval, monthly 12 / interval, quarterly 4 / interval, yearly 1 / interval (ported).</summary>
    public static decimal PeriodsPerYear(string cycle, int interval)
    {
        interval = Math.Max(1, interval);
        return cycle switch { "weekly" => 52m, "quarterly" => 4m, "yearly" => 1m, _ => 12m } / interval;
    }

    /// <summary>Whether it is paid less often than once a month: such a payment is easily forgotten.</summary>
    public static bool Rare(string cycle, int interval) => PeriodsPerYear(cycle, interval) < 12m;

    /// <summary>The cost of one payment per month, derived and never stored: rounded to the minor unit, half away from zero.</summary>
    public static decimal PerMonth(decimal amount, string cycle, int interval, int digits = 2) => Math.Round(amount * PeriodsPerYear(cycle, interval) / 12m, digits, MidpointRounding.AwayFromZero);

    public static decimal PerYear(decimal amount, string cycle, int interval, int digits = 2) => Math.Round(amount * PeriodsPerYear(cycle, interval), digits, MidpointRounding.AwayFromZero);

    /// <summary>The index of the first day on or after <paramref name="day"/>.</summary>
    public static int IndexOnOrAfter(DateOnly anchor, string cycle, int interval, DateOnly day)
    {
        interval = Math.Max(1, interval);
        var step = cycle switch { "weekly" => 7.0, "quarterly" => 91.3125, "yearly" => 365.25, _ => 30.4375 } * interval;
        var n = (int)Math.Floor((day.DayNumber - anchor.DayNumber) / step) - 2;
        while (Occurrence(anchor, cycle, interval, n) < day) n++;
        return n;
    }

    /// <summary>The day of the contract nearest to <paramref name="day"/> (of two as near the later one).</summary>
    public static DateOnly Nearest(DateOnly anchor, string cycle, int interval, DateOnly day)
    {
        var n = IndexOnOrAfter(anchor, cycle, interval, day);
        var (before, after) = (Occurrence(anchor, cycle, interval, n - 1), Occurrence(anchor, cycle, interval, n));
        return day.DayNumber - before.DayNumber < after.DayNumber - day.DayNumber ? before : after;
    }

    /// <summary>The days from <paramref name="from"/> to <paramref name="to"/>, both included, oldest first, with their index.</summary>
    public static IEnumerable<(int N, DateOnly Day)> Between(DateOnly anchor, string cycle, int interval, DateOnly from, DateOnly to)
    {
        for (var n = IndexOnOrAfter(anchor, cycle, interval, from); ; n++)
        {
            var day = Occurrence(anchor, cycle, interval, n);
            if (day > to) yield break;
            yield return (n, day);
        }
    }
}
