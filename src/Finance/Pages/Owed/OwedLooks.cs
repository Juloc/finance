using Base.Ui;
using Finance.Owed;

namespace Finance.Pages;

/// <summary>The page: the figures, then the purchases and how the payments and what is open change at the left, the months at the right; one under the other on a narrow window.</summary>
internal sealed class OwedCourse(OwedMoney o) : IComponent
{
    public void Write(ref Html h)
    {
        OwedWords.Tiles(h, o, new Amounts(false), links: false).Write(ref h);
        h.Open(Tag.Div); h.Class("ow-page"u8);
        h.Open(Tag.Div); h.Class("stack"u8);
        Items(ref h, "owed.rates", [.. o.Items.Where(i => i.Plan is not null)]);
        Items(ref h, "owed.later", [.. o.Items.Where(i => i.Plan is null)]);
        Charts(ref h);
        h.Close(Tag.Div);
        Months(ref h);
        h.Close(Tag.Div);
    }

    private void Items(ref Html h, string key, IReadOnlyList<OwedItem> items)
    {
        if (items.Count == 0) return;
        Part(ref h, key);
        StartFrame.Tray(ref h, [.. items.Select(i => (IComponent)new ListRow(OwedWords.Mark(i), new Piece((ref Html w) => w.Text(OwedWords.Name(i))), new Piece((ref Html w) => w.Text(OwedRows.Line(w, o, i))),
            new Piece((ref Html w) => { w.Open(Tag.B); w.Class("ow-end"u8); w.Text(OwedRows.Rest(w, i)); w.Close(Tag.B); }))
            { Href = OwedWords.Link(i), Extra = i.Plan is { } p ? [new Meter(p.Paid, p.Months) { LabelKey = "cards.paid", Bare = true, Cat = OwedWords.Cat }] : [] })]);
        h.Close(Tag.Section);
    }

    private static void Part(ref Html h, string key)
    {
        h.Open(Tag.Section); h.Class("ow-part"u8);
        h.Open(Tag.H2); h.T(key); h.Close(Tag.H2);
    }

    /// <summary>What goes off in each month as bars, and what is open after it as a line that falls.</summary>
    private void Charts(ref Html h)
    {
        if (o.Months.Count < 2) return;
        var (language, currency) = (h.Texts.Language, o.Currency);
        var pays = new Base.Ui.ChartPoint[o.Months.Count];
        var open = new Base.Ui.ChartPoint[o.Months.Count + 1];
        open[0] = new(h.Plain("fmt.today"), [(double)o.Total]);
        for (var i = 0; i < o.Months.Count; i++)
        {
            var (label, title) = (BudgetPieces.ShortMonth(h, o.Months[i].Month), ContractWords.MonthYear(h, o.Months[i].Month));
            pays[i] = new(label, [(double)o.Months[i].Amount], title);
            open[i + 1] = new(label, [(double)o.Months[i].Left], title);
        }
        string Format(double v) => PlanText.Whole(language, (decimal)v, currency);
        h.Open(Tag.Div); h.Class("ow-charts"u8);
        One(ref h, "owed.per_month", new Chart("owed-pays", [ChartSeries.Keyed("owed.per_month") with { Cat = 5 }], pays) { Kind = ChartKind.Bars, Height = 180, Format = Format });
        One(ref h, "owed.open", new Chart("owed-course", [ChartSeries.Keyed("owed.open") with { Cat = OwedWords.Cat }], open) { Kind = ChartKind.Area, Height = 180, Format = Format });
        h.Close(Tag.Div);
    }

    private static void One(ref Html h, string key, Chart chart)
    {
        Part(ref h, key);
        h.Open(Tag.Div); h.Class("card"u8); h.Class("pad"u8); h.Class("ow-chart"u8); chart.Write(ref h); h.Close(Tag.Div);
        h.Close(Tag.Section);
    }

