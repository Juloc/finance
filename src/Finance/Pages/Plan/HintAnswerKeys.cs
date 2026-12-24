using Base.Ui;

namespace Finance.Pages;

/// <summary>One of the two answers of a hint: a post of <see cref="Fields"/> to <see cref="PostTo"/>, or a link (a dialog) to <see cref="Href"/>.</summary>
internal sealed record HintKey(string LabelKey, string IconName, string? PostTo = null, (string Name, string Value)[]? Fields = null, string? Href = null);

/// <summary>
/// The two answers of a hint in fixed columns: left "this is so", right "it is not"; a third one (payments stopped: "it runs elsewhere now") stands in a row of its own below. The keys have one size, an icon and a word in fixed columns, so they line up from row to row. They are drawn here alone (with their stylesheet) and can be swapped.
/// </summary>
internal sealed class HintAnswerKeys(HintKey yes, HintKey no, HintKey? third = null) : IComponent
{
    public void Write(ref Html h)
    {
        h.Use("p/HintAnswerKeys.css");
        h.Open(Tag.Div); h.Class("vt-keys"u8);
        One(ref h, yes);
        One(ref h, no);
        if (third is not null) One(ref h, third);
        h.Close(Tag.Div);
    }

    private static void One(ref Html h, HintKey key)
    {
        if (key.Href is { } href)
        {
            h.Use("c/DialogHost.js");
            h.Open(Tag.A); h.Class("btn"u8); h.Class("sm"u8); h.Set(Attr.Href, href); h.Flag(Attr.DataDialog); Icon.WriteSmall(ref h, key.IconName); h.Open(Tag.Span); h.T(key.LabelKey); h.Close(Tag.Span); h.Close(Tag.A);
            return;
        }
        var fields = new List<IComponent>();
        foreach (var f in key.Fields ?? []) fields.Add(new HiddenField(f.Name, f.Value));
        fields.Add(new Button(key.LabelKey, ButtonKind.Tonal) { Size = ButtonSize.Small, IconName = key.IconName });
        new Form(key.PostTo!, [.. fields]) { Layout = "", SwapParts = ["vt"] }.Write(ref h);
    }
}
