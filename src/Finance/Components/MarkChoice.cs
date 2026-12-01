using Base.Ui;
using Finance.Categories;

namespace Finance.Pages;

/// <summary>
/// The round mark of a category or a collection (PAGES.md): the ten colours of the base as round dots and the symbols of the app's list as round buttons, each a radio of the form (no script). "None" is the first of each:
/// a category without a colour takes its parent's. <paramref name="color"/> and <paramref name="icon"/> are what the form shows now (what was entered, else what the thing has).
/// </summary>
public sealed class MarkChoice(string color, string icon) : IComponent
{
    public const string ColorName = "color", IconName = "icon";

    private static readonly string[] Symbols = [.. CategoryDefaults.Symbols.Order(StringComparer.Ordinal)];

    public void Write(ref Html h)
    {
        h.Open(Tag.Div); h.Class("field"u8);
        h.Open(Tag.Span); h.Class("field-label"u8); h.T("mark.color"); h.Close(Tag.Span);
        h.Open(Tag.Div); h.Class("swatches"u8); h.Set(Attr.Role, "radiogroup"); h.AttrT(Attr.AriaLabel, "mark.color");
        Swatch(ref h, "", -1, color.Length == 0);
        for (var i = 0; i < 10; i++) Swatch(ref h, i.ToString(System.Globalization.CultureInfo.InvariantCulture), i, color == i.ToString(System.Globalization.CultureInfo.InvariantCulture));
        h.Close(Tag.Div);
        h.Close(Tag.Div);
        h.Open(Tag.Div); h.Class("field"u8);
        h.Open(Tag.Span); h.Class("field-label"u8); h.T("mark.symbol"); h.Close(Tag.Span);
        h.Open(Tag.Div); h.Class("swatches"u8); h.Set(Attr.Role, "radiogroup"); h.AttrT(Attr.AriaLabel, "mark.symbol");
        Symbol(ref h, "", icon.Length == 0);
        foreach (var s in Symbols) Symbol(ref h, s, icon == s);
        h.Close(Tag.Div);
        h.Close(Tag.Div);
    }

    private static void Swatch(ref Html h, string value, int cat, bool on)
    {
        h.Open(Tag.Label); h.Class("swatch-pick"u8);
        h.Open(Tag.Input); h.Set(Attr.Type, "radio"); h.Set(Attr.NameOf, ColorName); h.Set(Attr.Value, value);
        if (cat < 0) h.AttrT(Attr.AriaLabel, "mark.none"); else h.Set(Attr.AriaLabel, "#" + (cat + 1).ToString(System.Globalization.CultureInfo.InvariantCulture));
        if (on) h.Flag(Attr.Checked);
        h.Open(Tag.Span); h.Class("swatch-dot"u8);
        if (cat < 0) h.Class("none"u8); else { h.Class("cat-" + cat.ToString(System.Globalization.CultureInfo.InvariantCulture)); h.Class("swatch-cat"u8); }
        h.Close(Tag.Span);
        h.Close(Tag.Label);
    }

    private static void Symbol(ref Html h, string value, bool on)
    {
        h.Open(Tag.Label); h.Class("swatch-pick"u8);
        h.Open(Tag.Input); h.Set(Attr.Type, "radio"); h.Set(Attr.NameOf, IconName); h.Set(Attr.Value, value);
        if (value.Length == 0) h.AttrT(Attr.AriaLabel, "mark.none"); else h.Set(Attr.AriaLabel, value);
        if (on) h.Flag(Attr.Checked);
        h.Open(Tag.Span); h.Class("swatch-dot"u8); h.Class("swatch-symbol"u8);
        if (value.Length > 0) Icon.Write(ref h, value);
        h.Close(Tag.Span);
        h.Close(Tag.Label);
    }
}
