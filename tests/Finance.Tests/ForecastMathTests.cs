using Finance.Budgets;
using Finance.Forecast;
using Finance.Rates;

namespace Finance.Tests;

/// <summary>The behaviour of the forecast without a database (ForecastMath): the median ignores a one-off, a budget replaces the behaviour of its category, a contract's payments are not counted twice, a short history gives none, money stays exact.</summary>
public class ForecastMathTests
{
    private static DateOnly D(string s) => DateOnly.Parse(s);
    private static readonly DateOnly Today = D("2026-12-15");
    private static readonly RateBook Rates = new([]);
    private static readonly Guid Account = Guid.NewGuid(), Food = Guid.NewGuid(), Fun = Guid.NewGuid();
    private static readonly ISet<Guid> NoContracts = new HashSet<Guid>();

    private static HistoryRow Spend(DateOnly day, decimal amount, Guid? category = null, Guid? contract = null) => new(day, -amount, "EUR", category, Account, null, contract, true);
    private static HistoryRow Income(DateOnly day, decimal amount) => new(day, amount, "EUR", null, Account, null, null, false);

    /// <summary>A steady history: every 10 days one spend of 30 EUR for 150 days back, an income of 100 EUR every 15 days.</summary>
    private static List<HistoryRow> Steady(Guid? category = null)
    {
        var rows = new List<HistoryRow>();
        for (var back = 1; back <= 150; back += 10) rows.Add(Spend(Today.AddDays(-back), 30m, category));
        for (var back = 1; back <= 150; back += 15) rows.Add(Income(Today.AddDays(-back), 100m));
        return rows;
    }

    private static Behaviour Estimate(IEnumerable<HistoryRow> rows, IEnumerable<ScopeSet>? budgets = null, ISet<Guid>? contracts = null, DateOnly? first = null) =>
        ForecastMath.Estimate(Today, first ?? Today.AddDays(-150), rows, budgets ?? [], contracts ?? NoContracts, Rates, "EUR");

    [Fact]
    public void The_median_of_the_blocks_ignores_a_single_big_one_off()
    {
        var rows = Steady();
        var plain = Estimate(rows);
        rows.Add(Spend(Today.AddDays(-45), 4000m));
        var withOneOff = Estimate(rows);
        Assert.True(plain.Any);
        Assert.Equal(plain.SpendPerDay, withOneOff.SpendPerDay);
        Assert.True(plain.SpendPerDay > 0m && plain.IncomePerDay > 0m);
    }

    [Fact]
    public void A_big_row_above_the_95th_percentile_is_left_out_when_there_are_enough_rows()
    {
        var rows = new List<HistoryRow>();
        for (var back = 1; back <= 89; back++) rows.Add(Spend(Today.AddDays(-back), 10m));
        var plain = Estimate(rows, first: Today.AddDays(-89));
        rows.Add(Spend(Today.AddDays(-5), 9000m));
        Assert.Equal(plain.SpendPerDay, Estimate(rows, first: Today.AddDays(-89)).SpendPerDay);
    }

    [Fact]
    public void The_daily_rate_is_exact_decimal_money()
    {
        var rows = new List<HistoryRow>();
        for (var block = 0; block < 3; block++) { rows.Add(Spend(Today.AddDays(-30 * block - 3), 30m)); rows.Add(Spend(Today.AddDays(-30 * block - 4), 30m)); }
        var b = Estimate(rows, first: Today.AddDays(-90));
        Assert.Equal(("days90", 2m, 0m), (b.Basis, b.SpendPerDay, b.IncomePerDay));
    }

    [Fact]
    public void A_budget_replaces_the_behaviour_of_its_category()
    {
        var rows = Steady(Food);
        var all = Estimate(rows);
        Assert.True(all.SpendPerDay > 0m);
        var covered = Estimate(rows, [new ScopeSet([Food], [], [], [])]);
        Assert.Equal(0m, covered.SpendPerDay);
        Assert.Equal(all.SpendPerDay, Estimate(rows, [new ScopeSet([Fun], [], [], [])]).SpendPerDay);
        Assert.Equal(all.IncomePerDay, covered.IncomePerDay);
    }

    [Fact]
    public void A_contracts_matched_payments_are_not_counted_twice()
    {
        var contract = Guid.NewGuid();
        var rows = Steady();
        var before = Estimate(rows).SpendPerDay;
        for (var month = 0; month < 5; month++) rows.Add(Spend(Today.AddDays(-5 - 30 * month), 500m, null, contract));
        Assert.Equal(before, Estimate(rows, contracts: new HashSet<Guid> { contract }).SpendPerDay);
        Assert.True(Estimate(rows).SpendPerDay > before);      // without a contract (a proposal) they are behaviour
    }

