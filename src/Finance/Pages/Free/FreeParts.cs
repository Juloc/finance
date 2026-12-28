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

    /// <summary>What goes off and what is left of the money that is there or comes, as one divided bar.</summary>
    public static Share[] Shares(in Html h, FreeMoney f, Amounts amounts)
    {
        var parts = new List<Share>();
        foreach (var g in f.Groups.Where(g => g.Sum < 0)) parts.Add(new(h.Plain("free.k." + g.Kind), (double)-g.Sum, amounts.Money(h, g.Sum, f.Currency), Look(g.Kind).Cat));
        if (f.Keep > 0) parts.Add(new(h.Plain("free.keep"), (double)f.Keep, amounts.Money(h, -f.Keep, f.Currency), 9));
        if (f.Free > 0) parts.Add(new(h.Plain("free.left"), (double)f.Free, amounts.Money(h, f.Free, f.Currency), 2));
        return [.. parts];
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
/// "Frei bis zum Gehalt" on top of Start, in one of two versions, the whole card the link to its calculation: 1 is the figure with what is left a day beside it, 2 the figure with the calculation. The switch between them is for an administrator only.
/// </summary>
internal sealed class StartFree(FreeMoney f, Amounts amounts, int version, bool switchable) : IComponent
{
    public const string VersionField = "free-version";

    public void Write(ref Html h)
    {
        h.Use(FreeWords.Css);
        h.Open(Tag.Section); h.Class("fr-start"u8);
        h.Open(Tag.A); h.Class("fr-link"u8); h.Set(Attr.Href, FreeWords.Href);
        if (version == 2) Two(ref h); else One(ref h);
        h.Close(Tag.A);
        if (switchable)
            new Form("/", new HiddenField("do", VersionField), new El(Tag.Div, [.. new[] { "1", "2" }.Select(n => new Button("planned.version", version.ToString(CultureInfo.InvariantCulture) == n ? ButtonKind.Tonal : ButtonKind.Quiet)
                { Words = [("n", n)], Name = VersionField, Value = n, Size = ButtonSize.Small })]).Class("cluster")) { Layout = "" }.Write(ref h);
        h.Close(Tag.Section);
    }

    private void One(ref Html h)
    {
        var (there, off) = (f.Held + f.In, f.Held + f.In - f.Free);
        h.Open(Tag.Div); h.Class("card"u8); h.Class("pad"u8); h.Class("fr-one"u8); if (f.Free < 0) h.Class("fr-under"u8);
        h.Open(Tag.Div); h.Class("fr-figure"u8);
        h.Open(Tag.H2); h.Text(FreeWords.Title(h, f)); h.Close(Tag.H2);
        h.Open(Tag.B); if (f.Free < 0) h.Class("fr-short"u8); h.Text(FreeWords.Figure(h, f, amounts)); h.Close(Tag.B);
        h.Open(Tag.Span); h.Text(FreeWords.Until(h, f) + " · " + FreeWords.Day(h, f, amounts)); h.Close(Tag.Span);
        h.Close(Tag.Div);
        h.Open(Tag.Div); h.Class("fr-rest"u8);
        if (!amounts.Hidden) new Meter((double)Math.Clamp(f.Free, 0, Math.Max(there, 0)), (double)Math.Max(there, 0.01m)) { LabelKey = "free.left" }.Write(ref h);
        h.Open(Tag.Span); h.Class("fr-foot"u8);
        h.Open(Tag.Span); h.T("free.sum", ("there", amounts.Money(h, there, f.Currency)), ("off", amounts.Money(h, off, f.Currency))); h.Close(Tag.Span);
        h.Open(Tag.Span); h.Class("fr-more"u8); h.T("free.show"); Icon.Write(ref h, Ic.Right); h.Close(Tag.Span);
        h.Close(Tag.Span);
        Note(ref h);
        h.Close(Tag.Div);
        h.Close(Tag.Div);
    }

    private void Two(ref Html h)
    {
        h.Open(Tag.Div); h.Class("card"u8); h.Class("pad"u8); h.Class("fr-two"u8);
        h.Open(Tag.Div); h.Class("fr-figure"u8);
        h.Open(Tag.H2); h.Text(FreeWords.Title(h, f)); h.Close(Tag.H2);
        h.Open(Tag.B); if (f.Free < 0) h.Class("fr-short"u8); h.Text(FreeWords.Figure(h, f, amounts)); h.Close(Tag.B);
        h.Open(Tag.Span); h.Text(FreeWords.Until(h, f)); h.Close(Tag.Span);
        h.Open(Tag.Span); h.Text(FreeWords.Day(h, f, amounts)); h.Close(Tag.Span);
        Note(ref h);
        h.Open(Tag.Span); h.Class("fr-more"u8); h.T("free.show"); Icon.Write(ref h, Ic.Right); h.Close(Tag.Span);
        h.Close(Tag.Div);
        h.Open(Tag.Div); h.Class("fr-calc"u8);
        h.Open(Tag.Span); h.T(f.In > 0 ? "free.there_in" : "free.there"); h.Open(Tag.B); h.Text(amounts.Money(h, f.Held + f.In, f.Currency)); h.Close(Tag.B); h.Close(Tag.Span);
        // hidden amounts: the widths of the bar would tell them
        if (!amounts.Hidden) new Base.Ui.ShareBar("free.calc", FreeWords.Shares(h, f, amounts)).Write(ref h);
        h.Close(Tag.Div);
        h.Close(Tag.Div);
    }

    // one note is enough on Start: the page has them all
    private void Note(ref Html h)
    {
        if (FreeWords.Notes(h, f, amounts) is not [var first, ..]) return;
        h.Open(Tag.Span); h.Class("fr-note"u8); if (first.Kind == NoticeKind.Warn) h.Class("warn"u8); Icon.WriteSmall(ref h, first.Kind == NoticeKind.Warn ? Ic.Alert : Ic.Info);
        h.Open(Tag.Span); h.Text(first.Text); h.Close(Tag.Span); h.Close(Tag.Span);
    }
}
