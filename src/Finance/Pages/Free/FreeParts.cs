using System.Globalization;
using Base.Ui;
using Finance.Free;
using Finance.Services;

namespace Finance.Pages;

/// <summary>The words, marks and links of "Frei bis zum Gehalt" on Start and on its page.</summary>
internal static class FreeWords
{
    public const string Css = "p/FreePage.css", Href = "/free", Edit = "/free/edit";

    /// <summary>The colour and the sign of a kind, the same in the bar and in the list.</summary>
    public static (int Cat, string Icon) Look(string kind) => kind switch
    {
        FreeMoney.Income => (2, Ic.Down),
        FreeMoney.Noted => (3, Ic.Clock),
        FreeMoney.Contracts => (0, Sym.Receipt),
        FreeMoney.Cards => (4, "card"),
        FreeMoney.Planned => (7, "calendar"),
        FreeMoney.Saving => (5, Sym.Piggy),
        FreeMoney.Budgets => (1, "cart"),
        _ => (6, Sym.Piggy),
    };

    /// <summary>The tile of a kind, in the colour its part of the bar has.</summary>
    public static Lead Tile(string kind) => new(Look(kind).Icon, "cat-" + Look(kind).Cat.ToString(CultureInfo.InvariantCulture) + " cat-soft");

    public static string LinkOf(string kind, string id) => kind switch
    {
        FreeMoney.Noted => "/bookings/" + id,
        FreeMoney.Cards => "/accounts/" + id + CardWords.Part,
        FreeMoney.Planned => "/planned/" + id,
        FreeMoney.Saving => "/accounts/" + id,
        FreeMoney.Budgets => "/budgets/" + id,
        FreeMoney.Goals => "/goals/" + id,
        _ => "/contracts/" + id,
    };

    public static string Title(in Html h, FreeMoney f) => h.Plain(f.End is "salary" or "late" ? "free.title" : "free.title_day");

    /// <summary>"bis 29. Januar", what the figure reaches to.</summary>
    public static string Until(in Html h, FreeMoney f) => h.Plain("free.until").Replace("{day}", ContractWords.Near(h, f.Until, f.Today), StringComparison.Ordinal);

    /// <summary>"120,00 €", or "Es fehlen 120,00 €" when more goes off than there is.</summary>
    public static string Figure(in Html h, FreeMoney f, Amounts amounts) => f.Free < 0
        ? h.Plain("free.short").Replace("{amount}", amounts.Money(h, -f.Free, f.Currency), StringComparison.Ordinal) : amounts.Money(h, f.Free, f.Currency);

    /// <summary>"rund 21 € am Tag, noch 12 Tage"; only the days when nothing is free.</summary>
    public static string Day(in Html h, FreeMoney f, Amounts amounts)
    {
        var days = h.Plain(f.Days == 1 ? "free.days.one" : "free.days").Replace("{n}", f.Days.ToString(CultureInfo.InvariantCulture), StringComparison.Ordinal);
        // while the salary is only waited for, a figure a day would spread the money over a few days that mean nothing
        return f.PerDay <= 0 || f.End == "late" ? days : h.Plain("free.per_day").Replace("{amount}", f.PerDay < 10 ? amounts.Money(h, f.PerDay, f.Currency) : amounts.Whole(h, decimal.Floor(f.PerDay), f.Currency), StringComparison.Ordinal) + " · " + days;
    }

    /// <summary>How it stands, as the sign before the heading says it: enough, something to know, too little.</summary>
    public static (string Tone, string Icon) State(in Html h, FreeMoney f, Amounts amounts) =>
        f.Free < 0 ? ("danger", Ic.Alert) : Notes(h, f, amounts).Any(n => n.Kind == NoticeKind.Warn) ? ("warn", Ic.Alert) : ("ok", Ic.Check);

    /// <summary>The bar: what is left of the money that is there or comes. Hidden amounts: its width would tell them.</summary>
    public static void Bar(ref Html h, FreeMoney f, Amounts amounts)
    {
        var there = f.Held + f.In;
        if (!amounts.Hidden) new Meter((double)Math.Clamp(f.Free, 0, Math.Max(there, 0)), (double)Math.Max(there, 0.01m)) { LabelKey = "free.left", Bare = true, Tone = "ok" }.Write(ref h);
        h.Open(Tag.Span); h.Class("fr-foot"u8); h.T("free.sum", ("there", amounts.Money(h, there, f.Currency)), ("off", amounts.Money(h, there - f.Free, f.Currency))); h.Close(Tag.Span);
    }

