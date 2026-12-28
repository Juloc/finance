using System.Globalization;
using Base.Ui;
using Finance.Free;

namespace Finance.Pages;

/// <summary>One part of the calculation as its page shows it: what lies on the accounts, what comes in, and each kind that goes off, with its lines.</summary>
internal sealed record FreePart(string Name, string Key, string Icon, int Cat, decimal Sum, string? Sub, List<ListRow> Lines)
{
    public bool On { get; init; } = true;

    /// <summary>What the sum's place says instead of 0: a part that is left out, or money that does not count yet.</summary>
    public string? Instead { get; init; }

    public const string There = "there", Keep = "keep";

    /// <summary>What is there and what comes in; then what goes off.</summary>
    public static (List<FreePart> Plus, List<FreePart> Minus) Of(in Html h, FreeMoney f)
    {
        var accounts = f.Accounts.Where(a => a.On).ToList();
        List<FreePart> plus = [new(There, "free.there", "bank", 0, f.Held, FreeWords.Count(h, "free.accounts_n", accounts.Count), [.. accounts.Select(a => Account(f, a))])];
        List<FreePart> minus = [];
        var (comes, look) = (f.Groups.FirstOrDefault(g => g.Kind == FreeMoney.Income), FreeWords.Look(FreeMoney.Income));
        if (comes is not null || f.Waits.Count > 0)
            plus.Add(new(FreeMoney.Income, "free.k.income", look.Icon, look.Cat, comes?.Sum ?? 0, comes is { Lines.Count: > 0 } ? FreeWords.Count(h, "free.lines_n", comes.Lines.Count) : Wait(h, f, f.Waits[0]),
                [.. (comes?.Lines ?? []).Select(l => Line(f, FreeMoney.Income, l)), .. f.Waits.Select(w => Waiting(f, w))]) { On = comes?.On ?? true, Instead = comes is null ? PlanText.Money(h, f.Waits.Sum(w => w.Amount), f.Currency) : comes.On ? null : h.Plain("free.off") });
        foreach (var g in f.Groups.Where(g => g.Kind != FreeMoney.Income))
        {
            look = FreeWords.Look(g.Kind);
            minus.Add(new(g.Kind, "free.k." + g.Kind, look.Icon, look.Cat, g.Sum, FreeWords.Count(h, "free.lines_n", g.Lines.Count), [.. g.Lines.Select(l => Line(f, g.Kind, l))]) { On = g.On, Instead = g.On ? null : h.Plain("free.off") });
        }
        if (f.Keep > 0) minus.Add(new(Keep, "free.keep", Sym.Shield, 9, -f.Keep, h.Plain("free.keep_line"), []));
        return (plus, minus);
    }

    /// <summary>The sum in words, with its sign.</summary>
    public void Amount(ref Html h, FreeMoney f)
    {
        if (Instead is not null) h.Text(Instead); else if (Name == There) h.Text(PlanText.Money(h, Sum, f.Currency)); else MoneyText.Write(ref h, Sum, f.Currency, plusSign: true);
    }

    private static string Wait(in Html h, FreeMoney f, FreeWait w) => w.Why == "late" ? h.Plain("free.wait_late") : h.Plain(w.Why == "salary" ? "free.wait_salary" : "free.wait_after").Replace("{day}", ContractWords.Near(h, w.Day, f.Today), StringComparison.Ordinal);

    public static ListRow Waiting(FreeMoney f, FreeWait w) => new(Mark(FreeMoney.Income, w.Name), new Piece((ref Html h) => h.Text(w.Name)), new Piece((ref Html h) => h.Text(Wait(h, f, w))),
        new Piece((ref Html h) => h.Text(PlanText.Money(h, w.Amount, f.Currency)))) { Href = FreeWords.LinkOf(FreeMoney.Income, w.Id), State = RowState.Past };

    private static ListRow Account(FreeMoney f, FreeAccount a) => new(new Avatar(a.Name) { IconName = "bank", Cat = a.Bank.Length > 0 ? BankLook.Tone(a.Bank) : AccountRows.Colour(a.Id), Square = true }, new Piece((ref Html w) => w.Text(a.Name)),
        a.Bank.Length > 0 || a.Amount is null ? new Piece((ref Html w) => { w.Text(a.Bank); if (a.Amount is null) { if (a.Bank.Length > 0) w.Text(" · "); w.T("free.no_balance"); } }) : null,
        new Piece((ref Html w) => { if (a.Amount is { } v) w.Text(PlanText.Money(w, v, f.Currency)); })) { Href = "/accounts/" + a.Id };

