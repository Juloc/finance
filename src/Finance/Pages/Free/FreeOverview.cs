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
    public static (List<FreePart> Plus, List<FreePart> Minus) Of(in Html h, FreeMoney f, Finance.Banks.BankPictures pictures)
    {
        var accounts = f.Accounts.Where(a => a.On).ToList();
        var faces = Finance.Accounts.AccountFaces.Of(accounts.Select(a => (a.Id, new Finance.Accounts.AccountFace(a.Name, a.Bank, a.Kind, a.Digits))));
        List<FreePart> plus = [new(There, "free.there", "bank", 0, f.Held, FreeWords.Count(h, "free.accounts_n", accounts.Count), [.. accounts.Select(a => Account(f, a, faces[a.Id], pictures))])];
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

    private static ListRow Account(FreeMoney f, FreeAccount a, Finance.Accounts.AccountFace face, Finance.Banks.BankPictures pictures) => new(new AccountMark(face, pictures), new Piece((ref Html w) => w.Text(AccountMark.NameOf(face))),
        a.Amount is null ? new T("free.no_balance") : null,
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
/// The page "Frei": the figure with its bar, then two sides, what is there and comes against what goes off; every part is one row that folds open.
/// </summary>
internal sealed class FreeOverview(FreeMoney f, Finance.Banks.BankPictures pictures) : IComponent
{
    public void Write(ref Html h)
    {
        var amounts = new Amounts(false);
        var (plus, minus) = FreePart.Of(h, f, pictures);
        new Card(null, new Piece((ref Html w) =>
        {
            w.Open(Tag.Div); w.Class("fm-top"u8);
            FreeWords.Head(w, f, amounts).Write(ref w);
            if (FreeWords.Bar(w, f, amounts, "free-bar") is { } bar) { w.Open(Tag.Div); w.Class("fm-bar"u8); bar.Write(ref w); w.Close(Tag.Div); }
            w.Close(Tag.Div);
        })).Write(ref h);
        Sides(ref h, plus, minus);
    }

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
        PartRow.Tray(ref h, [.. parts.Select(Fold)]);
        h.Close(Tag.Section);
    }

    // one part as a row that folds open, what comes in open from the start; one without lines is only the row
    private PartRow Fold(FreePart p) => new(PartRow.Tile(p.Icon, p.Cat), new T(p.Key), Sub(p), End(p))
        { Body = p.Lines.Count > 0 ? new RowList(p.Lines) : null, Open = p.Name == FreeMoney.Income, Quiet = p.Instead is not null };

    private static Piece? Sub(FreePart p) => p.Sub is { } sub ? new Piece((ref Html h) => h.Text(sub)) : null;
    private Piece End(FreePart p) => new((ref Html h) => p.Amount(ref h, f));
}
