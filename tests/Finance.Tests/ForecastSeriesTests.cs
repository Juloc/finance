using Finance.Forecast;
using Finance.Rates;

namespace Finance.Tests;

/// <summary>The forecast's series without a database (ARCHITECTURE 16.3, 16.8): the start, a late expense and a late income in the two lines, a budget spread over its days, an extra payment, several currencies summed after conversion and a missing rate. Invented figures.</summary>
public class ForecastSeriesTests
{
    private static DateOnly D(string s) => DateOnly.Parse(s);
    private static readonly DateOnly Today = D("2026-12-01");
    private static readonly RateBook Rates = new([(D("2026-12-01"), "USD", 2m)]);
    private static readonly Guid Id = Guid.NewGuid();

    private static StartFigure Start(decimal amount, string currency = "EUR", bool available = false) => new(Guid.NewGuid(), amount, currency, available);
    private static Move Fixed(string day, decimal amount, string currency = "EUR") => new("contract", Id, D(day), "x", amount, currency, false, true, true);
    private static SeriesResult Run(IReadOnlyList<StartFigure> starts, IReadOnlyList<Move> moves, string to = "2026-12-10") => ForecastSeries.Run(Today, D(to), starts, moves, Rates, "EUR", "day");
    private static decimal PlanOn(SeriesResult r, string day) => r.Points.Single(p => p.Day == D(day)).Plan;

    [Fact]
    public void The_series_starts_on_the_start_and_adds_each_move_on_its_day_in_both_lines()
    {
        var r = Run([Start(1000m)], [Fixed("2026-12-03", -100m), Fixed("2026-12-05", 300m)]);
        Assert.Equal(10, r.Points.Count);
        Assert.Equal((1000m, 900m, 1200m), (PlanOn(r, "2026-12-01"), PlanOn(r, "2026-12-03"), PlanOn(r, "2026-12-10")));
        Assert.All(r.Points, p => Assert.Equal(p.Plan, p.Fixed));
        Assert.Equal((D("2026-12-03"), 900m), (r.Lowest.Day == D("2026-12-03") ? r.Lowest.Day : default, r.Lowest.Plan));      // the lowest is the day after the debit
        Assert.Null(r.FirstNegative);
    }

    [Fact]
    public void A_late_expense_counts_in_both_lines_and_a_late_income_only_in_the_fixed_one()
    {
        var lateExpense = new Move("contract", Id, Today, "Miete", -500m, "EUR", true, true, true);
        var lateIncome = new Move("contract", Id, Today, "Gehalt", 2000m, "EUR", true, false, true);
        var r = Run([Start(1000m)], [lateExpense, lateIncome]);
        Assert.Equal((500m, 2500m), (r.Points[0].Plan, r.Points[0].Fixed));      // the salary is in the upper edge, not trusted in the plan
    }

    [Fact]
    public void A_budget_row_is_spread_evenly_over_its_days_and_is_only_in_the_plan()
    {
        var budget = new Move("budget", Id, D("2026-12-05"), "Essen", -50m, "EUR", false, true, false, D("2026-12-01"));      // 5 days of 10
        var r = Run([Start(1000m)], [budget], "2026-12-06");
        Assert.Equal((990m, 950m, 950m), (PlanOn(r, "2026-12-01"), PlanOn(r, "2026-12-05"), PlanOn(r, "2026-12-06")));
        Assert.All(r.Points, p => Assert.Equal(1000m, p.Fixed));      // the upper edge has no budget spending
        // a budget row that closes after the horizon still spends its share inside it
        var far = new Move("budget", Id, D("2026-12-31"), "Essen", -310m, "EUR", false, true, false, D("2026-12-01"));
        Assert.Equal(1000m - 10m * 10, PlanOn(Run([Start(1000m)], [far], "2026-12-10"), "2026-12-10"));
        // a period that began before today is spread from today on
        var begun = new Move("budget", Id, D("2026-12-04"), "Essen", -40m, "EUR", false, true, false, D("2026-11-20"));
        Assert.Equal(960m, PlanOn(Run([Start(1000m)], [begun], "2026-12-06"), "2026-12-04"));
    }

    [Fact]
    public void Currencies_are_added_after_conversion_and_a_missing_rate_leaves_the_part_out_and_names_it()
    {
        var r = Run([Start(1000m), Start(200m, "USD")], [Fixed("2026-12-02", -20m, "USD")]);
        Assert.Equal((1100m, 1090m), (PlanOn(r, "2026-12-01"), PlanOn(r, "2026-12-02")));      // 200 USD at 2 per euro is 100, 20 USD is 10
        Assert.Empty(r.Missing);
        var lost = Run([Start(1000m), Start(50m, "CHF")], [Fixed("2026-12-02", -10m, "CHF"), Fixed("2026-12-02", -1m)]);
        Assert.Equal(["CHF"], lost.Missing);
        Assert.Equal(999m, PlanOn(lost, "2026-12-02"));      // the CHF parts are not 1:1 and not 0: they are not there, and the answer says so
    }

    [Fact]
    public void The_first_negative_day_and_a_series_thinned_to_weeks_keep_the_first_and_the_last_day()
    {
        var r = Run([Start(100m)], [Fixed("2026-12-04", -150m)]);
        Assert.Equal((D("2026-12-04"), -50m), (r.FirstNegative!.Day, r.FirstNegative.Plan));
        var weeks = ForecastSeries.Run(Today, D("2027-12-31"), [Start(0m)], [], Rates, "EUR", "week");
        Assert.Equal(Today, weeks.Points[0].Day);
        Assert.Equal(D("2027-12-31"), weeks.Points[^1].Day);
        Assert.True(weeks.Points.Count < 60);
        Assert.Equal("week", ForecastSeries.StepFor(Today, D("2027-12-31"), null));
        Assert.Equal("day", ForecastSeries.StepFor(Today, D("2027-01-01"), null));
    }

    [Fact]
    public void The_moves_of_a_day_name_their_source_and_a_budget_its_daily_share()
    {
        var budget = new Move("budget", Id, D("2026-12-05"), "Essen", -50m, "EUR", false, true, false, D("2026-12-01"));
        var on = ForecastSeries.MovesOn(D("2026-12-03"), Today, [budget, Fixed("2026-12-03", -5m), Fixed("2026-12-04", -1m)]);
        Assert.Equal([("budget", -10m), ("contract", -5m)], on.Select(m => (m.Move.Source, m.Amount)));
    }
}
