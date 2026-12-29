using Finance.Contracts;

namespace Finance.Loans;

/// <summary>One point of the debt over time: a figure as stated (a measurement) or a day of the plan (computed).</summary>
public sealed record LoanPoint(DateOnly Day, decimal Amount, bool Stated);

/// <summary>A payment of the plan with whether it lies on or before today.</summary>
public sealed record LoanPaymentRow(ScheduleRow Row, bool Paid);

/// <summary>What a special repayment would do: computed only, never stored.</summary>
public sealed record ExtraEffect(DateOnly? OldPayoffOn, DateOnly? NewPayoffOn, decimal InterestSaved, int PaymentsSaved, decimal DebtAfter);

/// <summary>
/// What the page of a loan shows (pure, ARCHITECTURE 15.5): the figures as measured and the plan rolled from each of them. A figure re-bases the plan, so every segment counts the payments between its figure and the next one
/// (the last one up to today as paid, the rest as still to come). Interest paid is the interest of the paid payments since the first figure: the original amount on the start day when the person gave those, else the first stated debt.
/// </summary>
public sealed class LoanOverview
{
    public IReadOnlyList<LoanPoint> Points { get; }
    public IReadOnlyList<LoanPaymentRow> Payments { get; }
    public decimal? DebtToday { get; }
    public decimal InterestPaid { get; }
    public decimal InterestLeft { get; }
    public decimal Fees { get; }
    public DateOnly? PayoffOn { get; }
    public int PaymentsLeft { get; }
    public DateOnly? SinceOn { get; }
    /// <summary>The day of the first figure when the points before it are computed.</summary>
    public DateOnly? ComputedBefore { get; }
    /// <summary>False when the loan has a plan that cannot run from its figures (the payment does not cover the interest).</summary>
    public bool PlanRuns { get; }
    public decimal TotalCost => InterestPaid + InterestLeft + Fees;

    private readonly LoanTimeline _timeline;
    private readonly LoanPlan? _plan;
    private readonly int _digits;

    public LoanOverview(IEnumerable<LoanFigure> figures, LoanPlan? plan, decimal fees, DateOnly today, int digits = 2, LoanStart? start = null)
    {
        var all = figures.OrderBy(f => f.AsOf).ToList();
        (_plan, _digits, Fees) = (plan, digits, fees);
        _timeline = new LoanTimeline(all, plan, digits, start);
        var points = new List<LoanPoint>();
        var payments = new List<LoanPaymentRow>();
        PlanRuns = true;
        // the time before the first figure, from a known beginning on: computed, as the net worth counts it
        if (start?.Day is { } began && all.Count > 0 && began < all[0].AsOf)
        {
            var days = new List<DateOnly> { began };
            if (plan is not null)
                days.AddRange(ContractCycle.Between(plan.FirstPaymentOn, plan.Cycle, plan.Interval, began.AddDays(1), all[0].AsOf.AddDays(-1)).Select(x => x.Day));
            points.AddRange(days.Select(d => new LoanPoint(d, _timeline.At(d)!.Value.Amount, false)));
            ComputedBefore = all[0].AsOf;
        }
        for (var i = 0; i < all.Count; i++)
        {
            var figure = all[i];
            var end = i + 1 < all.Count ? all[i + 1].AsOf : DateOnly.MaxValue;
            points.Add(new(figure.AsOf, figure.Amount, true));
            if (plan is null) continue;
            if (_timeline.ScheduleFrom(figure) is not { } schedule) { PlanRuns = false; continue; }
            foreach (var row in schedule.Rows.Where(r => r.Day <= end))
            {
                payments.Add(new(row, row.Day <= today));
                points.Add(new(row.Day, row.Remaining, false));
            }
        }
        (Points, Payments) = (points, payments);
        SinceOn = all.Count == 0 ? null : all[0].AsOf;
        DebtToday = _timeline.At(today)?.Amount;
        InterestPaid = payments.Where(p => p.Paid).Sum(p => p.Row.Interest);
        var ahead = payments.Where(p => !p.Paid).ToList();
        InterestLeft = ahead.Sum(p => p.Row.Interest);
        PaymentsLeft = ahead.Count;
        PayoffOn = ahead.Count > 0 ? ahead[^1].Row.Day : null;
    }

    /// <summary>The chart's points, in day order and at most <paramref name="max"/>: every stated figure and the last day are kept, the plan days between are thinned evenly.</summary>
    public IReadOnlyList<LoanPoint> ChartPoints(int max = 240)
    {
        var sorted = Points.OrderBy(p => p.Day).ThenByDescending(p => p.Stated).ToList();
        if (sorted.Count <= max) return sorted;
        var k = (int)Math.Ceiling((double)sorted.Count / max);
        return [.. sorted.Where((p, i) => p.Stated || i % k == 0 || i == sorted.Count - 1)];
    }

    /// <summary>A special repayment of <paramref name="extra"/> on <paramref name="day"/> (not before the newest figure): the new end and the interest saved against the plan as it runs now. With <paramref name="every"/> it is paid with every payment after that day. Null without a plan or when the plan does not run.</summary>
    public ExtraEffect? WithExtra(decimal extra, DateOnly day, bool every = false)
    {
        if (ExtraPlan(extra, day, every) is not var (balance, schedule)) return null;
        var before = Payments.Where(p => p.Row.Day > day).ToList();
        var oldInterest = before.Sum(p => p.Row.Interest);
        var old = before.Count > 0 ? before[^1].Row.Day : (DateOnly?)null;
        if (schedule is null) return new(old, day, oldInterest, before.Count, 0m);
        return new(old, schedule.PayoffOn, oldInterest - schedule.TotalInterest, before.Count - schedule.Rows.Count, balance);
    }

    /// <summary>What is owed on <paramref name="day"/> after paying more and the plan from there; no plan when that pays it all off.</summary>
    public (decimal Balance, Schedule? Schedule)? ExtraPlan(decimal extra, DateOnly day, bool every = false)
    {
        if (_plan is null || !PlanRuns || extra <= 0 || _timeline.At(day) is not { } at) return null;
        var after = Math.Max(0m, every ? at.Amount : at.Amount - extra);
        if (after == 0) return (0m, null);
        var plan = every ? _plan with { Payment = _plan.Payment + extra } : _plan;
        return Amortization.Build(after, day, plan, _digits) is { Ok: true } built ? (after, built.Value) : null;
    }
}
