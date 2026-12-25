using System.Globalization;
using System.Text;
using Base.Ui;
using Finance.Bookings;
using Finance.Forecast;

namespace Finance.Pages;

/// <summary>
/// The picture of Prognose, drawn on the server so it stands there without script and at every width: the paths in a box that stretches with the page, the words, the signs and the marked days beside it at places in percent, so they are never
/// stretched. The pointer (<c>ForecastPage.js</c>) only moves a mark between the places this component wrote and shows the words it wrote; it works nothing out.
/// </summary>
public sealed class ForecastChart(ForecastSheet s) : IComponent
{
    private const double PhoneWidth = 300, WideWidth = 620;
    private static readonly Attr Preserve = Attr.Of("preserveaspectratio"), Dy = Attr.Of("dy"), Overflow = Attr.Of("overflow");

    public void Write(ref Html h)
    {
        var p = s.Picture;
        var band = !s.Address.Hides("band") && (p.Monthly || s.Band);
        var d = new ForecastDrawing(p, s.Before, band);
        var signs = ForecastDrawing.Wanted(s.Events, s.Address.Signs, p.Days[0].Day).ToList();
        var (phone, wide) = (d.Signs(signs, PhoneWidth, 31), d.Signs(signs, WideWidth, 33));
        var language = h.Texts.Language;
        var words = new List<string>();
        foreach (var k in new[] { "past", "today", "expected", "sofar", "running", "from_today", "more" }) words.Add(ForecastText.Text(h, "forecast.tip." + k));

        h.Open(Tag.Div); h.Class("fc-chart"u8); if (p.Monthly) h.Class("fc-months"u8); if (p.Monthly && p.Points.Count > 24) h.Class("fc-many"u8);
        h.Set(Attr.Data("points"), Points(h, d)); h.Set(Attr.Data("words"), string.Join('|', words));
        h.Open(Tag.Svg); h.Class("fc-svg"u8); h.Set(Attr.Role, "group"); h.Set(Attr.AriaLabel, Summary(h)); h.Set(Attr.Focusable, "false");

        h.Open(Tag.Svg); h.Set(Attr.Viewbox, "0 0 1000 1000"); h.Set(Preserve, "none"); h.Set(Attr.Width, "100%"); h.Set(Attr.Height, "100%"); h.Set(Attr.AriaHidden, "true");
        foreach (var v in d.Guides()) Path(ref h, v == 0 ? "fc-guide fc-zero" : "fc-guide", "M0 " + ForecastDrawing.Num(d.Y(v)) + "H1000");
        if (p.Monthly) for (var i = 1; i < p.Days.Count; i++) if (p.Days[i].Day is { Month: 1, Day: 1 }) Path(ref h, "fc-year", "M" + ForecastDrawing.Num(d.X(i)) + " 0V1000");
        Path(ref h, "fc-past", d.PastArea);
        Path(ref h, "fc-next", d.FutureArea);
        if (band) Path(ref h, "fc-range", d.Range);
        if (d.Bottom < 0) Path(ref h, "fc-minus", "M0 " + ForecastDrawing.Num(d.Y(0)) + "H1000V1000H0Z");
        if (s.Before is { } before) Path(ref h, "fc-before", d.LineOf(before));
        Path(ref h, "fc-line", d.PastLine);
        Path(ref h, "fc-line fc-dashed", d.FutureLine);
        Path(ref h, "fc-today", "M" + ForecastDrawing.Num(d.X(p.Today)) + " -30V1000");
        h.Close(Tag.Svg);

        foreach (var v in d.Guides())
        {
            Words(ref h, "fc-y fc-on-wide", "0", d.Y(v), "-8", PlanText.Number(language == "de", (decimal)v, "#,##0"), "4");
            Words(ref h, "fc-y fc-on-phone", "0", d.Y(v), "-6", v == 0 ? "0" : PlanText.Number(language == "de", (decimal)v / 1000, "0.##") + "k", "4");
        }
        foreach (var i in d.Ticks(PhoneWidth, 34)) Tick(ref h, d, p, i, "fc-x fc-on-phone");
        foreach (var i in d.Ticks(WideWidth, 46)) Tick(ref h, d, p, i, "fc-x fc-on-wide");
        Words(ref h, "fc-x fc-now", ForecastDrawing.Percent(d.X(p.Today)), 1000, null, h.Plain("fmt.today"), "20");

        if (p.Monthly)
            foreach (var point in p.Points)
            {
                var (x, y) = d.Place(point);
                Dot(ref h, point.Last > p.Today ? "fc-dot fc-open" : "fc-dot", x, y, p.Points.Count > 24 ? "3" : "3.5");
            }
        foreach (var e in wide.Union(phone)) Sign(ref h, d, p, e, wide.Contains(e), phone.Contains(e));
        if (!p.Monthly || band) Dot(ref h, "fc-low", d.Lowest.X, d.Lowest.Y, "6");
        h.Open(Tag.Line); h.Class("fc-cursor"u8); h.Set(Attr.Of("y2"), "100%"); h.Close(Tag.Line);
        Dot(ref h, "fc-mark", 0, 0, "5");
        h.Close(Tag.Svg);
        h.Open(Tag.Div); h.Class("fc-tip"u8); h.Flag(Attr.Hidden); h.Close(Tag.Div);
        h.Close(Tag.Div);
    }