    /// <summary>What goes off, each kind with its bar against the largest one.</summary>
    public static IReadOnlyList<IComponent> Parts(in Html h, FreeMoney f, Amounts amounts)
    {
        var parts = new List<(string Name, decimal Amount, (int Cat, string Icon) Look)>();
        foreach (var g in f.Groups.Where(g => g.Sum < 0)) parts.Add((h.Plain("free.k." + g.Kind), -g.Sum, Look(g.Kind)));
        if (f.Keep > 0) parts.Add((h.Plain("free.keep"), f.Keep, (9, Sym.Shield)));
        if (parts.Count == 0) return [];
        var most = parts.Max(p => p.Amount);
        return [.. parts.Select(p => (IComponent)new ListRow(new Avatar(p.Name) { IconName = p.Look.Icon, Cat = p.Look.Cat, Square = true }, new Piece((ref Html w) =>
                new Meter(amounts.Hidden ? 0 : (double)Math.Round(p.Amount / most * 100, 0, MidpointRounding.AwayFromZero), 100) { Cat = p.Look.Cat, LabelText = p.Name, Text = amounts.Money(w, -p.Amount, f.Currency) }.Write(ref w)), null) { Href = Href })];
    }

    /// <summary>What the person has to know about the figure: the salary is late or unknown, less is left on the way, an amount without a rate.</summary>
    public static IReadOnlyList<(NoticeKind Kind, string Text)> Notes(in Html h, FreeMoney f, Amounts amounts)
    {
        var notes = new List<(NoticeKind, string)>();
        if (f.Lowest is { } low)
            notes.Add((low.Amount < 0 ? NoticeKind.Warn : NoticeKind.Info, h.Plain(low.Amount < 0 ? "free.low_short" : "free.low").Replace("{day}", ContractWords.Near(h, low.Day, f.Today), StringComparison.Ordinal)
                .Replace("{amount}", amounts.Money(h, Math.Abs(low.Amount), f.Currency), StringComparison.Ordinal)));
        if (f.End == "late") notes.Add((NoticeKind.Warn, h.Plain("free.late")));
        if (f.End == "none") notes.Add((NoticeKind.Info, h.Plain("free.no_salary")));
        if (f.Missing.Count > 0) notes.Add((NoticeKind.Warn, h.Plain("forecast.missing").Replace("{what}", string.Join(", ", f.Missing), StringComparison.Ordinal)));
        return notes;
    }
}

/// <summary>
/// "Frei bis zum Gehalt" as a card of Start: a sign that says at once whether all is well, the figure and one bar, the whole of it the link to the calculation; what goes off is folded away under it,
/// or stands open when the person set the card so.
/// </summary>
internal sealed class StartFree(FreeMoney f, Amounts amounts, bool open) : IComponent
{
    public void Write(ref Html h)
    {
        h.Use(FreeWords.Css);
        h.Open(Tag.Section); h.Class("card"u8); h.Class("pad"u8); h.Class("fr-start"u8);
        h.Open(Tag.A); h.Class("fr-link"u8); h.Set(Attr.Href, FreeWords.Href);
        var (tone, icon) = FreeWords.State(h, f, amounts);
        h.Open(Tag.Span); h.Class("fr-state"u8); h.Class(tone); Icon.WriteSmall(ref h, icon); h.Close(Tag.Span);
        h.Open(Tag.Div); h.Class("fr-figure"u8);
        h.Open(Tag.H2); h.Text(FreeWords.Title(h, f)); h.Close(Tag.H2);
        h.Open(Tag.B); if (f.Free < 0) h.Class("fr-short"u8); h.Text(FreeWords.Figure(h, f, amounts)); h.Close(Tag.B);
        h.Open(Tag.Span); h.Text(FreeWords.Until(h, f) + " · " + FreeWords.Day(h, f, amounts)); h.Close(Tag.Span);
        h.Close(Tag.Div);
        Icon.Write(ref h, Ic.Right);
        h.Open(Tag.Div); h.Class("fr-bar"u8);
        FreeWords.Bar(ref h, f, amounts);
        // one note is enough here: the page has them all
        if (FreeWords.Notes(h, f, amounts) is [var first, ..])
        {
            h.Open(Tag.Span); h.Class("fr-note"u8); if (first.Kind == NoticeKind.Warn) h.Class("warn"u8); h.Text(first.Text); h.Close(Tag.Span);
        }
        h.Close(Tag.Div);
        h.Close(Tag.A);
        var parts = FreeWords.Parts(h, f, amounts);
        if (parts.Count > 0) new FoldCard("free.goes", new Piece((ref Html w) => StartFrame.Tray(ref w, parts))) { Quiet = true, Open = open }.Write(ref h);
        h.Close(Tag.Section);
    }
}
