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

/// <summary>When a loan began (null: nobody knows) and the amount it began with (null: not entered): what lets a day before the first figure have a debt.</summary>
public sealed record LoanStart(DateOnly? Day, decimal? Original = null);

/// <summary>The day a loan began and where it comes from: <c>entered</c>, <c>asset</c> (the purchase of the thing it paid for), <c>figure</c> (the first figure was the start) or <c>payment</c> (the first payment day); no day: unknown.</summary>
public sealed record LoanBegan(DateOnly? Day, string? From)
{
    public const string Entered = "entered", Asset = "asset", Figure = "figure", Payment = "payment";

    /// <summary>The first that applies; a purchase later than the first payment or the first figure is not the beginning of this loan.</summary>
    public static LoanBegan Of(DateOnly? startedOn, IEnumerable<DateOnly> purchases, DateOnly? firstFigure, DateOnly? firstPayment)
    {
        if (startedOn is { } entered) return new(entered, Entered);
        var bought = purchases.Where(d => !(d > firstPayment) && !(d > firstFigure)).Order().Select(d => (DateOnly?)d).FirstOrDefault();
        if (bought is not null) return new(bought, Asset);
        if (firstFigure <= firstPayment) return new(firstFigure, Figure);
        return firstPayment is { } paid ? new(paid, Payment) : new(null, null);
    }
}

/// <summary>
/// The debt of a loan on a day (ARCHITECTURE 15.5, pure): <b>the newest stated figure on or before the day, rolled forward by the plan</b> to that day (the payments dated after the figure's day and
/// up to the day), and without a plan the figure as it stands. A day before the first figure has a debt only when a <see cref="LoanStart"/> is given (the net worth and the loan's page; what splits a
/// payment gives none): from the beginning on, the plan run backwards from the first figure, never above the original amount; level before the first payment day and without a plan; none before the beginning. The plan is a model
/// and a figure is a measurement: a new figure (after a special repayment, a rate change, a fee) re-bases the schedule.
/// </summary>
public sealed class LoanTimeline(IEnumerable<LoanFigure> figures, LoanPlan? plan, int digits = 2, LoanStart? start = null)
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

    public LoanStart? Start => start;

    /// <summary>The debt on a day and whether it was computed (rolled by the plan, or taken back before the first figure).</summary>
    public (decimal Amount, bool Planned)? At(DateOnly day)
    {
        if (FigureAt(day) is not { } figure) return Before(day) is { } before ? (before, true) : null;
        if (ScheduleFrom(figure) is not { } schedule) return (figure.Amount, false);
        var paid = schedule.Rows.LastOrDefault(r => r.Day <= day);
        return paid is null ? (figure.Amount, false) : (paid.Remaining, true);
    }

    private decimal? Before(DateOnly day)
    {
        if (start is null || _figures.Length == 0 || day < start.Day) return null;
        var first = _figures[0];
        var most = start.Original ?? decimal.MaxValue;
        var balance = Math.Min(first.Amount, most);
        // a plan that cannot run forward from the figure (the payment does not cover the interest) says nothing about the time before it either
        if (plan is null || ScheduleFrom(first) is null) return balance;
        var perYear = ContractCycle.PeriodsPerYear(plan.Cycle, plan.Interval);
        var n = Math.Max(0, ContractCycle.IndexOnOrAfter(plan.FirstPaymentOn, plan.Cycle, plan.Interval, first.AsOf.AddDays(1))) - 1;
        for (; n >= 0 && balance < most && ContractCycle.Occurrence(plan.FirstPaymentOn, plan.Cycle, plan.Interval, n) > day; n--)
            balance = Math.Min(Unpaid(balance, perYear), most);
        return balance;
    }

    /// <summary>The balance before a payment that left <paramref name="after"/>: the one that <see cref="Amortization"/>'s step (balance plus the rounded interest, less the payment) takes to it, to the cent.</summary>
    private decimal Unpaid(decimal after, decimal perYear)
    {
        var rate = plan!.Rate / 100m / perYear;
        var unit = 1m / (decimal)Math.Pow(10, digits);
        decimal Paid(decimal before) => before + Math.Round(before * plan.Rate / 100m / perYear, digits, MidpointRounding.AwayFromZero) - plan.Payment;
        var before = Math.Round((after + plan.Payment) / (1 + rate), digits, MidpointRounding.AwayFromZero);
        while (Paid(before) < after) before += unit;
        while (Paid(before - unit) >= after) before -= unit;
        return before;
    }
}
