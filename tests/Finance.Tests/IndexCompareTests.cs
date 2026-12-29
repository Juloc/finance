using Finance.Depot;
using Finance.Rates;

namespace Finance.Tests;

/// <summary>The same money in an index fund (ARCHITECTURE 15.4), pure, with worked numbers. All figures are invented.</summary>
public class IndexCompareTests
{
    private static readonly Guid Fund = Guid.NewGuid();
    private static DateOnly D(string s) => DateOnly.Parse(s, System.Globalization.CultureInfo.InvariantCulture);
    private static DatedCashFlow In(string day, decimal amount) => new(D(day), -amount);
    private static DatedCashFlow Out(string day, decimal amount) => new(D(day), amount);

    private static PriceBook Book(string currency, params (string Day, decimal Price)[] prices) => new(prices.Select(p => new PriceRow(Fund, D(p.Day), "market", p.Price, currency)));

    /// <summary>5 January at 100, then the month ends at 100 and today (10 March) at <paramref name="today"/>.</summary>
    private static PriceBook Flat(decimal today) => Book("EUR", ("2026-01-05", 100m), ("2026-01-31", 100m), ("2026-02-28", 100m), ("2026-03-10", today));

    private static IndexComparison Run(IReadOnlyList<DatedCashFlow> flows, PriceBook book, Func<DateOnly, decimal?> depot, IReadOnlyList<DatedCashFlow>? dividends = null, string today = "2026-03-10", RateBook? rates = null) =>
        IndexCompare.Compare(flows, dividends ?? [], book, Fund, rates ?? RateBook.Empty, "EUR", depot, D(today));

    [Theory]
    [InlineData(80, 800, 500)]       // the index fell: 10 pieces at 80
    [InlineData(150, 1500, -200)]    // the index rose further than the depot
    public void One_purchase_the_index_up_more_and_less(int price, int index, int difference)
    {
        var r = Run([In("2026-01-05", 1000m)], Flat(price), _ => 1300m).Result!;
        Assert.Equal((1300m, (decimal)index, 1000m, (decimal)difference, difference / 1000m), (r.Depot, r.Index, r.PaidIn, r.Difference, r.Share!.Value));
        Assert.Equal(D("2026-01-05"), r.From);
        Assert.Equal([D("2026-01-05"), D("2026-01-31"), D("2026-02-28"), D("2026-03-10")], r.Course.Select(p => p.Day));
        Assert.Equal((1300m, 1000m), (r.Course[1].Depot, r.Course[1].Index));
    }

    [Fact]
    public void Two_purchases_on_two_days_buy_pieces_at_each_days_price()
    {
        var book = Book("EUR", ("2026-01-05", 100m), ("2026-01-31", 100m), ("2026-02-02", 125m), ("2026-02-28", 125m), ("2026-03-10", 150m));
        var r = Run([In("2026-01-05", 1000m), In("2026-02-02", 1000m)], book, _ => 2500m).Result!;
        Assert.Equal((2700m, 2000m, -200m), (r.Index, r.PaidIn, r.Difference));                   // 10 + 8 pieces at 150
    }

    [Fact]
    public void A_sale_takes_out_the_same_money()
    {
        var book = Book("EUR", ("2026-01-05", 100m), ("2026-01-31", 100m), ("2026-02-02", 120m), ("2026-02-28", 120m), ("2026-03-10", 130m));
        var r = Run([In("2026-01-05", 1000m), Out("2026-02-02", 600m)], book, _ => 700m).Result!;
        Assert.Equal((650m, 1000m, null), (r.Index, r.PaidIn, r.Floored));                          // 10 - 600/120 = 5 pieces at 130
    }

    [Fact]
    public void The_index_holding_never_falls_below_zero_and_the_day_is_said()
    {
        var r = Run([In("2026-01-05", 1000m), Out("2026-02-28", 1500m), In("2026-03-10", 200m)], Flat(100m), _ => 200m).Result!;
        Assert.Equal((D("2026-02-28"), 200m), (r.Floored!.Value, r.Index));                        // 0 after the sale, then 2 new pieces
        Assert.Equal(0m, r.Course.Single(p => p.Day == D("2026-02-28")).Index);
        // 500 came out of the depot that the index did not have: the depot is ahead by them, in the figure and on the line
        Assert.Equal((500m, 500m), (r.Short, r.Difference));
        Assert.Equal(700m, r.Course[^1].Depot);                                                     // 200 held and the 500
    }

    [Fact]
    public void Dividends_are_added_to_the_depot_and_not_invested_again()
    {
        var r = Run([In("2026-01-05", 1000m)], Flat(100m), _ => 1000m, [new(D("2026-02-10"), 50m)]).Result!;
        Assert.Equal((1000m, 50m, 1000m, 50m), (r.Depot, r.Dividends, r.Index, r.Difference));
        Assert.Equal((1000m, 1050m), (r.Course.Single(p => p.Day == D("2026-01-31")).Depot, r.Course.Single(p => p.Day == D("2026-02-28")).Depot));
    }

    [Fact]
    public void A_price_older_than_seven_days_is_no_price()
    {
        var old = Book("EUR", ("2026-01-01", 100m));
        Assert.Equal(IndexCompare.NoPrice, Run([In("2026-01-09", 1000m)], old, _ => 1000m, today: "2026-01-09").Reason);        // eight days
        Assert.NotNull(Run([In("2026-01-08", 1000m)], old, _ => 1000m, today: "2026-01-08").Result);                            // seven days
        Assert.Equal(IndexCompare.PriceGap, Run([In("2026-01-02", 1000m)], old, _ => 1000m).Reason);                            // today has none
    }

