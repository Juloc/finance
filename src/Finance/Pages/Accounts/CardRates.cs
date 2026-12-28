using Base.Ui;
using Finance.Cards;
using Finance.Services;

namespace Finance.Pages;

/// <summary>
/// The part "Ratenkäufe" of the page of a card (PAGES.md): what the instalments take in a month and the next debit, then the purchases in one of two versions: <see cref="CardRatesOne"/> has rows with a thin bar for what is paid,
/// <see cref="CardRatesTwo"/> cards with the months that are left written large. The switch between them is for an administrator only. To give up a version, delete its class and take the other one in <see cref="Write"/>.
/// The balance of the card is the debt; the purchases explain it and are never added to it.
/// </summary>
internal sealed class CardRates(CardPlace card, DateOnly today, bool switchable, string here) : IComponent
{
    public const string VersionField = "rates", Css = "p/CardRates.css";

    public string Currency => card.Currency;

    public void Write(ref Html h)
    {
        h.Use(Css);
        h.Open(Tag.Div); h.Class("cr"u8);
        if (switchable) Switch(ref h);
        foreach (var gap in card.Gaps) new Notice("warn", Gap(gap)).Write(ref h);
        Band(ref h);
        CardPlan[] open = [.. card.Plans.Where(p => p.Open)], done = [.. card.Plans.Where(p => !p.Open)];
        if (open.Length > 0) { if (card.Version == 2) new CardRatesTwo(this, open).Write(ref h); else new CardRatesOne(this, open).Write(ref h); }
        else new Card(null, new EmptyState(Ic.Check, "cards.none.title", "cards.none.text")).Write(ref h);
        if (open.Any(p => p.Older)) { new Muted(new T("cards.older")).Write(ref h); }
        if (done.Length > 0) new FoldCard("cards.done", new RowList([.. done.Select(Done)])) { SubText = h.Plain(done.Length == 1 ? "cards.count_one" : "cards.count").Replace("{n}", CardWords.Number(done.Length), StringComparison.Ordinal) }.Write(ref h);
        h.Close(Tag.Div);
    }

    public static Piece Gap(CardGap gap) => new((ref Html h) => h.T("cards.gap", ("from", ContractWords.Long(h, gap.After)), ("to", ContractWords.Long(h, gap.Before))));

    private void Switch(ref Html h)
    {
        new Form(here, new El(Tag.Div, [.. new[] { "1", "2" }.Select(n => new Button("planned.version", card.Version.ToString() == n ? ButtonKind.Tonal : ButtonKind.Quiet) { Words = [("n", n)], Name = VersionField, Value = n, Size = ButtonSize.Small })]).Class("cluster").Class("end")).Write(ref h);
    }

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

/// <summary>Version 1: a row for each purchase, with a thin bar for what is paid.</summary>
internal sealed class CardRatesOne(CardRates part, CardPlan[] plans) : IComponent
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

/// <summary>Version 2: a card for each purchase, the months that are left written large.</summary>
internal sealed class CardRatesTwo(CardRates part, CardPlan[] plans) : IComponent
{
    public void Write(ref Html h)
    {
        h.Open(Tag.Ul); h.Class("cr-cards"u8);
        foreach (var p in plans)
        {
            h.Open(Tag.Li);
            h.Open(Tag.Span); h.Class("cr-big"u8); h.Open(Tag.B); h.Text(CardWords.Number(p.Left)); h.Close(Tag.B); h.Open(Tag.Span); h.T(p.Left == 1 ? "cards.month_left" : "cards.months_left"); h.Close(Tag.Span); h.Close(Tag.Span);
            h.Open(Tag.B); h.Class("cr-name"u8); CardRates.Name(ref h, p); h.Close(Tag.B);
            h.Open(Tag.Span); h.Class("cr-line"u8); h.Open(Tag.Span); h.T("cards.a_month", "sum", PlanText.Money(h, p.Rate, part.Currency)); h.Close(Tag.Span); h.Open(Tag.B); h.T("cards.left", "sum", CardWords.Left(ref h, p.Rest, p.About, part.Currency)); h.Close(Tag.B); h.Close(Tag.Span);
            h.Open(Tag.Small); h.T("cards.of", ("n", CardWords.Number(p.Paid)), ("of", CardWords.Number(p.Months))); h.Text(" · "); h.T("cards.until", "month", part.Ends(ref h, p)); h.Close(Tag.Small);
            h.Close(Tag.Li);
        }
        h.Close(Tag.Ul);
    }
}
