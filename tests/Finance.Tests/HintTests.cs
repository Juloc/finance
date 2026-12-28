using Finance.Hints;

namespace Finance.Tests;

/// <summary>The numbers behind the hints, on both sides of each (ARCHITECTURE 16.4, 16.8). Invented figures.</summary>
public class HintTests
{
    private static DateOnly D(string s) => DateOnly.Parse(s);

    [Fact]
    public void Spending_above_the_usual_needs_150_percent_of_the_median_and_50_more()
    {
        decimal[] usual = [100, 100, 100, 100, 100, 100];
        Assert.False(HintRules.SpendingAboveUsual(150m, usual));      // exactly 150 %: not above
        Assert.True(HintRules.SpendingAboveUsual(150.01m, usual));
        Assert.False(HintRules.SpendingAboveUsual(149m, usual));
        decimal[] small = [10, 10, 10, 10, 10, 10];
        Assert.False(HintRules.SpendingAboveUsual(59m, small));      // 590 % but only 49 more
        Assert.True(HintRules.SpendingAboveUsual(60m, small));      // 50 more
        Assert.False(HintRules.SpendingAboveUsual(500m, []));      // no history: a category just begun is not unusual
        Assert.False(HintRules.SpendingAboveUsual(500m, [0, 0, 0, 0, 20, 20]));      // two periods are no usual
        Assert.True(HintRules.SpendingAboveUsual(500m, [0, 0, 0, 20, 20, 20]));      // three are
        Assert.False(HintRules.SpendingAboveUsual(500m, [2, 2, 2, 2, 2, 2]));      // a usual of 2 says nothing
        Assert.True(HintRules.SpendingAboveUsual(500m, [10, 10, 10, 10, 10, 10]));      // 10 is enough
        decimal[] odd = [10, 10, 10, 10, 10, 1000];      // the median ignores the one outlier
        Assert.Equal(10m, HintRules.Median(odd));
        Assert.Equal(15m, HintRules.Median([10m, 20m]));
    }

    [Fact]
    public void A_deadline_counts_from_today_to_three_months_and_a_valuation_is_old_after_12_months()
    {
        var today = D("2026-12-01");
        Assert.True(HintRules.DeadlineSoon(today, today));
        Assert.True(HintRules.DeadlineSoon(today.AddMonths(3), today));
        Assert.False(HintRules.DeadlineSoon(today.AddMonths(3).AddDays(1), today));
        Assert.False(HintRules.DeadlineSoon(today.AddDays(-1), today));      // passed: not a hint any more
        Assert.False(HintRules.ValuationOld(D("2025-12-01"), today));      // exactly twelve months
        Assert.True(HintRules.ValuationOld(D("2025-11-30"), today));
    }

    [Fact]
    public void No_hint_links_to_a_hash_route()
    {
        // the hints are made from the database, so the check reads the source of the one place that writes a link: every link is a path of the 1.0 pages
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "src", "Finance", "Hints", "HintService.cs"))) dir = dir.Parent;
        Assert.NotNull(dir);
        var source = File.ReadAllText(Path.Combine(dir!.FullName, "src", "Finance", "Hints", "HintService.cs"));
        Assert.DoesNotContain("\"#/", source);
        Assert.DoesNotContain("$\"#/", source);
    }
}
