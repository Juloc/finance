namespace Finance.Loans;

/// <summary>What one loan payment is made of: the interest (a cost) and the principal (the debt lowered, which is saving, not spending). Both are positive, and they add up to the payment.</summary>
public sealed record PaymentSplit(decimal Interest, decimal Principal);

/// <summary>
/// The split of a loan payment into interest and principal (ARCHITECTURE 15.12, pure, never stored). The plan is the one <see cref="LoanTimeline"/> rolls from the newest stated figure on or before the booking's day (a newer figure
/// re-bases it), and the payment of the plan that lies nearest to the booking's day gives the interest (within half a period, else the booking is no payment of the plan). <b>Interest is never above the amount paid and
/// principal is the rest, never negative</b>: a payment that is less than the plan's interest is all interest, a larger one (a special repayment) is the plan's interest and the rest principal.
/// No figure yet on that day, no plan, a plan that cannot run from the figure, or an outgoing amount of 0 or less: no split (null).
/// </summary>
public sealed class LoanSplit(IEnumerable<LoanFigure> figures, LoanPlan? plan, int digits = 2)
{
    private readonly LoanTimeline _timeline = new(figures, plan, digits);
    private readonly int _digits = digits;

    /// <summary>The split of a payment of <paramref name="amount"/> (its magnitude; the sign is ignored) booked on <paramref name="day"/>, or null.</summary>
    public PaymentSplit? Of(DateOnly day, decimal amount)
    {
        var paid = Math.Abs(amount);
        if (paid == 0 || plan is null || _timeline.FigureAt(day) is not { } figure || _timeline.ScheduleFrom(figure) is not { } schedule || schedule.Rows.Count == 0) return null;
        var near = schedule.Rows.MinBy(r => (Math.Abs(r.Day.DayNumber - day.DayNumber), r.Day))!;
        var reach = Math.Max(1, plan.Interval) * (plan.Cycle switch { "weekly" => 7.0, "quarterly" => 91.3125, "yearly" => 365.25, _ => 30.4375 }) / 2;
        if (Math.Abs(near.Day.DayNumber - day.DayNumber) > reach) return null;
        var interest = Math.Min(near.Interest, paid);
        return new(Math.Round(interest, _digits, MidpointRounding.AwayFromZero), Math.Max(0m, Math.Round(paid - interest, _digits, MidpointRounding.AwayFromZero)));
    }
}
