using Base.Data;
using Finance.Bookings;
using Finance.Budgets;
using Finance.Contracts;
using Finance.Overview;
using Finance.Services;
using Finance.Shares;
using Base.Core;

namespace Finance.Ask;

/// <summary>A booking an answer shows, with the amount it counts.</summary>
public sealed record AskBooking(Guid Id, DateOnly? Day, string Who, decimal Amount, string Currency)
{
    /// <summary>The principal of a loan payment that <see cref="Amount"/> leaves out (ARCHITECTURE 15.12); else null.</summary>
    public decimal? Repaid { get; init; }
}

/// <summary>
/// The answer to a plan. <see cref="Figure"/> is null when there is nothing to show (no such booking). <see cref="Query"/> is the filter of the page that lists exactly the bookings behind the figure, <see cref="Total"/> is that page's total.
/// <see cref="Others"/>: booked rows of the same filter in other currencies, which no sum holds. <see cref="Gone"/>: a category of the plan is none of the person's any more.
/// </summary>
public sealed record AskAnswer(AskPlan Plan)
{
    public decimal? Figure { get; init; }
    public string Currency { get; init; } = "EUR";
    public decimal Total { get; init; }
    public long Count { get; init; }
    public long Others { get; init; }
    public bool Gone { get; init; }

    /// <summary>For the average: over how many months.</summary>
    public int Span { get; init; }

    /// <summary>For the comparison: the total of the earlier period.</summary>
    public decimal Second { get; init; }
    public BookingsQuery? Query { get; init; }
    public BookingsQuery? SecondQuery { get; init; }
    public IReadOnlyList<string> Categories { get; init; } = [];
    public IReadOnlyList<AskBooking> Bookings { get; init; } = [];
    public IReadOnlyList<(DateOnly Month, decimal Sum)> Months { get; init; } = [];
    public IReadOnlyList<ContractSum> Contracts { get; init; } = [];
}

/// <summary>
/// Runs a plan through the reads the pages have: the bookings behind a figure (<see cref="OverviewRead"/> with the analysis' counted rows, so transfers, refunds, split bookings, savings and loan payments count as there) and the fixed costs of
/// Verträge. Every statement names the person. The figure is the one of the page the answer links to, because it is read by that page's own read with that page's own filter.
/// </summary>
public sealed class AskAnswers(BudgetStore budgets, ContractStore contracts, SharedPlanning shared, TimeProvider time)
{
    public const int Shown = 5, MostMonths = 24;

    public static BookingsQuery QueryOf(AskPlan p, DateOnly? from, DateOnly? to) => new(Q: p.Text, Direction: p.Direction, From: from, To: to, CategoryIds: p.Categories, NoFuture: true, Counted: true,
        NotSavings: p.Direction == "out" && p.Categories is null, Min: p.Min, Max: p.Max);

    /// <summary>What the loan payments repay, read once for all the plans of a page; nothing when none of them asks for money that went out.</summary>
    public static async Task<IReadOnlyDictionary<Guid, decimal>> RepaidAsync(SqlScope sql, Guid userId, IReadOnlyList<AskPlan> plans, CancellationToken ct) =>
        plans.Any(p => p.Direction == "out" && p.Kind is not (AskPlan.Nothing or AskPlan.Contracts)) ? await OverviewRepaid.LoadAsync(sql, userId, null, null, ct) : OverviewRepaid.None;

