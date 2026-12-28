using System.Globalization;
using Base.Ui;
using Finance.Analysis;

namespace Finance.Pages;

/// <summary>
/// The picture of <see cref="MoneyFlow"/> in the three looks: A bands from where the money comes through one bar to where it goes, as thick as the amount; B one area cut into parts as large as the amount; C steps, each part takes its piece
/// from what is there until what is left. To give up a look, delete its method. All is drawn by the server; the names and amounts are text, so the picture needs no table beside it.
/// </summary>
internal sealed class FlowPicture(MoneyFlow flow, FlowParts parts, char look) : IComponent
{
    public void Write(ref Html h)
    {
        if (look == 'b') Areas(ref h); else if (look == 'c') Steps(ref h); else Bands(ref h);
    }

    private static string N(double v) => v.ToString("0.##", CultureInfo.InvariantCulture);

    // ---- A ----
    private const double BarHeight = 420, RowHeight = 54, Gap = 6;

    /// <summary>One side: the rows under each other, each as high as its part of the bar, at least as high as its words.</summary>
    private sealed record Side(IReadOnlyList<FlowPart> Parts, double[] Node, double[] Row)
    {
        public static Side Of(IReadOnlyList<FlowPart> parts, double scale)
        {
            var node = parts.Select(p => Math.Max(2, (double)p.Amount * scale)).ToArray();
            return new(parts, node, [.. node.Select(n => Math.Max(RowHeight, Math.Ceiling(n)))]);
        }

        public double Height => Row.Sum() + Gap * (Row.Length - 1);
    }

    private void Bands(ref Html h)
    {
        var scale = BarHeight / (double)flow.Total;
        var one = flow.From.Count == 1;     // it all comes from one place: that is the bar itself
        var (from, to) = (Side.Of(flow.From, scale), Side.Of(flow.To, scale));
        var height = Math.Max(BarHeight, Math.Max(from.Height, to.Height));
        h.Open(Tag.Section); h.Class("card"u8); h.Class("pad"u8); h.Class("fl-bands"u8); if (one) h.Class("fl-single"u8);
        h.Open(Tag.H2); h.T(parts.In is null ? "flow.in" : "flow.out"); h.Close(Tag.H2);
        h.Open(Tag.H2); h.T("flow.to"); h.Close(Tag.H2);
        Column(ref h, from, true, !one);
        if (!one) Fan(ref h, from, height, true);
        h.Open(Tag.Svg); h.Class("fl-bar"u8); if (one) h.Class("cat-" + parts.Cat(flow.From[0]).ToString(CultureInfo.InvariantCulture)); h.Set(Attr.Width, "12"); h.Set(Attr.Height, N(height)); h.Set(Attr.AriaHidden, "true"); h.Set(Attr.Focusable, "false");
        h.Open(Tag.Rect); h.Set(Attr.Y, N((height - BarHeight) / 2)); h.Set(Attr.Width, "12"); h.Set(Attr.Height, N(BarHeight)); h.Set(Attr.Rx, "4"); h.Close(Tag.Rect);
        h.Close(Tag.Svg);
        Fan(ref h, to, height, false);
        Column(ref h, to, false, true);
        h.Close(Tag.Section);
    }

    private void Column(ref Html h, Side side, bool left, bool nodes)
    {
        h.Open(Tag.Ul); h.Class("fl-side"u8); if (left) h.Class("fl-left"u8);
        for (var i = 0; i < side.Parts.Count; i++)
        {
            var (p, row, node) = (side.Parts[i], side.Row[i], side.Node[i]);
            var href = parts.Href(p);
            h.Open(Tag.Li);
            h.Open(href is null ? Tag.Div : Tag.A); h.Class("fl-row"u8); h.Class("cat-" + parts.Cat(p).ToString(CultureInfo.InvariantCulture)); if (href is not null) h.Set(Attr.Href, href);
            if (nodes) Node(ref h, row, node);
            new Lead(parts.Icon(p), "cat-" + parts.Cat(p).ToString(CultureInfo.InvariantCulture) + " cat-soft").Write(ref h);
            var name = parts.Name(h, p);
            h.Open(Tag.Span); h.Class("fl-name"u8); h.Set(Attr.Title, name);
            h.Open(Tag.B); h.Text(name); h.Close(Tag.B);
            h.Open(Tag.Span); h.Text(parts.Words.Whole(p.Amount)); h.Open(Tag.Small); h.Text(" · " + parts.Share(p, flow.Total)); h.Close(Tag.Small); h.Close(Tag.Span);
            h.Close(Tag.Span);
            h.Close(href is null ? Tag.Div : Tag.A);
            h.Close(Tag.Li);
        }
        h.Close(Tag.Ul);
    }

