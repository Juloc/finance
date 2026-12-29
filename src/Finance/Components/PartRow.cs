using System.Globalization;
using Base.Ui;

namespace Finance.Pages;

/// <summary>
/// One row of a calculation or a plan in the base's tray (<see cref="ListVariant.Tray"/>): a sign, a name with a line under it, an optional bar and a figure at the end. With <see cref="Body"/> it folds open, with
/// <see cref="Href"/> it is a link, else only a row. The look is the base's <see cref="ListRow"/>; only the bar on a scale all rows share, which may begin later than at nought, is drawn here.
/// </summary>
internal sealed class PartRow(IComponent? lead, IComponent name, IComponent? sub, IComponent? end = null) : IComponent
{
    public const string Css = "p/PartRow.css";

    public IComponent? Body { get; init; }
    public bool Open { get; init; }

    public string? Href { get; init; }

    /// <summary>What stands under the second line (<see cref="ListRow.Extra"/>).</summary>
    public IReadOnlyList<IComponent>? Extra { get; init; }

    /// <summary>The figure says something else than a sum that counts: quieter.</summary>
    public bool Quiet { get; init; }

    /// <summary>The end holds what can be done with the row (keys, a menu), no figure.</summary>
    public bool Keys { get; init; }

    /// <summary>A quiet line under the figure.</summary>
    public IComponent? EndSub { get; init; }

    /// <summary>A key after the figure (a tick), for a row whose name is the link to the thing.</summary>
    public IComponent? Tick { get; init; }

    /// <summary>From where to where the bar goes, in per cent of the scale, and its colour.</summary>
    public (double From, double To, int Cat)? Bar { get; init; }

    public static Lead Tile(string icon, int cat) => new(icon, "cat-" + cat.ToString(CultureInfo.InvariantCulture) + " cat-soft");

    /// <summary>The tray the rows lie in; <paramref name="two"/>: two columns where there is room for them.</summary>
    public static RowList Rows(IEnumerable<IComponent> rows, bool two = false) => new([.. rows]) { Variant = ListVariant.Tray, Two = two };

    /// <summary>The tray, written into the markup of a part.</summary>
    public static void Tray(ref Html h, IEnumerable<IComponent> rows, bool two = false) => Rows(rows, two).Write(ref h);

    public void Write(ref Html h) => new ListRow(lead, name, sub, End()) { Href = Href, Extra = Extra, Fold = Body is null ? null : [Body], Open = Open, Slot = Bar is { } bar ? new Piece((ref Html w) => WriteBar(ref w, bar.From, bar.To, bar.Cat)) : null }.Write(ref h);

    private IComponent[] End()
    {
        if (end is null) return [];
        if (Keys) return [new RowEnd(end)];
        var amount = new RowAmount(Quiet ? new El(Tag.Span, end).Class("muted") : end, EndSub);
        return Tick is null ? [amount] : [amount, Tick];
    }

    // drawn with attributes, never a style (SEC-02)
    private static void WriteBar(ref Html h, double from, double to, int cat)
    {
        static string Percent(double v) => Math.Clamp(v, 0, 100).ToString("0.##", CultureInfo.InvariantCulture) + "%";
        h.Use(Css);
        h.Open(Tag.Svg); h.Class("prw-bar"u8); h.Class("cat-" + cat.ToString(CultureInfo.InvariantCulture)); h.Set(Attr.AriaHidden, "true"); h.Set(Attr.Focusable, "false");
        if (to > from) { h.Open(Tag.Rect); h.Set(Attr.X, Percent(Math.Min(from, 99.2))); h.Set(Attr.Width, Percent(Math.Max(to - from, 0.8))); h.Set(Attr.Height, "100%"); h.Set(Attr.Rx, "6"); h.Close(Tag.Rect); }
        h.Close(Tag.Svg);
    }
}
