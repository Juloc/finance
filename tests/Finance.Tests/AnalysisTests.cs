using Finance.Analysis;
using Finance.Categories;
using Finance.Rates;

namespace Finance.Tests;

/// <summary>The periods and the sums of the analysis without a database (ARCHITECTURE 16.1, 16.8): each period, a partial one and its same-days comparison, the pay cycle with a 31, the spend and savings rules, the tree, the merchants. Invented figures only.</summary>
public class AnalysisTests
{
    private static DateOnly D(string s) => DateOnly.Parse(s);
    private static readonly DateOnly Today = D("2026-12-14");
    private static readonly RateBook Rates = new([(D("2026-12-01"), "USD", 1.25m)]);

    [Fact]
    public void A_period_that_has_not_ended_is_partial_and_is_compared_with_the_same_days_of_the_previous_one()
    {
        var month = Periods.Resolve("month", null, Today)!;
        Assert.Equal((D("2026-12-01"), D("2026-12-31"), D("2026-12-14"), true), (month.From, month.To, month.Through, month.Partial));
        Assert.Equal((D("2026-11-01"), D("2026-11-14")), (month.PreviousFrom!.Value, month.PreviousThrough!.Value));      // 14 days of December against 14 days of November
        var done = Periods.Resolve("month", D("2026-10-20"), Today)!;
        Assert.False(done.Partial);
        Assert.Equal((D("2026-10-31"), D("2026-09-01"), D("2026-09-30")), (done.Through, done.PreviousFrom!.Value, done.PreviousThrough!.Value));
        // a previous month shorter than the days asked ends where it ends
        var march = Periods.Resolve("month", D("2026-03-31"), D("2026-03-31"))!;
        Assert.Equal((D("2026-02-01"), D("2026-02-28")), (march.PreviousFrom!.Value, march.PreviousThrough!.Value));
    }

    [Fact]
    public void Week_quarter_year_last_twelve_months_custom_and_all()
    {
        var week = Periods.Resolve("week", D("2026-12-13"), Today)!;       // a Sunday: the week began on the Monday before
        Assert.Equal((D("2026-12-07"), D("2026-12-13"), D("2026-11-30")), (week.From, week.To, week.PreviousFrom!.Value));
        var quarter = Periods.Resolve("quarter", null, Today)!;
        Assert.Equal((D("2026-10-01"), D("2026-12-31"), D("2026-07-01")), (quarter.From, quarter.To, quarter.PreviousFrom!.Value));
        Assert.Equal((D("2026-01-01"), D("2025-01-01")), (Periods.Resolve("year", null, Today)!.From, Periods.Resolve("year", null, Today)!.PreviousFrom!.Value));
        var last = Periods.Resolve("last12", null, Today)!;
        Assert.Equal((D("2025-12-15"), D("2026-12-14"), false), (last.From, last.To, last.Partial));
        Assert.Equal(D("2024-12-15"), last.PreviousFrom!.Value);
        var custom = Periods.Resolve("custom", null, Today, D("2026-11-10"), D("2026-11-19"))!;
        Assert.Equal((D("2026-10-31"), D("2026-11-09")), (custom.PreviousFrom!.Value, custom.PreviousThrough!.Value));      // the ten days before
        Assert.Null(Periods.Resolve("custom", null, Today, D("2026-11-10"), D("2026-11-09")));
        Assert.Null(Periods.Resolve("custom", null, Today));
        var all = Periods.Resolve("all", null, Today, firstDay: D("2024-03-02"))!;
        Assert.Equal((D("2024-03-02"), Today, null), (all.From, all.Through, all.PreviousFrom));
        Assert.Null(Periods.Resolve("nonsense", null, Today));
    }

    [Fact]
    public void The_pay_cycle_runs_from_the_pay_day_to_the_day_before_the_next_and_a_31_falls_on_the_last_day_of_a_short_month()
    {
        Assert.Null(Periods.Resolve("pay_cycle", null, Today));      // no income contract, no pay day, no such period
        var cycle = Periods.Resolve("pay_cycle", null, Today, payDay: 28)!;
        Assert.Equal((D("2026-11-28"), D("2026-12-27"), true), (cycle.From, cycle.To, cycle.Partial));
        Assert.Equal((D("2026-10-28"), D("2026-11-13")), (cycle.PreviousFrom!.Value, cycle.PreviousThrough!.Value));      // 17 days, the same number
        var thirty1 = Periods.Resolve("pay_cycle", D("2026-03-05"), Today, payDay: 31)!;
        Assert.Equal((D("2026-02-28"), D("2026-03-30")), (thirty1.From, thirty1.To));
    }

    private static Cell C(string? key, decimal spend, decimal incoming = 0, string currency = "EUR", string? rateDay = null, decimal saved = 0, long n = 1) =>
        new(key, currency, rateDay is null ? null : D(rateDay), spend, saved, incoming, n);

