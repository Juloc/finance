using System.Globalization;
using Base.Ui;
using Finance.Owed;

namespace Finance.Pages;

/// <summary>A: three figures, under them each purchase as a card with a ring that says which instalment it is at.</summary>
internal sealed class OwedCards(OwedMoney o) : IComponent
{
    public void Write(ref Html h)
    {
        OwedWords.Tiles(h, o, new Amounts(false), links: false).Write(ref h);
        Part(ref h, "owed.rates", [.. o.Items.Where(i => i.Plan is not null)]);
        Part(ref h, "owed.later", [.. o.Items.Where(i => i.Plan is null)]);
    }

    private void Part(ref Html h, string key, IReadOnlyList<OwedItem> items)
    {
        if (items.Count == 0) return;
        h.Open(Tag.Section); h.Class("ow-part"u8);
        h.Open(Tag.H2); h.T(key); h.Close(Tag.H2);
        h.Open(Tag.Div); h.Class("ow-cards"u8);
        foreach (var i in items) One(ref h, i);
        h.Close(Tag.Div);
        h.Close(Tag.Section);
    }

    private void One(ref Html h, OwedItem i)
    {
        h.Open(Tag.A); h.Class("card"u8); h.Class("pad"u8); h.Class("ow-card"u8); h.Set(Attr.Href, OwedWords.Link(i));
        if (i.Plan is { } p) new Ring(p.Paid, p.Months) { State = "ok", Text = p.Paid.ToString(CultureInfo.InvariantCulture) + "/" + p.Months.ToString(CultureInfo.InvariantCulture), LabelKey = "owed.ring" }.Write(ref h);
        else OwedWords.Mark(i).Write(ref h);
        h.Open(Tag.Div); h.Class("fg-words"u8);
        h.Open(Tag.H3); h.Text(OwedWords.Name(i)); h.Close(Tag.H3);
        h.Open(Tag.B); h.Text(OwedRows.Rest(h, i)); h.Close(Tag.B);
        h.Open(Tag.Span); h.Text(OwedRows.Line(h, o, i)); h.Close(Tag.Span);
        h.Close(Tag.Div);
        h.Close(Tag.A);
    }
}

/// <summary>B: how what is open becomes less month by month as a line, beside it every purchase as a row with its bar.</summary>
internal sealed class OwedCourse(OwedMoney o) : IComponent
{
    public void Write(ref Html h)
    {
        var amounts = new Amounts(false);
        var (language, currency) = (h.Texts.Language, o.Currency);
        var points = new Base.Ui.ChartPoint[o.Months.Count + 1];
        points[0] = new(h.Plain("fmt.today"), [(double)o.Total]);
        for (var i = 0; i < o.Months.Count; i++) points[i + 1] = new(BudgetPieces.ShortMonth(h, o.Months[i].Month), [(double)o.Months[i].Left], ContractWords.MonthYear(h, o.Months[i].Month));
        h.Open(Tag.Div); h.Class("ow-page"u8);
        h.Open(Tag.Div); h.Class("ow-stay"u8);
        new Card(null, new Piece((ref Html w) =>
        {
            new FigureHead(OwedWords.Icon, OwedWords.Cat, w.Plain("owed.open"), amounts.Whole(w, o.Total, currency), OwedWords.NextLine(w, o, amounts)).Write(ref w);
            w.Open(Tag.Div); w.Class("ow-chart"u8);
            new Chart("owed-course", [ChartSeries.Keyed("owed.open") with { Cat = OwedWords.Cat }], points) { Kind = ChartKind.Area, Height = 200, Format = v => PlanText.Whole(language, (decimal)v, currency) }.Write(ref w);
            w.Close(Tag.Div);
        })).Write(ref h);
        h.Close(Tag.Div);
        h.Open(Tag.Div); h.Class("stack"u8);
        Part(ref h, "owed.rates", [.. o.Items.Where(i => i.Plan is not null)]);
        Part(ref h, "owed.later", [.. o.Items.Where(i => i.Plan is null)]);
        h.Close(Tag.Div);
        h.Close(Tag.Div);
    }