    private static void Path(ref Html h, string classes, string d)
    {
        if (d.Length == 0) return;
        h.Open(Tag.Path); foreach (var c in classes.Split(' ')) h.Class(c);
        h.Set(Attr.D, d); h.Close(Tag.Path);
    }

    private static void Words(ref Html h, string classes, string x, double y, string? dx, string text, string dy)
    {
        h.Open(Tag.SvgText); foreach (var c in classes.Split(' ')) h.Class(c);
        h.Set(Attr.X, x); h.Set(Attr.Y, ForecastDrawing.Percent(y)); if (dx is not null) h.Set(Attr.Of("dx"), dx); h.Set(Dy, dy); h.Set(Attr.AriaHidden, "true"); h.Text(text); h.Close(Tag.SvgText);
    }

    private static void Tick(ref Html h, ForecastDrawing d, ForecastPicture p, int i, string classes)
    {
        var day = p.Days[i].Day;
        Words(ref h, classes, ForecastDrawing.Percent(d.X(i)), 1000, null, p.Days.Count <= 70 ? ForecastText.Day(h, day) : day.Month == 1 ? day.Year.ToString(CultureInfo.InvariantCulture) : h.Plain("fmt.month." + day.Month), "20");
    }

    private static void Dot(ref Html h, string classes, double x, double y, string r)
    {
        h.Open(Tag.Circle); foreach (var c in classes.Split(' ')) h.Class(c);
        h.Set(Attr.Cx, ForecastDrawing.Percent(x)); h.Set(Attr.Cy, ForecastDrawing.Percent(y)); h.Set(Attr.R, r); h.Set(Attr.AriaHidden, "true"); h.Close(Tag.Circle);
    }

    /// <summary>A special payment: a round sign on a stem that stands on the line at its day.</summary>
    private void Sign(ref Html h, ForecastDrawing d, ForecastPicture p, PictureEvent e, bool onWide, bool onPhone)
    {
        var day = d.DayOf(e);
        var name = Name(h, e);
        var amount = ForecastText.Signed(h, e.Amount, s.Currency);
        h.Open(Tag.Svg); h.Class("fc-sign"u8); h.Class("fc-c" + (e.Color ?? ForecastText.Colour(e.Kind))); if (!onPhone) h.Class("fc-on-wide"u8); if (!onWide) h.Class("fc-on-phone"u8);
        h.Set(Attr.X, ForecastDrawing.Percent(d.X(day))); h.Set(Attr.Y, ForecastDrawing.Percent(d.Y(p.LineAt(day).Value))); h.Set(Overflow, "visible");
        h.Set(Attr.Role, "img"); h.Set(Attr.AriaLabel, name + ", " + ForecastText.Day(h, e.Day) + ": " + amount);
        h.Set(Attr.Data("point"), p.PointOf(day).ToString(CultureInfo.InvariantCulture)); h.Set(Attr.Data("name"), Clean(name)); h.Set(Attr.Data("amount"), amount);
        Path(ref h, "fc-stem", "M0 0V-32");
        h.Open(Tag.Circle); h.Set(Attr.Cy, "-32"); h.Set(Attr.R, "14"); h.Close(Tag.Circle);
        h.Open(Tag.Svg); h.Set(Attr.X, "-9"); h.Set(Attr.Y, "-41"); h.Set(Attr.Width, "18"); h.Set(Attr.Height, "18");
        Icon.WriteSmall(ref h, e.Icon is { } own && IconSprite.Has(own) ? own : ForecastText.Symbol(e.Kind));
        h.Close(Tag.Svg);
        h.Close(Tag.Svg);
    }

    private static string Name(in Html h, PictureEvent e) => e.Label.Length > 0 ? e.Label : ForecastText.Text(h, e.Id is ForecastPlay.Spend or ForecastPlay.Income ? "forecast.item." + e.Id : "forecast.once_payment");

