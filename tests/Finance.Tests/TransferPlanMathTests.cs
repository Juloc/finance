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
}
