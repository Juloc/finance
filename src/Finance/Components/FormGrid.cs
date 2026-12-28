using Base.Ui;

namespace Finance.Pages;

/// <summary>
/// The fields of a form in two columns where the window is wide enough, one below the other on a phone: a dialog on a computer is wide instead of long. What is no single field (a switch, a check, a notice, the colour and symbol
/// of a mark) and what stands in a <see cref="FormWide"/> takes both columns.
/// </summary>
public sealed class FormGrid(params IComponent[] fields) : IComponent
{
    /// <summary>One line of a list of equal lines (an amount, a category, a note): three fields side by side.</summary>
    public bool Line { get; init; }

    public void Write(ref Html h)
    {
        h.Use("p/FormGrid.css");
        h.Open(Tag.Div); h.Class("fg"u8); if (Line) h.Class("fg-line"u8);
        foreach (var f in fields)
            if (f is FormSwitch or FormCheck or Notice or Muted or MarkChoice or Base.Ui.MarkChoice or FoldCard) new FormWide(f).Write(ref h);
            else f.Write(ref h);
        h.Close(Tag.Div);
    }
}

/// <summary>A field over both columns of <see cref="FormGrid"/>.</summary>
public sealed class FormWide(IComponent field) : IComponent
{
    public void Write(ref Html h) { h.Open(Tag.Div); h.Class("fg-wide"u8); field.Write(ref h); h.Close(Tag.Div); }
}

/// <summary>The other things one can do with what the dialog shows, as a row of keys that wraps.</summary>
public sealed class KeyRow(params IComponent[] keys) : IComponent
{
    public void Write(ref Html h)
    {
        if (keys.Length == 0) return;
        h.Use("p/FormGrid.css");
        h.Open(Tag.Div); h.Class("fg-keys"u8);
        foreach (var k in keys) k.Write(ref h);
        h.Close(Tag.Div);
    }
}
