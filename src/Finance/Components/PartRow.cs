using System.Globalization;
using Base.Ui;

namespace Finance.Pages;

/// <summary>
/// One raised row of a calculation or a plan, in a tray (<see cref="Tray"/>): a sign, a name with a line under it, an optional bar on a scale all rows share, and a figure at the end. With <see cref="Body"/> it folds open, with
/// <see cref="Href"/> it is a link, else only a row.
/// </summary>
internal sealed class PartRow(IComponent? lead, IComponent name, IComponent? sub, IComponent end) : IComponent
{
    public const string Css = "p/PartRow.css";

    public IComponent? Body { get; init; }
    public bool Open { get; init; }

    public string? Href { get; init; }

    /// <summary>The figure says something else than a sum that counts: quieter.</summary>
    public bool Quiet { get; init; }

    /// <summary>The end holds what can be done with the row (or nothing follows it), so it stands at the edge: no room is kept for the arrow of rows that open.</summary>
    public bool Edge { get; init; }

    /// <summary>The end holds keys with words: on a narrow window they stand under the name, over the whole width.</summary>
    public bool Below { get; init; }

    /// <summary>From where to where the bar goes, in per cent of the scale, and its colour.</summary>
    public (double From, double To, int Cat)? Bar { get; init; }

    public static Lead Tile(string icon, int cat) => new(icon, "cat-" + cat.ToString(CultureInfo.InvariantCulture) + " cat-soft");

    /// <summary>The tray the rows lie in; <paramref name="bars"/>: on a wide window the bars stand between name and figure, under each other; <paramref name="two"/>: as many columns as there is room for, filled from the left to the right.</summary>
    public static void Tray(ref Html h, IEnumerable<IComponent> rows, bool bars = false, bool two = false)
    {
        h.Use(Css);
        h.Open(Tag.Div); h.Class("prw-tray"u8); if (bars) h.Class("prw-bars"u8); if (two) h.Class("prw-two"u8);
        foreach (var r in rows) r.Write(ref h);
        h.Close(Tag.Div);
    }

    /// <summary>The tray as a part of a page.</summary>
    public static IComponent Rows(IEnumerable<IComponent> rows, bool two = false) => new Piece((ref Html h) => Tray(ref h, rows, two: two));

    public void Write(ref Html h)
    {
        h.Use(Css);
        var tag = Body is not null ? Tag.Summary : Href is not null ? Tag.A : Tag.Div;
        h.Open(Body is null ? Tag.Div : Tag.Details); h.Class("prw"u8); if (Body is not null && Open) h.Flag(Attr.Open);
        h.Open(tag); h.Class("prw-head"u8); if (lead is null) h.Class("prw-plain"u8); if (Edge) h.Class("prw-keys"u8); if (Below) h.Class("prw-below"u8); if (Href is not null) h.Set(Attr.Href, Href);
        lead?.Write(ref h);
        h.Open(Tag.Span); h.Class("prw-name"u8);
        h.Open(Tag.B); name.Write(ref h); h.Close(Tag.B);
        if (sub is not null) { h.Open(Tag.Span); sub.Write(ref h); h.Close(Tag.Span); }
        h.Close(Tag.Span);
        if (Bar is { } bar) WriteBar(ref h, bar.From, bar.To, bar.Cat);
        h.Open(Tag.Span); h.Class("prw-end"u8); if (Quiet) h.Class("prw-quiet"u8); end.Write(ref h); h.Close(Tag.Span);
        if (Body is not null || Href is not null) Icon.WriteSmall(ref h, Body is not null ? Ic.Down : Ic.Right);
        h.Close(tag);
        Body?.Write(ref h);
        h.Close(Body is null ? Tag.Div : Tag.Details);
    }

    // drawn with attributes, never a style (SEC-02)
    private static void WriteBar(ref Html h, double from, double to, int cat)
    {
        static string Percent(double v) => Math.Clamp(v, 0, 100).ToString("0.##", CultureInfo.InvariantCulture) + "%";
        h.Open(Tag.Svg); h.Class("prw-bar"u8); h.Class("cat-" + cat.ToString(CultureInfo.InvariantCulture)); h.Set(Attr.AriaHidden, "true"); h.Set(Attr.Focusable, "false");
        if (to > from) { h.Open(Tag.Rect); h.Set(Attr.X, Percent(Math.Min(from, 99.2))); h.Set(Attr.Width, Percent(Math.Max(to - from, 0.8))); h.Set(Attr.Height, "100%"); h.Set(Attr.Rx, "6"); h.Close(Tag.Rect); }
        h.Close(Tag.Svg);
    }
}