    private static ListRow Line(FreeMoney f, string kind, FreeLine l) => new(Mark(kind, l.Name), new Piece((ref Html w) => w.Text(l.Name)), new Piece((ref Html w) =>
    {
        if (!l.On) { w.T("free.off"); return; }
        if (kind == FreeMoney.Budgets) { w.T("free.budget_line"); return; }
        if (kind == FreeMoney.Goals) { w.T("free.goal_line"); return; }
        if (l.Late) { w.T("free.due"); return; }        // the plan has it on today, its own day is on its page
        w.Text(ContractWords.Near(w, l.Day, f.Today));
        if (l.Times > 1) w.Text(" · " + l.Times.ToString(CultureInfo.InvariantCulture) + "×");
    }), new Piece((ref Html w) => MoneyText.Write(ref w, l.Amount, f.Currency, plusSign: true))) { Href = FreeWords.LinkOf(kind, l.Id), State = l.On ? RowState.None : RowState.Off };

    private static Avatar Mark(string kind, string name) => new(name) { IconName = FreeWords.Look(kind).Icon, Cat = FreeWords.Look(kind).Cat, Square = true };
}

/// <summary>
/// The page "Frei" in one of three looks (<see cref="Services.Looks.FreePage"/>). A: two sides, what is there and comes against what goes off, every part one row that folds open. B: the parts as a list, the lines of the chosen one beside it.
/// C: the way from what is there down to what is free as one picture, a bar per part. To give up a look, delete its method.
/// </summary>
internal sealed class FreeOverview(FreeMoney f, char look, string? chosen) : IComponent
{
    public void Write(ref Html h)
    {
        var amounts = new Amounts(false);
        var (plus, minus) = FreePart.Of(h, f);
        new Card(null, new Piece((ref Html w) =>
        {
            w.Open(Tag.Div); w.Class("fm-top"u8);
            FreeWords.Head(w, f, amounts).Write(ref w);
            if (look != 'c' && FreeWords.Bar(w, f, amounts, "free-bar") is { } bar) { w.Open(Tag.Div); w.Class("fm-bar"u8); bar.Write(ref w); w.Close(Tag.Div); }
            w.Close(Tag.Div);
        })).Write(ref h);
        switch (look) { case 'b': Beside(ref h, [.. plus, .. minus]); break; case 'c': Steps(ref h, plus, minus); break; default: Sides(ref h, plus, minus); break; }
    }

    // ---- A ----
    private void Sides(ref Html h, List<FreePart> plus, List<FreePart> minus)
    {
        h.Open(Tag.Div); h.Class("fp-sides"u8);
        Side(ref h, "free.plus", plus, f.Held + f.In);
        if (minus.Count > 0) Side(ref h, "free.minus", minus, f.Free - f.Held - f.In);
        h.Close(Tag.Div);
    }

    private void Side(ref Html h, string titleKey, List<FreePart> parts, decimal sum)
    {
        h.Open(Tag.Section); h.Class("fp-side"u8);
        h.Open(Tag.H2); h.Open(Tag.Span); h.T(titleKey); h.Close(Tag.Span); h.Open(Tag.B); h.Text(PlanText.Money(h, sum, f.Currency)); h.Close(Tag.B); h.Close(Tag.H2);
        h.Open(Tag.Div); h.Class("fp-list"u8);
        foreach (var p in parts) Fold(ref h, p, null);
        h.Close(Tag.Div);
        h.Close(Tag.Section);
    }

    // one part as a row that folds open, what comes in open from the start; one without lines is only the row
    private void Fold(ref Html h, FreePart p, (double From, double To)? bar)
    {
        var folds = p.Lines.Count > 0;
        if (folds) { h.Open(Tag.Details); h.Class("fp-part"u8); if (p.Name == FreeMoney.Income) h.Flag(Attr.Open); h.Open(Tag.Summary); } else { h.Open(Tag.Div); h.Class("fp-part"u8); h.Open(Tag.Div); }
        h.Class("fp-head"u8);
        Head(ref h, p, bar);
        if (folds) { Base.Ui.Icon.WriteSmall(ref h, Ic.Down); h.Close(Tag.Summary); new RowList(p.Lines).Write(ref h); h.Close(Tag.Details); } else { h.Close(Tag.Div); h.Close(Tag.Div); }
    }

