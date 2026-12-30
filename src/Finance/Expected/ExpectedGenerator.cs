using Finance.Budgets;
using Finance.Contracts;
using Finance.Rates;

namespace Finance.Expected;

/// <summary>One row of the expected future that is not a booking: computed, never stored (ARCHITECTURE 14.4). The amount is signed. <see cref="PeriodStart"/> is the first day of the period a budget's row closes: the forecast spreads the row over its days (16.3), the list ignores it.
/// Of a planned payment <see cref="ContractId"/> is the contract it belongs to, and <see cref="About"/> says that its amount is known only roughly.</summary>
public sealed record ExpectedItem(string Source, Guid RefId, DateOnly Day, decimal Amount, string Currency, Guid? AccountId, Guid? CategoryId, string Label, bool Late, DateOnly? PeriodStart = null,
    Guid? ContractId = null, bool About = false);

/// <summary>An active contract that counts as a fixed cost, as the generator needs it; <see cref="Payments"/> are the bookings linked to it in the last weeks and in the future.</summary>
public sealed record ExpectedContract(Guid Id, string Name, string Direction, decimal Amount, string Currency, string Cycle, int Interval, DateOnly Anchor, DateOnly? EndsOn, Guid? AccountId, Guid? CategoryId,
    DateOnly MadeOn, IReadOnlyList<Payment> Payments)
{
    /// <summary>The changes that are still to come: a payment on a day has the amount and the account of that day (<see cref="ChangesAhead.On"/>).</summary>
    public IReadOnlyList<ChangeAhead> Ahead { get; init; } = [];
}

/// <summary>
/// What is coming, as rows (ARCHITECTURE 14.4). Pure: the same answer for the same inputs, with no clock and no database. A contract gives its occurrences minus the
/// ones a booking met and minus those after its end; a late one (unmet, within its window of the past) stays, dated its own day. A budget gives <b>one row per period on the
/// period's last day</b>: what is left of it after what was spent and after the contracts' rows and the planned payments inside its scope, so a budget and what it covers are never counted
/// twice. A booking that arrives is linked or counted, so the row that stood for it is simply not generated any more: there is nothing to clean up.
/// </summary>
public static class ExpectedGenerator
{
    public const string ContractSource = "contract", BudgetSource = "budget", PendingSource = "pending", PlannedSource = "planned", CardSource = "card";
    /// <summary>A planned transfer (14.17): only the list of one account shows it, over all accounts it adds up to nothing.</summary>
    public const string TransferSource = Finance.Transfers.TransferOutlook.Source;

    /// <summary>The rows of the contracts from the first late day to <paramref name="to"/>. Nothing before today minus the longest window is asked for.</summary>
    /// <param name="since">A day from which an unmet payment stays in the list however late it is (the month a person looks at); without it a payment is given up after its window.</param>
    public static List<ExpectedItem> Contracts(IEnumerable<ExpectedContract> contracts, DateOnly today, DateOnly to, DateOnly? since = null)
    {
        var rows = new List<ExpectedItem>();
        foreach (var c in contracts)
        {
            var window = ContractSchedule.Window(c.Cycle, c.Interval);
            var earliest = since is { } s && s < today.AddDays(-window) ? s : today.AddDays(-window);
            var start = new[] { earliest, c.Anchor, c.MadeOn }.Max();
            var end = c.EndsOn is { } e && e < to ? e : to;
            var occurrences = ContractCycle.Between(c.Anchor, c.Cycle, c.Interval, new[] { c.Anchor, earliest.AddDays(-window) }.Max(), to).Select(o => o.Day).ToList();
            var met = ContractSchedule.Meet(occurrences, c.Payments, window);
            var sign = c.Direction == "income" ? 1m : -1m;
            rows.AddRange(occurrences.Where(d => d >= start && d <= end && !met.ContainsKey(d))
                .Select(d => (Day: d, Now: ChangesAhead.On(c.Amount, c.AccountId, c.Ahead, d)))
                .Select(o => new ExpectedItem(ContractSource, c.Id, o.Day, sign * o.Now.Amount, c.Currency, o.Now.AccountId, c.CategoryId, c.Name, o.Day < today)));
        }
        return rows;
    }

    /// <summary>
    /// The rows of the budgets from <paramref name="today"/> up to <paramref name="to"/>. The current period uses its real figures (<paramref name="plans"/> carry its effective amount and what
    /// is spent, pending rows included); a later one uses the budget's amount alone, because what will be carried in is not known yet, less what is already spent in it (a pending or
    /// future-dated booking the bank announced is a row of its own, so it is not counted twice). A budget that has ended gives nothing, and no row is dated before today.
    /// </summary>
    /// <param name="rates">A payment in another currency than the budget is taken off converted at today's rate; without one it is not taken off (its own row stays, and a sum names the currency it leaves out).</param>
    public static List<ExpectedItem> Budgets(IEnumerable<PlanFigures> plans, IReadOnlyList<ExpectedItem> contractRows, DateOnly today, DateOnly to, RateBook? rates = null)
    {
        var rows = new List<ExpectedItem>();
        // a late payment is still to come, and the forecast counts it today (16.3): it is covered in the period that holds today, wherever its own day lies
        var payments = contractRows.Where(r => r.Source is ContractSource or PlannedSource && r.Amount < 0).Select(r => (Day: r.Late ? today : r.Day, r.Amount, r.Currency, r.CategoryId, r.AccountId)).OrderBy(r => r.Day).ToList();      // sorted once for every budget
        foreach (var (plan, current, effective, spent, spentIn) in plans)
        {
            if (plan.EndsOn is { } finished && finished < today) continue;
            // the expected payments of contracts and the planned ones inside this scope are already a row of their own: found once per plan, in day order, and walked with the periods
            var claimed = payments.Where(r => plan.Scope.ClaimsContract(r.CategoryId, r.AccountId))
                .Select(r => (r.Day, Amount: r.Currency == plan.Currency ? r.Amount : (rates ?? RateBook.Empty).Convert(r.Amount, r.Currency, plan.Currency, today).Value?.Amount ?? 0m)).ToList();
            var first = 0;
            for (var period = current; period.Start <= to && (plan.EndsOn is not { } end || period.Start <= end); period = plan.Cycle.Current(period.EndExclusive))
            {
                var day = plan.EndsOn is { } last && last < period.End ? last : period.End;
                if (day < today || (plan.StartsOn is { } begin && day < begin)) continue;
                while (first < claimed.Count && claimed[first].Day < period.Start) first++;
                var covered = 0m;
                for (var i = first; i < claimed.Count && claimed[i].Day <= period.End; i++) covered -= claimed[i].Amount;
                var left = Math.Round((period.Start == current.Start ? effective - spent : plan.Amount - spentIn(period)) - covered, Money.Digits(plan.Currency), MidpointRounding.AwayFromZero);
                if (left > 0 && day <= to) rows.Add(new ExpectedItem(BudgetSource, plan.Id, day, -left, plan.Currency, plan.SingleAccount, plan.SingleCategory, plan.Name, false, period.Start));
            }
        }
        return rows;
    }

    /// <summary>The order of a day: pending bookings first, then contracts, then planned payments, then the debits of cards, then budgets, then by their id (the cursor of a page is this place).</summary>
    public static int Rank(string source) => source switch { PendingSource => 0, ContractSource => 1, PlannedSource => 2, CardSource => 3, _ => 4 };
}
