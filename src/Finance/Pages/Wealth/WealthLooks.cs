using System.Globalization;
using Base.Ui;
using Finance.Services;
using Finance.Wealth;

namespace Finance.Pages;

/// <summary>What the looks of Vermögen are drawn from: the same read as the page without one.</summary>
internal sealed record WealthLook(WealthView View, IReadOnlyList<WealthGroup> Groups, bool Write, string Look, string? Off, string? Month);

/// <summary>
/// The three looks of Vermögen: A one strong line with the steps that come from one thing marked on it, B what it is made of as stacked areas (debts below zero) with the four sums as keys, C a column a month up or down and
/// what moved it. Under the picture the lists: as ever (A, B) or one tray by size (C).
/// </summary>
internal static class WealthLooks
{
    public const string Css = "p/WealthLooks.css", Off = "off", Month = "month";
    private const int MostMarks = 4;

    public static string Address(string range, string? look, string? off, string? month)
    {
        var address = WealthCourse.Address(range, look);
        if (off is { Length: > 0 }) address = Add(address, Off, off);
        return month is { Length: > 0 } ? Add(address, Month, month) : address;

        static string Add(string address, string name, string value) => address + (address.Contains('?') ? "&" : "?") + name + "=" + Uri.EscapeDataString(value);
    }

    public static void Write(ref Html h, WealthLook w)
    {
        h.Use(Css);
        h.Use("p/WealthPage.css");
        var action = Address(w.View.Range, w.Look, w.Off, w.Month);
        new SwapPart(WealthCourse.Part, new Piece((ref Html m) => Picture(ref m, w, action))).Write(ref h);
        if (w.Look == "c") All(ref h, w, action);
        else new WealthSides(w.View, w.Groups, w.Write) { Course = false, Action = action }.Write(ref h);
    }

    private static void Picture(ref Html h, WealthLook w, string action)
    {
        var view = w.View;
        var figures = new WealthFigures(view);
        var change = w.Look != "c" && figures.Change is { } c ? WealthFigures.Arrow(c.Amount) + PlanText.Whole(h, Math.Abs(c.Amount), view.Today.Currency) + " " + figures.Span(h) : null;
        h.Open(Tag.Section); h.Class("card"u8); h.Class("pad"u8); h.Class("lk-course"u8);
        h.Open(Tag.Div); h.Class("we-top"u8);
        h.Open(Tag.Div);
        h.Open(Tag.Div); h.Class("muted"u8); h.T("wealth.net_worth"); h.Close(Tag.Div);
        h.Open(Tag.B); h.Class("lk-total"u8); h.Text(PlanText.Whole(h, figures.Total, view.Today.Currency)); h.Close(Tag.B);
        if (change is not null) { h.Open(Tag.Strong); h.Class("lk-change"u8); if (figures.Change!.Value.Amount < 0) h.Class("lk-down"u8); h.Text(change); h.Close(Tag.Strong); }
        figures.Notes(ref h);
        h.Close(Tag.Div);
        new RangeKeys(action, WealthCourse.Field, "wealth.range_label", [.. ReadWealth.Ranges.Select(r => (r, "wealth.range." + r))], view.Range, WealthSide.Parts).Write(ref h);
        h.Close(Tag.Div);
        if (w.Look == "a") Line(ref h, w);
        else if (w.Look == "b") Stack(ref h, w);
        else Months(ref h, w);
        h.Close(Tag.Section);
    }

    private static double? Number(string? text) => text is null ? null : (double)PlanText.Num(text);

    // ----- A: one line -----

