using Finance.Expected;
using Finance.Transfers;

namespace Finance.Tests;

/// <summary>When a planned transfer runs, how much each target gets and which booked transfer settles which run (ARCHITECTURE 14.17). Pure; invented figures.</summary>
public class TransferPlanMathTests
{
    private static readonly Guid Main = Guid.NewGuid(), Saving = Guid.NewGuid(), Extra = Guid.NewGuid(), Shared = Guid.NewGuid();
    private static DateOnly D(int month, int day, int year = 2026) => new(year, month, day);

    private static TransferPart Fixed(int sort, Guid to, decimal amount) => new(sort, to, "fixed", amount, null);
    private static TransferPart Share(int sort, Guid to, decimal percent) => new(sort, to, "percent", null, percent);
    private static TransferPart Rest(int sort, Guid to) => new(sort, to, "rest", null, null);

    private static TransferPlan Plan(string kind, TransferPart[] parts, int delay = 0, int? day = null, int? weekday = null, DateOnly? once = null, DateOnly? starts = null, DateOnly? ends = null, decimal keep = 0, bool active = true) =>
        new(Guid.NewGuid(), "Verteilen Beispiel", Main, "EUR", kind, null, delay, day, weekday, once, starts ?? D(1, 1, 2025), ends, keep, active, D(1, 1, 2025), parts);

    private static List<DateOnly> Days(TransferPlan p, DateOnly from, DateOnly to, params SalaryDay[] salaries) => [.. TransferPlanMath.Days(p, salaries, from, to).Select(d => d.Day)];

    [Fact]
    public void Three_targets_with_a_rest_keep_amount_and_percent_rounding_add_up_to_the_cent()
    {
        var after = TransferPlanMath.Amounts([Fixed(0, Saving, 300), Share(1, Extra, 33.33m), Rest(2, Shared)], 100, 2000.01m, salary: true);
        Assert.Equal([300m, 666.60m, 933.41m], after);
        Assert.Equal(2000.01m - 100, after.Sum(a => a!.Value));
        // from a balance a percentage is of the balance less what stays
        Assert.Equal([300m, 633.27m, 966.74m], TransferPlanMath.Amounts([Fixed(0, Saving, 300), Share(1, Extra, 33.33m), Rest(2, Shared)], 100, 2000.01m, salary: false));
        // thirds: the rest takes the rounding
        Assert.Equal([33.33m, 33.33m, 33.34m], TransferPlanMath.Amounts([Share(0, Saving, 33.33m), Share(1, Extra, 33.33m), Rest(2, Shared)], 0, 100, salary: true));
    }

    [Fact]
    public void Several_percentages_are_together_their_exact_share_of_the_whole()
    {
        Assert.Equal([50.01m, 50m], TransferPlanMath.Amounts([Share(0, Saving, 50), Share(1, Extra, 50)], 0, 100.01m, salary: true));
        // the cent goes to the part that lost the most by cutting
        Assert.Equal([33.34m, 33.33m, 33.34m], TransferPlanMath.Amounts([Share(0, Saving, 33.33m), Share(1, Extra, 33.33m), Share(2, Shared, 33.34m)], 0, 100.01m, salary: true));
    }

    [Fact]
    public void A_salary_smaller_than_the_fixed_amounts_leaves_no_rest_and_an_unknown_one_no_share()
    {
        Assert.Equal([300m, 200m, 0m], TransferPlanMath.Amounts([Fixed(0, Saving, 300), Fixed(1, Extra, 200), Rest(2, Shared)], 50, 400, salary: true));
        Assert.Equal([300m, null, null], TransferPlanMath.Amounts([Fixed(0, Saving, 300), Share(1, Extra, 10), Rest(2, Shared)], 0, null, salary: false));
    }

    [Fact]
    public void The_31st_is_the_last_day_of_a_shorter_month_also_in_february()
    {
        var p = Plan("day", [Rest(0, Saving)], day: 31);
        Assert.Equal([D(1, 31), D(2, 28), D(3, 31), D(4, 30)], Days(p, D(1, 1), D(4, 30)));
        Assert.Equal([D(2, 29, 2028)], Days(p, D(2, 1, 2028), D(2, 29, 2028)));
    }

