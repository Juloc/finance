using System.Globalization;
using Base.Ui;

namespace Finance.Pages;

/// <summary>A month of <see cref="MonthsChart"/>: what came in and what went out.</summary>
internal readonly record struct MonthFlow(DateOnly Month, decimal Income, decimal Spending);

/// <summary>
/// Income and spending of months as one column a month (the base's columns in grooves), the same on the start page and on Analyse: what was spent of the income, what is left of it on top; a month that spent more than came in shows the rest in red.
/// The tip of a column names the month and what came in. With the amounts hidden the chart draws shares of its highest column, its axis has no numbers and no tip names an amount.
/// </summary>
internal sealed class MonthsChart(string id, IReadOnlyList<MonthFlow> months, string currency, Amounts? amounts = null) : IComponent
{
    /// <summary>A line across the columns with this amount, or none.</summary>
    public decimal? Target { get; init; }

    public int Height { get; init; } = 190;

    /// <summary>It stands on a card already (<see cref="Chart.Bare"/>).</summary>
    public bool Bare { get; init; }

    /// <summary><see cref="Chart.Clipped"/>.</summary>
    public bool Clipped { get; init; }

    public void Write(ref Html h)
    {
        var hidden = amounts?.Hidden == true;
        var top = hidden ? Math.Max(Math.Max(1, Target ?? 0), months.Max(m => Math.Max(m.Income, m.Spending))) : 0;
        double Value(decimal v) => hidden ? (double)Math.Round(v / top * 100, 0) : (double)v;
        var german = h.Texts.Language == "de";
        var points = new Base.Ui.ChartPoint[months.Count];
        for (var i = 0; i < points.Length; i++)
        {
            var m = months[i];
            var title = h.Plain("analysis.month" + m.Month.Month.ToString(CultureInfo.InvariantCulture)) + " " + m.Month.Year.ToString(CultureInfo.InvariantCulture);
            if (!hidden) title += " · " + h.Plain("analysis.income") + " " + PlanText.Whole(h, m.Income, currency);
            points[i] = new(BudgetPieces.ShortMonth(h, m.Month), [Value(Math.Min(m.Spending, m.Income)), Value(Math.Max(0, m.Income - m.Spending)), Value(Math.Max(0, m.Spending - m.Income))], title);
        }
        new Chart(id, [ChartSeries.Keyed("start.t.spending") with { Cat = 5 }, ChartSeries.Keyed("start.t.left", -1, "ok"), ChartSeries.Keyed("start.flow_more", -1, "danger")], points)
        {
            Bare = Bare, Clipped = Clipped, Kind = ChartKind.BarsStacked, Form = PartForm.B, Height = Height,
            Targets = Target is { } target ? [ChartTarget.Keyed("start.own.target", Value(target))] : null, Format = v => hidden ? "" : PlanText.Number(german, (decimal)v, "#,##0"),
        }.Write(ref h);
    }
}
