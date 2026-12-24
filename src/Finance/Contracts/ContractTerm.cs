namespace Finance.Contracts;

/// <summary>The term of a contract and its notice (ARCHITECTURE 14.2): the deadline is derived, never stored.</summary>
public static class ContractTerm
{
    /// <summary>The page warns this many days before a deadline (a mark, not a notice: push comes in milestone 7).</summary>
    public const int WarnDays = 60;

    /// <summary>
    /// The day by which a cancellation must be sent: the next end of a term that is not before <paramref name="today"/>, minus the notice. The first end is the
    /// minimum term's; with <paramref name="autoRenews"/> each following cycle is one more, and a term whose deadline has passed, the first one too, is skipped for
    /// the next one (a deadline of the past is of no use). No notice or no term end means no deadline. A confirmed cancellation has none.
    /// </summary>
    public static DateOnly? NextCancelBy(DateOnly? minTermEndsOn, int? noticeValue, string? noticeUnit, bool autoRenews, string cycle, int interval, DateOnly today, string cancelState = "none")
    {
        if (cancelState == "confirmed" || noticeValue is not { } value || noticeUnit is null || minTermEndsOn is not { } first) return null;
        var (end, n) = (first, 0);
        if (end < today)
        {
            if (!autoRenews) return null;
            n = ContractCycle.IndexOnOrAfter(first, cycle, interval, today);
            end = ContractCycle.Occurrence(first, cycle, interval, n);
        }
        while (autoRenews && Minus(end, value, noticeUnit) < today) end = ContractCycle.Occurrence(first, cycle, interval, ++n);
        return Minus(end, value, noticeUnit);
    }

    public static DateOnly Minus(DateOnly end, int value, string unit) => unit switch { "weeks" => end.AddDays(-7 * value), "months" => end.AddMonths(-value), _ => end.AddDays(-value) };

    public static DateOnly Plus(DateOnly day, int value, string unit) => unit switch { "weeks" => day.AddDays(7 * value), "months" => day.AddMonths(value), _ => day.AddDays(value) };

    /// <summary>
    /// The last day of a contract that is cancelled, when the person names none. It counts from the day the notice was sent (<paramref name="cancelledOn"/>), never from a
    /// day after <paramref name="today"/>: the end of the term that was running then and could still be left in time; a contract without a minimum term ends the day before
    /// the first day it is due after that day plus the notice; without a notice it ends before the next day it is due, because what is paid is paid. A proposal, never
    /// more: the person can name another day.
    /// </summary>
    public static DateOnly SuggestedEnd(DateOnly? minTermEndsOn, int? noticeValue, string? noticeUnit, bool autoRenews, string cycle, int interval, DateOnly anchor, DateOnly cancelledOn, DateOnly today)
    {
        var from = cancelledOn < today ? cancelledOn : today;
        if (minTermEndsOn is { } first && (first >= from || autoRenews))
        {
            var (value, unit) = (noticeValue ?? 0, noticeUnit ?? "days");
            var n = first >= from ? 0 : ContractCycle.IndexOnOrAfter(first, cycle, interval, from);
            var end = ContractCycle.Occurrence(first, cycle, interval, n);
            // a notice that came too late for this term ends the next one, when there is a next one
            while (autoRenews && Minus(end, value, unit) < from) end = ContractCycle.Occurrence(first, cycle, interval, ++n);
            return end;
        }
        // the first day the contract is due on or after a day; a contract whose anchor is still to come has not begun, so nothing is due before it
        DateOnly Due(DateOnly day) => ContractCycle.Occurrence(anchor, cycle, interval, ContractCycle.IndexOnOrAfter(anchor, cycle, interval, day > anchor || anchor <= today ? day : anchor));
        if (minTermEndsOn is null && noticeValue is { } notice && noticeUnit is not null) return Due(Plus(from, notice, noticeUnit).AddDays(1)).AddDays(-1);
        var next = Due(from);
        return next > from ? next.AddDays(-1) : from;
    }
}