    /// <summary>The piece at the end of a band; it is as high as the row, so the row keeps the height the bands are drawn for.</summary>
    private static void Node(ref Html h, double row, double node)
    {
        h.Open(Tag.Svg); h.Class("fl-node"u8); h.Set(Attr.Width, "10"); h.Set(Attr.Height, N(row)); h.Set(Attr.AriaHidden, "true"); h.Set(Attr.Focusable, "false");
        h.Open(Tag.Rect); h.Set(Attr.Y, N((row - node) / 2)); h.Set(Attr.Width, "10"); h.Set(Attr.Height, N(node)); h.Set(Attr.Rx, N(Math.Min(4, node / 2))); h.Close(Tag.Rect);
        h.Close(Tag.Svg);
    }

    /// <summary>The bands between a side and the bar: at both ends as thick as the amount.</summary>
    private void Fan(ref Html h, Side side, double height, bool left)
    {
        h.Open(Tag.Svg); h.Class("fl-fan"u8); h.Set(Attr.Height, N(height)); h.Set(Attr.Viewbox, "0 0 100 " + N(height)); h.Set(Attr.Of("preserveaspectratio"), "none"); h.Set(Attr.AriaHidden, "true"); h.Set(Attr.Focusable, "false");
        var (row, bar) = ((height - side.Height) / 2, (height - BarHeight) / 2);
        for (var i = 0; i < side.Parts.Count; i++)
        {
            var p = side.Parts[i];
            var thick = (double)p.Amount / (double)flow.Total * BarHeight;
            var (atRow, atBar) = (row + (side.Row[i] - side.Node[i]) / 2, bar);
            var (a, b) = left ? (atRow, atBar) : (atBar, atRow);
            var (ta, tb) = left ? (side.Node[i], thick) : (thick, side.Node[i]);
            h.Open(Tag.Path); h.Class("cat-" + parts.Cat(p).ToString(CultureInfo.InvariantCulture));
            h.Set(Attr.D, $"M0 {N(a)}C50 {N(a)} 50 {N(b)} 100 {N(b)}V{N(b + tb)}C50 {N(b + tb)} 50 {N(a + ta)} 0 {N(a + ta)}Z");
            h.Open(Tag.Title); h.Text(parts.Name(h, p) + ": " + parts.Words.Whole(p.Amount)); h.Close(Tag.Title);
            h.Close(Tag.Path);
            row += side.Row[i] + Gap;
            bar += thick;
        }
        h.Close(Tag.Svg);
    }

    // ---- B ----
    private void Areas(ref Html h)
    {
        h.Open(Tag.Section); h.Class("card"u8); h.Class("pad"u8); h.Class("fl-areas"u8);
        h.Open(Tag.H2); h.T("flow.to"); h.Close(Tag.H2);
        // cut anew for a wide and for a narrow place, the style sheet shows one of them; the narrowest width each is shown at decides which words have room
        Map(ref h, "fl-wide", 700, 440);
        Map(ref h, "fl-tall", 300, 540);
        h.Close(Tag.Section);
        if (flow.From.Count > 1 || parts.In is null) List(ref h, flow.From, "flow.in");
        List(ref h, flow.To, "flow.each");
    }