    private void Part(ref Html h, string key, IReadOnlyList<OwedItem> items)
    {
        if (items.Count == 0) return;
        h.Open(Tag.Section); h.Class("ow-part"u8);
        h.Open(Tag.H2); h.T(key); h.Close(Tag.H2);
        StartFrame.Tray(ref h, [.. items.Select(i => (IComponent)new ListRow(OwedWords.Mark(i), new Piece((ref Html w) => w.Text(OwedWords.Name(i))), new Piece((ref Html w) => w.Text(OwedRows.Line(w, o, i))),
            new Piece((ref Html w) => { w.Open(Tag.B); w.Class("ow-end"u8); w.Text(OwedRows.Rest(w, i)); w.Close(Tag.B); }))
            { Href = OwedWords.Link(i), Extra = i.Plan is { } p ? [new Meter(p.Paid, p.Months) { LabelKey = "cards.paid", Bare = true, Cat = OwedWords.Cat }] : [] })]);
        h.Close(Tag.Section);
    }
}

/// <summary>C: month by month what goes off, and what is still open after it.</summary>
internal sealed class OwedMonths(OwedMoney o) : IComponent
{
    public void Write(ref Html h)
    {
        OwedWords.Tiles(h, o, new Amounts(false), links: false).Write(ref h);
        h.Open(Tag.Div); h.Class("ow-months"u8);
        foreach (var m in o.Months)
        {
            if (m.Parts.Count == 0) continue;
            h.Open(Tag.Details); h.Class("card"u8); h.Class("ow-month"u8);
            h.Open(Tag.Summary);
            h.Open(Tag.Span); h.Open(Tag.B); h.Text(ContractWords.Capital(ContractWords.Month(h, m.Month, o.Today))); h.Close(Tag.B);
            h.Open(Tag.Span); h.Text(h.Plain(m.Left == 0 ? "owed.after_none" : "owed.after").Replace("{amount}", PlanText.Whole(h, m.Left, o.Currency), StringComparison.Ordinal)); h.Close(Tag.Span); h.Close(Tag.Span);
            h.Open(Tag.Strong); h.Text(PlanText.Money(h, m.Amount, o.Currency)); h.Close(Tag.Strong);
            Icon.WriteSmall(ref h, Ic.Down);
            h.Close(Tag.Summary);
            new RowList([.. m.Parts.Select(p => new ListRow(new Avatar(p.Name) { IconName = p.Number == 0 ? Ic.Clock : OwedWords.Icon, Cat = p.Number == 0 ? OwedWords.LaterCat : OwedWords.Cat, Square = true },
                new Piece((ref Html w) => w.Text(p.Number == 0 ? p.Name : CardWords.Merchant(p.Name))), new Piece((ref Html w) => w.Text(ContractWords.Near(w, p.Day, o.Today) + " · " + OwedWords.Rate(w, p.Number, p.Of))),
                new Piece((ref Html w) => w.Text(PlanText.Money(w, p.Amount, p.Currency)))) { Href = p.Number == 0 ? "/bookings/" + p.RefId : "/accounts/" + p.RefId + CardWords.Part })]).Write(ref h);
            h.Close(Tag.Details);
        }
        h.Close(Tag.Div);
    }
}

internal static class OwedRows
{
    public static string Rest(in Html h, OwedItem i) => PlanText.Whole(h, i.Rest, i.Currency);

    /// <summary>"85,00 € im Monat, bis März 2027", or when a purchase is due.</summary>
    public static string Line(in Html h, OwedMoney o, OwedItem i) => i.Plan is not { } p
        ? h.Plain("owed.due").Replace("{day}", ContractWords.Near(h, i.Next, o.Today), StringComparison.Ordinal)
        : h.Plain("owed.monthly").Replace("{sum}", PlanText.Money(h, p.Rate, i.Currency), StringComparison.Ordinal).Replace("{month}", ContractWords.MonthYear(h, i.Last), StringComparison.Ordinal);
}
