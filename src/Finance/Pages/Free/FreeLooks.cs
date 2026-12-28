using System.Globalization;
using Base.Ui;
using Finance.Free;

namespace Finance.Pages;

/// <summary>The rows of the calculation, the same in every look of the page.</summary>
internal static class FreeRows
{
    public static RowList Accounts(FreeMoney f) => new(f.Accounts.Where(a => a.On).Select(a => new ListRow(new Avatar(a.Name) { IconName = "bank", Cat = AccountRows.Colour(a.Id), Square = true }, new Piece((ref Html w) => w.Text(a.Name)),
        a.Bank.Length > 0 || a.Amount is null ? new Piece((ref Html w) => { w.Text(a.Bank); if (a.Amount is null) { if (a.Bank.Length > 0) w.Text(" · "); w.T("free.no_balance"); } }) : null,
        new Piece((ref Html w) => { if (a.Amount is { } v) MoneyText.Write(ref w, v, f.Currency); })) { Href = "/accounts/" + a.Id }));

    public static RowList Lines(FreeMoney f, FreeGroup g) => new(g.Lines.Select(l => new ListRow(Mark(g.Kind, l.Name), new Piece((ref Html w) => w.Text(l.Name)), new Piece((ref Html w) =>
    {
        if (!l.On) { w.T("free.off"); return; }
        if (g.Kind == FreeMoney.Budgets) { w.T("free.budget_line"); return; }
        if (g.Kind == FreeMoney.Goals) { w.T("free.goal_line"); return; }
        if (l.Late) { w.T("free.due"); return; }        // the plan has it on today, its own day is on its page
        w.Text(ContractWords.Near(w, l.Day, f.Today));
        if (l.Times > 1) w.Text(" · " + l.Times.ToString(CultureInfo.InvariantCulture) + "×");
    }), new Piece((ref Html w) => MoneyText.Write(ref w, l.Amount, f.Currency, plusSign: true))) { Href = FreeWords.LinkOf(g.Kind, l.Id), State = l.On ? RowState.None : RowState.Off }));

    public static Avatar Mark(string kind, string name) => new(name) { IconName = FreeWords.Look(kind).Icon, Cat = FreeWords.Look(kind).Cat, Square = true };
}

/// <summary>A: the figure with its bar and the parts of it over the whole width, under it each kind as a card, all folded.</summary>
internal sealed class FreeOverview(FreeMoney f) : IComponent
{
    public void Write(ref Html h)
    {
        var amounts = new Amounts(false);
        new Card(null, new Piece((ref Html w) =>
        {
            w.Open(Tag.Div); w.Class("fm-top"u8);
            FreeWords.Head(w, f, amounts).Write(ref w);
            if (FreeWords.Bar(w, f, amounts, "free-bar") is { } bar) { w.Open(Tag.Div); w.Class("fm-bar"u8); w.Class("fm-parts"u8); bar.Write(ref w); w.Close(Tag.Div); }
            w.Close(Tag.Div);
        })).Write(ref h);
        h.Open(Tag.Div); h.Class("fm-cards"u8);
        new FoldCard("free.there", FreeRows.Accounts(f)) { Lead = new Lead("bank", "cat-0 cat-soft"), SubPlural = ("free.accounts_n", f.Accounts.Count(a => a.On)), Values = new Piece((ref Html w) => w.Text(PlanText.Money(w, f.Held, f.Currency))) }.Write(ref h);
        foreach (var g in f.Groups)
            new FoldCard("free.k." + g.Kind, FreeRows.Lines(f, g))
            {
                Lead = FreeWords.Tile(g.Kind), SubPlural = ("free.lines_n", g.Lines.Count), Values = g.On ? new Piece((ref Html w) => MoneyText.Write(ref w, g.Sum, f.Currency, plusSign: true)) : new T("free.off"),
            }.Write(ref h);
        h.Close(Tag.Div);
    }
}

