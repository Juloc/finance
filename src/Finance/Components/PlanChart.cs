using System.Globalization;
using Base.Ui;

namespace Finance.Pages;

/// <summary>One day of a <see cref="PlanChart"/>: the figure (null is a gap, never a zero), the upper edge of a band when there is one (and its lower edge, when the band is not drawn from the line down), and whether the figure is only calculated (drawn lighter).</summary>
public readonly record struct ChartPoint(DateOnly Day, double? Value, double? Upper = null, bool Faint = false, double? Lower = null);

/// <summary>What a <see cref="PlanChart"/> says about itself: its legend (a swatch class and the key of a text each) and the key of the sentence for a screen reader, which may use {from}, {to}, {start}, {end}, {low}, {high} and {currency}.</summary>
public sealed record ChartWords(string SummaryKey, params (string Swatch, string Key)[] Legend);

/// <summary>
/// A day series drawn on the server: a line that may go below zero (the zero line is drawn), a gap where a figure is missing (the line ends there; a missing figure is never drawn as zero), a band between the line and an upper edge, a
/// lighter stretch where the figures are only calculated and a dashed stretch beyond the days that are still sure. A chosen day is a vertical line. It uses the markup and the stylesheet of the base's <c>Chart</c> (the plot, the guide numbers, the
/// axis, the legend) and adds what that one cannot draw: a negative scale, gaps, a band that is no layer of a stack, and a dashed stretch. Vermögen (a history with gaps) and a loan's schedule draw with it; Prognose has a picture of its own (<see cref="ForecastChart"/>).
/// STOPGAP, base 1.x: Chart gaps/band (a series that may go negative, a gap, a band between two lines, a dashed part, a day cursor), CODE-07, told to the base chief in the reports of M5 and M6a. When the base's <c>Chart</c> has them this file goes.
/// </summary>
public sealed class PlanChart : IComponent
{
    private const int Height = 200;
    private readonly IReadOnlyList<ChartPoint> _points;
    private readonly int _solidDays;
    private readonly DateOnly _from;
    private readonly DateOnly? _chosen;
    private readonly string _currency, _labelKey;
    private readonly bool _zeroBased;
    private readonly ChartWords _words;

    public PlanChart(IReadOnlyList<ChartPoint> points, int solidDays, DateOnly from, DateOnly? chosen, string currency, string labelKey, bool zeroBased, ChartWords words)
    {
        (_points, _solidDays, _from, _chosen, _currency, _labelKey, _zeroBased, _words) = (points, solidDays, from, chosen, currency, labelKey, zeroBased, words);
    }

    /// <summary>The line in a category colour, with the space under it filled softly, on the card it stands in (without a frame of its own); null for the plain line in its frame.</summary>
    public int? Cat { get; init; }

    /// <summary>A thicker line, no legend at all, and what is only calculated dashed.</summary>
    public bool Strong { get; init; }

    /// <summary>Days of the line with a number of their own on the line; what each means stands under the picture.</summary>
    public IReadOnlyList<(DateOnly Day, string Number)> Marks { get; init; } = [];

    /// <summary>No legend: the card around it says what the line is.</summary>
    public bool NoLegend { get; init; }

