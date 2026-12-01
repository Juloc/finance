using Base.Ui;

namespace Finance.Pages;

/// <summary>The heading of a page that shows none (the owner: no title where the page speaks for itself): there for a screen reader and for a page without script or style (PAGE-01).</summary>
public sealed class HiddenHeading(string key) : IComponent
{
    public void Write(ref Html h)
    {
        h.Open(Tag.H1); h.Class("sr-only"u8); h.T(key); h.Close(Tag.H1);
    }
}
