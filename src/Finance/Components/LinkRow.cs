using Base.Ui;

namespace Finance.Pages;

/// <summary>
/// A line of a dialog that says one thing about the thing and leads to the page where it is changed (a booking's category, its collections, its transfer): the label, what it is now (words from data, or a text key, or "none"), and a
/// chevron. A line without a place to go (<paramref name="href"/> null) is only the fact. Every change is a page of its own address (DIALOG-01), so the line is a plain link.
/// </summary>
public sealed class LinkRow(string labelKey, string? text, string? href, string? valueKey = null) : IComponent
{
    public void Write(ref Html h)
    {
        h.Open(href is null ? Tag.Div : Tag.A); h.Class("link-row"u8);
        if (href is not null) h.Set(Attr.Href, href);
        h.Open(Tag.Span); h.Class("link-label"u8); h.T(labelKey); h.Close(Tag.Span);
        h.Open(Tag.Span); h.Class("link-value"u8);
        if (!string.IsNullOrEmpty(text)) h.Text(text); else if (valueKey is not null) h.T(valueKey); else { h.Class("muted"u8); h.T("common.none"); }
        h.Close(Tag.Span);
        if (href is not null) Icon.Write(ref h, Ic.Right);
        h.Close(href is null ? Tag.Div : Tag.A);
    }
}
