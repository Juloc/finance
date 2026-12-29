using Base.Ui;
using Finance.Cards;
using Finance.Services;

namespace Finance.Pages;

/// <summary>
/// The part "Ratenkäufe" of the page of a card (PAGES.md): what the instalments take in a month and the next debit, then a row for each purchase with a thin bar for what is paid (<see cref="CardRatesRows"/>).
/// The balance of the card is the debt; the purchases explain it and are never added to it.
/// </summary>
internal sealed class CardRates(CardPlace card, DateOnly today) : IComponent
{
    public const string Css = "p/CardRates.css";

    public string Currency => card.Currency;

    public void Write(ref Html h)
    {
        h.Use(Css);
        h.Open(Tag.Div); h.Class("cr"u8);
        foreach (var gap in card.Gaps) new Notice("warn", Gap(gap)).Write(ref h);
        Band(ref h);
        CardPlan[] open = [.. card.Plans.Where(p => p.Open)], done = [.. card.Plans.Where(p => !p.Open)];
        if (open.Length > 0) new CardRatesRows(this, open).Write(ref h);
        else new Card(null, new EmptyState(Ic.Check, "cards.none.title", "cards.none.text")).Write(ref h);
        if (open.Any(p => p.Older)) { new Muted(new T("cards.older")).Write(ref h); }
        if (done.Length > 0) new FoldCard("cards.done", new RowList([.. done.Select(Done)]) { Variant = ListVariant.Tray }) { SubText = h.Plain(done.Length == 1 ? "cards.count_one" : "cards.count").Replace("{n}", CardWords.Number(done.Length), StringComparison.Ordinal) }.Write(ref h);
        h.Close(Tag.Div);
    }

    public static Piece Gap(CardGap gap) => new((ref Html h) => h.T("cards.gap", ("from", ContractWords.Long(h, gap.After)), ("to", ContractWords.Long(h, gap.Before))));

    /// <summary>The two figures above the purchases: what goes every month, and what the bank takes next.</summary>
    private void Band(ref Html h)
    {
        h.Open(Tag.Div); h.Class("cr-band"u8);
        if (card.PerMonth > 0) Figure(ref h, Ic.Repeat, "cards.per_month", PlanText.Money(h, card.PerMonth, Currency), new T("cards.in_balance"));
        if (card.Next is { } next)
            Figure(ref h, Ic.Calendar, "cards.next", (next.About ? h.Plain("cards.at_least") + " " : "") + PlanText.Money(h, next.Amount, Currency), new Piece((ref Html w) =>
            {
                w.T(next.Late ? "cards.next_late" : "cards.next_on", "day", ContractWords.Long(w, next.Day));
                if (next.From is { } from) { w.Text(" "); w.T("cards.next_from", "account", from); }
            }));
        h.Close(Tag.Div);
    }

    public static void Figure(ref Html h, string icon, string key, string value, IComponent under)
    {
        h.Open(Tag.Section); h.Class("cr-figure"u8);
        h.Open(Tag.Span); h.Class("cr-sign"u8); Icon.Write(ref h, icon); h.Close(Tag.Span);
        h.Open(Tag.Span); h.Class("cr-say"u8); h.T(key); h.Close(Tag.Span);
        h.Open(Tag.B); h.Text(value); h.Close(Tag.B);
        h.Open(Tag.Small); under.Write(ref h); h.Close(Tag.Small);
        h.Close(Tag.Section);
    }

    /// <summary>The name of a purchase; when its booking is known the name leads there.</summary>
    public static void Name(ref Html h, CardPlan p)
    {
        if (p.BookingId is { } id) { h.Open(Tag.A); h.SetUrl(Attr.Href, "/bookings/", id); h.Text(CardWords.Merchant(p.Merchant)); h.Close(Tag.A); }
        else h.Text(CardWords.Merchant(p.Merchant));
    }

    public string Ends(ref Html h, CardPlan p) => ContractWords.Month(h, p.EndsIn, today);

    private IComponent Done(CardPlan p) => new ListRow(new Lead(Ic.Check, "c"), new Piece((ref Html h) => Name(ref h, p)),
        new Piece((ref Html h) => { if (p.Paid == p.Months) h.T("cards.done_all", "n", CardWords.Number(p.Months)); else h.T("cards.done_early", ("n", CardWords.Number(p.Paid)), ("of", CardWords.Number(p.Months))); }),
        new Piece((ref Html h) => h.Text(PlanText.Money(h, p.Rate, Currency))));
}

/// <summary>A row for each purchase, with a thin bar for what is paid.</summary>
internal sealed class CardRatesRows(CardRates part, CardPlan[] plans) : IComponent
{
    public void Write(ref Html h)
    {
        h.Open(Tag.Ul); h.Class("cr-rows"u8);
        foreach (var p in plans)
        {
            h.Open(Tag.Li);
            h.Open(Tag.B); h.Class("cr-name"u8); CardRates.Name(ref h, p); h.Close(Tag.B);
            h.Open(Tag.B); h.Class("cr-sum"u8); h.T("cards.left", "sum", CardWords.Left(ref h, p.Rest, p.About, part.Currency)); h.Close(Tag.B);
            h.Open(Tag.Div); h.Class("cr-bar"u8); new Meter(p.Paid, p.Months) { LabelKey = "cards.paid", Bare = true }.Write(ref h); h.Close(Tag.Div);
            h.Open(Tag.Small); h.T("cards.of", ("n", CardWords.Number(p.Paid)), ("of", CardWords.Number(p.Months))); h.Text(" · "); h.T("cards.until", "month", part.Ends(ref h, p)); h.Close(Tag.Small);
            h.Open(Tag.Small); h.Class("cr-sum"u8); h.T("cards.a_month", "sum", PlanText.Money(h, p.Rate, part.Currency)); h.Close(Tag.Small);
            h.Close(Tag.Li);
        }
        h.Close(Tag.Ul);
    }
}