    [Fact]
    public void Weekly_once_ended_and_paused()
    {
        // 5 January 2026 is a Monday
        Assert.Equal([D(1, 9), D(1, 16)], Days(Plan("weekly", [Rest(0, Saving)], weekday: 5), D(1, 5), D(1, 20)));
        Assert.Equal([D(3, 4)], Days(Plan("once", [Rest(0, Saving)], once: D(3, 4)), D(1, 1), D(12, 31)));
        Assert.Equal([D(1, 10), D(2, 10)], Days(Plan("day", [Rest(0, Saving)], day: 10, ends: D(2, 10)), D(1, 1), D(12, 31)));
        Assert.Equal([D(3, 10)], Days(Plan("day", [Rest(0, Saving)], day: 10, starts: D(3, 1), ends: D(3, 31)), D(1, 1), D(12, 31)));
        Assert.Empty(Days(Plan("day", [Rest(0, Saving)], day: 10, active: false), D(1, 1), D(12, 31)));
    }

    [Fact]
    public void After_the_salary_the_run_follows_the_day_it_really_comes_and_two_salaries_give_two_runs()
    {
        var p = Plan("after_income", [Rest(0, Saving)], delay: 2);
        // early (27th instead of the 30th) and late (2nd instead of the 30th): the day of the salary counts, not the one that was expected
        Assert.Equal([D(1, 29)], Days(p, D(1, 1), D(1, 31), new SalaryDay(D(1, 27), 2000)));
        Assert.Equal([D(3, 4)], Days(p, D(2, 1), D(3, 31), new SalaryDay(D(3, 2), 2000)));
        var two = TransferPlanMath.Days(p, [new(D(1, 1), 1000), new(D(1, 15), 1200), new(D(1, 15), 50)], D(1, 1), D(1, 31));
        Assert.Equal([(D(1, 3), 1000m), (D(1, 17), 1250m)], two.Select(d => (d.Day, d.Salary!.Value)));
    }

    private static TransferOutlook Outlook(TransferPlan[] plans, TransferDone[] done, DateOnly today, SalaryBooked[]? booked = null, ExpectedItem[]? expected = null, Dictionary<string, string>? answers = null) =>
        TransferOutlook.Of(new(plans, done, booked ?? [], [new SalarySource(Guid.Empty, Main, true, 2000)], answers ?? []), expected ?? [], (_, _) => 1000m, today, today.AddDays(62));

    private static TransferDone Booked(Guid to, DateOnly day, decimal amount) => new(Guid.NewGuid(), Main, to, day, amount, "EUR");

    [Fact]
    public void A_booked_transfer_settles_one_run_only()
    {
        var today = D(3, 20);
        var p = Plan("weekly", [Fixed(0, Saving, 50)], weekday: 1);
        var one = Booked(Saving, D(3, 9), 50);
        var runs = Outlook([p], [one], today).Runs.Where(r => r.Day >= D(3, 2) && r.Day <= D(3, 16)).ToList();
        // 9 March is a Monday: it takes it, the weeks before and after stay open
        Assert.Equal([(D(3, 2), "open"), (D(3, 9), "met"), (D(3, 16), "open")], runs.Select(r => (r.Day, r.Parts[0].State)));
    }

