using System.Text;
using Base.Ui;

namespace Finance.Pages;

/// <summary>An active filter: its words as a text key or, for a name from data, as text; and the address without it.</summary>
public readonly record struct FilterChip(string? Key, string? Text, string RemoveHref);

/// <summary>
/// The active filters under the bar of a list, as the base's <see cref="Toolbar"/> draws them (<c>list-bar-chips</c>) but with the words of a fixed filter as a text key, which the toolbar's chip cannot take (it takes a text, and a page has
/// no way to look a text up in <c>Define</c>).
/// STOPGAP, base 1.x: <c>ToolbarChip</c> with a text key (CODE-07, told to the base chief in the report of M1).
/// </summary>
public sealed class FilterChips(IReadOnlyList<FilterChip> chips) : IComponent
{
    public void Write(ref Html h)
    {
        if (chips.Count == 0) return;
        h.Open(Tag.Div); h.Class("list-bar-chips"u8); h.Class("chips-apart"u8); h.Set(Attr.Role, "list"); h.AttrT(Attr.AriaLabel, "toolbar.active");
        foreach (var c in chips)
        {
            h.Open(Tag.Span); h.Class("chip"u8); h.Class("on"u8); h.Class("list-bar-chip"u8); h.Set(Attr.Role, "listitem");
            h.Open(Tag.Span); if (c.Key is not null) h.T(c.Key); else h.Text(c.Text ?? ""); h.Close(Tag.Span);
            h.Open(Tag.A); h.Class("chip-x"u8); h.Set(Attr.Href, c.RemoveHref);
            Icon.Write(ref h, Ic.X);
            h.Open(Tag.Span); h.Class("sr-only"u8); h.T("toolbar.remove", "name", c.Key is not null ? Encoding.UTF8.GetString(h.Texts.Get(c.Key)) : c.Text ?? ""); h.Close(Tag.Span);
            h.Close(Tag.A);
            h.Close(Tag.Span);
        }
        h.Close(Tag.Div);
    }
}
