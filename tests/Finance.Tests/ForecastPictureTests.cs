using System.Globalization;
using System.Text.RegularExpressions;
using Finance.Expected;
using Finance.Forecast;
using Finance.Pages;

namespace Finance.Tests;

/// <summary>
/// The picture of Prognose without a database or a page (ForecastPicture, ForecastDrawing, ForecastAddress): the mean, the lowest and the highest day of a month, the running month as one point and as two, an empty past, and that every point that is
/// drawn lies on the line that is drawn, the lowest day on it (days) or on the lower edge of the range (months). The state of the page in its address and what a switch does with it.
/// </summary>
public class ForecastPictureTests
{
    private static readonly DateOnly Today = new(2026, 12, 15);

    /// <summary>A picture whose day d has the value of <paramref name="value"/>, from <paramref name="back"/> days ago to <paramref name="on"/> days ahead.</summary>
    private static ForecastPicture Picture(int back, int on, Func<DateOnly, decimal> value, bool? monthly = null) =>
        new([.. Enumerable.Range(-back, back + on + 1).Select(i => Today.AddDays(i)).Select(d => new DayFigure(d, value(d), value(d) - 10, value(d) + 10))], Today, monthly);

    private static decimal Wave(DateOnly d) => 1000m + 37 * (d.DayNumber % 23) - 11 * (d.DayNumber % 7) + d.DayNumber % 365;

    [Fact]
    public void A_month_is_the_mean_of_its_days_and_its_lowest_and_highest_day()
    {
        var p = Picture(180, 365, Wave);
        Assert.True(p.Monthly);
        var march = Assert.Single(p.Points, x => x.Day == new DateOnly(2027, 3, 1));
        var days = Enumerable.Range(0, 31).Select(i => new DateOnly(2027, 3, 1).AddDays(i)).ToList();
        Assert.Equal(days.Average(Wave), march.Value);
        Assert.Equal(days.Min(Wave), march.Low);
        Assert.Equal(days.Max(Wave), march.High);
        Assert.Equal(days.MinBy(Wave), march.LowDay);
        Assert.Equal(days.MaxBy(Wave), march.HighDay);
        Assert.Equal(new DateOnly(2027, 3, 31), march.LastDay);
        // every day belongs to exactly one point, and the points follow each other
        Assert.Equal(p.Days.Count, p.Points.Sum(x => x.Last - x.First + 1));
        Assert.All(p.Points.Zip(p.Points.Skip(1)), x => Assert.Equal(x.First.Last + 1, x.Second.First));
    }

    [Fact]
    public void The_running_month_is_one_point_and_two_only_when_a_day_that_is_over_was_lower_than_the_lowest_to_come()
    {
        // it only grows from today on: the lowest day is today; the first days of the month were lower still
        var split = Picture(180, 365, d => 1000m + d.DayNumber - Today.DayNumber);
        var running = split.Points.Where(x => x.Day is { Year: 2026, Month: 12 }).ToList();
        Assert.Equal(2, running.Count);
        Assert.Equal(Today.AddDays(-1), running[0].LastDay);
        Assert.Equal(Today, running[1].Day);
        Assert.Equal(split.Days[split.LowestDay].Value, running[1].Low);
        Assert.Equal(Today, split.Days[split.LowestDay].Day);
        // it falls: the lowest day to come is the last one, the running month stays one point
        var one = Picture(180, 365, d => 1000m - (d.DayNumber - Today.DayNumber));
        Assert.Single(one.Points, x => x.Day is { Year: 2026, Month: 12 });
        Assert.Equal(one.Days.Count - 1, one.LowestDay);
        Assert.Equal(one.Points.Count - 1, one.LowestPoint);
    }

    [Fact]
    public void The_lowest_day_is_never_above_today()
    {
        foreach (var on in new[] { 1, 90, 400 })
        {
            var p = Picture(120, on, d => 15000m + 3 * (d.DayNumber - Today.DayNumber));
            Assert.Equal(p.Today, p.LowestDay);
            Assert.Equal(15000m, p.Days[p.LowestDay].Value);
            Assert.True(p.Points[p.LowestPoint].First <= p.Today && p.Points[p.LowestPoint].Last >= p.Today);
        }
    }

    [Fact]
    public void Without_a_past_the_picture_begins_today()
    {
        foreach (var on in new[] { 20, 90, 400 })
        {
            var p = Picture(0, on, Wave);
            Assert.Equal(0, p.Today);
            Assert.Equal(0, p.Line[0].At);
            Assert.Equal(on, p.Line[^1].At);
            Assert.Equal(p.Days.Min(d => d.Value), p.Days[p.LowestDay].Value);
            var d = new ForecastDrawing(p, null, true);
            Assert.Equal(d.X(0), d.X(p.Today));
            Assert.NotEmpty(d.FutureLine);
        }
    }

    [Fact]
    public void From_eleven_months_on_the_picture_speaks_of_months_and_below_of_days()
    {
        Assert.False(Picture(90, 183, Wave).Monthly);
        Assert.False(Picture(0, ForecastPicture.DayLimit - 1, Wave).Monthly);
        Assert.True(Picture(0, ForecastPicture.DayLimit, Wave).Monthly);
        Assert.Equal(274, Picture(90, 183, Wave).Points.Count);
    }