/// <summary>B: the calculation as a receipt: what is there, what comes, what goes off, a line under it and what is free. Every line folds open.</summary>
internal sealed class FreeSheet(FreeMoney f) : IComponent
{
    public void Write(ref Html h)
    {
        h.Open(Tag.Div); h.Class("fm-sheet"u8); h.Class("card"u8); h.Class("pad"u8);
        Line(ref h, new Avatar(h.Plain("free.there")) { IconName = "bank", Cat = 0, Square = true }, "free.there", PlanText.Money(h, f.Held, f.Currency), FreeRows.Accounts(f));
        foreach (var g in f.Groups) Line(ref h, FreeRows.Mark(g.Kind, h.Plain("free.k." + g.Kind)), "free.k." + g.Kind, g.On ? (g.Sum > 0 ? "+" : "") + PlanText.Money(h, g.Sum, f.Currency) : h.Plain("free.off"), FreeRows.Lines(f, g));
        if (f.Keep > 0) Line(ref h, new Avatar(h.Plain("free.keep")) { IconName = Sym.Shield, Cat = 9, Square = true }, "free.keep", PlanText.Money(h, -f.Keep, f.Currency), null);
        h.Open(Tag.Div); h.Class("fm-total"u8); if (f.Free < 0) h.Class("fm-short"u8);
        new Lead(FreeWords.Icon, FigureLook.Cat(f.Free < 0 ? 8 : 2)).Write(ref h);
        h.Open(Tag.Span); h.Open(Tag.B); h.T("free.left"); h.Close(Tag.B); h.Open(Tag.Span); h.Text(FreeWords.Line(h, f, new Amounts(false))); h.Close(Tag.Span); h.Close(Tag.Span);
        h.Open(Tag.Strong); h.Text(PlanText.Money(h, f.Free, f.Currency)); h.Close(Tag.Strong);
        h.Close(Tag.Div);
        h.Close(Tag.Div);
    }

    private static void Line(ref Html h, Avatar mark, string key, string value, IComponent? body)
    {
        h.Open(body is null ? Tag.Div : Tag.Details); h.Class("fm-line"u8);
        h.Open(body is null ? Tag.Div : Tag.Summary);
        mark.Write(ref h);
        h.Open(Tag.Span); h.T(key); h.Close(Tag.Span);
        h.Open(Tag.B); h.Text(value); h.Close(Tag.B);
        if (body is not null) Icon.WriteSmall(ref h, Ic.Down);
        h.Close(body is null ? Tag.Div : Tag.Summary);
        body?.Write(ref h);
        h.Close(body is null ? Tag.Div : Tag.Details);
    }
}

/// <summary>C: what is left day by day as a line, and each day with what goes off on it and what is left after it.</summary>
internal sealed class FreeDays(FreeMoney f) : IComponent
{
    public void Write(ref Html h)
    {
        var amounts = new Amounts(false);
        var start = f.Held - f.Keep;
        var days = f.Course.GroupBy(s => s.Day).ToDictionary(g => g.Key, g => g.Sum(s => s.Amount));
        var points = new Base.Ui.ChartPoint[f.Days + 1];
        var left = start;
        points[0] = new("", [(double)start], h.Plain("free.now"));
        for (var i = 0; i < f.Days; i++)
        {
            var day = f.Today.AddDays(i);
            left += days.GetValueOrDefault(day);
            points[i + 1] = new(day.Day.ToString(CultureInfo.InvariantCulture) + ".", [(double)left], ContractWords.Near(h, day, f.Today));
        }
        var (language, currency) = (h.Texts.Language, f.Currency);
        h.Open(Tag.Div); h.Class("fm-course"u8);
        h.Open(Tag.Div); h.Class("fm-stay"u8); h.Class("stack"u8);
        new Card(null, new Piece((ref Html w) =>
        {
            FreeWords.Head(w, f, amounts).Write(ref w);
            w.Open(Tag.Div); w.Class("fm-chart"u8);
            new Chart("free-days", [ChartSeries.Keyed("free.balance") with { Cat = 2 }], points) { Kind = ChartKind.Lines, Height = 200, Format = v => PlanText.Whole(language, (decimal)v, currency) }.Write(ref w);
            w.Close(Tag.Div);
        })).Write(ref h);
        h.Close(Tag.Div);
        h.Open(Tag.Div); h.Class("fm-days"u8);
        Day(ref h, h.Plain("free.now"), start, null);
        left = start;
        foreach (var g in f.Course.GroupBy(s => s.Day))
        {
            left += g.Sum(s => s.Amount);
            Day(ref h, ContractWords.Near(h, g.Key, f.Today), left, [.. g]);
        }
        h.Close(Tag.Div);
        h.Close(Tag.Div);
    }

    private void Day(ref Html h, string name, decimal left, IReadOnlyList<FreeStep>? steps)
    {
        h.Open(Tag.Section); h.Class("fm-day"u8);
        h.Open(Tag.H3); h.Open(Tag.Span); h.Text(name); h.Close(Tag.Span); h.Open(Tag.B); if (left < 0) h.Class("fm-minus"u8); h.Text(PlanText.Money(h, left, f.Currency)); h.Close(Tag.B); h.Close(Tag.H3);
        if (steps is not null)
            StartFrame.Tray(ref h, [.. steps.Select(s => (IComponent) new ListRow(FreeRows.Mark(s.Kind, s.Name), new Piece((ref Html w) => w.Text(s.Name)), new Piece((ref Html w) => w.T("free.k." + s.Kind)),
                new Piece((ref Html w) => MoneyText.Write(ref w, s.Amount, f.Currency, plusSign: true))) { Href = FreeWords.LinkOf(s.Kind, s.Id) })]);
        h.Close(Tag.Section);
    }
}
