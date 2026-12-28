using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Base.Ui;
using Finance.Categories;
using Finance.Services;

namespace Finance.Pages;

/// <summary>What the pages of "Aufräumen" have in common: the choice of what is tidied, how much waits, and their actions (the pill of a computer, the top bar of a phone).</summary>
internal static class TidyShell
{
    public const string Css = "p/TidyPage.css", Js = "p/TidyPage.js", AskForm = "tidy-ask";

    public static string Number(long n) => n.ToString("N0", CultureInfo.GetCultureInfo("")).Replace(',', '.');

    /// <summary>A short name for a key that may be long or hold any character, for an address or an id.</summary>
    public static string Anchor(string key) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(key)))[..10];

    public static string Count(in Html h, int n) => h.Plain(n == 1 ? "tidyup.booking_one" : "tidyup.bookings").Replace("{n}", Number(n), StringComparison.Ordinal);

    /// <summary>Several short facts in one line, the empty ones left out.</summary>
    public static string Line(params string[] facts) => string.Join(" · ", facts.Where(f => f.Length > 0));

    /// <summary>The place, how much waits there, and for an administrator the looks.</summary>
    public static IComponent Head(string here, long count, string textKey, long payees, LookSwitch? looks) => new Piece((ref Html h) =>
    {
        h.Use(Css); h.Use(Js);
        h.Open(Tag.Div); h.Class("tu-head"u8);
        NavLink To(string href, string key) => new(href, key, here == href);
        new Capsule("tidyup.kinds", To(TidyPage.Href(TidyWhat.Open), "tidyup.open"), To(TidyPage.Href(TidyWhat.Offers), "tidyup.offers"), To(TidyPage.Href(TidyWhat.Guessed), "tidyup.guessed"),
            To(TidyNamesPage.Address, "tidyup.names"), To(TidyDoublesPage.Address, "tidyup.doubles")).Write(ref h);
        h.Open(Tag.Div); h.Class("tu-count"u8);
        h.Open(Tag.P); h.Open(Tag.B); h.Text(Number(count)); h.Close(Tag.B); h.Gap(); h.Open(Tag.Span); h.T(textKey, "n", Number(payees)); h.Close(Tag.Span); h.Close(Tag.P);
        looks?.Write(ref h);
        h.Close(Tag.Div);
        h.Close(Tag.Div);
    });

    /// <summary>The actions of a page. <paramref name="main"/>: what it does for all rows; <paramref name="ask"/>: the key that asks the AI (posts <c>do=ask</c> with <see cref="AskForm"/>); <paramref name="skip"/>: the next one, where one stands alone.</summary>
    public static ActionBar Bar(IComponent? main, string? ask, string? skip, (string Form, IReadOnlyList<IComponent> Keys)? chosen = null)
    {
        List<IComponent> keys = [];
        if (main is not null) keys.Add(main);
        if (skip is not null) keys.Add(new LinkButton(skip, "tidyup.skip", ButtonKind.Quiet) { IconName = Ic.Right });
        if (ask is not null) keys.Add(new Button(ask, ButtonKind.Quiet) { IconName = Ic.Spark, FormId = AskForm });
        keys.Add(new LinkButton(HistoryPage.Address, "steps.title", ButtonKind.Quiet) { IconName = Ic.Clock });
        LinkButton More(string href, string key, string icon) => new(href, key, ButtonKind.Quiet) { IconName = icon, InMenu = true };
        keys.AddRange([More("/bookings/transfers", "offers.title", Sym.Arrows), More("/categories/tidy", "tidy.title", Ic.Link), More("/categories", "categories.title", Sym.Tag), More("/merchants", "merchants.title", Ic.List), More("/rules", "rules.title", Ic.Check)]);
        return new ActionBar(null, null, [.. keys]) { Pill = true, FirstIsHeadKey = main is null && skip is not null, SelectionForm = chosen?.Form, SelectionActions = chosen?.Keys };
    }

    /// <summary>The form behind the key that asks the AI.</summary>
    public static IComponent Asking(string address) => new Form(address, new HiddenField("do", "ask")) { Layout = "", Id = AskForm };

    /// <summary>One key of a row: a form of its own with what it says.</summary>
    public static IComponent Key(string address, string label, string icon, ButtonKind kind, string next, params (string Name, string Value)[] fields) =>
        new Form(address, [.. fields.Select(f => new HiddenField(f.Name, f.Value)), .. next.Length > 0 ? [new HiddenField("next", next)] : Array.Empty<HiddenField>(), new Button(label, kind) { IconName = icon }]) { Layout = "" };

    /// <summary>The page after an answer: the next one where one stands alone, else the page as it was.</summary>
    public static string After(string address, string next) => next.Length == 10 && next.All(char.IsAsciiHexDigitLower) ? address + (address.Contains('?') ? '&' : '?') + "at=" + next : address;
}

/// <summary>One proposal: its mark, its name and a line about it, what is proposed in one line and in full, and its keys (they take the anchor of the next one, empty when the page stays).</summary>
internal sealed record TidyItem(string Key, Avatar Mark, string Name, IComponent Line, IComponent Short, IComponent Full, Func<string, IReadOnlyList<IComponent>> Keys)
{
    /// <summary>The value of its check box; null when it cannot be chosen with others.</summary>
    public string? Box { get; init; }
    /// <summary>The full text stands in the list too, so there is nothing to fold open.</summary>
    public bool Plain { get; init; }

    public string Anchor => TidyShell.Anchor(Key);
}