    private void Map(ref Html h, string shape, double width, double height)
    {
        h.Open(Tag.Svg); h.Class("fl-map"u8); h.Class(shape); h.Set(Attr.Width, "100%"); h.Set(Attr.Height, N(height)); h.Set(Attr.Role, "group"); h.AttrT(Attr.AriaLabel, "flow.to");
        var sum = (double)flow.To.Sum(p => p.Amount);
        var places = FlowAreas.Cut([.. flow.To.Select(p => (double)p.Amount / sum)], width, height);
        for (var i = 0; i < places.Length; i++)
        {
            var (p, r) = (flow.To[i], places[i]);
            var name = parts.Name(h, p);
            var href = parts.Href(p);
            if (href is not null) { h.Open(Tag.A); h.Set(Attr.Href, href); h.Set(Attr.AriaLabel, name + ", " + parts.Words.Whole(p.Amount)); }
            h.Open(Tag.Svg); h.Class("fl-area"u8); h.Class("cat-" + parts.Cat(p).ToString(CultureInfo.InvariantCulture));
            h.Set(Attr.X, N(r.X / width * 100) + "%"); h.Set(Attr.Y, N(r.Y)); h.Set(Attr.Width, N(r.W / width * 100) + "%"); h.Set(Attr.Height, N(r.H));
            h.Open(Tag.Title); h.Text(name + ": " + parts.Words.Whole(p.Amount) + " · " + parts.Share(p, flow.Total)); h.Close(Tag.Title);
            h.Open(Tag.Rect); h.Set(Attr.Width, "100%"); h.Set(Attr.Height, "100%"); h.Set(Attr.Rx, "10"); h.Close(Tag.Rect);
            Label(ref h, p, name, r);
            h.Close(Tag.Svg);
            if (href is not null) h.Close(Tag.A);
        }
        h.Close(Tag.Svg);
    }

    /// <summary>The words of an area as far as it has room: name, amount and share, else smaller with the name in two lines, else its sign.</summary>
    private void Label(ref Html h, FlowPart p, string name, FlowAreas.Place r)
    {
        var amount = parts.Words.Whole(p.Amount);
        if (r.H >= 58 && r.W >= Math.Max(name.Length * 8.2, amount.Length * 8.6) + 26)
        {
            Words(ref h, 14, 27, "fl-t", name);
            Words(ref h, 14, 47, "fl-v", amount);
            if (r.H >= 86) Words(ref h, 14, 66, "fl-s", parts.Share(p, flow.Total));
            return;
        }
        string[] lines = name.Length * 7.2 + 20 <= r.W ? [name] : name.Split(' ', 2);
        if (lines.All(l => l.Length * 7.2 + 20 <= r.W) && amount.Length * 7.2 + 20 <= r.W && r.H >= 32 + 16 * lines.Length)
        {
            for (var i = 0; i < lines.Length; i++) Words(ref h, 10, 21 + 16 * i, "fl-t fl-s", lines[i]);
            Words(ref h, 10, 21 + 16 * lines.Length, "fl-s", amount);
            return;
        }
        if (r.W < 26 || r.H < 24) return;
        h.Open(Tag.Svg); h.Class("fl-sign"u8); h.Set(Attr.X, "50%"); h.Set(Attr.Y, "50%"); h.Set(Attr.Width, "18"); h.Set(Attr.Height, "18");
        Icon.Write(ref h, parts.Icon(p));
        h.Close(Tag.Svg);
    }

    private static void Words(ref Html h, int x, int y, string kind, string text)
    {
        h.Open(Tag.SvgText); foreach (var k in kind.Split(' ')) h.Class(k); h.Set(Attr.X, N(x)); h.Set(Attr.Y, N(y)); h.Text(text); h.Close(Tag.SvgText);
    }

    private void List(ref Html h, IReadOnlyList<FlowPart> of, string titleKey)
    {
        h.Open(Tag.Section); h.Class("fl-list"u8);
        h.Open(Tag.H2); h.T(titleKey); h.Close(Tag.H2);
        PartRow.Tray(ref h, [.. of.Select(p => Row(p, null, parts.Href(p), null))], two: true);
        h.Close(Tag.Section);
    }

    private PartRow Row(FlowPart p, (double, double, int)? bar, string? href, IComponent? body, bool minus = false) =>
        new(PartRow.Tile(parts.Icon(p), parts.Cat(p)), new Piece((ref Html w) => w.Text(parts.Name(w, p))), new Piece((ref Html w) => w.Text(parts.Share(p, flow.Total))),
            new Piece((ref Html w) => w.Text((minus ? "−" : "") + parts.Words.Whole(p.Amount)))) { Bar = bar, Href = href, Body = body };

