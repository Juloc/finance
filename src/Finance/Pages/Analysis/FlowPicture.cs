using System.Globalization;
using Base.Ui;
using Finance.Analysis;

namespace Finance.Pages;

/// <summary>The part of the picture that is opened: what it is made of, how those are called, and the list of all its bookings when there is one.</summary>
internal sealed record FlowOpen(FlowPart Part, MoneyFlow Flow, FlowParts Parts, string? All);

/// <summary>
/// The picture of <see cref="MoneyFlow"/>: bands from where the money comes through one bar to where it goes, as thick as the amount. An opened part (<see cref="FlowOpen"/>) keeps its place: its name is a head, and its band splits into one
/// for each thing it is made of. Opening is a post that puts in only the picture anew (<see cref="Swap"/>), so the page stays where it is. All is drawn by the server; the names and amounts are text, so the picture needs no table beside it.
/// </summary>
internal sealed class FlowPicture(MoneyFlow flow, FlowParts parts, FlowOpen? open, string address) : IComponent
{
    /// <summary>The part of the page a press puts in anew, and the field that says what to open; empty closes.</summary>
    public const string Part = "flow", Field = "in";

    private static string N(double v) => v.ToString("0.##", CultureInfo.InvariantCulture);

    private const double BarHeight = 420, RowHeight = 54, LinkHeight = 40, Gap = 6;

    /// <summary>One row of a side: a part with its band (<see cref="Node"/> high at the row, <see cref="Thick"/> at the bar), or, without one, the head of an opened part and the link to all its bookings.</summary>
    private sealed record Row(FlowPart Part, double Node, double Thick, FlowParts Words, bool Head = false, bool Inner = false, bool Link = false)
    {
        public bool Bare => Head || Link;
        public double Height => Link ? LinkHeight : Head ? RowHeight : Math.Max(RowHeight, Math.Ceiling(Node));
    }

    private static Row Of(FlowPart p, double thick, FlowParts words, bool inner = false) => new(p, Math.Max(2, thick), thick, words, Inner: inner);

    private List<Row> Rows(IReadOnlyList<FlowPart> side, double scale)
    {
        var rows = new List<Row>();
        foreach (var p in side)
        {
            var thick = (double)p.Amount * scale;
            if (open is null || !ReferenceEquals(side, flow.To) || p != open.Part) { rows.Add(Of(p, thick, parts)); continue; }
            rows.Add(new(p, 0, 0, parts, Head: true));
            // its parts share its band; with refunds they are more than it, so each takes its share
            var all = (double)open.Flow.To.Sum(k => k.Amount);
            rows.AddRange(open.Flow.To.Select(k => Of(k, (double)k.Amount / all * thick, open.Parts, true)));
            if (open.All is not null) rows.Add(new(p, 0, 0, parts, Link: true));
        }
        return rows;
    }

    private static double Height(List<Row> rows) => rows.Sum(r => r.Height) + Gap * (rows.Count - 1);

    public void Write(ref Html h)
    {
        var scale = BarHeight / (double)flow.Total;
        var (from, to) = (Rows(flow.From, scale), Rows(flow.To, scale));
        var height = Math.Max(BarHeight, Math.Max(Height(from), Height(to)));
        new Form(address, new Piece((ref Html w) => Bands(ref w, from, to, height))) { Layout = "", SwapParts = [Part] }.Write(ref h);
    }

    private void Bands(ref Html h, List<Row> from, List<Row> to, double height)
    {
        h.Open(Tag.Section); h.Class("card"u8); h.Class("pad"u8); h.Class("fl-bands"u8);
        Column(ref h, from, true);
        Fan(ref h, from, height, true);
        h.Open(Tag.Svg); h.Class("fl-bar"u8); h.Set(Attr.Width, "12"); h.Set(Attr.Height, N(height)); h.Set(Attr.AriaHidden, "true"); h.Set(Attr.Focusable, "false");
        h.Open(Tag.Rect); h.Set(Attr.Y, N((height - BarHeight) / 2)); h.Set(Attr.Width, "12"); h.Set(Attr.Height, N(BarHeight)); h.Close(Tag.Rect);
        h.Close(Tag.Svg);
        Fan(ref h, to, height, false);
        Column(ref h, to, false);
        h.Close(Tag.Section);
    }