    private void Head(ref Html h, FreePart p, (double From, double To)? bar = null)
    {
        new Lead(p.Icon, "cat-" + p.Cat.ToString(CultureInfo.InvariantCulture) + " cat-soft").Write(ref h);
        h.Open(Tag.Span); h.Class("fp-name"u8);
        h.Open(Tag.B); h.T(p.Key); h.Close(Tag.B);
        if (p.Sub is not null) { h.Open(Tag.Span); h.Text(p.Sub); h.Close(Tag.Span); }
        h.Close(Tag.Span);
        if (bar is { } b) Bar(ref h, b.From, b.To, p.Cat);
        h.Open(Tag.Span); h.Class("fp-sum"u8); if (p.Instead is not null) h.Class("fp-off"u8); p.Amount(ref h, f); h.Close(Tag.Span);
    }

    // ---- B ----
    private void Beside(ref Html h, List<FreePart> parts)
    {
        var now = parts.FirstOrDefault(p => p.Name == chosen && p.Lines.Count > 0) ?? parts[0];
        h.Open(Tag.Div); h.Class("fp-beside"u8);
        h.Open(Tag.Nav); h.Class("fp-list"u8); h.AttrT(Attr.AriaLabel, "free.parts");
        foreach (var p in parts)
        {
            if (p.Lines.Count == 0) { h.Open(Tag.Div); h.Class("fp-part"u8); h.Class("fp-head"u8); Head(ref h, p); h.Close(Tag.Div); continue; }
            h.Open(Tag.A); h.Class("fp-part"u8); h.Class("fp-head"u8); h.Set(Attr.Href, FreeWords.Href + "?part=" + p.Name + "#part"); if (p == now) h.Set(Attr.AriaCurrent, "true");
            Head(ref h, p);
            Base.Ui.Icon.WriteSmall(ref h, Ic.Right);
            h.Close(Tag.A);
        }
        h.Close(Tag.Nav);
        h.Open(Tag.Section); h.Class("fp-side"u8); h.Set(Attr.Id, "part");
        h.Open(Tag.H2); h.Open(Tag.Span); h.T(now.Key); h.Close(Tag.Span); h.Open(Tag.B); now.Amount(ref h, f); h.Close(Tag.B); h.Close(Tag.H2);
        StartFrame.Tray(ref h, [.. now.Lines]);
        h.Close(Tag.Section);
        h.Close(Tag.Div);
    }

    // ---- C ----
    private void Steps(ref Html h, List<FreePart> plus, List<FreePart> minus)
    {
        var (top, low, at) = (Math.Max(f.Held + f.In, 1), Math.Min(0, Math.Min(f.Free, f.Held)), 0m);
        double X(decimal v) => (double)((v - low) / (Math.Max(top, f.Held) - low)) * 100;
        h.Open(Tag.Div); h.Class("fp-list"u8); h.Class("fp-steps"u8);
        foreach (var p in plus.Concat(minus))
        {
            Fold(ref h, p, (X(Math.Min(at, at + p.Sum)), X(Math.Max(at, at + p.Sum))));
            at += p.Sum;
        }
        h.Open(Tag.Div); h.Class("fp-part"u8); h.Class("fp-end"u8); h.Open(Tag.Div); h.Class("fp-head"u8);
        Head(ref h, new FreePart("free", "free.left", FreeWords.Icon, f.Free < 0 ? 8 : 2, f.Free, FreeWords.Until(h, f), []), (X(Math.Min(0, f.Free)), X(Math.Max(0, f.Free))));
        h.Close(Tag.Div); h.Close(Tag.Div);
        h.Close(Tag.Div);
    }

    // drawn with attributes, never a style (SEC-02)
    private static void Bar(ref Html h, double from, double to, int cat)
    {
        static string Percent(double v) => Math.Clamp(v, 0, 100).ToString("0.##", CultureInfo.InvariantCulture) + "%";
        h.Open(Tag.Svg); h.Class("fp-bar"u8); h.Class("cat-" + cat.ToString(CultureInfo.InvariantCulture)); h.Set(Attr.AriaHidden, "true"); h.Set(Attr.Focusable, "false");
        if (to > from) { h.Open(Tag.Rect); h.Set(Attr.X, Percent(Math.Min(from, 99.2))); h.Set(Attr.Width, Percent(Math.Max(to - from, 0.8))); h.Set(Attr.Height, "100%"); h.Set(Attr.Rx, "6"); h.Close(Tag.Rect); }
        h.Close(Tag.Svg);
    }
}
