using Base.Ui;

namespace Finance.Pages;

/// <summary>One row of a list of the ordering pages (a category, a rule, a merchant, a collection, an offered pair): where a tap leads, the round mark (a picture, or a symbol on one of the ten colours, else the first letter), the two lines, what stands at the right and the row's menu.</summary>
public sealed record OrderRow(string? Href, string Title, string? Sub = null, string? Icon = null, int? Cat = null, string? Image = null, IComponent? Right = null, MenuItem[]? Menu = null, bool Off = false, string? SubKey = null, string? SubKeyValue = null);

/// <summary>
/// The rows of the pages that keep the data in order, as the rows of Konten are drawn (one look: <c>.acc-row</c>). A row with an address is a link; a row without one is the fact. Marks are always round (the owner's rule).
/// </summary>
public sealed class OrderRows(IReadOnlyList<OrderRow> rows, string? labelKey = null) : IComponent
{
    public void Write(ref Html h)
    {
        h.Open(Tag.Ul); h.Class("acc-rows"u8);
        foreach (var row in rows)
        {
            h.Open(Tag.Li); h.Class("acc-row"u8); if (row.Off) h.Class("off"u8);
            h.Open(row.Href is null ? Tag.Div : Tag.A); h.Class("acc-main"u8); if (row.Href is not null) h.Set(Attr.Href, row.Href);
            new Avatar(row.Title) { IconName = row.Icon, Cat = row.Cat, Image = row.Image }.Write(ref h);
            h.Open(Tag.Span); h.Class("acc-text"u8);
            h.Open(Tag.Span); h.Class("acc-name"u8); h.Text(row.Title); h.Close(Tag.Span);
            if (row.Sub is not null || row.SubKey is not null)
            {
                h.Open(Tag.Span); h.Class("acc-sub"u8);
                if (row.SubKey is not null) h.T(row.SubKey, "value", row.SubKeyValue ?? ""); else h.Text(row.Sub!);
                h.Close(Tag.Span);
            }
            h.Close(Tag.Span);
            if (row.Right is not null) { h.Open(Tag.Span); h.Class("acc-balance"u8); row.Right.Write(ref h); h.Close(Tag.Span); }
            h.Close(row.Href is null ? Tag.Div : Tag.A);
            if (row.Menu is { Length: > 0 } items) new Menu(labelKey ?? "common.more_choices", items).Write(ref h);
            h.Close(Tag.Li);
        }
        h.Close(Tag.Ul);
    }
}

/// <summary>A card of the ordering pages: a head (the title and how many) over its rows, drawn as the groups of Konten are, folded by the browser's own <c>details</c> when it says so.</summary>
public sealed class OrderCard(string titleKey, int count, bool folded, params IComponent[] body) : IComponent
{
    public void Write(ref Html h)
    {
        h.Open(Tag.Details); h.Class("group-card"u8); if (!folded) h.Flag(Attr.Open);
        h.Open(Tag.Summary); h.Class("group-head"u8);
        Icon.Write(ref h, Ic.Down);
        h.Open(Tag.Span); h.Class("group-name"u8); h.T(titleKey); h.Close(Tag.Span);
        h.Open(Tag.Span); h.Class("group-count"u8); h.Text(count.ToString(System.Globalization.CultureInfo.InvariantCulture)); h.Close(Tag.Span);
        h.Close(Tag.Summary);
        foreach (var part in body) part.Write(ref h);
        h.Close(Tag.Details);
    }
}
