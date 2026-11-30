namespace Finance.Budgets;

/// <summary>
/// The signed sums of a budget's counted rows per day, with running totals over the sorted days, so the sum over any range of days is two binary searches: a budget of one-day
/// periods over twenty years asks for thousands of ranges, and a scan of every day for each was periods × days (ARCHITECTURE 14.11).
/// </summary>
public sealed class DayTotals
{
    private readonly DateOnly[] days;
    private readonly decimal[] running;   // running[i] = the sum of days[0..i)

    public DayTotals(Dictionary<DateOnly, decimal> sums)
    {
        days = [.. sums.Keys.Order()];
        running = new decimal[days.Length + 1];
        for (var i = 0; i < days.Length; i++) running[i + 1] = running[i] + sums[days[i]];
    }

    /// <summary>The sum of the days from <paramref name="from"/> to <paramref name="to"/>, both included; 0 when the range is empty.</summary>
    public decimal Sum(DateOnly from, DateOnly to)
    {
        if (to < from) return 0m;
        var low = Index(from);
        var high = Index(to.AddDays(1));
        return running[high] - running[low];
    }

    /// <summary>How many days are before <paramref name="day"/>.</summary>
    private int Index(DateOnly day)
    {
        var at = Array.BinarySearch(days, day);
        return at >= 0 ? at : ~at;
    }
}
