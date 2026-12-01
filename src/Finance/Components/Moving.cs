using Base.Ui;

namespace Finance.Pages;

/// <summary>"This part is being moved": what a page shows while its part of Finanzen has not moved to the new base yet (docs/MOVE-1.0.md). The data is untouched; the words are <c>moving.*</c>.</summary>
public sealed class Moving : IComponent
{
    public void Write(ref Html h) => new Card(null, new EmptyState(Ic.Clock, "moving.title", "moving.text")).Write(ref h);
}
