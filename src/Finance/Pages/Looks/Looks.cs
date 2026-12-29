using Base.Ui;
using Base.Web;

namespace Finance.Pages;

/// <summary>Three looks of a page to choose from (this branch only): the address says which (<c>?look=a|b|c</c>), and every link and form of the page keeps it.</summary>
internal static class Looks
{
    public const string Field = "look", Choose = "/looks", Css = "p/LooksBar.css";

    public static string? Of(PageContext c) => c.Query(Field) is { } look && look is "a" or "b" or "c" ? look : null;

    /// <summary>The address with the look in it; without one the address as it is. A part after <c>#</c> stays at the end.</summary>
    public static string With(string address, string? look)
    {
        if (look is null) return address;
        var at = address.IndexOf('#');
        var (path, part) = at < 0 ? (address, "") : (address[..at], address[at..]);
        return path + (path.Contains('?') ? "&" : "?") + Field + "=" + look + part;
    }
}

/// <summary>The slim bar on top of a page shown in one of its looks: which one it is, the keys A, B, C and the way back to the choice.</summary>
internal sealed class LookBar(string address, string look) : IComponent
{
    public void Write(ref Html h)
    {
        h.Use(Looks.Css);
        h.Open(Tag.Div); h.Class("lk-bar"u8);
        h.Open(Tag.Strong); h.T("looks.now", ("look", look.ToUpperInvariant())); h.Close(Tag.Strong);
        new Chips("looks.versions", [.. new[] { "a", "b", "c" }.Select(x => new Chip(Looks.With(address, x), null, x == look, x.ToUpperInvariant()))]) { Wrap = true }.Write(ref h);
        new LinkButton(Looks.Choose, "looks.back", ButtonKind.Quiet) { IconName = Ic.Left }.Write(ref h);
        h.Close(Tag.Div);
    }
}
