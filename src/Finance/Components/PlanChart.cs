using System.Globalization;
using Base.Ui;
using Finance.Forecast;

namespace Finance.Pages;

/// <summary>
/// A day series with a band, drawn on the server: the plan as a line (it may go below zero: the zero line is drawn), the band between the plan and the upper edge (what is left when only contracts and income count), and the line dashed
/// beyond the days that are still sure. A chosen day is a vertical line. It uses the markup and the stylesheet of the base's <c>Chart</c> (the plot, the guide numbers, the axis, the legend) and adds what that one cannot draw: a negative scale, a band that
/// is no layer of a stack, and a dashed stretch.
/// STOPGAP, base 1.x: Chart gaps/band (a series that may go negative, a band between two lines, a dashed part, a day cursor), CODE-07, told to the base chief in the report of M5. When the base's <c>Chart</c> has them this file goes.
/// </summary>
public sealed class PlanChart(IReadOnlyList<PointDto> points, int solidDays, DateOnly from, DateOnly? chosen, string currency, string labelKey) : IComponent
{
    private const int Height = 200;

    public void Write(ref Html h)
    {
        var n = points.Count;
        h.Use("c/Chart.css");
        var plan = new double[n];
        var upper = new double[n];
        for (var i = 0; i < n; i++) { plan[i] = (double)decimal.Parse(points[i].Plan, CultureInfo.InvariantCulture); upper[i] = (double)decimal.Parse(points[i].Fixed, CultureInfo.InvariantCulture); }
        var (lo, hi, step) = Scale(n == 0 ? 0 : Math.Min(0, plan.Min()), n == 0 ? 0 : Math.Max(0, Math.Max(plan.Max(), upper.Max())));
        double Y(double v) => 100 - (v - lo) / (hi - lo) * 100;
        double X(int i) => n == 1 ? 50 : (double)i / (n - 1) * 100;
        var language = h.Texts.Language;
        string Money(double v) => Format(v, language);

        h.Open(Tag.Figure); h.Class("panel"u8); h.Class("chart"u8); h.Class("plan-chart"u8);
        h.Open(Tag.Div); h.Class("ch-legend"u8); h.Set(Attr.Role, "group"); h.AttrT(Attr.AriaLabel, "chart.legend");
        h.Open(Tag.Span); h.Class("ch-key"u8); h.Open(Tag.I); h.Class("ch-swatch"u8); h.Class("pc-sw-line"u8); h.Close(Tag.I); h.T("forecast.edge_low"); h.Close(Tag.Span);
        h.Open(Tag.Span); h.Class("ch-key"u8); h.Open(Tag.I); h.Class("ch-swatch"u8); h.Class("pc-sw-band"u8); h.Close(Tag.I); h.T("forecast.edge_high"); h.Close(Tag.Span);
        h.Close(Tag.Div);
        // the sentence for a screen reader: where it starts, its lowest and its end
        h.Open(Tag.P); h.Class("sr-only"u8); h.Set(Attr.Id, "plan-chart-summary");
        if (n == 0) h.T("chart.empty");
        else h.T("forecast.chart_summary", ("from", points[0].Day.ToString("dd.MM.yyyy", CultureInfo.InvariantCulture)), ("to", points[^1].Day.ToString("dd.MM.yyyy", CultureInfo.InvariantCulture)), ("start", Money(plan[0])), ("end", Money(plan[^1])), ("currency", MoneyText.Sign(currency)));
        h.Close(Tag.P);

        var widest = 2;
        for (var g = 25; g <= 75; g += 25) widest = Math.Max(widest, Money(lo + (hi - lo) * g / 100).Length);
        h.Open(Tag.Div); h.Class("ch-body"u8); h.Class("ch-yw-" + Math.Clamp(widest, 2, 12));
        h.Open(Tag.Div); h.Class("ch-plot"u8); h.Set(Attr.Role, "group"); h.AttrT(Attr.AriaLabel, labelKey); h.Set(Attr.AriaDescribedBy, "plan-chart-summary");
        h.Set(Attr.Data("from"), from.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)); h.Set(Attr.Data("days"), n == 0 ? "0" : (points[^1].Day.DayNumber - from.DayNumber + 1).ToString(CultureInfo.InvariantCulture));
        h.Open(Tag.Div); h.Class("ch-y"u8); h.Set(Attr.AriaHidden, "true");
        for (var g = 25; g <= 75; g += 25) { h.Open(Tag.Span); h.Class("ch-y-" + g); h.Text(Money(lo + (hi - lo) * g / 100)); h.Close(Tag.Span); }
        h.Close(Tag.Div);
        h.Open(Tag.Svg); h.Class("ch-svg"u8); h.Set(Attr.Viewbox, "0 0 100 100"); h.Set(Attr.Of("preserveaspectratio"), "none"); h.Set(Attr.AriaHidden, "true"); h.Set(Attr.Focusable, "false");
        for (var g = 25; g <= 75; g += 25) { h.Open(Tag.Path); h.Class("ch-guide"u8); h.Set(Attr.D, "M0 " + (100 - g) + "H100"); h.Close(Tag.Path); }
        if (lo < 0 && hi > 0) { h.Open(Tag.Path); h.Class("pc-zero"u8); h.Set(Attr.D, "M0 " + ChartMath.Num(Y(0)) + "H100"); h.Close(Tag.Path); }
        if (n > 1)
        {
            var top = new (double X, double Y)[n];
            var bottom = new (double X, double Y)[n];
            for (var i = 0; i < n; i++) { top[i] = (X(i), Y(upper[i])); bottom[i] = (X(i), Y(plan[i])); }
            h.Open(Tag.Path); h.Class("pc-band"u8); h.Set(Attr.D, ChartMath.LayerPath(top, bottom)); h.Close(Tag.Path);
            // solid while the days are sure, dashed beyond: the two stretches share the point where they meet
            var cut = 0;
            while (cut < n - 1 && (points[cut].Day.DayNumber - from.DayNumber) < solidDays) cut++;
            Line(ref h, bottom.AsSpan(0, cut + 1), "pc-line"u8);
            if (cut < n - 1) Line(ref h, bottom.AsSpan(cut), "pc-line pc-dash"u8);
        }
        if (chosen is { } day && n > 0 && day >= from && day <= points[^1].Day)
        {
            var span = Math.Max(1, points[^1].Day.DayNumber - from.DayNumber);
            h.Open(Tag.Path); h.Class("pc-cursor"u8); h.Set(Attr.D, "M" + ChartMath.Num((double)(day.DayNumber - from.DayNumber) / span * 100) + " 0V100"); h.Close(Tag.Path);
        }
        h.Close(Tag.Svg);
        if (n == 0) { h.Open(Tag.P); h.Class("ch-empty"u8); h.T("chart.empty"); h.Close(Tag.P); }
        h.Close(Tag.Div);
        h.Open(Tag.Div); h.Class("ch-axis"u8); h.Set(Attr.AriaHidden, "true");
        var count = Math.Min(n, 5);
        for (var k = 0; k < count; k++)
        {
            var i = count == 1 ? 0 : (int)Math.Round((double)k * (n - 1) / (count - 1));
            h.Open(Tag.Span); h.Class("ch-x-" + (n == 1 ? 50 : (int)Math.Round((double)i / (n - 1) * 100)));
            if (count > 1) { if (k == 0) h.Class("first"u8); else if (k == count - 1) h.Class("last"u8); }
            if (count == 5 && k % 2 == 1) h.Class("ch-opt"u8);
            h.Text(points[i].Day.ToString("dd.MM.", CultureInfo.InvariantCulture));
            h.Close(Tag.Span);
        }
        h.Close(Tag.Div);
        h.Close(Tag.Div);
        h.Close(Tag.Figure);
    }

    private static void Line(ref Html h, ReadOnlySpan<(double X, double Y)> pts, ReadOnlySpan<byte> classes)
    {
        var sb = new System.Text.StringBuilder(64 + pts.Length * 40);
        sb.Append('M').Append(ChartMath.Num(pts[0].X)).Append(' ').Append(ChartMath.Num(pts[0].Y));
        foreach (var s in ChartMath.Curve(pts)) { sb.Append('C'); for (var i = 0; i < 6; i++) { if (i > 0) sb.Append(' '); sb.Append(ChartMath.Num(s[i])); } }
        h.Open(Tag.Path);
        foreach (var c in System.Text.Encoding.UTF8.GetString(classes).Split(' ')) h.Class(c);
        h.Set(Attr.D, sb.ToString()); h.Close(Tag.Path);
    }

    /// <summary>The scale: four equal steps of a round size that hold every value (a plan that goes below zero has its bottom below it); the first guide (25 %) is a step above the bottom.</summary>
    public static (double Lo, double Hi, double Step) Scale(double min, double max)
    {
        if (!(max > min)) { var one = max == 0 ? 1 : Math.Abs(max) * 0.1; return (min - one, max + one * 3, one); }
        var step = ChartMath.NiceMax((max - min) * 1.05, false) / 4;
        var lo = Math.Floor(min / step) * step;
        while (lo + 4 * step < max) step = ChartMath.NiceMax(step * 4 * 1.2, false) / 4;
        lo = Math.Floor(min / step) * step;
        return (lo, lo + 4 * step, step);
    }

    private static readonly NumberFormatInfo German = new() { NumberDecimalSeparator = ",", NumberGroupSeparator = "." };

    private static string Format(double v, string language) => Math.Round(v).ToString("#,##0", language == "de" ? German : NumberFormatInfo.InvariantInfo);
}
