namespace Finance.Depot;

public readonly record struct TwrSubperiod(decimal StartValue, decimal ExternalFlowAtStart, decimal EndValue);
public readonly record struct DatedCashFlow(DateOnly Date, decimal Amount);

/// <summary>
/// The two returns of a portfolio (ARCHITECTURE 15.4, ported from FullWorth's <c>InvestmentPerformanceMath</c>). The time-weighted one chains sub-periods broken at every external flow and is null when a sub-period
/// has no positive capital; the money-weighted one is the rate of return of dated flows, found by a grid and bisection, and <b>is null when it has more than one root</b>: "nicht verfügbar" is better than a
/// misleading number.
/// </summary>
public static class PerformanceMath
{
    public static decimal? TimeWeightedReturn(IReadOnlyList<TwrSubperiod> periods)
    {
        if (periods.Count == 0) return null;
        decimal factor = 1m;
        foreach (var period in periods)
        {
            var capital = period.StartValue + period.ExternalFlowAtStart;
            if (capital <= 0m || period.EndValue < 0m) return null;
            factor *= period.EndValue / capital;
        }
        return factor - 1m;
    }

    /// <param name="daysPerPeriod">The time the rate is for: 365 (the default) gives the rate per year; the days of a window give the return of that window.</param>
    public static decimal? Xirr(IReadOnlyList<DatedCashFlow> cashFlows, int daysPerPeriod = 365)
    {
        if (cashFlows.Count < 2) return null;
        var ordered = cashFlows.OrderBy(flow => flow.Date).ToArray();
        if (!ordered.Any(flow => flow.Amount < 0m) || !ordered.Any(flow => flow.Amount > 0m)) return null;
        if (ordered[0].Date == ordered[^1].Date) return null;
        var firstDate = ordered[0].Date;
        double Npv(double rate)
        {
            if (rate <= -1d) return double.NaN;
            var total = 0d;
            foreach (var flow in ordered) total += (double)flow.Amount / Math.Pow(1d + rate, (flow.Date.DayNumber - firstDate.DayNumber) / (double)daysPerPeriod);
            return total;
        }
        // a grid finds the brackets without relying on a start value; more than one sign change is more than one mathematical rate, which is not safe to show as a personal return
        double[] grid = [-0.9999d, -0.99d, -0.95d, -0.9d, -0.8d, -0.6d, -0.4d, -0.2d, -0.1d, 0d, 0.05d, 0.1d, 0.15d, 0.2d, 0.3d, 0.5d, 0.75d, 1d, 1.5d, 2d, 3d, 5d, 8d, 12d, 20d, 50d, 100d];
        var brackets = new List<(double A, double B)>();
        double? previousRate = null, previousValue = null;
        foreach (var rate in grid)
        {
            var value = Npv(rate);
            if (double.IsNaN(value) || double.IsInfinity(value)) continue;
            if (Math.Abs(value) < 1e-10) brackets.Add((Math.Max(-0.999999d, rate - 1e-7d), rate + 1e-7d));
            if (previousRate.HasValue && previousValue.HasValue && Math.Sign(previousValue.Value) != Math.Sign(value)) brackets.Add((previousRate.Value, rate));
            (previousRate, previousValue) = (rate, value);
        }
        var roots = new List<double>();
        foreach (var bracket in brackets)
        {
            var root = Bisect(Npv, bracket.A, bracket.B);
            if (root.HasValue && roots.All(existing => Math.Abs(existing - root.Value) > 1e-6d)) roots.Add(root.Value);
        }
        if (roots.Count != 1 || roots[0] <= -1d || double.IsNaN(roots[0]) || double.IsInfinity(roots[0])) return null;
        return decimal.Round((decimal)roots[0], 10, MidpointRounding.AwayFromZero);
    }

    private static double? Bisect(Func<double, double> function, double a, double b)
    {
        double fa = function(a), fb = function(b);
        if (double.IsNaN(fa) || double.IsNaN(fb)) return null;
        if (Math.Abs(fa) < 1e-10) return a;
        if (Math.Abs(fb) < 1e-10) return b;
        if (Math.Sign(fa) == Math.Sign(fb)) { var m = (a + b) / 2d; return Math.Abs(function(m)) < 1e-8 ? m : null; }
        for (var i = 0; i < 120; i++)
        {
            var mid = (a + b) / 2d;
            var fm = function(mid);
            if (double.IsNaN(fm)) return null;
            if (Math.Abs(fm) < 1e-10 || Math.Abs(b - a) < 1e-10) return mid;
            if (Math.Sign(fa) == Math.Sign(fm)) (a, fa) = (mid, fm); else (b, fb) = (mid, fm);
        }
        return (a + b) / 2d;
    }
}

