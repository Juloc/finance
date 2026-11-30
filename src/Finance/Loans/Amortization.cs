using Base.Core;
using Finance.Contracts;

namespace Finance.Loans;

/// <summary>The repayment plan of a loan: a nominal rate a year, the payment, how often, and the day of the first payment (ARCHITECTURE 15.5).</summary>
public sealed record LoanPlan(decimal Rate, decimal Payment, string Cycle, int Interval, DateOnly FirstPaymentOn);

public sealed record ScheduleRow(int Number, DateOnly Day, decimal Payment, decimal Interest, decimal Principal, decimal Remaining);

public sealed record Schedule(IReadOnlyList<ScheduleRow> Rows, DateOnly? PayoffOn, decimal TotalInterest);

/// <summary>
/// The schedule of a loan from a stated remaining debt (ARCHITECTURE 15.5, ported from FullWorth's <c>AmortizationCalculator</c>): every payment after the day of the figure pays the
/// interest of the period on the balance (a nominal rate divided by the periods of a year, rounded to the minor unit, half away from zero) and the rest of the payment reduces the debt;
/// the last payment is the balance plus its interest. <b>The days are the first payment day plus n cycles counted from it</b> (<see cref="ContractCycle.Occurrence"/>), not stepped from
/// the previous day, which drifts at a month end (31 January, 28 February, 31 March). A payment that does not cover one period's interest is refused, as is a schedule past
/// <see cref="MaxPeriods"/>.
/// </summary>
public static class Amortization
{
    public const int MaxPeriods = 10_000;

    public static Result<Schedule> Build(decimal balance, DateOnly after, LoanPlan plan, int digits = 2)
    {
        var rows = new List<ScheduleRow>();
        var (remaining, totalInterest) = (balance, 0m);
        var perYear = ContractCycle.PeriodsPerYear(plan.Cycle, plan.Interval);
        // the first payment after the day of the figure; none is due before the first payment day of the plan
        var n = Math.Max(0, ContractCycle.IndexOnOrAfter(plan.FirstPaymentOn, plan.Cycle, plan.Interval, after.AddDays(1)));
        while (remaining > 0)
        {
            if (rows.Count >= MaxPeriods) return Error.Invalid("loan.schedule_too_long", "The schedule would have more than 10 000 payments.");
            var interest = Math.Round(remaining * plan.Rate / 100m / perYear, digits, MidpointRounding.AwayFromZero);
            if (plan.Payment <= interest) return Error.Invalid("loan.payment_too_low", "The payment does not cover the interest of one period.");
            var payment = Math.Min(plan.Payment, remaining + interest);
            var principal = payment - interest;
            remaining -= principal;
            totalInterest += interest;
            rows.Add(new(rows.Count + 1, ContractCycle.Occurrence(plan.FirstPaymentOn, plan.Cycle, plan.Interval, n++), payment, interest, principal, remaining));
        }
        return new Schedule(rows, rows.Count == 0 ? null : rows[^1].Day, totalInterest);
    }
}

/// <summary>A remaining debt as stated on a day: a measurement, never changed (ARCHITECTURE 15.1).</summary>
public sealed record LoanFigure(DateOnly AsOf, decimal Amount);

/// <summary>
/// The debt of a loan on a day (ARCHITECTURE 15.5, pure): <b>the newest stated figure on or before the day, rolled forward by the plan</b> to that day (the payments dated after the figure's day and
/// up to the day), and without a plan the figure as it stands. A day before the first figure has no debt: null (not zero, and not counted), like an asset before its first value. The plan is a model
/// and a figure is a measurement: a new figure (after a special repayment, a rate change, a fee) re-bases the schedule.
/// </summary>
public sealed class LoanTimeline(IEnumerable<LoanFigure> figures, LoanPlan? plan, int digits = 2)
{
    private readonly LoanFigure[] _figures = [.. figures.OrderBy(f => f.AsOf)];
    private readonly Dictionary<DateOnly, Schedule?> _schedules = [];

    /// <summary>The schedule rolled from a figure; null when the plan cannot be run from it (the figure then stands as it is).</summary>
    public Schedule? ScheduleFrom(LoanFigure figure)
    {
        if (plan is null) return null;
        if (!_schedules.TryGetValue(figure.AsOf, out var schedule)) _schedules[figure.AsOf] = schedule = Amortization.Build(figure.Amount, figure.AsOf, plan, digits) is { Ok: true } built ? built.Value : null;
        return schedule;
    }

    public LoanFigure? FigureAt(DateOnly day) => _figures.LastOrDefault(f => f.AsOf <= day);

    /// <summary>The debt on a day and whether it was rolled by the plan.</summary>
    public (decimal Amount, bool Planned)? At(DateOnly day)
    {
        if (FigureAt(day) is not { } figure) return null;
        if (ScheduleFrom(figure) is not { } schedule) return (figure.Amount, false);
        var paid = schedule.Rows.LastOrDefault(r => r.Day <= day);
        return paid is null ? (figure.Amount, false) : (paid.Remaining, true);
    }
}
