using System.Globalization;
using Base.Ui;
using Finance.Owed;

namespace Finance.Pages;

/// <summary>The words, marks and links of "Raten und später bezahlen" on Start and on its page.</summary>
internal static class OwedWords
{
    public const string Css = "p/OwedPage.css", Href = "/owed", Icon = "card";
    public const int Cat = 4, LaterCat = 6;

    /// <summary>What goes off next: the debit of a card, or the first purchase that is due.</summary>
    public static (DateOnly Day, decimal Amount, string Currency)? Next(OwedMoney o)
    {
        var later = o.Items.FirstOrDefault(i => i.Plan is null);
        if (o.NextDebit is { } d && (later is null || d.Day <= later.Next)) return (d.Day, -d.Amount, d.Currency);
        if (later is not null) return (later.Next, later.Amount, later.Currency);
        // instalments of a card whose debit is not known by itself: what they take on the first day
        return o.Items is [var first, ..] ? (first.Next, o.Items.Where(i => i.Next == first.Next && i.Currency == first.Currency).Sum(i => i.Amount), first.Currency) : null;
    }

    /// <summary>"Nächste Abbuchung 3. Januar: 85,00 €".</summary>
    public static string? NextLine(in Html h, OwedMoney o, Amounts amounts) => Next(o) is not { } n ? null
        : h.Plain("owed.next").Replace("{day}", ContractWords.Near(h, n.Day, o.Today), StringComparison.Ordinal).Replace("{amount}", amounts.Money(h, n.Amount, n.Currency).Replace(' ', '\u00a0'), StringComparison.Ordinal);

    public static string Short(in Html h, OwedMoney o, ShortAccount s, Amounts amounts) => h.Plain("owed.short").Replace("{day}", ContractWords.Near(h, s.Day, o.Today), StringComparison.Ordinal)
        .Replace("{amount}", amounts.Money(h, s.Missing, s.Currency), StringComparison.Ordinal).Replace("{name}", s.Name, StringComparison.Ordinal);

    /// <summary>The last month in which something goes off, and how many instalments that is.</summary>
    public static DateOnly Done(OwedMoney o) => o.Items.Max(i => i.Last);

    /// <summary>How much of the instalment plans is paid, in per cent; null without one. A share of the money, plan by plan in its own currency weighed by its rate.</summary>
    public static int? Paid(OwedMoney o)
    {
        var plans = o.Items.Where(i => i.Plan is not null && i.Currency == o.Currency).Select(i => i.Plan!).ToList();
        var all = plans.Sum(p => p.Rate * p.Months);
        return all <= 0 ? null : (int)Math.Clamp(Math.Round(plans.Sum(p => p.Rate * p.Paid) / all * 100, 0, MidpointRounding.AwayFromZero), 0, 100);
    }

    public static string Name(OwedItem i) => i.Plan is null ? i.Name : CardWords.Merchant(i.Name);

    public static Avatar Mark(OwedItem i) => new(Name(i)) { IconName = i.Plan is null ? Ic.Clock : Icon, Cat = i.Plan is null ? LaterCat : Cat, Square = true };

    public static string Link(OwedItem i) => i.Plan is null ? "/bookings/" + i.RefId : "/accounts/" + i.RefId + CardWords.Part;

    /// <summary>"Rate 5 von 12", or that it is paid at once.</summary>
    public static string Rate(in Html h, int number, int of) => number == 0 ? h.Plain("owed.at_once")
        : h.Plain("owed.rate_n").Replace("{n}", number.ToString(CultureInfo.InvariantCulture), StringComparison.Ordinal).Replace("{of}", of.ToString(CultureInfo.InvariantCulture), StringComparison.Ordinal);