    private void Column(ref Html h, List<Row> rows, bool left)
    {
        h.Open(Tag.Ul); h.Class("fl-side"u8); if (left) h.Class("fl-left"u8); h.AttrT(Attr.AriaLabel, left ? "flow.in" : "flow.to");
        foreach (var r in rows)
        {
            var p = r.Part;
            var cat = "cat-" + r.Words.Cat(p).ToString(CultureInfo.InvariantCulture);
            if (r.Link)
            {
                h.Open(Tag.Li); h.Open(Tag.A); h.Class("fl-row"u8); h.Class("fl-all"u8); h.Set(Attr.Href, open!.All!); Node(ref h, r, left); h.Open(Tag.Span); h.T("flow.bookings"); h.Close(Tag.Span); Base.Ui.Icon.WriteSmall(ref h, Ic.Right); h.Close(Tag.A); h.Close(Tag.Li);
                continue;
            }
            var opens = left ? null : r.Words.Opens(p);
            var href = opens is null ? r.Words.Href(p) : null;
            var tag = opens is not null ? Tag.Button : href is not null ? Tag.A : Tag.Div;
            h.Open(Tag.Li);
            h.Open(tag); h.Class("fl-row"u8); if (r.Head) h.Class("fl-open"u8); h.Class(cat); if (href is not null) h.Set(Attr.Href, href);
            // a part that opens says so, and which one is open
            if (opens is not null) { h.Set(Attr.Type, "submit"); h.Set(Attr.NameOf, Field); h.Set(Attr.Value, r.Head ? "" : opens); h.Set(Attr.Of("aria-expanded"), r.Head ? "true" : "false"); h.Set(Swap.FocusAttr, "flow-" + opens); }
            Node(ref h, r, left);
            new Lead(r.Words.Icon(p), cat + " cat-soft").Write(ref h);
            var name = r.Words.Name(h, p);
            h.Open(Tag.Span); h.Class("fl-name"u8); h.Set(Attr.Title, name);
            h.Open(Tag.B); h.Text(name); h.Close(Tag.B);
            h.Open(Tag.Span); h.Text(parts.Words.Whole(p.Amount)); h.Open(Tag.Small); h.Text(" · " + parts.Share(p, flow.Total)); h.Close(Tag.Small); h.Close(Tag.Span);
            h.Close(Tag.Span);
            if (opens is not null) Base.Ui.Icon.WriteSmall(ref h, r.Head ? Sym.Up : Ic.Down);
            h.Close(tag);
            h.Close(Tag.Li);
        }
        h.Close(Tag.Ul);
    }

    /// <summary>The piece at the end of a band, round only on its outer side; it is as high as the row, so the row keeps the height the bands are drawn for.</summary>
    private static void Node(ref Html h, Row r, bool left)
    {
        h.Open(Tag.Svg); h.Class("fl-node"u8); h.Set(Attr.Width, "10"); h.Set(Attr.Height, N(r.Height)); h.Set(Attr.AriaHidden, "true"); h.Set(Attr.Focusable, "false");
        if (!r.Bare)
        {
            var (top, end, round) = ((r.Height - r.Node) / 2, (r.Height + r.Node) / 2, Math.Min(4, r.Node / 2));
            h.Open(Tag.Path);
            h.Set(Attr.D, left ? $"M10 {N(top)}H{N(round)}Q0 {N(top)} 0 {N(top + round)}V{N(end - round)}Q0 {N(end)} {N(round)} {N(end)}H10Z"
                : $"M0 {N(top)}H{N(10 - round)}Q10 {N(top)} 10 {N(top + round)}V{N(end - round)}Q10 {N(end)} {N(10 - round)} {N(end)}H0Z");
            h.Close(Tag.Path);
        }
        h.Close(Tag.Svg);
    }

    /// <summary>The bands between a side and the bar: at both ends as thick as the amount.</summary>
    private static void Fan(ref Html h, List<Row> rows, double height, bool left)
    {
        h.Open(Tag.Svg); h.Class("fl-fan"u8); h.Set(Attr.Height, N(height)); h.Set(Attr.Viewbox, "0 0 100 " + N(height)); h.Set(Attr.Of("preserveaspectratio"), "none"); h.Set(Attr.AriaHidden, "true"); h.Set(Attr.Focusable, "false");
        var (row, bar) = ((height - Height(rows)) / 2, (height - BarHeight) / 2);
        foreach (var r in rows)
        {
            if (!r.Bare)
            {
                var (atRow, atBar) = (row + (r.Height - r.Node) / 2, bar);
                var (a, b) = left ? (atRow, atBar) : (atBar, atRow);
                var (ta, tb) = left ? (r.Node, r.Thick) : (r.Thick, r.Node);
                h.Open(Tag.Path); h.Class("cat-" + r.Words.Cat(r.Part).ToString(CultureInfo.InvariantCulture));
                h.Set(Attr.D, $"M0 {N(a)}C50 {N(a)} 50 {N(b)} 100 {N(b)}V{N(b + tb)}C50 {N(b + tb)} 50 {N(a + ta)} 0 {N(a + ta)}Z");
                h.Open(Tag.Title); h.Text(r.Words.Name(h, r.Part) + ": " + r.Words.Words.Whole(r.Part.Amount)); h.Close(Tag.Title);
                h.Close(Tag.Path);
            }
            row += r.Height + Gap;
            bar += r.Thick;
        }
        h.Close(Tag.Svg);
    }
}