    private static void Line(ref Html h, WealthLook w)
    {
        var view = w.View;
        var points = view.History.Points.Select(p => new ChartPoint(p.Day, Number(p.Total), null, !p.Measured)).ToArray();
        var marks = Marks(h, view);
        new PlanChart(points, int.MaxValue, points.Length > 0 ? points[0].Day : view.From, null, view.History.Currency, "wealth.history", false, new ChartWords("wealth.chart_summary"))
            { Cat = 6, Strong = true, Marks = [.. marks.Select((m, i) => (m.Point, (i + 1).ToString(CultureInfo.InvariantCulture)))] }.Write(ref h);
        if (marks.Count == 0) return;
        List<PartRow> rows = [];
        for (var i = 0; i < marks.Count; i++)
        {
            var m = marks[i];
            var day = h.Plain("wealth.lk_day").Replace("{day}", m.Day.Day.ToString(CultureInfo.InvariantCulture), StringComparison.Ordinal)
                .Replace("{month}", h.Plain("booking.month." + m.Day.Month.ToString(CultureInfo.InvariantCulture)), StringComparison.Ordinal);
            if (m.Day.Year != view.History.Points[^1].Day.Year) day += " " + m.Day.Year.ToString(CultureInfo.InvariantCulture);
            var number = (i + 1).ToString(CultureInfo.InvariantCulture);
            rows.Add(new PartRow(null, new Text(number + " · " + day + " · " + m.Word), null, new Text(Signed(h, m.Jump, view.History.Currency))) { Href = m.Href });
        }
        PartRow.Tray(ref h, rows);
    }

    /// <summary>A step of the line: the day it happened, the day of the line it shows on, what it was, where it leads and by how much the line moved.</summary>
    internal sealed record Mark(DateOnly Day, DateOnly Point, string Word, string Href, decimal Jump);

    /// <summary>The steps of the line that come from one thing: a loan that begins or was entered, a value that was stated. The largest jumps, at most <see cref="MostMarks"/>, in the order of their days.</summary>
    internal static IReadOnlyList<Mark> Marks(in Html h, WealthView view)
    {
        var points = view.History.Points.Where(p => p.Total is not null).Select(p => (p.Day, Total: PlanText.Num(p.Total!))).ToList();
        if (points.Count < 2) return [];
        var events = view.History.Starts.Concat(view.History.Computed).Where(s => s.Kind is "asset" or "loan").Select(s => (s.Id, s.Day, s.Kind, s.Name))
            .Concat(view.Assets.Where(a => a.InNetWorth && a.Value is not null).Select(a => (a.Id, Day: a.Value!.ValuedOn, Kind: "asset", a.Name)));
        List<Mark> found = [];
        foreach (var e in events)
        {
            var at = points.FindIndex(p => p.Day >= e.Day);
            if (at <= 0) continue;
            var jump = points[at].Total - points[at - 1].Total;
            var word = h.Plain(e.Kind == "loan" ? "wealth.lk_loan" : "wealth.lk_value").Replace("{name}", e.Name, StringComparison.Ordinal);
            var href = (e.Kind == "loan" ? "/wealth/loans/" : "/wealth/assets/") + e.Id.ToString("D");
            if (jump != 0 && found.All(f => f.Point != points[at].Day)) found.Add(new(e.Day, points[at].Day, word, href, jump));
        }
        var height = points.Max(p => p.Total) - points.Min(p => p.Total);
        return [.. found.Where(f => Math.Abs(f.Jump) * 20 >= height).OrderByDescending(f => Math.Abs(f.Jump)).Take(MostMarks).OrderBy(f => f.Point)];
    }

    // ----- B: what it is made of -----