    public async Task<AskAnswer> OfAsync(SqlScope sql, Guid userId, AskPlan plan, IReadOnlyDictionary<Guid, decimal> repaid, CancellationToken ct)
    {
        var answer = new AskAnswer(plan);
        if (plan.Kind == AskPlan.Nothing) return answer;
        if (plan.Kind == AskPlan.Contracts) return await ContractsAsync(sql, userId, answer, ct);
        var today = DateOnly.FromDateTime(time.GetLocalNow().DateTime);
        var query = QueryOf(plan, plan.From, plan.To);
        var byAmount = plan.Kind == AskPlan.Largest;
        if (await OverviewRead.LoadAsync(sql, budgets, userId, new OverviewQuery(query) { ByAmount = byAmount }, ct, repaid) is not { Ok: true, Value: var view }) return answer with { Gone = true };
        var booked = view.Rows.Where(b => b.Status == "booked" && b.Day is not null).ToList();
        var currency = OverviewMath.MainCurrency(view);
        var math = new OverviewMath(view.Months, currency);
        answer = answer with
        {
            Currency = currency, Total = math.Total, Count = math.Count, Others = view.Months.Where(m => m.Currency != currency).Sum(m => m.Count), Query = query,
            Categories = [.. (plan.Categories ?? []).Select(id => view.Named!.Categories[id])],
        };
        if (plan.Kind is AskPlan.Largest or AskPlan.Latest)
        {
            // a refund is among the rows of what went out: it is not the booking that is asked for
            var sign = plan.Direction == "in" ? 1 : -1;
            var fitting = booked.Where(b => Math.Sign(b.Value) == sign && (!byAmount || b.Currency == currency)).ToList();
            if (fitting.Count == 0) return answer;
            var shown = fitting.Take(Shown).Select(Booking).ToList();
            // the last one is one booking in its own currency: nothing is left out of it
            return answer with { Figure = shown[0].Amount, Currency = shown[0].Currency, Bookings = shown, Others = byAmount ? answer.Others : 0 };
        }
        answer = answer with { Bookings = [.. booked.Where(b => b.Currency == currency).Take(Shown).Select(Booking)], Months = Columns(math, plan, today) };
        if (plan.Kind == AskPlan.Compare)
        {
            var earlier = QueryOf(plan, plan.CompareFrom, plan.CompareTo);
            if (await OverviewRead.LoadAsync(sql, budgets, userId, new OverviewQuery(earlier), ct, repaid) is not { Ok: true, Value: var then }) return answer with { Gone = true };
            var other = new OverviewMath(then.Months, math.Any ? currency : OverviewMath.MainCurrency(then));
            return answer with
            {
                Currency = other.Currency, Figure = math.Any || other.Any ? math.Total : null, Second = other.Total, SecondQuery = earlier, Months = [],
                Others = answer.Others + then.Months.Where(m => m.Currency != other.Currency).Sum(m => m.Count),
            };
        }
        if (!math.Any) return answer;
        if (plan.Kind == AskPlan.Sum) return answer with { Figure = math.Total };
        var span = math.Span(plan.To ?? today);
        return answer with { Figure = decimal.Round(math.Total / span, Money.Digits(currency), MidpointRounding.AwayFromZero), Span = span };
    }

    /// <summary>The months from the first with a booking to the end of the period, one without a booking as nothing; none when there is only one.</summary>
    private static List<(DateOnly, decimal)> Columns(OverviewMath math, AskPlan plan, DateOnly today)
    {
        if (!math.Any) return [];
        var all = math.Bars(plan.To ?? today, true);
        return all.Count < 2 ? [] : [.. all.TakeLast(MostMonths).Select(b => (b.Month, b.Sum))];
    }

    private static AskBooking Booking(BookingDto b) => new(b.Id, b.Day, CounterpartyName.Shown(b.Names?.Merchant, b.Counterparty is { Length: > 0 } who ? who : b.PurposeShown), b.Value, b.Currency) { Repaid = b.Repaid };

    private async Task<AskAnswer> ContractsAsync(SqlScope sql, Guid userId, AskAnswer answer, CancellationToken ct)
    {
        var view = await contracts.ViewAsync(sql, shared, userId, ContractInput.Filter(new ContractsQuery(), new Validator()), ct);
        var sums = view.Summary.OrderByDescending(s => s.Contracts).ThenBy(s => s.Currency, StringComparer.Ordinal).ToList();
        return sums.Count == 0 ? answer : answer with { Contracts = sums, Currency = sums[0].Currency, Figure = PlanDecimal(sums[0].PerMonth), Count = sums[0].Contracts };
    }

    private static decimal PlanDecimal(string amount) => decimal.Parse(amount, System.Globalization.CultureInfo.InvariantCulture);
}
