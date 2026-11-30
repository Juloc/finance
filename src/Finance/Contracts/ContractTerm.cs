namespace Finance.Contracts;

/// <summary>The term of a contract and its notice (ARCHITECTURE 14.2): the deadline is derived, never stored.</summary>
public static class ContractTerm
{
    /// <summary>The page warns this many days before a deadline (a mark, not a notice: push comes in milestone 7).</summary>
    public const int WarnDays = 60;

    /// <summary>
    /// The day by which a cancellation must be sent: the next end of a term that is not before <paramref name="today"/>, minus the notice. The first end is the
    /// minimum term's; with <paramref name="autoRenews"/> each following cycle is one more, and a term whose deadline has passed is skipped for the next one (a
    /// deadline of the past is of no use). No notice or no term end means no deadline. A confirmed cancellation has none.
    /// </summary>
    public static DateOnly? NextCancelBy(DateOnly? minTermEndsOn, int? noticeValue, string? noticeUnit, bool autoRenews, string cycle, int interval, DateOnly today, string cancelState = "none")
    {
        if (cancelState == "confirmed" || noticeValue is not { } value || noticeUnit is null || minTermEndsOn is not { } first) return null;
        var end = first;
        if (end < today)
        {
            if (!autoRenews) return null;
            var n = ContractCycle.IndexOnOrAfter(first, cycle, interval, today);
            end = ContractCycle.Occurrence(first, cycle, interval, n);
            while (Minus(end, value, noticeUnit) < today) end = ContractCycle.Occurrence(first, cycle, interval, ++n);
        }
        return Minus(end, value, noticeUnit);
    }

    public static DateOnly Minus(DateOnly end, int value, string unit) => unit switch { "weeks" => end.AddDays(-7 * value), "months" => end.AddMonths(-value), _ => end.AddDays(-value) };
}
