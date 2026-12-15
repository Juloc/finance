using Base.Ui;

namespace Finance.Pages;

/// <summary>
/// A choice whose label and hint are words of the data (the header of a column of a file, the name of an account of a file), which the base's <c>FormSelect</c> cannot say: its label is a text key. The same markup, so it looks and
/// works as a <c>FormSelect</c> does (a native select, label above, hint under it). The option texts are keys or data as in a <see cref="Choice"/>.
/// </summary>
public sealed class NamedSelect(string name, string label, Choice[] choices, string chosen, string? hint = null, string? whyKey = null) : IComponent
{
    public void Write(ref Html h)
    {
        var id = "f-" + name;
        h.Open(Tag.Div); h.Class("field"u8);
        h.Open(Tag.Label); h.Set(Attr.For, id); h.Text(label); h.Close(Tag.Label);
        h.Open(Tag.Select); h.Class("select"u8); h.Set(Attr.Id, id); h.Set(Attr.NameOf, name);
        if (hint is not null || whyKey is not null) h.Set(Attr.AriaDescribedBy, id + "-hint");
        foreach (var c in choices)
        {
            h.Open(Tag.Option); h.Set(Attr.Value, c.Value); if (c.Value == chosen) h.Flag(Attr.Selected);
            if (c.Text is not null) h.Text(c.Text); else h.T(c.TextKey);
            h.Close(Tag.Option);
        }
        h.Close(Tag.Select);
        if (hint is not null || whyKey is not null)
        {
            h.Open(Tag.P); h.Class("field-hint"u8); h.Set(Attr.Id, id + "-hint");
            if (hint is not null) h.Text(hint);
            if (hint is not null && whyKey is not null) h.Text(" · ");
            if (whyKey is not null) h.T(whyKey);
            h.Close(Tag.P);
        }
        h.Close(Tag.Div);
    }
}
