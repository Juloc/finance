using Finance.Budgets;
using Finance.Contracts;
using Finance.Expected;

namespace Finance.Tests;

/// <summary>
/// The generator of the expected future (ARCHITECTURE 14.4), pure: contracts' occurrences minus the met ones, late ones kept, the end of a contract, a budget's rest that never
/// counts a contract twice, the periods of a budget, the horizon, and the order of a day. Invented data only (SEC-06).
/// </summary>
public class ExpectedTests
{
    private static readonly DateOnly Today = new(2026, 11, 30);
    private static DateOnly D(int y, int m, int d) => new(y, m, d);

    private static ExpectedContract Contract(string name = "Streaming Beispiel", decimal amount = 9.99m, DateOnly? anchor = null, string cycle = "monthly", int interval = 1, DateOnly? ends = null,
        string direction = "expense", Guid? category = null, Guid? account = null, DateOnly? made = null, params Payment[] payments) =>
        new(Guid.NewGuid(), name, direction, amount, "EUR", cycle, interval, anchor ?? D(2026, 12, 5), ends, account, category, made ?? D(2026, 1, 1), payments);

    // ---- contracts

    [Fact]
    public void A_contract_gives_its_days_from_the_anchor_to_the_horizon_with_the_sign_of_its_direction()
    {
        var expense = Contract(anchor: D(2026, 12, 31));
        var income = Contract("Lohn Beispiel", 2500m, D(2026, 12, 28), direction: "income");

        var rows = ExpectedGenerator.Contracts([expense, income], Today, D(2027, 3, 31));

        Assert.Equal([D(2026, 12, 31), D(2027, 1, 31), D(2027, 2, 28), D(2027, 3, 31)], rows.Where(r => r.RefId == expense.Id).Select(r => r.Day));      // the month end does not drift
        Assert.All(rows.Where(r => r.RefId == expense.Id), r => Assert.Equal(-9.99m, r.Amount));
        Assert.All(rows.Where(r => r.RefId == income.Id), r => Assert.Equal(2500m, r.Amount));
        Assert.All(rows, r => Assert.Equal(ExpectedGenerator.ContractSource, r.Source));
    }

    [Fact]
    public void A_booking_within_the_window_meets_the_occurrence_and_the_row_is_not_made_and_one_outside_it_does_not()
    {
        var met = Contract(anchor: D(2026, 12, 5), payments: [new Payment(Guid.NewGuid(), D(2026, 12, 2))]);                  // 3 days before: within 7
        var apart = Contract(anchor: D(2026, 12, 5), payments: [new Payment(Guid.NewGuid(), D(2026, 11, 28))]);                // 7 days before: still within
        var far = Contract(anchor: D(2026, 12, 5), payments: [new Payment(Guid.NewGuid(), D(2026, 11, 27))]);                  // 8 days: not met

        Assert.Equal([D(2027, 1, 5)], ExpectedGenerator.Contracts([met], Today, D(2027, 1, 31)).Select(r => r.Day));
        Assert.Equal([D(2027, 1, 5)], ExpectedGenerator.Contracts([apart], Today, D(2027, 1, 31)).Select(r => r.Day));
        Assert.Equal([D(2026, 12, 5), D(2027, 1, 5)], ExpectedGenerator.Contracts([far], Today, D(2027, 1, 31)).Select(r => r.Day));
    }

    [Fact]
    public void A_late_occurrence_stays_dated_its_own_day_and_one_past_its_window_or_before_the_contract_was_made_does_not()
    {
        var late = Contract(anchor: D(2026, 11, 27));            // 3 days ago, window 7: late
        var gone = Contract(anchor: D(2026, 11, 20));            // 10 days ago: it is missing, and no longer on the list
        var fresh = Contract(anchor: D(2026, 11, 27), made: Today);       // made today: nothing was expected before

        var rows = ExpectedGenerator.Contracts([late, gone, fresh], Today, D(2026, 12, 31));

        var lateRow = Assert.Single(rows, r => r.RefId == late.Id && r.Day < Today);
        Assert.Equal((D(2026, 11, 27), true), (lateRow.Day, lateRow.Late));
        Assert.DoesNotContain(rows, r => r.RefId == gone.Id && r.Day < Today);
        Assert.DoesNotContain(rows, r => r.RefId == fresh.Id && r.Day < Today);
        Assert.All(rows.Where(r => r.Day >= Today), r => Assert.False(r.Late));
    }

    [Fact]
    public void Nothing_comes_after_the_end_of_a_contract_and_a_weekly_one_has_its_weeks()
    {
        var ending = Contract(anchor: D(2026, 12, 5), ends: D(2027, 2, 5));
        var weekly = Contract("Markt Beispiel", 10m, D(2026, 12, 1), "weekly");

        Assert.Equal([D(2026, 12, 5), D(2027, 1, 5), D(2027, 2, 5)], ExpectedGenerator.Contracts([ending], Today, D(2027, 6, 1)).Select(r => r.Day));
        Assert.Equal(5, ExpectedGenerator.Contracts([weekly], Today, D(2026, 12, 31)).Count);              // 1, 8, 15, 22, 29 December
    }

    // ---- budgets

    private static BudgetPlan Plan(string name = "Essen", decimal amount = 100m, ScopeSet? scope = null, DateOnly? ends = null, DateOnly? starts = null, string period = "monthly") =>
        new(Guid.NewGuid(), name, "EUR", amount, BudgetCycle.Resolve(period, null, null), starts, ends, scope ?? new([], [], [], []), null, null);

    private static (BudgetPlan, BudgetPeriod, decimal, decimal) Now(BudgetPlan plan, decimal spent, decimal? effective = null) =>
        (plan, plan.Cycle.Current(Today), effective ?? plan.Amount, spent);

