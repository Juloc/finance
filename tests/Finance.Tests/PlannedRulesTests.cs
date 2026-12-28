using Finance.Budgets;
using Finance.Expected;
using Finance.Planned;

namespace Finance.Tests;

/// <summary>The rules of a planned payment (ARCHITECTURE 14.13), pure, with both sides of every limit. Invented data only (SEC-06).</summary>
public class PlannedRulesTests
{
    private static readonly DateOnly Today = new(2026, 12, 20);
    private static readonly DateTimeOffset Then = new(2026, 12, 1, 0, 0, 0, TimeSpan.Zero);
    private static readonly HashSet<string> Nothing = [];
    private static DateOnly D(int y, int m, int d) => new(y, m, d);

    private static PlannedPayment Plan(decimal amount = 300m, bool income = false, DateOnly? day = null, DateOnly? month = null, bool about = false, string name = "Reparatur Fahrrad", Guid? account = null, Guid? category = null,
        Guid? contract = null, params string[] keys) =>
        new(Guid.CreateVersion7(), new(income ? "income" : "expense", amount, "EUR", about, month is null ? day ?? D(2026, 12, 20) : null, month, name, account, category, contract, ""), false, null, false, Then, keys);

    private static PlannedCandidate Row(decimal amount = -300m, DateOnly? day = null, string counterparty = "FAHRRAD BEISPIEL", Guid? account = null, bool regular = false, DateTimeOffset? seen = null) =>
        new(Guid.CreateVersion7(), account ?? Guid.NewGuid(), day ?? D(2026, 12, 20), amount, "EUR", counterparty, false, false, regular, seen ?? Then.AddDays(1));

    private static bool Fits(PlannedPayment p, PlannedCandidate b) => PlannedRules.Fits(p.Fields, b);

    // ---- the day it counts on

    [Fact]
    public void Of_a_month_only_money_going_out_counts_on_the_first_day_never_before_today_and_money_coming_in_on_the_last()
    {
        Assert.Equal(D(2027, 3, 1), PlannedRules.DueOn(Plan(month: D(2027, 3, 1)).Fields, Today));
        Assert.Equal(D(2027, 3, 31), PlannedRules.DueOn(Plan(income: true, month: D(2027, 3, 1)).Fields, Today));
        Assert.Equal(D(2027, 2, 28), PlannedRules.DueOn(Plan(income: true, month: D(2027, 2, 1)).Fields, Today));
        Assert.Equal(Today, PlannedRules.DueOn(Plan(month: D(2026, 12, 1)).Fields, Today));                          // the month runs: today, not its first day
        Assert.Equal(D(2026, 12, 1), PlannedRules.DueOn(Plan(month: D(2026, 12, 1)).Fields, D(2026, 12, 1)));
        Assert.Equal(D(2026, 12, 31), PlannedRules.DueOn(Plan(income: true, month: D(2026, 12, 1)).Fields, Today));
        Assert.Equal(D(2027, 1, 7), PlannedRules.DueOn(Plan(day: D(2027, 1, 7)).Fields, Today));
    }

    [Fact]
    public void A_late_payment_counts_for_14_days_more_and_then_no_longer()
    {
        var kept = Plan(day: Today.AddDays(-14));
        var gone = Plan(day: Today.AddDays(-15));
        var row = Assert.Single(PlannedRules.Rows([kept, gone, Plan(day: Today)], Today, Today.AddDays(30)), r => r.Late);
        Assert.Equal((kept.Id, -300m, "planned"), (row.RefId, row.Amount, row.Source));
        Assert.False(PlannedRules.Late(Plan(day: Today).Fields, Today));
        Assert.True(PlannedRules.Missing(gone.Fields, Today));
        // a month is late from the day after its last one
        Assert.False(PlannedRules.Late(Plan(month: D(2026, 11, 1)).Fields, D(2026, 11, 30)));
        Assert.True(PlannedRules.Late(Plan(month: D(2026, 11, 1)).Fields, D(2026, 12, 1)));
        Assert.False(PlannedRules.Missing(Plan(month: D(2026, 11, 1)).Fields, D(2026, 12, 14)));
        Assert.True(PlannedRules.Missing(Plan(month: D(2026, 11, 1)).Fields, D(2026, 12, 15)));
    }

    [Fact]
    public void Only_an_open_payment_up_to_the_horizon_is_a_row_with_the_sign_of_its_direction()
    {
        var income = Plan(85m, income: true, day: D(2027, 1, 19));
        PlannedPayment[] all = [income, Plan(day: D(2027, 1, 20)), Plan() with { Dropped = true }, Plan() with { BookingId = Guid.NewGuid() }];
        var row = Assert.Single(PlannedRules.Rows(all, Today, D(2027, 1, 19)));
        Assert.Equal((income.Id, 85m, D(2027, 1, 19), false), (row.RefId, row.Amount, row.Day, row.Late));
    }

    [Fact]
    public void A_planned_expense_in_the_scope_of_a_budget_is_covered_by_it_and_one_outside_is_not()
    {
        var category = Guid.NewGuid();
        var budget = new BudgetPlan(Guid.NewGuid(), "Freizeit", "EUR", 100m, BudgetCycle.Resolve("monthly", null, null), null, null, new([category], [], [], []), null, null);
        var figures = new PlanFigures(budget, budget.Cycle.Current(Today), 100m, 20m, _ => 0m);
        decimal Rest(params PlannedPayment[] planned) =>
            ExpectedGenerator.Budgets([figures], [.. PlannedRules.Rows(planned, Today, D(2026, 12, 31))], Today, D(2026, 12, 31)).Sum(r => r.Amount);
        Assert.Equal(-80m, Rest());
        Assert.Equal(-50m, Rest(Plan(30m, category: category)));
        Assert.Equal(0m, Rest(Plan(90m, category: category)));
        Assert.Equal(-80m, Rest(Plan(30m, category: Guid.NewGuid())));
    }

