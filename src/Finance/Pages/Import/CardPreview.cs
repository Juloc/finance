using Base.Ui;
using Finance.Services;

namespace Finance.Pages;

/// <summary>What a credit card statement brings beside its bookings, before anything is written: its days, what was owed before and what is owed now, the next debit and the instalment purchases; and what does not fit together.</summary>
internal sealed class CardPreview(DryCardDto card) : IComponent
{
    public void Write(ref Html h)
    {
        foreach (var gap in card.Gaps) new Notice("warn", CardRates.Gap(gap)).Write(ref h);
        foreach (var x in card.Doubles)
            new Notice("warn", new Piece((ref Html w) =>
            {
                w.T(x.Kind == "loan" ? "import.card.double_loan" : "import.card.double_contract", "name", x.Name); w.Text(" ");
                w.Open(Tag.A); w.SetUrl(Attr.Href, x.Kind == "loan" ? "/wealth/loans/" : "/contracts/", x.Id); w.T(x.Kind == "loan" ? "import.card.to_loan" : "import.card.to_contract"); w.Close(Tag.A);
            })).Write(ref h);
        h.Use(CardRates.Css);
        new Card("import.card.title", new Muted(new Piece((ref Html w) => w.T("import.card.period", ("from", Days.Shown(ref w, card.From)), ("to", Days.Shown(ref w, card.To))))), new Piece(Figures)).Write(ref h);
        if (card.Rates.Count == 0) return;
        new ResultPart("cards.plans", new RowList([.. card.Rates.Select(r => new ListRow(new Lead(Ic.Repeat), new Piece((ref Html w) => w.Text(CardWords.Merchant(r.Merchant))),
            new Piece((ref Html w) => { w.T("cards.of", ("n", CardWords.Number(r.Paid)), ("of", CardWords.Number(r.Months))); w.Text(" · "); w.T("cards.a_month", "sum", PlanText.Money(w, PlanText.Num(r.Rate), card.Currency)); }),
            new Piece((ref Html w) => { if (r.Paid == r.Months) w.T("cards.paid_all"); else w.T("cards.left", "sum", CardWords.Left(ref w, PlanText.Num(r.Left), r.About, card.Currency)); })))]) { Variant = ListVariant.Tray }) { Bare = true }.Write(ref h);
    }

    /// <summary>A debt is written as what it is, without a sign that could be read the wrong way round.</summary>
    private void Figures(ref Html h)
    {
        h.Open(Tag.Div); h.Class("cr-band"u8);
        CardRates.Figure(ref h, "wallet", "import.card.after", Owed(ref h, card.After), new Piece((ref Html w) => w.T("import.card.before", "sum", Owed(ref w, card.Before))));
        if (card is { DebitOn: { } day, Debit: { } amount })
            CardRates.Figure(ref h, Ic.Calendar, "cards.next", PlanText.Money(h, PlanText.Num(amount), card.Currency), new Piece((ref Html w) => w.T("cards.next_on", "day", ContractWords.Long(w, day))));
        h.Close(Tag.Div);
    }

    private string Owed(ref Html h, string amount) => PlanText.Num(amount) is var v && v > 0 ? PlanText.Money(h, v, card.Currency) + " " + h.Plain("import.card.credit") : PlanText.Money(h, -v, card.Currency);
}