    /// <summary>The three figures of it: still open, the next debit, when all is paid.</summary>
    public static FigureTiles Tiles(in Html h, OwedMoney o, Amounts amounts, bool links)
    {
        var next = Next(o);
        var href = links ? Href : null;
        return new FigureTiles(
            new FigureTile(Icon, Cat, h.Plain("owed.open"), amounts.Whole(h, o.Total, o.Currency), FreeWords.Count(h, "owed.items", o.Items.Count), href),
            new FigureTile(Ic.Calendar, 5, h.Plain("owed.next_debit"), next is { } n ? amounts.Money(h, n.Amount, n.Currency) : "–", next is { } d ? ContractWords.Near(h, d.Day, o.Today) : null, href),
            new FigureTile("flag", 2, h.Plain("owed.done"), ContractWords.MonthYear(h, Done(o)), Paid(o) is { } paid ? h.Plain("owed.paid_share").Replace("{n}", paid.ToString(CultureInfo.InvariantCulture), StringComparison.Ordinal) : ContractWords.Near(h, Done(o), o.Today), href));
    }
}

/// <summary>
/// What is bought and not paid yet, on Start, in one of three looks (<see cref="Services.Looks"/>): A the sum with how much of it is paid; B the next payments as rows; C three tiles, open, next debit, done. A narrow card
/// (<paramref name="compact"/>) is one tile in every look. To give up a look, delete its method.
/// </summary>
internal sealed class StartOwed(OwedMoney o, Amounts amounts, char look, bool compact) : IComponent
{
    private const int Rows = 4;

    public void Write(ref Html h)
    {
        h.Use(OwedWords.Css);
        if (compact)
        {
            new FigureTile(OwedWords.Icon, OwedWords.Cat, h.Plain("owed.short_title"), amounts.Whole(h, o.Total, o.Currency), OwedWords.Next(o) is { } n ? h.Plain("owed.next_day").Replace("{day}", ContractWords.Near(h, n.Day, o.Today), StringComparison.Ordinal) : null, OwedWords.Href).Write(ref h);
            return;
        }
        h.Open(Tag.Section); h.Class("ow-start"u8);
        switch (look) { case 'b': List(ref h); break; case 'c': OwedWords.Tiles(h, o, amounts, links: true).Write(ref h); Note(ref h); break; default: Sum(ref h); break; }
        h.Close(Tag.Section);
    }

    private void Sum(ref Html h)
    {
        h.Open(Tag.A); h.Class("card"u8); h.Class("pad"u8); h.Class("ow-link"u8); h.Set(Attr.Href, OwedWords.Href);
        new FigureHead(OwedWords.Icon, OwedWords.Cat, h.Plain("owed.title"), amounts.Whole(h, o.Total, o.Currency), OwedWords.NextLine(h, o, amounts)) { Goes = true }.Write(ref h);
        if (!amounts.Hidden && OwedWords.Paid(o) is { } paid)
            new Meter(paid, 100) { Cat = OwedWords.Cat, LabelKey = "owed.paid", Text = paid.ToString(CultureInfo.InvariantCulture) + " %" }.Write(ref h);
        Note(ref h);
        h.Close(Tag.A);
    }

    private void List(ref Html h)
    {
        StartFrame.Open(ref h, null, "owed.title");
        var rows = new List<IComponent>();
        foreach (var i in o.Items.Take(Rows))
        {
            var number = i.Plan is { } plan ? plan.Months - plan.Left + 1 : 0;
            rows.Add(new ListRow(OwedWords.Mark(i), new Piece((ref Html w) => w.Text(OwedWords.Name(i))),
                new Piece((ref Html w) => w.Text(ContractWords.Near(w, i.Next, o.Today) + " · " + OwedWords.Rate(w, number, i.Plan?.Months ?? 0))), new Piece((ref Html w) => w.Text(amounts.Money(w, i.Amount, i.Currency)))) { Href = OwedWords.Href });
        }
        StartFrame.Tray(ref h, rows);
        Note(ref h);
        StartFrame.More(ref h, OwedWords.Href, "owed.all");
        StartFrame.Close(ref h);
    }

    private void Note(ref Html h)
    {
        if (o.Short is not { } s) return;
        h.Open(Tag.Span); h.Class("ow-note"u8); Icon.WriteSmall(ref h, Ic.Alert); h.Open(Tag.Span); h.Text(OwedWords.Short(h, o, s, amounts)); h.Close(Tag.Span); h.Close(Tag.Span);
    }
}
