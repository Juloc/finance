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

    /// <summary>What a day can take: "21 € pro Tag"; null when nothing is free, or while the salary is only waited for (it would spread the money over a few days that mean nothing).</summary>
    public static string? Day(in Html h, FreeMoney f, Amounts amounts) => f.PerDay <= 0 || f.End == "late" ? null
        : h.Plain("free.per_day").Replace("{amount}", f.PerDay < 10 ? amounts.Money(h, f.PerDay, f.Currency) : amounts.Whole(h, decimal.Floor(f.PerDay), f.Currency), StringComparison.Ordinal);

    /// <summary>The line under the figure: until when, and what a day can take; less than nothing says so.</summary>
    public static string Line(in Html h, FreeMoney f, Amounts amounts) =>
        f.Free < 0 ? h.Plain("free.short").Replace("{day}", ContractWords.Near(h, f.Until, f.Today), StringComparison.Ordinal) : Until(h, f) + (Day(h, f, amounts) is { } day ? " · " + day : "");

    public const string Icon = "wallet";

    /// <summary>"3 Konten": a count with its word.</summary>
    public static string Count(in Html h, string key, int n) => h.Plain(key + (n == 1 ? ".one" : ".other")).Replace("{n}", n.ToString(CultureInfo.InvariantCulture), StringComparison.Ordinal);

    /// <summary>The colour of the figure: enough, something to know, too little.</summary>
    public static int Cat(in Html h, FreeMoney f, Amounts amounts) => f.Free < 0 ? 8 : Notes(h, f, amounts).Any(n => n.Kind == NoticeKind.Warn) ? 5 : 2;

    /// <summary>What goes off, the largest colour coded part by part, with what always stays.</summary>
    public static List<(string Icon, int Cat, string Name, decimal Amount)> Parts(in Html h, FreeMoney f)
    {
        var parts = new List<(string, int, string, decimal)>();
        foreach (var g in f.Groups.Where(g => g.Sum < 0)) parts.Add((Look(g.Kind).Icon, Look(g.Kind).Cat, h.Plain("free.k." + g.Kind), -g.Sum));
        if (f.Keep > 0) parts.Add((Sym.Shield, 9, h.Plain("free.keep"), f.Keep));
        return parts;
    }

    /// <summary>All that is planned already, together.</summary>
    public static decimal Planned(FreeMoney f) => f.Held + f.In - f.Free;

    /// <summary>The bar of the money that is there or comes: what stays free and what each kind takes. Null with hidden amounts (its widths would tell them) and when there is nothing to divide.</summary>
    public static Chart? Bar(in Html h, FreeMoney f, Amounts amounts, string id, ChartParts look = ChartParts.Groove)
    {
        if (amounts.Hidden) return null;
        var parts = Parts(h, f);
        if (f.Free > 0) parts.Insert(0, (Icon, 2, h.Plain("free.left"), f.Free));
        if (parts.Count == 0) return null;
        var (language, currency) = (h.Texts.Language, f.Currency);
        return new Chart(id, [.. parts.Select(p => new ChartSeries(p.Name) { Cat = p.Cat })], [new Base.Ui.ChartPoint(h.Plain("free.title_day"), [.. parts.Select(p => (double)p.Amount)])])
            { Kind = ChartKind.Donut, Parts = look, Format = v => PlanText.Whole(language, (decimal)v, currency) };
    }

    public static IComponent Head(in Html h, FreeMoney f, Amounts amounts, bool goes = false) =>
        new FigureHead(Icon, Cat(h, f, amounts), Title(h, f), amounts.Whole(h, f.Free, f.Currency), Line(h, f, amounts)) { Goes = goes, Tone = f.Free < 0 ? "danger" : "" };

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
/// "Frei bis zum Gehalt" as a card of Start, in one of three looks (<see cref="Services.Looks"/>): A the figure over one bar that shows what is planned already, with the kinds folded away under it; B the share that is free as a ring
/// beside the kinds as small figures; C three tiles, free, there, planned. A narrow card (<paramref name="compact"/>) is one tile in every look. To give up a look, delete its method.
/// </summary>
internal sealed class StartFree(FreeMoney f, Amounts amounts, char look, bool compact, bool open, string id, IComponent? choose) : IComponent
{
    public void Write(ref Html h)
    {
        h.Use(FreeWords.Css);
        if (compact)
        {
            new FigureTile(FreeWords.Icon, FreeWords.Cat(h, f, amounts), FreeWords.Title(h, f), amounts.Whole(h, f.Free, f.Currency), f.Free < 0 ? FreeWords.Line(h, f, amounts) : FreeWords.Until(h, f), FreeWords.Href) { Tone = f.Free < 0 ? "danger" : "" }.Write(ref h);
            return;
        }
        h.Open(Tag.Section); h.Class("fm-start"u8);
        switch (look) { case 'b': Round(ref h); break; case 'c': Tiles(ref h); break; default: Bar(ref h); break; }
        choose?.Write(ref h);
        h.Close(Tag.Section);
    }