    [Fact]
    public void Prices_are_converted_at_the_days_rate_and_a_missing_rate_gives_a_reason()
    {
        var usd = Book("USD", ("2026-01-05", 125m), ("2026-01-31", 125m));
        var flows = new[] { In("2026-01-05", 1000m) };
        var missing = Run(flows, usd, _ => 1000m, today: "2026-01-31");
        Assert.Equal((IndexCompare.NoRate, "USD"), (missing.Reason, missing.Currency));
        var rates = new RateBook([(D("2026-01-05"), "USD", 1.25m), (D("2026-01-31"), "USD", 1.0m)]);
        Assert.Equal(1250m, Run(flows, usd, _ => 1000m, today: "2026-01-31", rates: rates).Result!.Index);                      // 10 pieces, 125 USD = 125 EUR today
    }

    [Fact]
    public void Flows_before_the_first_price_are_named_and_what_was_held_goes_in_with_its_value()
    {
        var book = Book("EUR", ("2026-02-02", 100m), ("2026-02-28", 100m), ("2026-03-10", 110m));
        var flows = new[] { In("2025-06-02", 400m), In("2026-02-02", 500m) };
        var r = Run(flows, book, day => day == D("2026-02-01") ? 600m : 1300m).Result!;
        Assert.Equal((D("2026-02-02"), 1100m, 1210m), (r.From, r.PaidIn, r.Index));                                              // 600 held + 500, 11 pieces at 110
        Assert.Equal([In("2025-06-02", 400m)], r.Earlier);
        Assert.Equal(IndexCompare.NoDepotValue, Run(flows, book, day => day == D("2026-02-01") ? null : 1300m).Reason);
    }

    [Fact]
    public void A_month_end_without_a_depot_value_is_left_out_and_today_without_one_gives_no_figure()
    {
        var r = Run([In("2026-01-05", 1000m)], Flat(100m), day => day == D("2026-01-31") ? null : 1000m).Result!;
        Assert.DoesNotContain(r.Course, p => p.Day == D("2026-01-31"));
        Assert.Equal(IndexCompare.NoDepotValue, Run([In("2026-01-05", 1000m)], Flat(100m), day => day == D("2026-03-10") ? null : 1000m).Reason);
        Assert.Equal(IndexCompare.NoFlows, Run([], Flat(100m), _ => 1000m).Reason);
    }

    [Fact]
    public void Both_lines_start_with_the_same_money_and_a_deposit_is_no_gain()
    {
        // the price never moves; the depot is worth 5 less than was paid (a fee) on the day of the first purchase
        var flows = new[] { In("2026-01-05", 1005m), In("2026-02-02", 1000m) };
        var book = Book("EUR", ("2026-01-05", 100m), ("2026-02-01", 100m), ("2026-02-02", 100m), ("2026-03-10", 100m));
        var course = Run(flows, book, day => day < D("2026-02-02") ? 1000m : 2000m).Result!.Course;
        Assert.Equal((1005m, 1005m), (course[0].Depot, course[0].Index));
        Assert.Equal([-5m, -5m, -5m], course.Skip(1).Select(p => p.Depot - p.Index));               // before, on and after the deposit: the same gap
    }

    [Fact]
    public void A_day_without_a_price_of_its_own_takes_the_last_one_and_before_the_first_price_there_is_no_line()
    {
        var book = Book("EUR", ("2026-01-05", 100m), ("2026-01-07", 110m), ("2026-01-09", 120m));
        var r = Run([In("2026-01-05", 1000m)], book, day => day < D("2026-01-07") ? null : 1000m, today: "2026-01-12").Result!;
        Assert.Equal(D("2026-01-05"), r.From);
        Assert.Equal([D("2026-01-07"), D("2026-01-09"), D("2026-01-12")], r.Course.Select(p => p.Day));
        Assert.Equal((1100m, 1200m), (r.Course[0].Index, r.Course[^1].Index));                      // today has no price: the one of the 9th
        Assert.Equal(1000m, r.Course[0].Depot);
    }

    [Fact]
    public void A_long_course_is_thinned_evenly_and_keeps_its_ends_and_its_order()
    {
        var all = Enumerable.Range(0, 1000).ToList();
        var kept = IndexCompare.Thin(all, IndexCompare.MaxPoints);
        Assert.Equal((IndexCompare.MaxPoints, 0, 999), (kept.Count, kept[0], kept[^1]));
        Assert.All(kept.Zip(kept.Skip(1)), pair => Assert.InRange(pair.Second - pair.First, 5, 6));
        Assert.Equal(all.Take(180), IndexCompare.Thin(all.Take(180).ToList(), IndexCompare.MaxPoints));

        var days = Enumerable.Range(0, 400).Select(n => D("2025-01-01").AddDays(n)).ToList();
        var book = Book("EUR", [.. days.Select(d => (d.ToString("yyyy-MM-dd"), 100m))]);
        var course = Run([In("2025-01-01", 1000m)], book, _ => 1000m, today: "2026-02-04").Result!.Course;
        Assert.Equal((IndexCompare.MaxPoints, days[0], days[^1]), (course.Count, course[0].Day, course[^1].Day));
    }
}