    private static void Stack(ref Html h, WealthLook w)
    {
        var off = (w.Off ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries);
        var shown = w.Groups.Where(g => !off.Contains(g.Key)).ToList();
        var points = w.View.History.Points;
        var n = points.Count;
        // for each place what stands above and below zero so far
        var up = new double[n];
        var down = new double[n];
        List<(int Cat, double[] Bottom, double[] Top)> layers = [];
        foreach (var g in shown)
        {
            var values = points.Select(p => Number(p.Parts?.GetValueOrDefault(g.Key)) ?? 0).ToArray();
            foreach (var above in new[] { true, false })
            {
                var stand = above ? up : down;
                var bottom = stand.ToArray();
                for (var i = 0; i < n; i++) stand[i] += above ? Math.Max(0, values[i]) : Math.Min(0, values[i]);
                if (!bottom.SequenceEqual(stand)) layers.Add((g.Cat, bottom, stand.ToArray()));
            }
        }
        var (lo, hi, _) = PlanChart.Scale(Math.Min(0, down.DefaultIfEmpty(0).Min()), Math.Max(0, up.DefaultIfEmpty(0).Max()));
        double X(int i) => n == 1 ? 50 : (double)i / (n - 1) * 100;
        double Y(double v) => 100 - (v - lo) / (hi - lo) * 100;
        var german = h.Texts.Language == "de";
        string Money(double v) => PlanText.Number(german, (decimal)Math.Round(v), "#,##0");

        var widest = 2;
        for (var g = 25; g <= 75; g += 25) widest = Math.Max(widest, Money(lo + (hi - lo) * g / 100).Length);
        h.Open(Tag.Figure); h.Class("chart"u8); h.Class("plan-chart"u8);
        h.Open(Tag.Div); h.Class("ch-body"u8); h.Class("ch-yw-" + Math.Clamp(widest, 2, 12));
        h.Open(Tag.Div); h.Class("ch-plot"u8); h.Set(Attr.Role, "img"); h.AttrT(Attr.AriaLabel, "wealth.history");
        h.Open(Tag.Div); h.Class("ch-y"u8); h.Set(Attr.AriaHidden, "true");
        for (var g = 25; g <= 75; g += 25) { h.Open(Tag.Span); h.Class("ch-y-" + g); h.Text(Money(lo + (hi - lo) * g / 100)); h.Close(Tag.Span); }
        h.Close(Tag.Div);
        h.Open(Tag.Svg); h.Class("ch-svg"u8); h.Set(Attr.Viewbox, "0 0 100 100"); h.Set(Attr.Of("preserveaspectratio"), "none"); h.Set(Attr.AriaHidden, "true"); h.Set(Attr.Focusable, "false");
        foreach (var (cat, bottom, top) in layers)
        {
            var d = new System.Text.StringBuilder("M");
            for (var i = 0; i < n; i++) d.Append(i == 0 ? "" : "L").Append(ChartMath.Num(X(i))).Append(' ').Append(ChartMath.Num(Y(top[i])));
            for (var i = n - 1; i >= 0; i--) d.Append('L').Append(ChartMath.Num(X(i))).Append(' ').Append(ChartMath.Num(Y(bottom[i])));
            h.Open(Tag.Path); h.Class("lk-layer"u8); h.Class("cat-" + cat.ToString(CultureInfo.InvariantCulture)); h.Set(Attr.D, d.Append('Z').ToString()); h.Close(Tag.Path);
        }
        h.Open(Tag.Path); h.Class("pc-zero"u8); h.Set(Attr.D, "M0 " + ChartMath.Num(Y(0)) + "H100"); h.Close(Tag.Path);
        h.Close(Tag.Svg);
        h.Close(Tag.Div);
        h.Open(Tag.Div); h.Class("ch-axis"u8); h.Set(Attr.AriaHidden, "true");
        for (var k = 0; k < Math.Min(n, 3); k++)
        {
            var i = n < 3 ? k : k * (n - 1) / 2;
            h.Open(Tag.Span); h.Class("ch-x-" + ((int)Math.Round(X(i))).ToString(CultureInfo.InvariantCulture)); if (n > 1) { if (i == 0) h.Class("first"u8); else if (i == n - 1) h.Class("last"u8); }
            h.Text(points[i].Day.ToString("MM.yy", CultureInfo.InvariantCulture)); h.Close(Tag.Span);
        }
        h.Close(Tag.Div);
        h.Close(Tag.Div);
        h.Close(Tag.Figure);

        // the four sums as quiet keys with the colour of their part: each shows or hides it
        h.Open(Tag.Div); h.Class("lk-keys"u8); h.Set(Attr.Role, "group"); h.AttrT(Attr.AriaLabel, "wealth.lk_parts");
        foreach (var g in w.Groups)
        {
            var on = !off.Contains(g.Key);
            var next = on ? off.Append(g.Key) : off.Where(x => x != g.Key);
            h.Open(Tag.A); h.Class("lk-key"u8); h.Class("cat-" + g.Cat.ToString(CultureInfo.InvariantCulture)); if (on) h.Set(Attr.AriaCurrent, "true"); else h.Class("off"u8);
            h.Set(Attr.Href, Address(w.View.Range, w.Look, string.Join(',', next), null));
            h.Open(Tag.I); h.Close(Tag.I);
            h.Open(Tag.Span); h.T(g.Title); h.Close(Tag.Span);
            h.Open(Tag.B); h.Text(PlanText.Whole(h, g.Sum, w.View.Today.Currency)); h.Close(Tag.B);
            h.Close(Tag.A);
        }
        h.Close(Tag.Div);
    }