/// <summary>Pieces of a security that no purchase (more than zero) or no sale (less than zero) in the ledger explains.</summary>
public sealed record MissingPieces(string Name, decimal Pieces);
public sealed record PerformanceResult(decimal? Twr, decimal? Mwr, string? Reason, IReadOnlyList<MissingPieces>? Missing = null);

/// <summary>
/// The inputs of the two returns for one window (ARCHITECTURE 15.4). <b>The portfolio is the securities</b> (cash is not part of it). External flows are buys (the value plus the fees, entering), sells (the value
/// less fees and taxes, leaving) and transfers at that day's price; <b>a dividend is a return, not a flow</b>: it is added to the end value of its sub-period (TWR) and is a positive dated flow (MWR). A holding the
/// ledger does not explain enters as an inflow on the day of the first snapshot at that day's price, and the time before it is not computed. <b>A figure is null with a reason when a position is unpriced on a
/// boundary day or the walk is inconsistent</b>, never a percentage from half the data. Flows happen at the start of their day and a value is the end of a day.
/// </summary>
public static class DepotPerformance
{
    public const string Incomplete = "performance.incomplete", NoData = "performance.no_data", Purchases = "performance.purchases";

    /// <param name="valueAt">The value of the portfolio at the end of a day, null when a position is unpriced or unknown that day.</param>
    /// <param name="flows">The external flows in (from, to] as the investor sees them: entering is negative for the investor, leaving positive; plus the day's dividends in <paramref name="dividends"/>.</param>
    public static PerformanceResult Compute(DateOnly from, DateOnly to, Func<DateOnly, decimal?> valueAt, IReadOnlyList<DatedCashFlow> flows, IReadOnlyList<DatedCashFlow> dividends)
    {
        if (to < from) return new(null, null, NoData);       // from == to is one day: from the value at the end of the day before (1 January, since the start of the year)
        var startValue = valueAt(from.AddDays(-1));
        var endValue = valueAt(to);
        if (startValue is null || endValue is null) return new(null, null, Incomplete);
        // sub-periods break at the days with a flow (a flow of the first day is a flow at the start)
        var breaks = flows.Select(f => f.Date).Where(d => d >= from && d <= to).Append(from).Distinct().Order().ToList();
        var periods = new List<TwrSubperiod>();
        for (var i = 0; i < breaks.Count; i++)
        {
            var (s, e) = (breaks[i], i + 1 < breaks.Count ? breaks[i + 1].AddDays(-1) : to);
            var start = valueAt(s.AddDays(-1));
            var end = valueAt(e);
            if (start is null || end is null) return new(null, null, Incomplete);
            var flowAtStart = -flows.Where(f => f.Date == s).Sum(f => f.Amount);
            periods.Add(new(start.Value, flowAtStart, end.Value + dividends.Where(d => d.Date >= s && d.Date <= e).Sum(d => d.Amount)));
        }
        // the time before anything was held has no capital and no return: it is not a sub-period (a window that starts before the first purchase)
        periods = [.. periods.SkipWhile(p => p.StartValue + p.ExternalFlowAtStart == 0m && p.EndValue == 0m)];
        var twr = PerformanceMath.TimeWeightedReturn(periods);
        var all = new List<DatedCashFlow>();
        if (startValue.Value > 0) all.Add(new(from.AddDays(-1), -startValue.Value));
        all.AddRange(flows.Where(f => f.Date >= from && f.Date <= to));
        all.AddRange(dividends.Where(d => d.Date >= from && d.Date <= to));
        all.Add(new(to, endValue.Value));
        // over the window, as the time-weighted one is: a rate per year beside it reads 3 % of two weeks as more than 100 %
        var mwr = all.Count < 2 ? null : PerformanceMath.Xirr(all, Math.Max(1, to.DayNumber - all.Min(f => f.Date).DayNumber));
        return new(twr, mwr, twr is null && mwr is null ? Incomplete : null);
    }
}
