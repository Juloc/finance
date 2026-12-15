using Base.Ui;

namespace Finance.Pages;

/// <summary>
/// The bar at the foot of every step of the import wizard: "Zurück" and the step's main action ("Weiter", "12 übernehmen"), fixed at the bottom above the menu on a phone and at the foot of the content on a wide screen, so the action is never below long content.
/// STOPGAP (CODE-07, C-14; the base chief is told): the base's <see cref="ActionBar"/> would be right, but the frame moves every <see cref="ActionBar"/> into the top bar (decision of 2026-12-14), where "Zurück" would stand behind the three dots. This writes the base's own
/// classes (<c>action-bar float-bar</c>, kit.css), so it looks and sits as the bar does elsewhere; the frame leaves it where it is. It is followed by a spacer so that the last line of the page can be scrolled clear of it.
/// </summary>
public sealed class WizardBar(IComponent? text, params IComponent[] actions) : IComponent
{
    public void Write(ref Html h)
    {
        h.Open(Tag.Div); h.Class("bar-space"u8); h.Close(Tag.Div);
        h.Open(Tag.Div); h.Class("action-bar"u8); h.Class("float-bar"u8); h.Set(Attr.Role, "region"); h.AttrT(Attr.AriaLabel, "bar.actions");
        foreach (var a in actions.Take(1)) a.Write(ref h);
        if (text is not null) { h.Open(Tag.Span); h.Class("action-bar-text"u8); text.Write(ref h); h.Close(Tag.Span); }
        foreach (var a in actions.Skip(1)) a.Write(ref h);
        h.Close(Tag.Div);
    }
}
