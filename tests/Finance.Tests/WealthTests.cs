using Finance.Balances;
using Finance.Loans;
using Finance.Rates;
using Finance.Wealth;

namespace Finance.Tests;

/// <summary>
/// The pure parts of milestone 5 (ARCHITECTURE 15.3 to 15.5): the schedule of a loan with its rounding, its last payment and the 31 January, the debt on a day rolled from the newest figure, the balance walk with
/// the document's worked example, the net worth's sum (a negative balance counts, a missing part is named), the facts of an asset and the days of a series. Invented figures only.
/// </summary>
public class WealthTests
{
    private static DateOnly D(string s) => DateOnly.Parse(s);

    // ---- the schedule

    [Fact]
    public void A_schedule_pays_the_interest_of_each_period_and_the_last_payment_is_the_balance_plus_its_interest()
    {
        var plan = new LoanPlan(12m, 100m, "monthly", 1, D("2026-02-01"));
        var schedule = Amortization.Build(1000m, D("2026-01-15"), plan).Value;
        Assert.Equal(10.00m, schedule.Rows[0].Interest);                           // 1 000 × 12 % / 12
        Assert.Equal(90.00m, schedule.Rows[0].Principal);
        Assert.Equal(910.00m, schedule.Rows[0].Remaining);
        Assert.Equal(D("2026-02-01"), schedule.Rows[0].Day);
        var last = schedule.Rows[^1];
        Assert.Equal(0m, last.Remaining);
        Assert.True(last.Payment <= 100m && last.Payment > 0m);
        Assert.Equal(last.Day, schedule.PayoffOn);
        Assert.Equal(1000m, schedule.Rows.Sum(r => r.Principal));                  // the whole debt is paid, no cent left or made
        Assert.Equal(schedule.Rows.Sum(r => r.Interest), schedule.TotalInterest);
        Assert.Equal(schedule.Rows.Sum(r => r.Payment), 1000m + schedule.TotalInterest);
    }

    [Fact]
    public void Interest_is_rounded_half_away_from_zero_at_every_step()
    {
        // 100.50 × 6 % / 12 = 0.5025 → 0.50; 1.5 % of 10.00 a month = 0.0125 → 0.01
        Assert.Equal(0.50m, Amortization.Build(100.50m, D("2026-01-01"), new(6m, 50m, "monthly", 1, D("2026-02-01"))).Value.Rows[0].Interest);
        var half = Amortization.Build(100m, D("2026-01-01"), new(6m, 50m, "monthly", 1, D("2026-02-01")));
        Assert.Equal(0.50m, half.Value.Rows[0].Interest);
        Assert.Equal(0.01m, Amortization.Build(10m, D("2026-01-01"), new(1.5m, 5m, "monthly", 1, D("2026-02-01"))).Value.Rows[0].Interest);
    }

    [Fact]
    public void The_days_are_counted_from_the_first_payment_so_a_month_end_does_not_drift()
    {
        var rows = Amortization.Build(300m, D("2026-01-01"), new(0m, 100m, "monthly", 1, D("2026-01-31"))).Value.Rows;
        Assert.Equal([D("2026-01-31"), D("2026-02-28"), D("2026-03-31")], rows.Select(r => r.Day));   // FullWorth stepped from the previous day: 31 Jan, 28 Feb, 28 Mar
    }

    [Fact]
    public void A_loan_without_interest_is_paid_in_equal_parts_and_a_weekly_plan_with_an_interval_steps_by_it()
    {
        var rows = Amortization.Build(300m, D("2026-01-01"), new(0m, 100m, "monthly", 1, D("2026-02-01"))).Value.Rows;
        Assert.Equal(3, rows.Count);
        Assert.All(rows, r => Assert.Equal(0m, r.Interest));
        var biweekly = Amortization.Build(200m, D("2026-01-01"), new(0m, 100m, "weekly", 2, D("2026-01-05"))).Value.Rows;
        Assert.Equal([D("2026-01-05"), D("2026-01-19")], biweekly.Select(r => r.Day));
    }

    [Fact]
    public void A_payment_that_does_not_cover_the_interest_and_a_schedule_without_end_are_refused_as_values_not_exceptions()
    {
        Assert.Equal("loan.payment_too_low", Amortization.Build(100_000m, D("2026-01-01"), new(12m, 1000m, "monthly", 1, D("2026-02-01"))).Error!.Code);   // interest 1 000: no progress
        Assert.Equal("loan.schedule_too_long", Amortization.Build(1_000_000m, D("2026-01-01"), new(0.1m, 100.01m, "weekly", 1, D("2026-02-01"))).Error!.Code);
        Assert.Empty(Amortization.Build(0m, D("2026-01-01"), new(5m, 100m, "monthly", 1, D("2026-02-01"))).Value.Rows);
    }

    // ---- the debt on a day