    [Fact]
    public void A_fixed_amount_must_match_to_the_cent_and_a_share_any_plausible_one_and_a_refused_one_is_left()
    {
        var today = D(3, 20);
        var salary = new SalaryBooked(Main, D(3, 1), 2000, null, true);
        var p = Plan("after_income", [Fixed(0, Saving, 300), Share(1, Extra, 10)]);
        var near = Booked(Extra, D(3, 2), 190);
        var outlook = Outlook([p], [Booked(Saving, D(3, 2), 299), near], today, booked: [salary]);
        var run = Assert.Single(outlook.Runs, r => r.Day == D(3, 1));
        Assert.Equal(("open", "met", 190m, 200m), (run.Parts[0].State, run.Parts[1].State, run.Parts[1].Actual!.Value, run.Parts[1].Amount!.Value));
        // too far off to be it
        Assert.Equal("open", Outlook([p], [Booked(Extra, D(3, 2), 900)], today, booked: [salary]).Runs.First(r => r.Day == D(3, 1)).Parts[1].State);
        // "it is not this one"
        var refused = Outlook([p], [near], today, booked: [salary], answers: new() { [TransferOutlook.RefusedKey(p.Id, D(3, 1), near.Booking)] = "ignored" });
        Assert.Equal("open", refused.Runs.First(r => r.Day == D(3, 1)).Parts[1].State);
        // outside the window of 3 days before and 7 after
        Assert.Equal("open", Outlook([p], [Booked(Saving, D(3, 9), 300)], today, booked: [salary]).Runs.First(r => r.Day == D(3, 1)).Parts[0].State);
    }

    [Fact]
    public void Missing_after_three_days_and_the_answers_close_the_run()
    {
        var p = Plan("day", [Fixed(0, Saving, 50)], day: 10);
        Assert.DoesNotContain(Outlook([p], [], D(3, 12)).Missing(D(3, 12)), m => m.Run.Day == D(3, 10));
        Assert.Single(Outlook([p], [], D(3, 13)).Missing(D(3, 13)), m => m.Run.Day == D(3, 10));
        var done = Outlook([p], [], D(3, 13), answers: new() { [TransferOutlook.Key(p.Id, D(3, 10), Saving)] = "done" });
        Assert.Equal("done", done.Runs.First(r => r.Day == D(3, 10)).Parts[0].State);
        Assert.DoesNotContain(done.Moves(new HashSet<Guid> { Main }, D(3, 13), D(3, 31)), m => m.Day <= D(3, 13));
    }

    [Fact]
    public void An_expected_salary_counts_until_the_booked_one_takes_its_place_and_a_late_one_does_not()
    {
        var today = D(3, 20);
        var p = Plan("after_income", [Rest(0, Saving)]);
        var coming = new ExpectedItem("contract", Guid.Empty, D(3, 30), 2000, "EUR", Main, null, "Gehalt", false);
        Assert.Equal([D(3, 30)], Outlook([p], [], today, expected: [coming]).Runs.Select(r => r.Day));
        Assert.Empty(Outlook([p], [], today, expected: [coming with { Day = D(3, 18), Late = true }]).Runs);
        // it came early: one run, on the day it came
        Assert.Equal([D(3, 27)], Outlook([p], [], D(3, 27), booked: [new(Main, D(3, 27), 2000, null, true)], expected: [coming]).Runs.Select(r => r.Day));
    }

    // ---- what the contracts of the account take until the next salary. The salary is 2,480.00 on 28 December, the next one on 28 January.

    private static ExpectedItem Coming(string name, DateOnly day, decimal amount, Guid? id = null, Guid? account = null, string source = ExpectedGenerator.ContractSource, bool late = false) =>
        new(source, id ?? Guid.NewGuid(), day, -amount, "EUR", account ?? Main, null, name, late);

    private static readonly DateOnly Payday = D(12, 28), NextPay = D(1, 28, 2027);

    private static List<KeptPayment> Kept(IReadOnlyList<ExpectedItem> expected, IReadOnlyList<TransferPaid>? paid = null, Guid? sent = null) =>
        TransferPlanMath.Kept(Main, "EUR", Payday, NextPay, D(12, 30), true, expected, paid ?? [], (contract, _) => contract == sent);