    private static List<(double X, double Y)> Corners(string path) =>
        [.. Regex.Matches(path, @"[ML](-?[\d.]+) (-?[\d.]+)").Select(m => (double.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture), double.Parse(m.Groups[2].Value, CultureInfo.InvariantCulture)))];

    private static double Drawn(double v) => double.Parse(ForecastDrawing.Num(v), CultureInfo.InvariantCulture);

    /// <summary>The height of a drawn path at a place, from the text that is in the page.</summary>
    private static double HeightAt(List<(double X, double Y)> path, double x)
    {
        var j = path.FindIndex(p => p.X >= x - 0.05);
        if (j <= 0) return path[Math.Max(0, j)].Y;
        var (a, b) = (path[j - 1], path[j]);
        return b.X - a.X < 0.001 ? b.Y : a.Y + (b.Y - a.Y) * Math.Clamp((x - a.X) / (b.X - a.X), 0, 1);
    }

    [Theory]
    [InlineData(10, 12)]
    [InlineData(45, 90)]
    [InlineData(90, 183)]
    [InlineData(180, 365)]
    [InlineData(180, 730)]
    [InlineData(0, 365)]
    public void Every_point_that_is_drawn_lies_on_the_line_that_is_drawn_in_every_span(int back, int on)
    {
        foreach (var value in new Func<DateOnly, decimal>[] { Wave, d => Wave(d) - 1500m, d => 1000m + d.DayNumber - Today.DayNumber, d => -20m * (d.DayNumber - Today.DayNumber) })
        {
            var p = Picture(back, on, value);
            var d = new ForecastDrawing(p, null, true);
            var (past, next) = (Corners(d.PastLine), Corners(d.FutureLine));
            foreach (var point in p.Points)
            {
                var (x, y) = d.Place(point);
                Assert.Contains((Drawn(x), Drawn(y)), point.At <= p.Today ? past : next);          // the very corner of the path, to the last digit that is written
                Assert.InRange(y, 0, 1000);
            }
            Assert.Equal(past[^1], next[0]);                      // the filled and the dashed part meet at today
            // the lowest day to come: on the line in days, on the lower edge of the range in months; its figure is the one of the headline
            var lowest = d.Lowest;
            Assert.Equal(d.Y((double)p.Days[p.LowestDay].Value), lowest.Y);
            if (!p.Monthly) Assert.Contains((Drawn(lowest.X), Drawn(lowest.Y)), next);
            else
            {
                Assert.Equal(p.Points[p.LowestPoint].Low, p.Days[p.LowestDay].Value);
                var range = Corners(d.Range);
                Assert.Contains(range[(range.Count / 2)..], c => Math.Abs(c.X - lowest.X) < 0.1 && Math.Abs(c.Y - lowest.Y) < 0.1);
            }
            // a sign stands on the line at its day
            var day = p.Today + on / 2;
            if (p.Monthly) Assert.Equal(HeightAt(next, d.X(day)), d.Y(p.LineAt(day).Value), 0.5); else Assert.Contains((Drawn(d.X(day)), Drawn(d.Y(p.LineAt(day).Value))), next);
        }
    }

    [Fact]
    public void The_state_of_the_page_is_read_back_from_its_address()
    {
        var id = Guid.NewGuid();
        var a = new ForecastAddress(365, From: Today.AddDays(-30), To: Today.AddDays(200), Accounts: [id], Off: [ForecastPlay.Budgets, id.ToString("D")], Saving: true, Amounts: [new(id.ToString("D"), "12.50")],
            Extra: [new(Today.AddDays(9), "-800.00", "Fahrrad & Schloss: rot", true)], Signs: "largest", Hide: ["past"], Open: ForecastPlay.Once);
        var back = ForecastAddress.Read(a.Segment());
        Assert.Equal(a.Href(), back.Href());
        Assert.Equal(200, back.End(Today).DayNumber - Today.DayNumber);
        Assert.Equal(-800m, ForecastPlay.Figure(Assert.Single(back.Extra!).Amount));
        Assert.True(back.Changed);
        Assert.False(back.Back().Changed);
        Assert.Equal(back.To, back.Back().To);                    // the span and the accounts are not a change
        // nonsense is left out, never an error
        Assert.Equal(new ForecastAddress().Href(), ForecastAddress.Read("h=abc&off=<b>&sum=x:y&extra=1:2:3&signs=all").Href());
    }

    [Fact]
    public void A_switch_leaves_out_what_was_shown_and_a_line_that_was_not_shown_stays_as_it_is()
    {
        var (one, two, hidden) = (Guid.NewGuid().ToString("D"), Guid.NewGuid().ToString("D"), Guid.NewGuid().ToString("D"));
        var a = ForecastPlay.Switched(new ForecastAddress(Off: [hidden]), [one, two, ForecastPlay.Contracts], [two, ForecastPlay.Contracts]);
        Assert.True(a.IsOff(one));
        Assert.False(a.IsOff(two));
        Assert.True(a.IsOff(hidden));
        Assert.False(ForecastPlay.Switched(a, [one], [one]).IsOff(one));
        // saving is the one kind that is off until it is switched on
        Assert.True(ForecastPlay.Switched(new(), [ForecastPlay.Saving], [ForecastPlay.Saving]).Saving);
        Assert.False(ForecastPlay.Switched(new(Saving: true), [ForecastPlay.Saving], []).Saving);
    }

    [Fact]
    public void Whole_figures_add_up_to_the_whole_total()
    {
        var whole = ForecastMath.WholeParts([10.4m, 10.4m, -3.3m, 0m], 18);
        Assert.Equal(18, whole.Sum());
        Assert.Equal(0, whole[3]);
    }
}