    private void Bar(ref Html h)
    {
        h.Open(Tag.Div); h.Class("card"u8); h.Class("pad"u8); h.Class("fm-card"u8);
        h.Open(Tag.A); h.Class("fm-link"u8); h.Set(Attr.Href, FreeWords.Href);
        FreeWords.Head(h, f, amounts, goes: true).Write(ref h);
        if (FreeWords.Bar(h, f, amounts, "start-free-" + id) is { } bar) { h.Open(Tag.Div); h.Class("fm-bar"u8); bar.Write(ref h); h.Close(Tag.Div); }
        Note(ref h);
        h.Close(Tag.A);
        var parts = FreeWords.Parts(h, f);
        if (parts.Count > 0)
        {
            var planned = amounts.Whole(h, FreeWords.Planned(f), f.Currency);
            var figures = new List<(string, int, string, string)>();
            foreach (var p in parts) figures.Add((p.Icon, p.Cat, p.Name, amounts.Whole(h, p.Amount, f.Currency)));
            new FreeFold(planned, open, new FigureList(figures)).Write(ref h);
        }
        h.Close(Tag.Div);
    }

    private void Round(ref Html h)
    {
        var parts = FreeWords.Parts(h, f);
        h.Open(Tag.A); h.Class("card"u8); h.Class("pad"u8); h.Class("fm-card"u8); h.Class("fm-link"u8); h.Set(Attr.Href, FreeWords.Href);
        h.Open(Tag.Div); h.Class("fm-round"u8);
        h.Open(Tag.Div); h.Class("fm-ring"u8);
        if (!amounts.Hidden)
        {
            var there = f.Held + f.In;
            var share = there <= 0 || f.Free <= 0 ? 0 : (int)Math.Clamp(Math.Round(f.Free / there * 100, 0, MidpointRounding.AwayFromZero), 1, 100);
            new Ring(share, 100) { State = f.Free < 0 ? "danger" : "ok", Text = share.ToString(CultureInfo.InvariantCulture) + " %", Label = h.Plain("free.share").Replace("{n}", share.ToString(CultureInfo.InvariantCulture), StringComparison.Ordinal) }.Write(ref h);
        }
        h.Open(Tag.Div); h.Class("fg-words"u8); if (f.Free < 0) h.Class("fm-short"u8);
        h.Open(Tag.H2); h.Text(FreeWords.Title(h, f)); h.Close(Tag.H2);
        h.Open(Tag.B); h.Text(amounts.Whole(h, f.Free, f.Currency)); h.Close(Tag.B);
        h.Open(Tag.Span); h.Text(FreeWords.Line(h, f, amounts)); h.Close(Tag.Span);
        h.Close(Tag.Div);
        h.Close(Tag.Div);
        if (parts.Count > 0)
        {
            var figures = new List<(string, int, string, string)>();
            foreach (var p in parts) figures.Add((p.Icon, p.Cat, p.Name, amounts.Whole(h, p.Amount, f.Currency)));
            h.Open(Tag.Div); h.Class("fm-well"u8); new FigureList(figures).Write(ref h); h.Close(Tag.Div);
        }
        h.Close(Tag.Div);
        Note(ref h);
        h.Close(Tag.A);
    }

    private void Tiles(ref Html h)
    {
        var n = f.Accounts.Count(a => a.On);
        new FigureTiles(
            new FigureTile(FreeWords.Icon, FreeWords.Cat(h, f, amounts), FreeWords.Title(h, f), amounts.Whole(h, f.Free, f.Currency), FreeWords.Line(h, f, amounts), FreeWords.Href) { Tone = f.Free < 0 ? "danger" : "" },
            new FigureTile("bank", 0, h.Plain("free.there"), amounts.Whole(h, f.Held, f.Currency), FreeWords.Count(h, "free.accounts_n", n), "/accounts"),
            new FigureTile(Ic.Calendar, 5, h.Plain("free.planned"), amounts.Whole(h, FreeWords.Planned(f), f.Currency), FreeWords.Count(h, "free.lines_n", f.Groups.Where(g => g.Sum < 0).Sum(g => g.Lines.Count(l => l.On))), FreeWords.Href)).Write(ref h);
        Note(ref h);
    }

    // one note is enough here: the page has them all
    private void Note(ref Html h)
    {
        if (FreeWords.Notes(h, f, amounts).FirstOrDefault(n => n.Kind == NoticeKind.Warn) is not { Text: { } text }) return;
        h.Open(Tag.Span); h.Class("fm-note"u8); Base.Ui.Icon.WriteSmall(ref h, Ic.Alert); h.Open(Tag.Span); h.Text(text); h.Close(Tag.Span); h.Close(Tag.Span);
    }
}

/// <summary>"Bereits verplant" with its sum: one row that folds open.</summary>
internal sealed class FreeFold(string sum, bool open, IComponent body) : IComponent
{
    public void Write(ref Html h)
    {
        h.Open(Tag.Details); h.Class("fm-fold"u8); if (open) h.Flag(Attr.Open);
        h.Open(Tag.Summary);
        h.Open(Tag.Span); h.T("free.planned"); h.Close(Tag.Span);
        h.Open(Tag.B); h.Text(sum); h.Close(Tag.B);
        Base.Ui.Icon.WriteSmall(ref h, Ic.Down);
        h.Close(Tag.Summary);
        body.Write(ref h);
        h.Close(Tag.Details);
    }
}