/// <summary>
/// The proposals of "Vorschläge", "Händler" and "Duplikate", in three looks (<see cref="Looks.TidyList"/>). A: a list with columns, the check box first, everything about one folded. B: a tile for each. C: one alone with large keys, then the
/// next. The boxes belong to <paramref name="form"/>, whose actions the bar shows as soon as one is ticked.
/// </summary>
internal sealed class TidyList(char look, string form, string who, string what, IReadOnlyList<TidyItem> items, string? at, bool write) : IComponent
{
    /// <summary>The one that stands alone in look C.</summary>
    public static int Place(IReadOnlyList<TidyItem> items, string? at)
    {
        for (var i = 0; i < items.Count; i++) if (items[i].Anchor == at) return i;
        return 0;
    }

    /// <summary>The address of the one after it; null in the other looks and when there is no other.</summary>
    public static string? Skip(char look, string address, IReadOnlyList<TidyItem> items, string? at) => look == 'c' && items.Count > 1 ? TidyShell.After(address, items[(Place(items, at) + 1) % items.Count].Anchor) : null;

    public void Write(ref Html h)
    {
        switch (look) { case 'b': Tiles(ref h); break; case 'c': One(ref h); break; default: Rows(ref h); break; }
    }

    private void Box(ref Html h, TidyItem i)
    {
        if (!write || i.Box is null) return;
        h.Open(Tag.Input); h.Set(Attr.Type, "checkbox"); h.Set(Attr.NameOf, "take"); h.Set(Attr.FormId, form); h.Set(Attr.Value, i.Box); h.Close(Tag.Input);
    }

    private static void Who(ref Html h, TidyItem i)
    {
        i.Mark.Write(ref h);
        h.Open(Tag.Span); h.Class("tu-what"u8); h.Open(Tag.B); h.Text(i.Name); h.Close(Tag.B); h.Open(Tag.Small); i.Line.Write(ref h); h.Close(Tag.Small); h.Close(Tag.Span);
    }

    private void Keys(ref Html h, TidyItem i, string next)
    {
        if (!write) return;
        h.Open(Tag.Div); h.Class("tu-row-keys"u8);
        foreach (var k in i.Keys(next)) k.Write(ref h);
        h.Close(Tag.Div);
    }

    private void Rows(ref Html h)
    {
        var boxes = write && items.Any(i => i.Box is not null);
        h.Open(Tag.Div); h.Class("tu-list"u8); if (boxes) h.Class("boxes"u8);
        h.Open(Tag.Div); h.Class("tu-heads"u8);
        if (boxes) AllBox(ref h, false, "tidyup.all");
        h.Open(Tag.Span); h.T(who); h.Close(Tag.Span); h.Open(Tag.Span); h.T(what); h.Close(Tag.Span);
        h.Close(Tag.Div);
        h.Open(Tag.Ul);
        foreach (var i in items)
        {
            h.Open(Tag.Li);
            h.Open(Tag.Label); h.Class("tu-who"u8); Box(ref h, i); Who(ref h, i); h.Close(Tag.Label);
            if (i.Plain) i.Full.Write(ref h);
            else
            {
                h.Open(Tag.Details); h.Class("tu-fold"u8);
                h.Open(Tag.Summary); i.Short.Write(ref h); Icon.WriteSmall(ref h, Ic.Down); h.Close(Tag.Summary);
                i.Full.Write(ref h);
                h.Close(Tag.Details);
            }
            Keys(ref h, i, "");
            h.Close(Tag.Li);
        }
        h.Close(Tag.Ul);
        h.Close(Tag.Div);
    }

    /// <summary>The box over a list that ticks all of it (by script; without script the boxes are ticked one by one).</summary>
    public static void AllBox(ref Html h, bool on, string key)
    {
        h.Open(Tag.Label); h.Class("tu-all"u8);
        h.Open(Tag.Input); h.Set(Attr.Type, "checkbox"); h.Flag(Attr.Data("all")); if (on) h.Flag(Attr.Checked);
        h.Open(Tag.Span); h.T(key); h.Close(Tag.Span);
        h.Close(Tag.Label);
    }

    private void Tiles(ref Html h)
    {
        h.Open(Tag.Ul); h.Class("tu-cards"u8);
        foreach (var i in items)
        {
            h.Open(Tag.Li);
            h.Open(Tag.Label); h.Class("tu-who"u8); Box(ref h, i); Who(ref h, i); h.Close(Tag.Label);
            i.Full.Write(ref h);
            Keys(ref h, i, "");
            h.Close(Tag.Li);
        }
        h.Close(Tag.Ul);
    }

    private void One(ref Html h)
    {
        var place = Place(items, at);
        var i = items[place];
        h.Open(Tag.Section); h.Class("tu-one"u8);
        Progress(ref h, place + 1, items.Count);
        h.Open(Tag.Div); h.Class("tu-one-who"u8);
        i.Mark.Write(ref h);
        h.Open(Tag.H2); h.Text(i.Name); h.Close(Tag.H2);
        h.Open(Tag.P); i.Line.Write(ref h); h.Close(Tag.P);
        h.Close(Tag.Div);
        i.Full.Write(ref h);
        Keys(ref h, i, items.Count > 1 ? items[(place + 1) % items.Count].Anchor : "");
        h.Close(Tag.Section);
    }

    /// <summary>"3 von 17" with its bar.</summary>
    public static void Progress(ref Html h, int place, long all)
    {
        h.Open(Tag.Div); h.Class("tu-progress"u8);
        h.Open(Tag.Span); h.T("tidyup.place", ("n", TidyShell.Number(place)), ("of", TidyShell.Number(all))); h.Close(Tag.Span);
        new Meter(place, (double)Math.Max(1, all)) { LabelKey = "tidyup.progress", Bare = true }.Write(ref h);
        h.Close(Tag.Div);
    }
}
