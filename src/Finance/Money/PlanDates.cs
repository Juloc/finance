using Base.Core;

namespace Finance;

/// <summary>
/// The days a contract or a budget may name (ARCHITECTURE 14.11): from 2000-01-01 to ten years after today. A cycle is counted from its anchor and a carry from its start, so a
/// date of the year 1 or 9999 would be thousands of periods of work (or an overflow of the calendar) for one request; no real contract or budget lies outside this window.
/// </summary>
public static class PlanDates
{
    public static readonly DateOnly Earliest = new(2000, 1, 1);
    public const int Years = 10;
    public const string DateRange = "plan.date_range";

    public static DateOnly Latest(DateOnly today) => today.AddYears(Years);

    /// <summary>
    /// A day that is a fact the person states (a trade, a price, a valuation, the start of a history): not before 2000-01-01 (the floor of the plan window, and no rate or price source reaches further back) and not after
    /// today. A future day is <c>balance.future</c>, a day before the floor <see cref="DateRange"/>; a request for a history from the year 1 would otherwise be centuries of days of work.
    /// </summary>
    public static void CheckPast(Validator v, string field, DateOnly? day, DateOnly today)
    {
        if (day is not { } d) return;
        if (d > today) v.Fail(field, "balance.future");
        else if (d < Earliest) v.Fail(field, DateRange);
    }

    /// <summary>Records <see cref="DateRange"/> for <paramref name="field"/> when the day is set and outside the window.</summary>
    public static void Check(Validator v, string field, DateOnly? day, DateOnly today)
    {
        if (day is { } d && (d < Earliest || d > Latest(today))) v.Fail(field, DateRange);
    }
}
