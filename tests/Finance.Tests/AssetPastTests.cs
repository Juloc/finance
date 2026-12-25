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
}
