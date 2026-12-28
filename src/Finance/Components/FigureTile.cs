using Base.Ui;

namespace Finance.Pages;

/// <summary>
/// One figure as a tile: the raised icon in its colour, the name small over the figure, one line under it. It is the look of the figures on Start and is laid out by its own width, so it stands anywhere: a long amount
/// becomes smaller, in a narrow place the icon stands over the words. With <paramref name="href"/> the whole tile is the link.
/// </summary>
internal sealed class FigureTile(string icon, int cat, string label, string value, string? sub = null, string? href = null) : IComponent
{
    public const string Css = "p/FigureTile.css";

    /// <summary>The line under the figure tinted: <c>ok</c> or <c>danger</c>; with <see cref="Arrow"/> and an arrow before it.</summary>
    public string Tone { get; init; } = "";
    /// <summary>1 up, -1 down, 0 none.</summary>
    public int Arrow { get; init; }

    public void Write(ref Html h)
    {
        h.Use(Css);
        h.Open(Tag.Div); h.Class("fg"u8);
        if (value.Length > 11) h.Class("fg-huge"u8); else if (value.Length > 8) h.Class("fg-long"u8);
        if (Tone.Length > 0) h.Class("fg-" + Tone);
        if (Arrow != 0) h.Class(Arrow > 0 ? "fg-up"u8 : "fg-down"u8);
        new NumberStrip("start.tiles", new NumberBox(icon, value, "", href) { ShowIcon = true, Cat = cat, Sub = sub, LabelText = label }) { Many = true, Raised = true }.Write(ref h);
        h.Close(Tag.Div);
    }
}

/// <summary>The same figure as the head of a card that shows more under it: larger, on the card itself.</summary>
internal sealed class FigureHead(string icon, int cat, string label, string value, string? sub = null) : IComponent
{
    public string Tone { get; init; } = "";
    /// <summary>The card is a link: the arrow at the end says so.</summary>
    public bool Goes { get; init; }

    public void Write(ref Html h)
    {
        h.Use(FigureTile.Css);
        h.Open(Tag.Div); h.Class("fg-head"u8); if (Tone.Length > 0) h.Class("fg-" + Tone);
        new Lead(icon, FigureLook.Cat(cat)).Write(ref h);
        h.Open(Tag.Div); h.Class("fg-words"u8);
        h.Open(Tag.H2); h.Text(label); h.Close(Tag.H2);
        h.Open(Tag.B); h.Text(value); h.Close(Tag.B);
        if (sub is not null) { h.Open(Tag.Span); h.Text(sub); h.Close(Tag.Span); }
        h.Close(Tag.Div);
        if (Goes) Icon.Write(ref h, Ic.Right);
        h.Close(Tag.Div);
    }
}

/// <summary>Several tiles side by side: the first over the whole width where there is no room for all.</summary>
internal sealed class FigureTiles(params FigureTile[] tiles) : IComponent
{
    public void Write(ref Html h)
    {
        h.Use(FigureTile.Css);
        h.Open(Tag.Div); h.Class("fg-room"u8);
        h.Open(Tag.Div); h.Class("fg-row"u8); h.Class(tiles.Length switch { 2 => "n2"u8, 4 => "n4"u8, _ => "n3"u8 });
        foreach (var t in tiles) t.Write(ref h);
        h.Close(Tag.Div);
        h.Close(Tag.Div);
    }
}

/// <summary>Small figures in a grid, each with its mark: what a sum is made of.</summary>
internal sealed class FigureList(IReadOnlyList<(string Icon, int Cat, string Name, string Value)> figures) : IComponent
{
    public void Write(ref Html h)
    {
        h.Use(FigureTile.Css);
        h.Open(Tag.Ul); h.Class("fg-list"u8);
        foreach (var f in figures)
        {
            h.Open(Tag.Li);
            new Avatar(f.Name) { IconName = f.Icon, Cat = f.Cat, Square = true }.Write(ref h);
            h.Open(Tag.Span); h.Text(f.Name); h.Close(Tag.Span);
            h.Open(Tag.B); h.Text(f.Value); h.Close(Tag.B);
            h.Close(Tag.Li);
        }
        h.Close(Tag.Ul);
    }
}

internal static class FigureLook
{
    private static readonly string[] Cats = [.. Enumerable.Range(0, 10).Select(n => "cat-" + n)];

    public static string Cat(int cat) => Cats[cat];
}