    [Fact]
    public void A_reversal_of_an_expense_and_a_refund_are_no_income_but_a_salary_is()
    {
        Assert.False(ForecastMath.IsOut(2450m, false, "income.salary"));
        Assert.False(ForecastMath.IsOut(100m, false, null));      // not categorised: income
        Assert.True(ForecastMath.IsOut(25m, false, "food.groceries"));      // a reversal of an expense
        Assert.True(ForecastMath.IsOut(25m, true, null));      // a refund linked to its original
        Assert.True(ForecastMath.IsOut(25m, false, "income.refunds"));
        Assert.True(ForecastMath.IsOut(-5m, false, "income.salary"));
        // a reversal reduces the spending: a spend of 30 and a reversal of 30 leave no spending
        var rows = new List<HistoryRow>();
        for (var back = 1; back <= 60; back += 5) { rows.Add(Spend(Today.AddDays(-back), 30m)); rows.Add(new HistoryRow(Today.AddDays(-back), 30m, "EUR", null, Account, null, null, true)); }
        var b = Estimate(rows, first: Today.AddDays(-60));
        Assert.Equal((0m, 0m), (b.SpendPerDay, b.IncomePerDay));
    }

    [Fact]
    public void A_pending_row_is_stale_after_14_days()
    {
        Assert.True(ForecastMath.StalePending(Today.AddDays(-15), Today));
        Assert.False(ForecastMath.StalePending(Today.AddDays(-14), Today));
        Assert.False(ForecastMath.StalePending(null, Today));
        Assert.False(ForecastMath.StalePending(Today.AddDays(2), Today));
    }

    [Fact]
    public void The_lowest_point_counts_todays_figure()
    {
        var move = new Move("contract", Guid.NewGuid(), Today.AddDays(2), "x", 500m, "EUR", false, true, true);
        var r = ForecastSeries.Run(Today, Today.AddDays(5), [new(Guid.NewGuid(), 1000m, "EUR", false)], [move], Rates, "EUR", "day");
        Assert.Equal((Today, 1000m), (r.Lowest.Day, r.Lowest.Plan));
    }

    [Fact]
    public void An_empty_or_short_history_gives_no_behaviour()
    {
        var none = ForecastMath.Estimate(Today, null, [], [], NoContracts, Rates, "EUR");
        Assert.Equal(("none", 0m, 0m), (none.Basis, none.SpendPerDay, none.IncomePerDay));
        Assert.False(Estimate(Steady(), first: Today.AddDays(-10)).Any);
    }

    [Fact]
    public void A_currency_without_a_rate_is_left_out_and_named()
    {
        var rows = Steady();
        rows.Add(new HistoryRow(Today.AddDays(-3), -50m, "CHF", null, Account, null, null, true));
        var b = Estimate(rows);
        Assert.Equal(["CHF"], b.Missing);
        Assert.Equal(Estimate(Steady()).SpendPerDay, b.SpendPerDay);
    }

    [Fact]
    public void The_band_is_around_the_line_and_widens_with_the_square_root_of_the_months()
    {
        var rows = Steady();
        rows.Add(Spend(Today.AddDays(-20), 200m));
        var b = Estimate(rows);
        var (low1, high1) = ForecastMath.Band(b, 30);
        var (low4, high4) = ForecastMath.Band(b, 120);
        Assert.True(low1 <= 0m && high1 >= 0m);
        Assert.Equal(low1 * 2m, low4, 6);
        Assert.Equal(high1 * 2m, high4, 6);
        Assert.Equal((0m, 0m), ForecastMath.Band(Behaviour.None, 100));
    }

    [Fact]
    public void Percentile_interpolates_and_the_median_of_an_even_count_is_the_middle()
    {
        Assert.Equal(2.5m, ForecastMath.Median([1m, 2m, 3m, 4m]));
        Assert.Equal(0m, ForecastMath.Median([]));
    }

    [Fact]
    public void The_series_adds_the_behaviour_as_an_even_daily_share_and_widens_the_band()
    {
        var days = 10;
        var b = new Behaviour("days90", 3m, 1m, -30m, 30m, 3, []);
        var to = Today.AddDays(days - 1);
        var moves = new List<Move>
        {
            new(ForecastSeries.BehaviourSource, Guid.Empty, to, "", -3m * days, "EUR", false, true, false, Today),
            new(ForecastSeries.BehaviourSource, Guid.Empty, to, "", 1m * days, "EUR", false, true, false, Today),
        };
        var r = ForecastSeries.Run(Today, to, [new(Guid.NewGuid(), 1000m, "EUR", false)], moves, Rates, "EUR", "day", b);
        Assert.Equal(998m, r.Points[0].Plan);
        Assert.Equal(980m, r.Points[^1].Plan);
        Assert.Equal(r.Points[0].Plan, r.Points[0].Low);
        Assert.True(r.Points[^1].Low < r.Points[^1].Plan && r.Points[^1].High > r.Points[^1].Plan);
        Assert.Null(ForecastSeries.FirstMoveDay(Today, to, moves));
    }
}