    [Fact]
    public void Salary_less_the_contracts_and_what_stays_on_top_is_what_is_shared_out()
    {
        var (order, streaming) = (Guid.NewGuid(), Guid.NewGuid());
        List<ExpectedItem> expected =
        [
            Coming("Miete Beispiel", D(1, 1, 2027), 900), Coming("Strom Beispiel", D(1, 5, 2027), 39.99m),
            // a yearly one counts in the period it falls in, a planned payment like a contract
            Coming("Versicherung Beispiel", D(1, 10, 2027), 100), Coming("Geschenk Beispiel", D(1, 15, 2027), 20.01m, source: ExpectedGenerator.PlannedSource),
            // on the day of the next salary, on another account, into an own account, money coming in, a budget: none of them
            Coming("Am Gehaltstag", NextPay, 55), Coming("Anderes Konto", D(1, 2, 2027), 77, account: Extra), Coming("Dauerauftrag Sparen", D(1, 2, 2027), 300, order),
            Coming("Einnahme", D(1, 3, 2027), -10), Coming("Budget", D(1, 3, 2027), 250, source: ExpectedGenerator.BudgetSource),
        ];
        // booked the day after the salary: still of this salary, and once
        List<TransferPaid> paid = [new(Main, D(12, 29), 11.90m, "EUR", streaming, "Streaming Beispiel"), new(Main, D(12, 27), 8, "EUR", streaming, "Vor dem Gehalt"), new(Main, D(12, 29), 300, "EUR", order, "Dauerauftrag Sparen")];
        var kept = Kept(expected, paid, order);
        Assert.Equal(["Streaming Beispiel", "Miete Beispiel", "Strom Beispiel", "Versicherung Beispiel", "Geschenk Beispiel"], kept.Select(k => k.Name));
        Assert.Equal(1071.90m, kept.Sum(k => k.Amount));
        TransferPart[] parts = [Fixed(0, Saving, 300), Rest(1, Shared)];
        Assert.Equal([300m, 908.10m], TransferPlanMath.Amounts(parts, 200, 2480, salary: true, 1071.90m));
        Assert.Equal(0m, TransferPlanMath.Short(2480, 200, 1071.90m, [300, 908.10m]));
        // a percentage stays one of the whole salary
        Assert.Equal([248m, 960.10m], TransferPlanMath.Amounts([Share(0, Saving, 10), Rest(1, Shared)], 200, 2480, salary: true, 1071.90m));
    }

    [Fact]
    public void Only_what_a_plan_sends_anyway_is_left_out_of_the_contracts()
    {
        var plan = Plan("after_income", [Fixed(0, Saving, 300)]);
        var other = Plan("day", [Fixed(0, Extra, 50), Rest(1, Shared)], day: 1);
        Assert.True(TransferPlanMath.Sends(plan, [plan, other], Saving, 250));
        // another plan from the account: a fixed amount to the cent, a rest of any amount
        Assert.True(TransferPlanMath.Sends(plan, [plan, other], Extra, 50));
        Assert.False(TransferPlanMath.Sends(plan, [plan, other], Extra, 60));
        Assert.True(TransferPlanMath.Sends(plan, [plan, other], Shared, 60));
        Assert.False(TransferPlanMath.Sends(plan, [plan, other with { Active = false }], Shared, 60));
        Assert.False(TransferPlanMath.Sends(plan, [plan, other with { From = Extra }], Shared, 60));
        Assert.False(TransferPlanMath.Sends(plan, [plan], Guid.NewGuid(), 250));
    }

    [Fact]
    public void Cards_on_the_account_and_contracts_without_one_are_named_and_not_kept()
    {
        var loose = Guid.NewGuid();
        List<ExpectedItem> expected =
        [
            new(ExpectedGenerator.CardSource, Extra, D(1, 3, 2027), -320, "EUR", Main, null, "Karte", false, About: true),
            new(ExpectedGenerator.ContractSource, loose, D(1, 5, 2027), -20, "EUR", null, null, "Ohne Konto", false),
            new(ExpectedGenerator.ContractSource, Guid.NewGuid(), D(1, 6, 2027), -25, "EUR", null, null, "Auch ohne", false),
            new(ExpectedGenerator.ContractSource, Guid.NewGuid(), NextPay, -99, "EUR", null, null, "Danach", false),
        ];
        var beside = TransferPlanMath.Beside(Main, "EUR", Payday, NextPay, expected);
        Assert.Equal(new CardDue(Extra, D(1, 3, 2027), 320, true), Assert.Single(beside.Cards));
        Assert.Equal((2, 45m), (beside.Loose, beside.LooseSum));
        Assert.Empty(Kept(expected));
    }

