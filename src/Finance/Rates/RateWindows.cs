namespace Finance.Rates;

/// <summary>
/// Which window of the ECB table to ask for next (ARCHITECTURE 15.2). The table stays contiguous: a window always <b>ends at the earliest stored day</b> (the first fill: at today), so the
/// table can never have a hole in the middle and "covered" is a question with one answer. Pure, so the planner is tested without a clock.
/// </summary>
public static class RateWindows
{
    /// <summary>A request holds at most this many days (it also keeps the provider's answer a daily table), and a tick at most <see cref="PerTick"/> requests.</summary>
    public const int WindowDays = 90, PerTick = 10, DailyOverlapDays = 14, Slack = 7;

    /// <summary>The first ECB fixing; nothing is asked for before it.</summary>
    public static readonly DateOnly Floor = new(1999, 1, 4);

    /// <summary>How far back the table must reach: 400 days, or the earliest day with a booking or a balance of anybody when that is earlier, never before the floor.</summary>
    public static DateOnly NeedFrom(DateOnly today, DateOnly? earliestData)
    {
        var need = today.AddDays(-400);
        if (earliestData is { } d && d < need) need = d;
        return need < Floor ? Floor : need;
    }

    /// <summary>
    /// The next window towards the past, or null when the table reaches back far enough: the earliest stored day is at most <see cref="Slack"/> days after the need (a window that
    /// starts on a weekend makes the earliest day a little later than asked, and without the slack every tick would ask again).
    /// </summary>
    public static (DateOnly From, DateOnly To)? Backfill(DateOnly? earliest, DateOnly needFrom, DateOnly today)
    {
        if (earliest is null) return (today.AddDays(1 - WindowDays), today);
        if (earliest.Value <= needFrom.AddDays(Slack)) return null;
        var to = earliest.Value;
        var from = to.AddDays(1 - WindowDays);
        return (from < needFrom ? needFrom : from, to);
    }

    /// <summary>The daily part: from the newest stored day minus 14 days to today, so a provider that was down for a while is caught up and a revised fixing is taken again.</summary>
    public static (DateOnly From, DateOnly To) Daily(DateOnly newest, DateOnly today) => (newest.AddDays(-DailyOverlapDays), today);
}
