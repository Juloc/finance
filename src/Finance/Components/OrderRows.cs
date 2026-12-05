using Base.Ui;

namespace Finance.Pages;

/// <summary>One row of a list of the ordering pages (a category, a rule, a merchant, a collection, an offered pair): where a tap leads, the round mark (a picture, or a symbol on one of the ten colours, else the first letter), the two lines, what stands at the right and the row's menu.</summary>
public sealed record OrderRow(string? Href, string Title, string? Sub = null, string? Icon = null, int? Cat = null, string? Image = null, IComponent? Right = null, MenuItem[]? Menu = null, bool Off = false, string? PluralKey = null, long Count = 0)
{
    /// <summary>Words that are written instead of the title (a sentence of a rule): they wrap over lines.</summary>
    public IComponent? TitleBody { get; init; }
}

/// <summary>
/// The rows of the pages that keep the data in order: the base's <see cref="RowList"/> of <see cref="ListRow"/>s, one look with the rows of Konten. A row with an address is a link; a row without one is the fact. Marks are always
/// round (the owner's rule). A row with a menu is no link as a whole (a link must not hold a menu, as the base's <see cref="FileRow"/> says): its title is the link.
/// </summary>
public sealed class OrderRows(IReadOnlyList<OrderRow> rows, string? labelKey = null) : IComponent
{
    public void Write(ref Html h) => new RowList(rows.Select(Row)).Write(ref h);

    private ListRow Row(OrderRow row)
    {
        var menu = row.Menu is { Length: > 0 } items ? new Menu(labelKey ?? "common.more_choices", items) : null;
        IComponent title = row.TitleBody ?? new Text(row.Title);
        if (row.Off) { var inner = title; title = new Piece((ref Html h) => { h.Open(Tag.Span); h.Class("muted"u8); inner.Write(ref h); h.Close(Tag.Span); }); }
        if (menu is not null && row.Href is not null) title = new Link(row.Href, title);
        IComponent? sub = row.Sub is null && row.PluralKey is null ? null : new Piece((ref Html h) =>
        {
            if (row.Sub is not null) { h.Text(row.Sub); if (row.PluralKey is not null) h.Text(" · "); }
            if (row.PluralKey is not null) h.Plural(row.PluralKey, (int)Math.Min(row.Count, int.MaxValue));
        });
        List<IComponent> end = [];
        if (row.Right is not null) end.Add(new Piece((ref Html h) => { h.Open(Tag.Span); h.Class("row-end"u8); row.Right.Write(ref h); h.Close(Tag.Span); }));
        if (menu is not null) end.Add(menu);
        return new ListRow(new Avatar(row.Title) { IconName = row.Icon, Cat = row.Cat, Image = row.Image }, title, sub, [.. end]) { Href = menu is null ? row.Href : null };
    }
}

/// <summary>A card of the ordering pages: the base's <see cref="FoldCard"/> (the title, a text key or the name of a thing, and how many) over its rows, folded when it says so.</summary>
public sealed class OrderCard(int count, bool folded, params IComponent[] body) : IComponent
{
    public string? TitleKey { get; init; }
    public string? Title { get; init; }

    public void Write(ref Html h) => new FoldCard(TitleKey ?? "", body) { TitleText = Title, SubText = count.ToString(System.Globalization.CultureInfo.InvariantCulture), Open = !folded }.Write(ref h);
}