    // ---- C ----
    private void Steps(ref Html h)
    {
        var (total, at) = ((double)flow.Total, 0d);
        var rows = new List<IComponent>();
        foreach (var p in flow.From)
        {
            rows.Add(Row(p, (at / total * 100, (at + (double)p.Amount) / total * 100, parts.Cat(p)), parts.Href(p), null));
            at += (double)p.Amount;
        }
        foreach (var p in flow.To)
        {
            var c = parts.Of(p);
            var left = p.Kind == FlowPart.Left;
            rows.Add(Row(p, ((left ? 0 : at - (double)p.Amount) / total * 100, at / total * 100, parts.Cat(p)), c is null ? parts.Href(p) : null, c is null ? null : Made(c), !left));
            at -= (double)p.Amount;
        }
        PartRow.Tray(ref h, rows, bars: true);
    }

    /// <summary>What a category is made of, each part the way to its bookings.</summary>
    private RowList Made(LookCategory c)
    {
        var within = parts.Within(c);
        List<ListRow> rows = [.. MoneyFlow.Inside(c).To.Select(p => new ListRow(new Avatar("") { IconName = within.Icon(p), Cat = within.Cat(p), Square = true }, new Piece((ref Html w) => w.Text(within.Name(w, p))), null,
            new Piece((ref Html w) => w.Text(within.Words.Whole(p.Amount)))) { Href = within.Href(p) })];
        rows.Add(new ListRow(new Avatar("") { IconName = "list", Square = true }, new T("analysis.all_bookings"), null) { Href = parts.BookingsOf(c) });
        return new RowList(rows);
    }
}

/// <summary>Cuts an area into parts as large as their shares, as near to squares as it goes (the largest first, row by row along the shorter side), with a small gap.</summary>
internal static class FlowAreas
{
    public readonly record struct Place(double X, double Y, double W, double H);

    private const double Between = 4;

    /// <summary><paramref name="shares"/> add up to 1; the places are in the same order.</summary>
    public static Place[] Cut(double[] shares, double width, double height)
    {
        var order = Enumerable.Range(0, shares.Length).OrderByDescending(i => shares[i]).ToArray();
        var places = new Place[shares.Length];
        var (x, y, w, h, area) = (0d, 0d, width, height, width * height);
        for (var at = 0; at < order.Length;)
        {
            var side = Math.Min(w, h);
            var n = 1;
            while (at + n < order.Length && Worst(shares, order, at, n + 1, area, side) <= Worst(shares, order, at, n, area, side)) n++;
            var sum = 0d;
            for (var i = at; i < at + n; i++) sum += shares[order[i]] * area;
            var deep = side <= 0 ? 0 : sum / side;
            var along = 0d;
            for (var i = at; i < at + n; i++)
            {
                var len = deep <= 0 ? 0 : shares[order[i]] * area / deep;
                places[order[i]] = Trim(w >= h ? new(x, y + along, deep, len) : new(x + along, y, len, deep), width, height);
                along += len;
            }
            if (w >= h) { x += deep; w -= deep; } else { y += deep; h -= deep; }
            at += n;
        }
        return places;
    }

    /// <summary>The longest shape in a row of <paramref name="n"/> parts: 1 is a square.</summary>
    private static double Worst(double[] shares, int[] order, int at, int n, double area, double side)
    {
        double sum = 0, most = 0, least = double.MaxValue;
        for (var i = at; i < at + n; i++) { var a = shares[order[i]] * area; sum += a; most = Math.Max(most, a); least = Math.Min(least, a); }
        return Math.Max(side * side * most / (sum * sum), sum * sum / (side * side * least));
    }

    // the gap lies between two parts, not at the edge
    private static Place Trim(Place p, double width, double height) =>
        new(p.X, p.Y, Math.Max(1, p.W - (p.X + p.W < width - 0.5 ? Between : 0)), Math.Max(1, p.H - (p.Y + p.H < height - 0.5 ? Between : 0)));
}