    [Fact]
    public void The_debt_is_the_newest_figure_rolled_by_the_plan_and_a_new_figure_rebases_it()
    {
        var plan = new LoanPlan(0m, 100m, "monthly", 1, D("2026-02-01"));
        var line = new LoanTimeline([new(D("2026-01-15"), 1000m)], plan);
        Assert.Null(line.At(D("2026-01-14")));                                      // before the first figure: no debt, not zero
        Assert.Equal((1000m, false), line.At(D("2026-01-20")));                     // as entered, no payment yet
        Assert.Equal((900m, true), line.At(D("2026-02-01")));
        Assert.Equal((700m, true), line.At(D("2026-04-15")));                       // three payments
        // a special repayment: the stated figure of 500 on 2026-03-10 is a measurement and the plan rolls from it
        var rebased = new LoanTimeline([new(D("2026-01-15"), 1000m), new(D("2026-03-10"), 500m)], plan);
        Assert.Equal((800m, true), rebased.At(D("2026-03-09")));
        Assert.Equal((500m, false), rebased.At(D("2026-03-10")));
        Assert.Equal((400m, true), rebased.At(D("2026-04-01")));
    }

    [Fact]
    public void Without_a_plan_the_figure_stands_as_it_is_and_a_plan_that_cannot_run_does_not_hide_the_figure()
    {
        Assert.Equal((250m, false), new LoanTimeline([new(D("2026-01-15"), 250m)], null).At(D("2027-01-01")));
        var broken = new LoanTimeline([new(D("2026-01-15"), 100_000m)], new LoanPlan(12m, 10m, "monthly", 1, D("2026-02-01")));
        Assert.Equal((100_000m, false), broken.At(D("2026-06-01")));
    }

    // ---- the balance walk

    [Fact]
    public void The_balance_walk_gives_the_documents_worked_example()
    {
        var sums = new[] { (D("2026-03-03"), -50m), (D("2026-03-02"), 200m), (D("2026-03-01"), -30m) };
        var walk = new BalanceWalk([(D("2026-03-03"), 1000m)], sums);
        Assert.Equal([1000m, 1050m, 850m], [walk.At(D("2026-03-03"))!.Value, walk.At(D("2026-03-02"))!.Value, walk.At(D("2026-03-01"))!.Value]);
        Assert.Null(walk.At(D("2026-02-28")));                                      // nothing before the first day, and that is no missing amount
        // a measured 1 100 on day 2: the walk re-anchors on it, the 50 the booking does not explain is visible and not smoothed
        var measured = new BalanceWalk([(D("2026-03-02"), 1100m), (D("2026-03-03"), 1000m)], sums);
        Assert.Equal([1000m, 1100m, 900m], [measured.At(D("2026-03-03"))!.Value, measured.At(D("2026-03-02"))!.Value, measured.At(D("2026-03-01"))!.Value]);
    }

    [Fact]
    public void The_balance_walk_agrees_with_the_one_of_the_day_ends_on_every_day()
    {
        var rng = new Random(7);
        var days = Enumerable.Range(0, 90).Select(i => D("2026-01-01").AddDays(i)).ToArray();
        var sums = days.Where(_ => rng.Next(3) > 0).Select(d => (d, (decimal)rng.Next(-5000, 5000) / 100m)).ToArray();
        var anchors = new[] { (D("2026-02-10"), 1234.56m), (D("2026-03-20"), 99.99m) };
        var walk = new BalanceWalk(anchors, sums);
        foreach (var d in days.Where(d => d >= walk.FirstDay)) Assert.Equal(BalanceHistory.At(anchors, sums, d), walk.At(d));
    }

    [Fact]
    public void An_account_with_only_bookings_starts_on_its_first_booking_and_one_with_nothing_has_no_day()
    {
        Assert.Equal(D("2026-03-01"), new BalanceWalk([(D("2026-03-05"), 10m)], [(D("2026-03-01"), 1m)]).FirstDay);
        Assert.Null(new BalanceWalk([], []).FirstDay);
        Assert.Null(new BalanceWalk([], []).At(D("2026-03-01")));
    }

    // ---- the net worth

    private static SourceValue Source(string kind, string group, string currency, decimal? amount, string name = "x") => new(kind, group, Guid.NewGuid(), null, null, name, currency, amount);

    [Fact]
    public void The_net_worth_adds_up_negative_balances_and_debts_and_names_a_part_it_could_not_convert()
    {
        var book = new RateBook([(D("2026-03-02"), "USD", 1.1m)]);
        var sources = new[]
        {
            Source("account", "accounts", "EUR", 1000m), Source("account", "accounts", "EUR", -200m), Source("account", "accounts", "USD", 110m),
            Source("loan", "debts", "EUR", -300m), Source("account", "accounts", "JPY", 5000m),
        };
        var today = NetWorth.Today(sources, book, "EUR", D("2026-03-02"));
        Assert.False(today.Total.Complete);
        Assert.Equal("600", today.Total.Amount);                                    // 1000 − 200 + 100 − 300; the yen is left out and named
        Assert.Equal(1, today.Total.Missing["JPY"]);
        Assert.Equal(["accounts", "debts"], today.Parts.Select(p => p.Group));
        Assert.Equal("-300", today.Parts.Single(p => p.Group == "debts").Total.Amount);   // a debt is a line of its own, with its minus
        Assert.Equal(["EUR 500", "JPY 5000", "USD 110"], today.Holdings.Select(h => h.Currency + " " + h.Amount));    // the facts under the derived number
    }