    // ----- C: what changed -----

    /// <summary>A month and how the net worth changed in it, without what was only newly known; the parts add up to it.</summary>
    internal sealed record Moved(DateOnly Month, decimal? Change, IReadOnlyList<(string Key, decimal Amount)> By);

    internal static IReadOnlyList<Moved> Changes(HistoryAnswer history)
    {
        List<Moved> months = [];
        var points = history.Points;
        for (var i = 1; i < points.Count; i++)
        {
            var (before, after) = (points[i - 1], points[i]);
            if (before.Total is null || after.Total is null) { months.Add(new(after.Day, null, [])); continue; }
            var joined = history.Joins.Where(j => j.Day > before.Day && j.Day <= after.Day).Sum(j => j.Amount);
            List<(string, decimal)> by = [];
            foreach (var key in NetWorth.Groups)
            {
                var moved = PlanText.Num(after.Parts?.GetValueOrDefault(key) ?? "0") - PlanText.Num(before.Parts?.GetValueOrDefault(key) ?? "0");
                if (moved != 0) by.Add((key, moved));
            }
            if (joined != 0) by.Add(("new", -joined));
            months.Add(new(after.Day, PlanText.Num(after.Total) - PlanText.Num(before.Total) - joined, by));
        }
        return months;
    }

    private static void Months(ref Html h, WealthLook w)
    {
        var months = Changes(w.View.History);
        var currency = w.View.Today.Currency;
        if (months.Count == 0) { h.Open(Tag.P); h.Class("muted"u8); h.T("chart.empty"); h.Close(Tag.P); return; }
        static string Id(DateOnly d) => d.ToString("yyyy-MM", CultureInfo.InvariantCulture);
        var chosen = months.FirstOrDefault(m => Id(m.Month) == w.Month) ?? months[^1];
        var (most, least) = (Math.Max(0, months.Max(m => m.Change ?? 0)), Math.Min(0, months.Min(m => m.Change ?? 0)));
        var span = most - least == 0 ? 1 : most - least;
        var zero = (double)(most / span) * 100;
        static string Percent(double v) => ChartMath.Num(v) + "%";
        var slot = 100.0 / months.Count;
        h.Open(Tag.Svg); h.Class("lk-columns"u8); h.Set(Attr.Role, "group"); h.AttrT(Attr.AriaLabel, "wealth.lk_months"); h.Set(Attr.Focusable, "false");
        for (var i = 0; i < months.Count; i++)
        {
            var m = months[i];
            var height = (double)(Math.Abs(m.Change ?? 0) / span) * 100;
            var words = Word(h, m.Month) + " " + (m.Change is { } c ? Signed(h, c, currency) : "–");
            h.Open(Tag.A); h.Set(Attr.Href, Address(w.View.Range, w.Look, null, Id(m.Month)) + "#moved"); h.Set(Attr.AriaLabel, words); if (m == chosen) h.Class("on"u8);
            h.Open(Tag.Rect); h.Class("lk-hit"u8); h.Set(Attr.X, Percent(i * slot)); h.Set(Attr.Width, Percent(slot)); h.Set(Attr.Height, "100%"); h.Close(Tag.Rect);
            h.Open(Tag.Rect); h.Class("lk-column"u8); if (m.Change < 0) h.Class("lk-down"u8); h.Set(Attr.X, Percent(i * slot + slot * .18)); h.Set(Attr.Width, Percent(slot * .64));
            h.Set(Attr.Y, Percent(m.Change < 0 ? zero : zero - height)); h.Set(Attr.Height, Percent(height)); h.Set(Attr.Rx, "4"); h.Close(Tag.Rect);
            h.Close(Tag.A);
        }
        h.Open(Tag.Rect); h.Class("lk-zero"u8); h.Set(Attr.X, "0"); h.Set(Attr.Width, "100%"); h.Set(Attr.Y, Percent(Math.Min(zero, 99.6))); h.Set(Attr.Height, "1"); h.Close(Tag.Rect);
        h.Close(Tag.Svg);
        // a label every second or third month, more sparsely for years, the last one always
        var every = months.Count <= 12 ? 3 : (months.Count + 5) / 6;
        h.Open(Tag.Svg); h.Class("lk-axis"u8); h.Set(Attr.AriaHidden, "true"); h.Set(Attr.Focusable, "false");
        for (var i = (months.Count - 1) % every; i < months.Count; i += every)
        {
            var d = months[i].Month;
            h.Open(Tag.SvgText); h.Set(Attr.X, Percent((i + .5) * slot)); h.Set(Attr.Y, "14"); h.Set(Attr.Of("text-anchor"), i == months.Count - 1 ? "end" : i == 0 ? "start" : "middle");
            h.Text(d.ToString("MM.yy", CultureInfo.InvariantCulture)); h.Close(Tag.SvgText);
        }
        h.Close(Tag.Svg);

        h.Open(Tag.Div); h.Set(Attr.Id, "moved"); h.Class("stack"u8); h.Class("s"u8);
        h.Open(Tag.H2); h.Text(Word(h, chosen.Month) + ": " + (chosen.Change is { } total ? Signed(h, total, currency) : "–")); h.Close(Tag.H2);
        List<PartRow> rows = [];
        foreach (var (key, amount) in chosen.By)
        {
            var group = w.Groups.FirstOrDefault(g => g.Key == key);
            rows.Add(new PartRow(key == "new" ? PartRow.Tile(Ic.Plus, 9) : PartRow.Tile(group?.Icon ?? Sym.Chart, group?.Cat ?? 9), new T(key == "new" ? "wealth.lk_new" : "wealth.group." + key), null, new Text(Signed(h, amount, currency))));
        }
        if (rows.Count > 0) PartRow.Tray(ref h, rows);
        else { h.Open(Tag.P); h.Class("muted"u8); h.T("wealth.lk_still"); h.Close(Tag.P); }
        h.Close(Tag.Div);
    }

    private static string Word(in Html h, DateOnly d) => h.Plain("booking.month." + d.Month.ToString(CultureInfo.InvariantCulture)) + " " + d.Year.ToString(CultureInfo.InvariantCulture);

    private static string Signed(in Html h, decimal value, string currency) => (value > 0 ? "+" : value < 0 ? "−" : "") + PlanText.Whole(h, Math.Abs(value), currency);

    // every thing in one tray, the largest first
    private static void All(ref Html h, WealthLook w, string action)
    {
        var range = w.Write ? w.View.Range : null;
        var lines = w.Groups.SelectMany(g => g.Lines).OrderByDescending(l => l.Size).ThenBy(l => l.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
        new SwapPart("g-all", PartRow.Rows(lines.Select(l => WealthSide.Debt(l, range, action)))).Write(ref h);
    }
}