    [Fact]
    public void A_budget_gives_one_row_per_period_on_its_last_day_with_what_is_left_and_shrinks_as_money_is_spent()
    {
        var plan = Plan();

        var rows = ExpectedGenerator.Budgets([Now(plan, 30m)], [], D(2027, 1, 31));

        Assert.Equal([(D(2026, 11, 30), -70m), (D(2026, 12, 31), -100m), (D(2027, 1, 31), -100m)], rows.Select(r => (r.Day, r.Amount)));      // the current period uses its figures, later ones the amount alone
        Assert.All(rows, r => Assert.Equal((ExpectedGenerator.BudgetSource, "Essen", false), (r.Source, r.Label, r.Late)));
        // used up (or over): no row for the current period; the next one is whole again
        Assert.Equal([D(2026, 12, 31)], ExpectedGenerator.Budgets([Now(plan, 100m)], [], D(2026, 12, 31)).Select(r => r.Day));
        Assert.Equal([D(2026, 12, 31)], ExpectedGenerator.Budgets([Now(plan, 140m)], [], D(2026, 12, 31)).Select(r => r.Day));
        // a carry that made the effective budget larger shows in the current period only
        Assert.Equal(-170m, ExpectedGenerator.Budgets([Now(plan, 30m, 200m)], [], D(2026, 11, 30)).Single().Amount);
    }

    [Fact]
    public void A_budget_and_the_contracts_it_covers_are_never_counted_twice()
    {
        var food = Guid.NewGuid();
        var plan = Plan(scope: new([food], [], [], []));
        var inside = Contract("Kochbox Beispiel", 40m, D(2026, 11, 30), category: food);
        var outside = Contract("Miete Beispiel", 800m, D(2026, 11, 30), category: Guid.NewGuid());
        var contractRows = ExpectedGenerator.Contracts([inside, outside], Today, D(2026, 12, 31));

        var rows = ExpectedGenerator.Budgets([Now(plan, 0m)], contractRows, D(2026, 12, 31));

        Assert.Equal([-60m, -60m], rows.Select(r => r.Amount));                                              // 100 less the 40 of the contract inside its scope, in both periods
        // the contract row is there once, and the budget's row is what is left
        Assert.Equal(2, contractRows.Count(r => r.RefId == inside.Id));
        // the booking arrives: the contract row is not made, the spent amount holds it, and the budget's row is the same 60
        var paid = Contract("Kochbox Beispiel", 40m, D(2026, 11, 30), category: food, payments: [new Payment(Guid.NewGuid(), Today)]);
        var afterwards = ExpectedGenerator.Budgets([Now(plan, 40m)], ExpectedGenerator.Contracts([paid], Today, D(2026, 12, 31)), D(2026, 11, 30));
        Assert.Equal(-60m, afterwards.Single().Amount);
    }

    [Fact]
    public void Only_a_scope_of_categories_and_accounts_claims_a_contract_and_a_scope_with_merchants_or_collections_never_does()
    {
        var (food, giro) = (Guid.NewGuid(), Guid.NewGuid());
        var contract = ExpectedGenerator.Contracts([Contract(amount: 40m, anchor: D(2026, 11, 30), category: food, account: giro)], Today, D(2026, 11, 30));
        decimal Row(ScopeSet scope) => ExpectedGenerator.Budgets([Now(Plan(scope: scope), 0m)], contract, D(2026, 11, 30)).Single().Amount;

        Assert.Equal(-60m, Row(new([food], [giro], [], [])));
        Assert.Equal(-60m, Row(new([], [], [], [])));                                    // a budget of all spending covers every contract
        Assert.Equal(-100m, Row(new([Guid.NewGuid()], [], [], [])));                     // another category
        Assert.Equal(-100m, Row(new([food], [Guid.NewGuid()], [], [])));                 // another account
        Assert.Equal(-100m, Row(new([food], [], [Guid.NewGuid()], [])));                 // a merchant: a contract has none
        Assert.Equal(-100m, Row(new([], [], [], [Guid.NewGuid()])));                     // nor a collection
    }

    [Fact]
    public void A_budget_that_ends_gives_no_row_after_its_end_and_its_last_row_is_dated_the_end()
    {
        var plan = Plan(ends: D(2027, 1, 15));

        var rows = ExpectedGenerator.Budgets([Now(plan, 0m)], [], D(2027, 6, 30));

        Assert.Equal([D(2026, 11, 30), D(2026, 12, 31), D(2027, 1, 15)], rows.Select(r => r.Day));
        Assert.Empty(ExpectedGenerator.Budgets([Now(Plan(starts: D(2027, 3, 1)), 0m)], [], D(2027, 1, 31)));       // it has not begun
    }

    [Fact]
    public void A_weekly_budget_has_a_row_every_week_and_a_row_after_the_horizon_is_not_made()
    {
        var weekly = Plan(period: "weekly");

        var rows = ExpectedGenerator.Budgets([Now(weekly, 0m)], [], D(2026, 12, 20));

        Assert.Equal([D(2026, 12, 6), D(2026, 12, 13), D(2026, 12, 20)], rows.Select(r => r.Day));            // the weeks end on Sundays; the current one ends on 6 December
        Assert.Empty(ExpectedGenerator.Budgets([Now(Plan(), 0m)], [], D(2026, 11, 29)));
    }

    [Fact]
    public void A_day_is_ordered_pending_then_contracts_then_budgets()
    {
        Assert.Equal([0, 1, 2], new[] { ExpectedGenerator.PendingSource, ExpectedGenerator.ContractSource, ExpectedGenerator.BudgetSource }.Select(ExpectedGenerator.Rank));
    }
}
