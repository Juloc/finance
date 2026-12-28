using Finance.Wealth;

namespace Finance.Tests;

/// <summary>What a thing was worth before its first value (pure). All figures are invented (SEC-06).</summary>
public class AssetPastTests
{
    private static DateOnly D(string s) => DateOnly.Parse(s);

    private static AssetData Flat(string? acquired, decimal? price, params (string Day, decimal Amount)[] values) => new(Guid.NewGuid(),
        new("Flat", "real_estate", "EUR", 100m, true, acquired is null ? null : D(acquired), price, "{}", ""),
        [.. values.Select(v => new Valuation(Guid.NewGuid(), v.Amount, D(v.Day), DateTimeOffset.UnixEpoch, "manual", ""))], []);

    [Fact]
    public void From_the_purchase_the_purchase_price_and_then_the_values()
    {
        var flat = Flat("2026-05-02", 300_000m, ("2026-12-01", 320_000m));
        Assert.Null(flat.At(D("2026-05-01")));
        Assert.Equal((300_000m, true), flat.At(D("2026-05-02")));
        Assert.Equal((300_000m, true), flat.At(D("2026-11-30")));
        Assert.Equal((320_000m, false), flat.At(D("2026-12-01")));
        Assert.Equal((320_000m, true), Flat("2026-05-02", null, ("2026-12-01", 320_000m)).At(D("2026-06-01")));
    }

    [Fact]
    public void Without_a_purchase_date_it_begins_with_its_loan_and_else_the_first_value_counts_for_all_the_time_before()
    {
        var flat = Flat(null, 300_000m, ("2026-12-01", 320_000m));
        Assert.Null(flat.At(D("2026-05-01"), D("2026-05-02")));
        Assert.Equal((320_000m, true), flat.At(D("2026-05-02"), D("2026-05-02")));
        Assert.Equal((320_000m, true), flat.At(D("2001-01-01")));
        Assert.Null(Flat("2026-05-02", 1m).At(D("2026-06-01")));      // no value at all: as today, it does not count
    }

    private static AssetRow Row(string share, string? acquired, string? price, params (string Day, string Amount)[] values) => new(Guid.NewGuid(), "Flat", "real_estate", "EUR", share, true, acquired is null ? null : D(acquired), price, default, "",
        values.Length == 0 ? null : new AssetValue(values[^1].Amount, values[^1].Amount, D(values[^1].Day), "manual", false), null, [], [.. values.Select(v => new ValuationRow(Guid.NewGuid(), v.Amount, D(v.Day), DateTimeOffset.UnixEpoch, "manual", ""))]);

    [Fact]
    public void The_course_runs_from_the_purchase_to_today_and_counts_only_the_share()
    {
        var points = AssetCourse.Of(Row("50", "2026-05-02", "300000.00", ("2026-12-01", "320000.00")), D("2026-12-28"));
        Assert.Equal((D("2026-05-02"), 150_000m, true), points[0]);
        Assert.Equal((D("2026-12-28"), 160_000m, false), points[^1]);
        Assert.InRange(points.Count, 2, AssetCourse.MostPoints + 1);
        Assert.Empty(AssetCourse.Of(Row("100", "2026-05-02", "300000.00"), D("2026-12-28")));
        Assert.Single(AssetCourse.Of(Row("100", null, null, ("2026-12-28", "10.00")), D("2026-12-28")));
    }

    [Fact]
    public void Since_the_purchase_is_the_gain_of_the_share_and_the_percent_of_the_price()
    {
        Assert.Equal((10_000m, 6.7m), AssetCourse.SinceBought(Row("50", null, "300000.00", ("2026-12-01", "320000.00"))));
        Assert.Equal((-25m, -25m), AssetCourse.SinceBought(Row("100", null, "100.00", ("2026-12-01", "75.00"))));
        Assert.Null(AssetCourse.SinceBought(Row("100", null, null, ("2026-12-01", "75.00"))));
        Assert.Null(AssetCourse.SinceBought(Row("100", null, "0.00", ("2026-12-01", "75.00"))));
        Assert.Null(AssetCourse.SinceBought(Row("100", null, "100.00")));
    }
}