    /// <summary>Every month with what goes off in it and what is open after it; a month in which less goes off than before says why. Its payments fold open.</summary>
    private void Months(ref Html h)
    {
        Part(ref h, "owed.months");
        h.Open(Tag.Div); h.Class("ow-months"u8);
        OwedMonth? before = null;
        foreach (var m in o.Months)
        {
            if (m.Parts.Count > 0) Month(ref h, m, before);
            before = m;
        }
        h.Close(Tag.Div);
        h.Close(Tag.Section);
    }

    private void Month(ref Html h, OwedMonth m, OwedMonth? before)
    {
        h.Open(Tag.Details); h.Class("ow-month"u8);
        h.Open(Tag.Summary);
        h.Open(Tag.Span); h.Open(Tag.B); h.Text(ContractWords.Capital(ContractWords.Month(h, m.Month, o.Today))); h.Close(Tag.B);
        h.Open(Tag.Span); h.Text(h.Plain(m.Left == 0 ? "owed.after_none" : "owed.after").Replace("{amount}", PlanText.Whole(h, m.Left, o.Currency), StringComparison.Ordinal)); h.Close(Tag.Span);
        if (before is not null && m.Amount < before.Amount && OwedRows.Ended(before) is { Length: > 0 } ended)
        {
            h.Open(Tag.Span); h.Class("ow-less"u8); Icon.WriteSmall(ref h, Ic.Check); h.Open(Tag.Span);
            h.Text(h.Plain("owed.less").Replace("{amount}", PlanText.Money(h, before.Amount - m.Amount, o.Currency), StringComparison.Ordinal).Replace("{name}", ended, StringComparison.Ordinal));
            h.Close(Tag.Span); h.Close(Tag.Span);
        }
        h.Close(Tag.Span);
        h.Open(Tag.Strong); h.Text(PlanText.Money(h, m.Amount, o.Currency)); h.Close(Tag.Strong);
        Icon.WriteSmall(ref h, Ic.Down);
        h.Close(Tag.Summary);
        new RowList([.. m.Parts.Select(p => new ListRow(new Avatar(p.Name) { IconName = p.Number == 0 ? Ic.Clock : OwedWords.Icon, Cat = p.Number == 0 ? OwedWords.LaterCat : OwedWords.Cat, Square = true },
            new Piece((ref Html w) => w.Text(p.Number == 0 ? p.Name : CardWords.Merchant(p.Name))), new Piece((ref Html w) => w.Text(ContractWords.Near(w, p.Day, o.Today) + " · " + OwedWords.Rate(w, p.Number, p.Of))),
            new Piece((ref Html w) => w.Text(PlanText.Money(w, p.Amount, p.Currency)))) { Href = p.Number == 0 ? "/bookings/" + p.RefId : "/accounts/" + p.RefId + CardWords.Part })]).Write(ref h);
        h.Close(Tag.Details);
    }
}

internal static class OwedRows
{
    public static string Rest(in Html h, OwedItem i) => PlanText.Whole(h, i.Rest, i.Currency);

    /// <summary>What was paid for the last time in a month.</summary>
    public static string Ended(OwedMonth m) => string.Join(", ", m.Parts.Where(p => p.Number == p.Of).Select(p => p.Number == 0 ? p.Name : CardWords.Merchant(p.Name)).Distinct());

    /// <summary>"85,00 € im Monat, bis März 2027", or when a purchase is due.</summary>
    public static string Line(in Html h, OwedMoney o, OwedItem i) => i.Plan is not { } p
        ? h.Plain("owed.due").Replace("{day}", ContractWords.Near(h, i.Next, o.Today), StringComparison.Ordinal)
        : h.Plain("owed.monthly").Replace("{sum}", PlanText.Money(h, p.Rate, i.Currency), StringComparison.Ordinal).Replace("{month}", ContractWords.MonthYear(h, i.Last), StringComparison.Ordinal);
}
