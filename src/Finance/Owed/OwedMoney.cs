using Finance.Cards;
using Finance.Expected;
using Finance.Rates;
using Finance.Transfers;

namespace Finance.Owed;

/// <summary>
/// One purchase that is still to be paid: in instalments on a card (<see cref="Plan"/> set, <see cref="From"/> the card) or later at once (<see cref="Plan"/> null, <see cref="RefId"/> its booking). <see cref="Next"/> is the day the
/// next money goes off, <see cref="Amount"/> how much. <see cref="About"/>: the rest is known only roughly, or the day is only the usual one.
/// </summary>
public sealed record OwedItem(Guid RefId, string Name, string From, decimal Rest, decimal Amount, string Currency, DateOnly Next, DateOnly Last, bool About, CardPlan? Plan = null);

/// <summary>What goes off in one month for everything that is owed, in the report currency.</summary>
public sealed record OwedMonth(DateOnly Month, decimal Amount)
{
    /// <summary>What it is made of, in the order of the days.</summary>
    public IReadOnlyList<OwedPart> Parts { get; init; } = [];
    /// <summary>What is still to be paid when the month is over, in the report currency.</summary>
    public decimal Left { get; init; }
}

/// <summary>One payment of a month in its own currency; <see cref="Number"/> of <see cref="Of"/>: which instalment it is, 0 for a purchase paid at once.</summary>
public sealed record OwedPart(Guid RefId, string Name, DateOnly Day, decimal Amount, string Currency, int Number, int Of);

/// <summary>
/// "Raten und später bezahlen" (ARCHITECTURE 14.16), pure: what the person has bought and not paid yet, from the instalments of the cards (14.15) and the open purchases of "pay later" (13.2). The sums are in the report currency; an
/// amount without a rate is left out and its currency named in <see cref="Missing"/>. The loans have a page of their own and are not in it. <see cref="Short"/>: the account a debit of these goes off will not hold.
/// </summary>
public sealed record OwedMoney(string Currency, DateOnly Today, decimal Total, IReadOnlyList<OwedItem> Items, IReadOnlyList<OwedMonth> Months, ExpectedItem? NextDebit, ShortAccount? Short, IReadOnlyList<string> Missing)
{
    /// <summary>How many months the picture shows at most.</summary>
    public const int MonthsShown = 12;

    /// <summary>The coming debits of the cards something is paid off with, the next one first.</summary>
    public IReadOnlyList<ExpectedItem> Debits { get; init; } = [];

    public bool About => Items.Any(i => i.About);

    /// <summary>Null when nothing is owed.</summary>
    public static OwedMoney? Of(IReadOnlyList<CardOutlook> cards, IEnumerable<ExpectedItem> debits, IEnumerable<OpenPurchase> purchases, IReadOnlyList<ShortAccount> shorts, RateBook book, string currency, DateOnly today)
    {
        var items = new List<OwedItem>();
        var months = new SortedDictionary<DateOnly, decimal>();
        var parts = new List<OwedPart>();
        var missing = new SortedSet<string>(StringComparer.Ordinal);
        decimal Worth(decimal amount, string from)
        {
            var c = book.Convert(amount, from, currency, today);
            if (c.Value is { } v) return decimal.Round(v.Amount, 2, MidpointRounding.AwayFromZero);
            missing.Add(c.MissingCurrency!);
            return 0;
        }
        void Goes(DateOnly day, decimal amount, string from)
        {
            var month = new DateOnly(day.Year, day.Month, 1);
            months[month] = months.GetValueOrDefault(month) + Worth(amount, from);
        }

        foreach (var c in cards)
            foreach (var p in c.Plans.Where(p => p.Open && p.Left > 0))
            {
                // the debit the statement names holds the rate it lists; the next one is a month later. A statement that is old leaves months behind that have passed: what they took is still in the rest, until a new one says it is paid
                var next = Enumerable.Range(1, p.Left).FirstOrDefault(n => c.DebitOn.AddMonths(n) >= today, p.Left);
                items.Add(new(c.CardId, p.Merchant, c.Name, p.Rest, p.Due(next), c.Currency, c.DebitOn.AddMonths(next), c.DebitOn.AddMonths(p.Left), p.About, p));
                for (var n = next; n <= p.Left; n++)
                {
                    Goes(c.DebitOn.AddMonths(n), p.Due(n), c.Currency);
                    parts.Add(new(c.CardId, p.Merchant, c.DebitOn.AddMonths(n), p.Due(n), c.Currency, p.Paid + n, p.Months));
                }
            }
        foreach (var b in purchases)
        {
            var due = b.DueOn < today ? today : b.DueOn;
            items.Add(new(b.Id, b.Name, "", b.Amount, b.Amount, b.Currency, due, due, true));
            Goes(due, b.Amount, b.Currency);
            parts.Add(new(b.Id, b.Name, due, b.Amount, b.Currency, 0, 0));
        }
        if (items.Count == 0) return null;
        // the months without a debit in between stand as 0, so the picture has no jump
        var (first, last) = (months.Keys.First(), months.Keys.Last());
        var line = new List<OwedMonth>();
        var left = items.Sum(i => Worth(i.Rest, i.Currency));
        for (var m = first; m <= last && line.Count < MonthsShown; m = m.AddMonths(1))
        {
            var amount = months.GetValueOrDefault(m);
            left -= amount;
            line.Add(new(m, amount) { Left = Math.Max(0, left), Parts = [.. parts.Where(p => p.Day.Year == m.Year && p.Day.Month == m.Month).OrderBy(p => p.Day).ThenBy(p => p.Name, StringComparer.CurrentCultureIgnoreCase)] });
        }

        var with = cards.Where(c => c.Plans.Any(p => p.Open)).ToList();
        var debit = debits.Where(d => d.Source == ExpectedGenerator.CardSource && with.Any(c => c.CardId == d.RefId)).OrderBy(d => d.Day).ToList();
        var paying = with.Select(c => c.PaidFrom).OfType<Guid>().ToHashSet();
        return new(currency, today, items.Sum(i => Worth(i.Rest, i.Currency)), [.. items.OrderBy(i => i.Next).ThenBy(i => i.Last).ThenBy(i => i.Name, StringComparer.CurrentCultureIgnoreCase)], line, debit.FirstOrDefault(),
            shorts.FirstOrDefault(s => paying.Contains(s.AccountId)), [.. missing]) { Debits = debit };
    }
}