    // ---- which booking can be it

    [Fact]
    public void An_exact_amount_fits_to_the_cent_and_a_rough_one_within_a_fifth()
    {
        Assert.True(Fits(Plan(300m), Row(-300m)));
        Assert.False(Fits(Plan(300m), Row(-300.01m)));
        Assert.False(Fits(Plan(300m), Row(-299.99m)));
        Assert.True(Fits(Plan(300m, about: true), Row(-240m)));
        Assert.True(Fits(Plan(300m, about: true), Row(-360m)));
        Assert.False(Fits(Plan(300m, about: true), Row(-239.99m)));
        Assert.False(Fits(Plan(300m, about: true), Row(-360.01m)));
    }

    [Fact]
    public void The_day_lies_within_14_days_of_the_planned_day_or_month()
    {
        Assert.True(Fits(Plan(), Row(day: Today.AddDays(-14))));
        Assert.True(Fits(Plan(), Row(day: Today.AddDays(14))));
        Assert.False(Fits(Plan(), Row(day: Today.AddDays(-15))));
        Assert.False(Fits(Plan(), Row(day: Today.AddDays(15))));
        var month = Plan(month: D(2027, 3, 1));
        Assert.True(Fits(month, Row(day: D(2027, 2, 15))));
        Assert.False(Fits(month, Row(day: D(2027, 2, 14))));
        Assert.True(Fits(month, Row(day: D(2027, 4, 14))));
        Assert.False(Fits(month, Row(day: D(2027, 4, 15))));
    }

    [Fact]
    public void Direction_currency_and_a_named_account_must_agree_and_a_transfer_or_an_ignored_booking_never_fits()
    {
        var account = Guid.NewGuid();
        Assert.False(Fits(Plan(), Row(300m)));
        Assert.False(Fits(Plan(), Row() with { Currency = "CHF" }));
        Assert.True(Fits(Plan(account: account), Row(account: account)));
        Assert.False(Fits(Plan(account: account), Row()));
        Assert.False(Fits(Plan(), Row() with { Transfer = true }));
        Assert.False(Fits(Plan(), Row() with { Ignored = true }));
    }

    // ---- by itself, or a question

    [Fact]
    public void Linked_by_itself_only_with_one_candidate_that_shares_a_whole_word_or_is_a_provider_of_the_contract()
    {
        bool? Sure(PlannedPayment p, params PlannedCandidate[] rows) => PlannedRules.Find([p], rows, Nothing).SingleOrDefault()?.Sure;
        Assert.True(Sure(Plan(), Row()));
        Assert.False(Sure(Plan(), Row(), Row()));                                             // two that fit: asked
        Assert.False(Sure(Plan(), Row(counterparty: "FAHRRADLADEN BEISPIEL")));               // a part of a word is no word
        Assert.False(Sure(Plan(name: "Rechnung GmbH"), Row(counterparty: "Laden GmbH")));     // a word that says nothing
        Assert.True(Sure(Plan(name: "Nachzahlung", keys: "STADTWERKE BEISPIEL"), Row(counterparty: "Stadtwerke Beispiel")));
        Assert.Null(Sure(Plan(), Row(-1m)));
        Assert.False(Sure(Plan(), Row(regular: true)));                                       // a contract's regular payment is asked about
        Assert.False(Sure(Plan(), Row(seen: Then.AddSeconds(-1))));                           // it was there before the payment was planned
        Assert.True(Sure(Plan(), Row(seen: Then)));
    }

    [Fact]
    public void One_booking_that_two_payments_could_claim_is_asked_about_once_and_never_linked_by_itself()
    {
        var found = Assert.Single(PlannedRules.Find([Plan(), Plan()], [Row()], Nothing));
        Assert.False(found.Sure);
    }

    [Fact]
    public void A_no_is_remembered_for_that_pair_and_the_next_booking_is_asked_about()
    {
        var p = Plan(name: "Nachzahlung");
        var (first, second) = (Row(), Row(day: Today.AddDays(3)));
        Assert.Equal(first.Id, Assert.Single(PlannedRules.Find([p], [first, second], Nothing)).Booking.Id);
        HashSet<string> no = [PlannedRules.Key(p.Id, first.Id)];
        Assert.Equal(second.Id, Assert.Single(PlannedRules.Find([p], [first, second], no)).Booking.Id);
        Assert.Empty(PlannedRules.Find([p], [first], no));
    }

    [Fact]
    public void The_hints_ask_about_a_booking_and_say_once_it_no_longer_counts_that_it_has_not_come()
    {
        var asked = Plan(name: "Nachzahlung", day: Today.AddDays(-15));
        var late = Plan(12m, day: Today.AddDays(-14));
        var gone = Plan(13m, day: Today.AddDays(-15));
        var hints = PlannedRules.Hints([asked, late, gone], [Row(day: Today.AddDays(-14))], Nothing, Today).ToList();
        Assert.Equal(["hint.planned", "hint.planned_late"], hints.Select(h => h.Code).Order());
        Assert.Contains(hints, h => h.Key == PlannedRules.LateKey(gone));
    }
}