    [Fact]
    public void Spending_is_the_net_clamped_once_over_the_total_and_a_refund_across_a_boundary_is_not_lost()
    {
        // January: 30 spent in one category, a refund of 80 for a December purchase in another: the total nets to zero (max(0, 30 - 80)), the second category alone is clamped to 0 in its own row
        var cells = new[] { C(KeyId("a").ToString(), -30m), C(KeyId("b").ToString(), 80m) };
        var f = AnalysisMath.Totals(cells, Rates, "EUR", Today);
        Assert.Equal(0m, f.Spending.Amount);
        var tree = new[] { Cat("a", null), Cat("b", null) };
        var rows = AnalysisMath.Categories(cells, tree, new HashSet<Guid>(), Rates, "EUR", Today, f.Spending);
        Assert.Equal(["a", "b"], rows.Select(r => tree.Single(c => c.Id == r.Id).Key));      // b holds more refunds than spending: it shows 0, never a minus
        Assert.Equal(("30", "0"), (rows[0].Total.Amount, rows[1].Total.Amount));
        // the roots can add up to more than the total: a category's own clamp is not the total's
        var more = new[] { C(KeyId("a").ToString(), -30m), C(KeyId("b").ToString(), -10m), C(KeyId("c").ToString(), 25m) };
        var tree3 = new[] { Cat("a", null), Cat("b", null), Cat("c", null) };
        var total = AnalysisMath.Totals(more, Rates, "EUR", Today);
        Assert.Equal(15m, total.Spending.Amount);
        Assert.Equal(40m, AnalysisMath.Categories(more, tree3, new HashSet<Guid>(), Rates, "EUR", Today, total.Spending).Sum(r => decimal.Parse(r.Total.Amount, System.Globalization.CultureInfo.InvariantCulture)));
    }

    [Fact]
    public void The_savings_rate_includes_what_was_set_aside_and_is_null_without_income_or_with_a_missing_rate()
    {
        var f = AnalysisMath.Totals([C(null, -600m, 1000m, saved: -100m)], Rates, "EUR", Today);
        Assert.Equal((600m, 100m, 400m, 0.4m), (f.Spending.Amount, f.SetAside.Amount, f.Saved.Amount, f.Rate));      // saved is income minus spending: the set-aside 100 is part of it, not subtracted again
        Assert.Null(AnalysisMath.Totals([C(null, -600m)], Rates, "EUR", Today).Rate);      // no income: no rate
        Assert.Equal(-0.2m, AnalysisMath.Totals([C(null, -1200m, 1000m)], Rates, "EUR", Today).Rate);      // negative, shown with its minus, not capped
        var missing = AnalysisMath.Totals([C(null, -600m, 1000m), C(null, -50m, 0m, "CHF", "2026-12-02")], Rates, "EUR", Today);
        Assert.False(missing.Spending.Complete);
        Assert.Equal(["CHF"], missing.Spending.Missing.Keys);
        Assert.Equal(600m, missing.Spending.Amount);      // a lower bound, never a smaller exact number
        Assert.Null(missing.Rate);
        var change = AnalysisMath.Change(missing, AnalysisMath.Totals([C(null, -500m, 900m)], Rates, "EUR", Today));
        Assert.Equal((null, null, "100"), (change.Spending, change.Saved, change.Income));      // a difference of a lower bound is no change
    }

    [Fact]
    public void A_foreign_row_converts_at_its_own_days_rate()
    {
        var f = AnalysisMath.Totals([C(null, -125m, 0, "USD", "2026-12-01")], Rates, "EUR", Today);
        Assert.Equal(100m, f.Spending.Amount);
    }

    private static Category Cat(string key, Guid? parent, Guid? id = null) => new(id ?? KeyId(key), key, parent, key, null, null, 0, false, null, 0, 0);
    private static Guid KeyId(string key) => new(System.Security.Cryptography.MD5.HashData(System.Text.Encoding.UTF8.GetBytes(key)));

    [Fact]
    public void The_tree_rolls_a_subtree_into_its_root_leaves_out_savings_and_shows_the_uncategorised_last()
    {
        var food = Cat("food", null);
        var groceries = Cat("groceries", food.Id);
        var savings = Cat("savings", null);
        var tree = new[] { food, groceries, savings };
        var cells = new[] { C(food.Id.ToString(), -10m), C(groceries.Id.ToString(), -30m, n: 2), C(null, -5m), C(savings.Id.ToString(), 0m, saved: -200m) };
        var total = AnalysisMath.Totals(cells, Rates, "EUR", Today);
        var rows = AnalysisMath.Categories(cells, tree, new HashSet<Guid> { savings.Id }, Rates, "EUR", Today, total.Spending);
        Assert.Equal([food.Id, null], rows.Select(r => r.Id));
        Assert.Equal(("40", "3"), (rows[0].Total.Amount, rows[0].N.ToString()));      // its own 10 plus the child's 30
        Assert.Equal([groceries.Id], rows[0].Children.Select(c => c.Id));
        Assert.Equal("0.8889", rows[0].Share);      // 40 of 45
        Assert.Equal(200m, total.SetAside.Amount);
        Assert.Equal(45m, total.Spending.Amount);      // the 200 set aside is no spending
    }

    [Fact]
    public void The_ten_biggest_merchants_then_the_rest_then_none()
    {
        var cells = Enumerable.Range(1, 12).Select(i => C(new Guid(i, 0, 0, new byte[8]).ToString(), -i * 10m)).Append(C(null, -7m)).ToList();
        var rows = AnalysisMath.Merchants(cells, Rates, "EUR", Today);
        Assert.Equal(12, rows.Count);      // ten, "Weitere", "Ohne Händler"
        Assert.Equal("120", rows[0].Total.Amount);
        Assert.True(rows[10].Other);
        Assert.Equal(("30", 2L), (rows[10].Total.Amount, rows[10].N));      // merchants 1 and 2: 10 and 20
        Assert.False(rows[11].Other);
        Assert.Null(rows[11].Id);
        Assert.Equal("7", rows[11].Total.Amount);
    }
}