    [Fact]
    public void Every_thing_is_listed_with_its_amount_and_the_list_adds_up_to_the_total()
    {
        var book = new RateBook([(D("2026-03-02"), "USD", 1.1m)]);
        var today = NetWorth.Today([Source("account", "accounts", "EUR", 1000m, "a"), Source("account", "accounts", "USD", 110m, "b"), Source("loan", "debts", "EUR", -300m, "c"), Source("account", "accounts", "JPY", 5000m, "d")], book, "EUR", D("2026-03-02"));
        Assert.Equal(["a:1000", "b:100", "c:-300", "d:"], today.Items.OrderBy(i => i.Name).Select(i => i.Name + ":" + i.Amount?.ToString("0.##", System.Globalization.CultureInfo.InvariantCulture)));
        Assert.Equal(today.Total.Amount, today.Items.Sum(i => i.Amount ?? 0).ToString("0.##", System.Globalization.CultureInfo.InvariantCulture));
    }

    [Fact]
    public void The_change_leaves_out_what_a_later_account_brought_and_is_absent_when_an_end_is_a_gap()
    {
        static SeriesPoint P(string day, string? total) => new(D(day), total, true, null);
        SeriesPoint[] points = [P("2026-01-01", "100"), P("2026-02-01", "5000"), P("2026-03-01", "5250.50")];
        Assert.Equal(5150.50m, NetWorth.Change(points, 0));
        Assert.Equal(250.50m, NetWorth.Change(points, 4900m));
        Assert.Null(NetWorth.Change([P("2026-01-01", null), .. points[1..]], 0));
        Assert.Null(NetWorth.Change([.. points[..2], P("2026-03-01", null)], 0));
        Assert.Null(NetWorth.Change([points[0]], 0));
        Assert.Null(NetWorth.Change([], 0));
    }

    [Fact]
    public void An_unvalued_source_is_left_out_and_named_by_what_it_is()
    {
        var sources = new[] { Source("account", "accounts", "EUR", 10m), new SourceValue("depot", "depots", Guid.NewGuid(), null, null, "Depot", "EUR", null, "price:XX") };
        var today = NetWorth.Today(sources, RateBook.Empty, "EUR", D("2026-03-02"));
        Assert.False(today.Total.Complete);
        Assert.Equal(1, today.Total.Missing["price:XX"]);
    }

    // ---- the facts of an asset and the days of a series

    [Fact]
    public void The_facts_of_an_asset_are_a_fixed_list_per_kind()
    {
        static System.Text.Json.JsonElement J(string s) => System.Text.Json.JsonDocument.Parse(s).RootElement.Clone();
        Assert.Equal("""{"areaM2":92.5,"usage":"own"}""", AssetFacts.Check("real_estate", J("""{"areaM2":92.5,"usage":" own ","builtYear":null,"x":null}""".Replace(""","x":null""", ""))).Value);
        Assert.Equal("{}", AssetFacts.Check("other", null).Value);
        foreach (var (kind, bad) in new[] { ("vehicle", """{"areaM2":5}"""), ("real_estate", """{"areaM2":"big"}"""), ("real_estate", """{"areaM2":-1}"""), ("receivable", """{"dueOn":"soon"}"""), ("other", """{"anything":1}"""), ("real_estate", "[]") })
            Assert.Equal("asset.facts_invalid", AssetFacts.Check(kind, J(bad)).Error!.Code);
        Assert.Equal("asset.facts_invalid", AssetFacts.Check("vehicle", J($$"""{"make":"{{new string('x', 101)}}"}""")).Error!.Code);
    }

    [Fact]
    public void A_series_has_the_last_day_of_each_step_and_the_last_day_asked_and_years_are_thinned()
    {
        Assert.Equal(["2026-03-01", "2026-03-08", "2026-03-10"], WealthService.Days(D("2026-02-23"), D("2026-03-10"), "week").Select(d => d.ToString("yyyy-MM-dd")));   // Sundays and the end
        Assert.Equal(["2026-01-31", "2026-02-28", "2026-03-10"], WealthService.Days(D("2026-01-15"), D("2026-03-10"), "month").Select(d => d.ToString("yyyy-MM-dd")));
        Assert.Equal("day", WealthService.StepFor(D("2026-01-01"), D("2026-06-01"), null));
        Assert.Equal("week", WealthService.StepFor(D("2024-01-01"), D("2026-06-01"), null));
        Assert.Equal("month", WealthService.StepFor(D("2000-01-01"), D("2026-06-01"), null));
        Assert.Equal("month", WealthService.StepFor(D("2026-01-01"), D("2026-06-01"), "month"));    // coarser is allowed, finer is not
        Assert.Equal("week", WealthService.StepFor(D("2024-01-01"), D("2026-06-01"), "day"));
    }
}
