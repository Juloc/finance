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

    /// <summary>The places of "Aufräumen", and how much waits where no list says it itself.</summary>
    public static IComponent Head(string here, IComponent? count = null) => new Piece((ref Html h) =>
    {
        h.Use(Css); h.Use(Js);
        h.Open(Tag.Div); h.Class("tu-head"u8);
        NavLink To(string href, string key, string icon) => new(href, key, here == href) { IconName = icon };
        new Capsule("tidyup.kinds", To(TidyPage.Href(TidyWhat.Open), "tidyup.open", Sym.Tag), To(TidyPage.Href(TidyWhat.Offers), "tidyup.offers", Ic.Spark), To(TidyPage.Href(TidyWhat.Guessed), "tidyup.guessed", Ic.Eye),
            To(TidyNamesPage.Address, "tidyup.names", "cart"), To(TidyDoublesPage.Address, "tidyup.doubles", Ic.Copy)).Write(ref h);
        count?.Write(ref h);
        h.Close(Tag.Div);
    });

    /// <summary>"33 Buchungen ohne Kategorie · 13 Empfänger": the number and what it counts.</summary>
    public static IComponent Waiting(long count, string textKey, long payees = 0) => new Piece((ref Html h) =>
    {
        h.Open(Tag.P); h.Class("tu-count"u8); h.Open(Tag.B); h.Text(Number(count)); h.Close(Tag.B); h.Gap(); h.Open(Tag.Span); h.T(textKey, "n", Number(payees)); h.Close(Tag.Span); h.Close(Tag.P);
    });

    /// <summary>The actions of a page. <paramref name="main"/>: what it does for all rows; <paramref name="ask"/>: the key that asks the AI (posts <c>do=ask</c> with <see cref="AskForm"/>); <paramref name="chosen"/>: what it does with the ticked ones of a form.</summary>
    public static ActionBar Bar(IComponent? main, string? ask, (string Form, IReadOnlyList<IComponent> Keys)? chosen = null)
    {
        List<IComponent> keys = [];
        if (main is not null) keys.Add(main);
        if (ask is not null) keys.Add(new Button(ask, ButtonKind.Quiet) { IconName = Ic.Spark, FormId = AskForm });
        keys.Add(new LinkButton(HistoryPage.Address, "steps.title", ButtonKind.Quiet) { IconName = Ic.Clock });
        LinkButton More(string href, string key, string icon) => new(href, key, ButtonKind.Quiet) { IconName = icon, InMenu = true };
        keys.AddRange([More("/bookings/transfers", "offers.title", Sym.Arrows), More("/categories/tidy", "tidy.title", Ic.Link), More("/rules", "rules.title", Ic.Check)]);
        return new ActionBar(null, null, [.. keys]) { Pill = true, SelectionForm = chosen?.Form, SelectionActions = chosen?.Keys };
    }

    /// <summary>The form behind the key that asks the AI.</summary>
    public static IComponent Asking(string address) => new Form(address, new HiddenField("do", "ask")) { Layout = "", Id = AskForm };

    /// <summary>One key of a row: a form of its own with what it says.</summary>
    public static IComponent Key(string address, string label, string icon, ButtonKind kind, params (string Name, string Value)[] fields) =>
        new Form(address, [.. fields.Select(f => new HiddenField(f.Name, f.Value)), new Button(label, kind) { IconName = icon }]) { Layout = "" };
}

/// <summary>One proposal: its mark, its name and a line about it, what is proposed, and its keys.</summary>
internal sealed record TidyItem(Avatar Mark, string Name, IComponent Line, IComponent What, IReadOnlyList<IComponent> Keys)
{
    /// <summary>The value of its check box; null when it cannot be chosen with others.</summary>
    public string? Box { get; init; }
}

/// <summary>
/// The proposals of "Vorschläge", "Händler" and "Duplikate": over them one line with the box for all of them and <paramref name="count"/>, then a raised row for each, the check box first. The boxes belong to <paramref name="form"/>, whose
/// actions the bar shows as soon as one is ticked.
/// </summary>
internal sealed class TidyList(string form, IComponent count, IReadOnlyList<TidyItem> items, bool write) : IComponent
{
    public void Write(ref Html h)
    {
        h.Open(Tag.Div); h.Class("tu-list"u8);
        h.Open(Tag.Div); h.Class("tu-heads"u8);
        if (write && items.Any(i => i.Box is not null)) AllBox(ref h, false, "tidyup.all");
        count.Write(ref h);
        h.Close(Tag.Div);
        h.Open(Tag.Ul);
        foreach (var i in items)
        {
            h.Open(Tag.Li);
            h.Open(Tag.Label); h.Class("tu-who"u8);
            if (write && i.Box is not null) { h.Open(Tag.Input); h.Set(Attr.Type, "checkbox"); h.Set(Attr.NameOf, "take"); h.Set(Attr.FormId, form); h.Set(Attr.Value, i.Box); h.Close(Tag.Input); }
            i.Mark.Write(ref h);
            h.Open(Tag.Span); h.Class("tu-what"u8); h.Open(Tag.B); h.Text(i.Name); h.Close(Tag.B); h.Open(Tag.Small); i.Line.Write(ref h); h.Close(Tag.Small); h.Close(Tag.Span);
            h.Close(Tag.Label);
            i.What.Write(ref h);
            if (write)
            {
                h.Open(Tag.Div); h.Class("tu-row-keys"u8);
                foreach (var k in i.Keys) k.Write(ref h);
                h.Close(Tag.Div);
            }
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
}
