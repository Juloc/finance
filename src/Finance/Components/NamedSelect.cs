using Base.Ui;

namespace Finance.Pages;

/// <summary>
/// A choice whose label and hint are words of the data (the header of a column of a file, the name of an account of a file), which the base's <c>FormSelect</c> cannot say: its label is a text key. The same markup, so it looks and
/// works as a <c>FormSelect</c> does (a native select, label above, hint under it). The option texts are keys or data as in a <see cref="Choice"/>.
/// </summary>
public sealed class NamedSelect(string name, string label, Choice[] choices, string chosen, string? hint = null, string? whyKey = null) : IComponent
{
    private static readonly Attr DataIcons = Attr.Data("icons"), DataPack = Attr.Data("pack"), DataSearch = Attr.Data("search"), DataSearchLabel = Attr.Data("search-label"), DataNothing = Attr.Data("nothing"), DataSub = Attr.Data("sub"), DataBadge = Attr.Data("badge");

    /// <summary>The base's own list with a search field (<c>&lt;b-dropdown data-search&gt;</c>, as <c>FormSelect.Search</c> writes it): a sheet from below on a phone instead of the browser's list, for a long list.</summary>
    public bool Search { get; init; }

    /// <summary>A part of the one hint line written after the hint and before the reason (it needs the texts, so it is written, not given as a string).</summary>
    public WriteTo? HintPart { get; init; }

    public void Write(ref Html h)
    {
        var id = "f-" + name;
        h.Open(Tag.Div); h.Class("field"u8);
        h.Open(Tag.Label); h.Set(Attr.For, id); h.Text(label); h.Close(Tag.Label);
        if (Search)
        {
            h.Use("c/Dropdown.js");
            h.Open(Tag.BDropdown); h.Class("dd"u8); h.Set(DataIcons, h.Icons.File);
            if (h.Icons.Filled) h.Set(DataPack, "filled");
            h.Flag(DataSearch);
            h.AttrT(DataSearchLabel, "dropdown.search"); h.AttrT(DataNothing, "dropdown.nothing");
        }
        h.Open(Tag.Select); h.Class("select"u8); h.Set(Attr.Id, id); h.Set(Attr.NameOf, name);
        if (hint is not null || whyKey is not null || HintPart is not null) h.Set(Attr.AriaDescribedBy, id + "-hint");
        // as the base's FormSelect writes them (decision 764): a second line and a badge as data, consecutive equal groups as one optgroup; without script the label alone is the option
        string? group = null;
        foreach (var c in choices)
        {
            if (c.Group != group)
            {
                if (group is not null) h.Close(Tag.Optgroup);
                group = c.Group;
                if (group is not null) { h.Open(Tag.Optgroup); h.Set(Attr.Label, group); }
            }
            h.Open(Tag.Option); h.Set(Attr.Value, c.Value); if (c.Value == chosen) h.Flag(Attr.Selected);
            if (c.Sub is not null) h.Set(DataSub, c.Sub);
            if (c.Badge is not null) h.Set(DataBadge, c.Badge);
            if (c.Text is not null) h.Text(c.Text); else h.T(c.TextKey);
            h.Close(Tag.Option);
        }
        if (group is not null) h.Close(Tag.Optgroup);
        h.Close(Tag.Select);
        if (Search) h.Close(Tag.BDropdown);
        if (hint is not null || whyKey is not null || HintPart is not null)
        {
            h.Open(Tag.P); h.Class("field-hint"u8); h.Set(Attr.Id, id + "-hint");
            if (hint is not null) h.Text(hint);
            if (HintPart is not null) { if (hint is not null) h.Text(" · "); HintPart(ref h); }
            if ((hint is not null || HintPart is not null) && whyKey is not null) h.Text(" · ");
            if (whyKey is not null) h.T(whyKey);
            h.Close(Tag.P);
        }
        h.Close(Tag.Div);
    }
}