    [Fact]
    public void More_contracts_than_salary_share_out_nothing_and_fixed_amounts_stay()
    {
        TransferPart[] parts = [Fixed(0, Saving, 300), Share(1, Extra, 10), Rest(2, Shared)];
        Assert.Equal([300m, 0m, 0m], TransferPlanMath.Amounts(parts, 200, 1000, salary: true, 1071.90m));
        Assert.Equal(571.90m, TransferPlanMath.Short(1000, 200, 1071.90m, [300, 0, 0]));
        // without contracts a plan does what it did
        Assert.Equal([300m, 100m, 0m], TransferPlanMath.Amounts(parts, 1200, 1000, salary: true));
    }

    [Fact]
    public void The_period_ends_with_the_next_salary_and_without_one_after_a_month()
    {
        Assert.Equal(NextPay, TransferPlanMath.PeriodEnd(Payday, [new(Payday, 2480), new(NextPay, 2480), new(D(2, 26, 2027), 2480)]));
        Assert.Equal(NextPay, TransferPlanMath.PeriodEnd(Payday, [new(Payday, 2480)]));
        // one salary was not booked: the one after it is no next one
        Assert.Equal(NextPay, TransferPlanMath.PeriodEnd(Payday, [new(D(2, 26, 2027), 2480)]));
    }

    [Fact]
    public void A_monthly_plan_keeps_from_the_balance_only_what_still_comes()
    {
        var plan = Plan("day", [Rest(0, Saving)], day: 2, keep: 200) with { KeepContracts = true, CreatedOn = D(1, 1) };
        var data = new TransferData([plan], [], [], [], new Dictionary<string, string>(), Paid: [new(Main, D(12, 29), 11.90m, "EUR", Guid.NewGuid(), "Schon gebucht")]);
        // the balance of 2 January holds what goes off up to that day
        List<ExpectedItem> expected = [Coming("Miete Beispiel", D(1, 2, 2027), 900), Coming("Strom Beispiel", D(1, 5, 2027), 40), Coming("Nächster Monat", D(2, 2, 2027), 70), Coming("Überfällig", D(12, 27), 15, late: true)];
        var run = TransferOutlook.Of(data, expected, (_, _) => 1000, D(12, 30), D(1, 10, 2027)).Runs[^1];
        Assert.Equal((D(1, 2, 2027), 40m, 760m), (run.Day, run.Contracts!.Value, run.Parts[0].Amount!.Value));
    }

    [Fact]
    public void After_a_salary_the_run_leaves_the_contracts_until_the_next_one()
    {
        var salary = Guid.NewGuid();
        var plan = Plan("after_income", [Fixed(0, Saving, 300), Rest(1, Shared)], delay: 2, keep: 200) with { KeepContracts = true, CreatedOn = D(12, 1) };
        var data = new TransferData([plan], [], [new(Main, Payday, 2480, salary, true)], [new(salary, Main, true, 2480)], new Dictionary<string, string>(), Paid: [new(Main, D(12, 29), 11.90m, "EUR", Guid.NewGuid(), "Streaming Beispiel")]);
        List<ExpectedItem> expected = [Coming("Miete Beispiel", D(1, 1, 2027), 1060), new(ExpectedGenerator.ContractSource, salary, NextPay, 2480, "EUR", Main, null, "Gehalt", false), Coming("Miete Beispiel", D(2, 1, 2027), 1060)];
        var runs = TransferOutlook.Of(data, expected, (_, _) => null, D(12, 30), D(1, 31, 2027)).Runs;
        Assert.Equal([D(12, 30), D(1, 30, 2027)], runs.Select(r => r.Day));
        Assert.Equal((1071.90m, 908.10m), (runs[0].Contracts!.Value, runs[0].Parts[1].Amount!.Value));
        Assert.Equal((1060m, 920m), (runs[1].Contracts!.Value, runs[1].Parts[1].Amount!.Value));
    }
}