    public void Write(ref Html h)
    {
        var n = _points.Count;
        var figures = _points.Where(p => p.Value is not null).ToList();
        var any = figures.Count > 0;
        var values = figures.Select(p => p.Value!.Value).Concat(figures.Where(p => p.Upper is not null).Select(p => p.Upper!.Value)).Concat(figures.Where(p => p.Lower is not null).Select(p => p.Lower!.Value)).ToList();
        var (lo, hi, _) = Scale(any ? (_zeroBased ? Math.Min(0, values.Min()) : values.Min()) : 0, any ? (_zeroBased ? Math.Max(0, values.Max()) : values.Max()) : 0);
        double Y(double v) => 100 - (v - lo) / (hi - lo) * 100;
        double X(int i) => n == 1 ? 50 : (double)i / (n - 1) * 100;
        var language = h.Texts.Language;
        string Money(double v) => Format(v, language);
        var format = n > 1 && _points[^1].Day.DayNumber - _points[0].Day.DayNumber > 400 ? "MM.yy" : "dd.MM.";

        h.Open(Tag.Figure); if (Cat is { } cat) { h.Class("pc-open"u8); h.Class("cat-" + cat.ToString(CultureInfo.InvariantCulture)); } else h.Class("panel"u8);
        h.Class("chart"u8); h.Class("plan-chart"u8); if (Strong) h.Class("pc-strong"u8);
        // one kind of line needs no word: the legend stands where a figure is only calculated in some places
        var mixed = Cat is null || figures.Any(p => p.Faint) && figures.Any(p => !p.Faint);
        if (!NoLegend)
        {
            h.Open(Tag.Div); h.Class("ch-legend"u8); h.Set(Attr.Role, "group"); h.AttrT(Attr.AriaLabel, "chart.legend");
            if (mixed && !Strong) foreach (var (swatch, key) in _words.Legend) { h.Open(Tag.Span); h.Class("ch-key"u8); h.Open(Tag.I); h.Class("ch-swatch"u8); h.Class(swatch); h.Close(Tag.I); h.T(key); h.Close(Tag.Span); }
            h.Close(Tag.Div);
        }
        // the sentence for a screen reader: where it starts, its lowest and its end
        h.Open(Tag.P); h.Class("sr-only"u8); h.Set(Attr.Id, "plan-chart-summary");
        if (!any) h.T("chart.empty");
        else
            h.T(_words.SummaryKey, ("from", _points[0].Day.ToString("dd.MM.yyyy", CultureInfo.InvariantCulture)), ("to", _points[^1].Day.ToString("dd.MM.yyyy", CultureInfo.InvariantCulture)), ("start", Money(figures[0].Value!.Value)), ("end", Money(figures[^1].Value!.Value)),
                ("low", Money(figures.Min(p => p.Value!.Value))), ("high", Money(figures.Max(p => p.Value!.Value))), ("currency", MoneyText.Sign(_currency)));
        h.Close(Tag.P);

        var widest = 2;
        for (var g = 25; g <= 75; g += 25) widest = Math.Max(widest, Money(lo + (hi - lo) * g / 100).Length);
        h.Open(Tag.Div); h.Class("ch-body"u8); h.Class("ch-yw-" + Math.Clamp(widest, 2, 12));
        h.Open(Tag.Div); h.Class("ch-plot"u8); h.Set(Attr.Role, "group"); h.AttrT(Attr.AriaLabel, _labelKey); h.Set(Attr.AriaDescribedBy, "plan-chart-summary");
        h.Set(Attr.Data("from"), _from.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)); h.Set(Attr.Data("days"), n == 0 ? "0" : (_points[^1].Day.DayNumber - _from.DayNumber + 1).ToString(CultureInfo.InvariantCulture));
        h.Open(Tag.Div); h.Class("ch-y"u8); h.Set(Attr.AriaHidden, "true");
        for (var g = 25; g <= 75; g += 25) { h.Open(Tag.Span); h.Class("ch-y-" + g); h.Text(Money(lo + (hi - lo) * g / 100)); h.Close(Tag.Span); }
        h.Close(Tag.Div);
        h.Open(Tag.Svg); h.Class("ch-svg"u8); h.Set(Attr.Viewbox, "0 0 100 100"); h.Set(Attr.Of("preserveaspectratio"), "none"); h.Set(Attr.AriaHidden, "true"); h.Set(Attr.Focusable, "false");
        for (var g = 25; g <= 75; g += 25) { h.Open(Tag.Path); h.Class("ch-guide"u8); h.Set(Attr.D, "M0 " + (100 - g) + "H100"); h.Close(Tag.Path); }
        if (lo < 0 && hi > 0) { h.Open(Tag.Path); h.Class("pc-zero"u8); h.Set(Attr.D, "M0 " + ChartMath.Num(Y(0)) + "H100"); h.Close(Tag.Path); }
        if (n > 1)
        {
            // the band: every stretch of days that have both edges
            for (var i = 0; i < n;)
            {
                if (_points[i].Value is null || _points[i].Upper is null) { i++; continue; }
                var j = i;
                while (j + 1 < n && _points[j + 1].Value is not null && _points[j + 1].Upper is not null) j++;
                if (j > i)
                {
                    var top = new (double X, double Y)[j - i + 1];
                    var bottom = new (double X, double Y)[j - i + 1];
                    for (var k = i; k <= j; k++) { top[k - i] = (X(k), Y(_points[k].Upper!.Value)); bottom[k - i] = (X(k), Y(_points[k].Lower ?? _points[k].Value!.Value)); }
                    h.Open(Tag.Path); h.Class("pc-band"u8); h.Set(Attr.D, ChartMath.LayerPath(top, bottom)); h.Close(Tag.Path);
                }
                i = j + 1;
            }
            // the line, in stretches of days that have a figure each and look alike (solid or lighter, sure or dashed): a gap ends a stretch, and two stretches share the day where they meet
            bool Dashed(int i) => _points[i].Day.DayNumber - _from.DayNumber >= _solidDays;
            // a line that is calculated all the way has nothing to set a dashed part against
            var mixedFaint = figures.Any(p => !p.Faint);
            bool Joined(int i) => _points[i].Value is not null && _points[i + 1].Value is not null;
            for (var i = 0; i < n - 1;)
            {
                if (!Joined(i)) { i++; continue; }
                var (faint, dash) = (_points[i + 1].Faint, Dashed(i));
                var j = i + 1;
                while (j < n - 1 && Joined(j) && _points[j + 1].Faint == faint && Dashed(j) == dash) j++;
                var pts = new (double X, double Y)[j - i + 1];
                for (var k = i; k <= j; k++) pts[k - i] = (X(k), Y(_points[k].Value!.Value));
                if (Cat is not null) { h.Open(Tag.Path); h.Class("pc-area"u8); h.Set(Attr.D, ChartMath.LayerPath(pts, [.. pts.Select(p => (p.X, 100.0))])); h.Close(Tag.Path); }
                Line(ref h, pts, Strong ? (faint && mixedFaint || dash ? "pc-line pc-dash" : "pc-line") : faint ? (dash ? "pc-line pc-faint pc-dash" : "pc-line pc-faint") : (dash ? "pc-line pc-dash" : "pc-line"));
                i = j;
            }
        }
        // a day with a figure and no neighbour with one is a dot (the round end of a line of no length)
        for (var i = 0; i < n; i++)
            if (_points[i].Value is { } v && (i == 0 || _points[i - 1].Value is null) && (i == n - 1 || _points[i + 1].Value is null))
                Line(ref h, new[] { (X(i), Y(v)), (X(i), Y(v)) }, _points[i].Faint ? "pc-line pc-faint" : "pc-line");
        if (_chosen is { } day && n > 0 && day >= _from && day <= _points[^1].Day)
        {
            var span = Math.Max(1, _points[^1].Day.DayNumber - _from.DayNumber);
            h.Open(Tag.Path); h.Class("pc-cursor"u8); h.Set(Attr.D, "M" + ChartMath.Num((double)(day.DayNumber - _from.DayNumber) / span * 100) + " 0V100"); h.Close(Tag.Path);
        }
        h.Close(Tag.Svg);
        if (Marks.Count > 0 && n > 1) WriteMarks(ref h, X, Y);
        if (!any) { h.Open(Tag.P); h.Class("ch-empty"u8); h.T("chart.empty"); h.Close(Tag.P); }
        h.Close(Tag.Div);
        h.Open(Tag.Div); h.Class("ch-axis"u8); h.Set(Attr.AriaHidden, "true");
        var count = Math.Min(n, 5);
        for (var k = 0; k < count; k++)
        {
            var i = count == 1 ? 0 : (int)Math.Round((double)k * (n - 1) / (count - 1));
            h.Open(Tag.Span); h.Class("ch-x-" + (n == 1 ? 50 : (int)Math.Round((double)i / (n - 1) * 100)));
            if (count > 1) { if (k == 0) h.Class("first"u8); else if (k == count - 1) h.Class("last"u8); }
            if (count == 5 && k % 2 == 1) h.Class("ch-opt"u8);
            h.Text(_points[i].Day.ToString(format, CultureInfo.InvariantCulture));
            h.Close(Tag.Span);
        }
        h.Close(Tag.Div);
        h.Close(Tag.Div);
        h.Close(Tag.Figure);
    }

    // over the plot, not stretched with it: places as percentages of its size, so dots stay round and words keep their shape
    private void WriteMarks(ref Html h, Func<int, double> x, Func<double, double> y)
    {
        static string Percent(double v) => ChartMath.Num(v) + "%";
        h.Open(Tag.Svg); h.Class("pc-marks"u8); h.Set(Attr.Focusable, "false"); h.Set(Attr.AriaHidden, "true");
        foreach (var (day, number) in Marks)
        {
            var i = 0;
            while (i < _points.Count - 1 && _points[i].Day < day) i++;
            if (_points[i].Value is not { } v) continue;
            var (px, py) = (Percent(x(i)), Percent(y(v)));
            h.Open(Tag.Circle); h.Set(Attr.Cx, px); h.Set(Attr.Cy, py); h.Set(Attr.R, "10"); h.Close(Tag.Circle);
            h.Open(Tag.SvgText); h.Set(Attr.X, px); h.Set(Attr.Y, py); h.Set(Attr.Of("text-anchor"), "middle"); h.Set(Attr.Of("dominant-baseline"), "central"); h.Text(number); h.Close(Tag.SvgText);
        }
        h.Close(Tag.Svg);
    }

    private static void Line(ref Html h, ReadOnlySpan<(double X, double Y)> pts, string classes)
    {
        var sb = new System.Text.StringBuilder(64 + pts.Length * 40);
        sb.Append('M').Append(ChartMath.Num(pts[0].X)).Append(' ').Append(ChartMath.Num(pts[0].Y));
        if (pts.Length == 2 && pts[0] == pts[1]) sb.Append('L').Append(ChartMath.Num(pts[1].X)).Append(' ').Append(ChartMath.Num(pts[1].Y));
        else foreach (var s in ChartMath.Curve(pts)) { sb.Append('C'); for (var i = 0; i < 6; i++) { if (i > 0) sb.Append(' '); sb.Append(ChartMath.Num(s[i])); } }
        h.Open(Tag.Path);
        foreach (var c in classes.Split(' ')) h.Class(c);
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