    /// <summary>The two signs the words of the pointer are cut at never stand in a name.</summary>
    private static string Clean(string name) => name.Replace('|', '/').Replace('~', '-');

    private string Summary(in Html h) => h.Plain("forecast.summary").Replace("{from}", ForecastText.Day(h, s.Picture.Days[0].Day, true)).Replace("{to}", ForecastText.Day(h, s.To, true))
        .Replace("{start}", PlanText.Whole(h, s.Start, s.Currency)).Replace("{low}", PlanText.Whole(h, s.Picture.Days[s.Picture.LowestDay].Value, s.Currency)).Replace("{end}", PlanText.Whole(h, s.End, s.Currency));

    /// <summary>
    /// What the pointer shows at each point, in the words of the page: the place, the day or the month, which of the state words, the figure, the line under it, then lines of a kind (s a figure, p money that came, m money that went, n how many more),
    /// a name and an amount each.
    /// </summary>
    private string Points(in Html h, ForecastDrawing d)
    {
        var p = s.Picture;
        var most = p.Monthly ? 4 : 5;
        var of = s.Events.Where(e => e.Day >= p.Days[0].Day && (p.Monthly || !e.Spread)).ToLookup(e => p.PointOf(d.DayOf(e)));
        var sb = new StringBuilder(p.Points.Count * 90);
        for (var i = 0; i < p.Points.Count; i++)
        {
            var q = p.Points[i];
            var (x, y) = d.Place(q);
            if (i > 0) sb.Append('~');
            sb.Append(ForecastDrawing.Num(x)).Append('|').Append(ForecastDrawing.Num(y)).Append('|');
            var past = q.Last < p.Today;
            if (p.Monthly)
            {
                var running = !past && q.Day.Year == s.Today.Year && q.Day.Month == s.Today.Month;
                sb.Append(h.Plain("day.mon." + q.Day.Month)).Append(' ').Append(q.Day.Year).Append('|').Append(running ? i > 0 && p.Points[i - 1].Day.Month == q.Day.Month && p.Points[i - 1].Day.Year == q.Day.Year ? 5 : q.Last > p.Today ? 4 : 3 : past ? 0 : 2);
                sb.Append('|').Append(Money(h, q.Value)).Append('|').Append(ForecastText.Text(h, "forecast.tip.mean"));
                Stat(sb, h, h.Plain("forecast.tip.low").Replace("{day}", ForecastText.Day(h, q.LowDay)), q.Low);
                Stat(sb, h, h.Plain("forecast.tip.high").Replace("{day}", ForecastText.Day(h, q.HighDay)), q.High);
                if (i == p.Points.Count - 1 && q.Last > p.Today) Stat(sb, h, h.Plain("forecast.tip.on").Replace("{day}", ForecastText.Day(h, q.LastDay)), p.Days[^1].Value);
            }
            else
            {
                sb.Append(ForecastText.Weekday(h, q.Day)).Append(' ').Append(ForecastText.Day(h, q.Day, q.Day.Year != s.Today.Year)).Append('|').Append(past ? 0 : i == p.Today ? 1 : 2).Append('|').Append(Money(h, q.Value)).Append('|');
                if (q.High - q.Low > 20) sb.Append(h.Plain("forecast.tip.between").Replace("{low}", Money(h, q.Low)).Replace("{high}", Money(h, q.High)));
            }
            var paid = new List<(string Name, decimal Amount)>();
            foreach (var g in of[i].GroupBy(e => (e.Kind, e.Id is ForecastPlay.Spend or ForecastPlay.Income ? e.Id : e.Label))) paid.Add((Name(h, g.First()), g.Sum(e => e.Amount)));
            var rows = paid.Where(e => Math.Abs(e.Amount) >= 0.5m).OrderByDescending(e => Math.Abs(e.Amount)).ToList();
            foreach (var (name, amount) in rows.Take(most)) sb.Append(amount > 0 ? "|p|" : "|m|").Append(Clean(name.Length > 28 ? name[..27].TrimEnd() + "…" : name)).Append('|').Append(ForecastText.Signed(h, amount, s.Currency));
            if (rows.Count > most) sb.Append("|n|").Append(rows.Count - most).Append('|');
        }
        return sb.ToString();
    }

    private string Money(in Html h, decimal v) => PlanText.Whole(h, v, s.Currency);
    private void Stat(StringBuilder sb, in Html h, string words, decimal v) => sb.Append("|s|").Append(words).Append('|').Append(Money(h, v));
}
