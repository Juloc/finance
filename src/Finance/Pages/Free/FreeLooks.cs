using System.Globalization;
using Base.Ui;
using Finance.Free;

namespace Finance.Pages;

/// <summary>The rows of the calculation.</summary>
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

/// <summary>The figure with its bar and the parts of it over the whole width, under it each kind as a card: open on a wide window, folded on a narrow one.</summary>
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
        h.Use("p/WideOpen.css");
        h.Open(Tag.Div); h.Class("fm-cards"u8); h.Class("wide-open"u8);
        new FoldCard("free.there", FreeRows.Accounts(f)) { Lead = new Lead("bank", "cat-0 cat-soft"), SubPlural = ("free.accounts_n", f.Accounts.Count(a => a.On)), Values = new Piece((ref Html w) => w.Text(PlanText.Money(w, f.Held, f.Currency))) }.Write(ref h);
        foreach (var g in f.Groups)
            new FoldCard("free.k." + g.Kind, FreeRows.Lines(f, g))
            {
                Lead = FreeWords.Tile(g.Kind), SubPlural = ("free.lines_n", g.Lines.Count), Values = g.On ? new Piece((ref Html w) => MoneyText.Write(ref w, g.Sum, f.Currency, plusSign: true)) : new T("free.off"),
            }.Write(ref h);
        h.Close(Tag.Div);
    }
}
