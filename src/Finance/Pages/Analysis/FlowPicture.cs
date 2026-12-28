using System.Globalization;
using Base.Ui;
using Finance.Analysis;

namespace Finance.Pages;

/// <summary>
/// The picture of <see cref="MoneyFlow"/>: bands from where the money comes through one bar to where it goes, as thick as the amount. All is drawn by the server; the names and amounts are text, so the picture needs no table beside it.
/// </summary>
internal sealed class FlowPicture(MoneyFlow flow, FlowParts parts) : IComponent
{
    private static string N(double v) => v.ToString("0.##", CultureInfo.InvariantCulture);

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

    public void Write(ref Html h)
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
}
