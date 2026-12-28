using Finance.Bookings;
using Finance.Imports;

namespace Finance.Cards;

/// <summary>A statement as the rules read it: its days, its totals and its rows about instalments.</summary>
public sealed record StatementFacts(DateOnly From, DateOnly To, decimal Before, decimal After, IReadOnlyList<CardRate> Rates, IReadOnlyList<CardPlanStart> Starts);

/// <summary>A purchase on the card, as a plan looks for its own.</summary>
public sealed record CardSale(Guid Id, DateOnly Day, decimal Amount, string Counterparty);

/// <summary>
/// One purchase that is paid in instalments. <see cref="Paid"/> of <see cref="Months"/> are paid on <see cref="LastStatement"/>. <see cref="Total"/> is what it cost, when a statement said so.
/// <see cref="Open"/>: rates are still to come (a plan the newest statement no longer lists was paid off early).
/// </summary>
public sealed record CardPlan(string Merchant, decimal Rate, int Paid, int Months, decimal? Interest, decimal? Total, DateOnly FirstSeen, DateOnly LastStatement, bool Open, Guid? BookingId)
{
    public int Left => Open ? Months - Paid : 0;

    // without interest the rates add up to the price, so the rest is known to the cent
    private decimal? Known => Interest is 0 && Total is { } total && total - Paid * Rate is var rest && rest > 0 && Math.Abs(rest - (Months - Paid) * Rate) <= Rate ? rest : null;

    /// <summary>What is still to be paid.</summary>
    public decimal Rest => Open ? Known ?? (Months - Paid) * Rate : 0;

    /// <summary>The last rate can differ by cents, and nothing says by how many.</summary>
    public bool About => Open && Known is null;

    /// <summary>What the statement <paramref name="ahead"/> months after the last one takes: a rate, the rest with the last one, nothing after it.</summary>
    public decimal Due(int ahead) => ahead < 1 || ahead > Left ? 0 : ahead == Left ? Rest - (Left - 1) * Rate : Rate;

    /// <summary>The month of the last rate.</summary>
    public DateOnly EndsIn => LastStatement.AddMonths(Left);

    /// <summary>It began before the first statement that was read, so nothing says what was bought and when.</summary>
    public bool Older => Total is null;
}

/// <summary>Two statements that do not follow one another: one between them was not read.</summary>
public sealed record CardGap(DateOnly After, DateOnly Before);

/// <summary>
/// The instalment purchases of a card from its statements (ARCHITECTURE 14.15). Pure, and always made from every statement in the order of their days: the order in which they are read makes no difference, and an older one never
/// moves a plan back.
/// </summary>
public static class CardPlans
{
    /// <summary>How many days before it was turned into instalments a purchase can lie.</summary>
    private const int SaleDays = 90;

    private sealed class Track(CardRate first, DateOnly on)
    {
        public string Merchant = first.Merchant, Key = NameKey(first.Merchant);
        public decimal Rate = first.Amount;
        public int Paid = first.Paid;
        public readonly int Months = first.Of, First = first.Paid;
        public decimal? Interest = first.Interest, Total;
        public DateOnly Last = on;
        public readonly DateOnly Seen = on;
        public DateOnly? Bought;
        public Guid? Booking;

        public bool Takes(CardRate r, DateOnly on) => Months == r.Of && r.Paid > Paid && Last < on && SameName(Key, NameKey(r.Merchant))
            && (r.Amount == Rate || r.Paid == r.Of && Math.Abs(r.Amount - Rate) <= Rate);      // the last rate takes the cents that are left

        /// <summary>How far the row is from the one this plan expects on that day.</summary>
        public int Off(CardRate r, DateOnly on) => Math.Abs(r.Paid - Paid - MonthsBetween(Last, on));

        public void Move(CardRate r, DateOnly on)
        {
            (Paid, Last) = (r.Paid, on);
            if (r.Merchant.Length > Merchant.Length) (Merchant, Key) = (r.Merchant, NameKey(r.Merchant));
            Interest = r.Interest ?? Interest;
        }

        public bool Begins(CardPlanStart s) => Total is null && First == 1 && Months == s.Months && SameName(Key, NameKey(s.Merchant))
            && Rate * Months >= s.Amount - Months * 0.01m && Rate * Months <= s.Amount * (s.Interest is 0 ? 1 : 2) + Rate;
    }

    private static int MonthsBetween(DateOnly a, DateOnly b) => (b.Year - a.Year) * 12 + b.Month - a.Month;

    /// <summary>A merchant as it is compared: the bank cuts a name wherever its column ends, so only its beginning counts.</summary>
    private static string NameKey(string merchant)
    {
        var key = Counterparty.Normalise(merchant).Replace(" ", "", StringComparison.Ordinal);
        return key.StartsWith("KLARNA", StringComparison.Ordinal) && key.Length > 10 ? key[6..] : key;
    }

    private static bool SameName(string a, string b) => a == b || Math.Min(a.Length, b.Length) >= 4 && (a.StartsWith(b, StringComparison.Ordinal) || b.StartsWith(a, StringComparison.Ordinal));

    /// <summary>The plans, those with rates to come first, and each group by what ends first.</summary>
    public static List<CardPlan> Of(IEnumerable<StatementFacts> statements, IEnumerable<CardSale> sales)
    {
        var tracks = new List<Track>();
        var ordered = statements.OrderBy(s => s.To).ToList();
        foreach (var s in ordered)
        {
            var moved = new HashSet<Track>();
            // the row that fits a plan best is given to it first, so two purchases at one merchant do not swap places
            var open = s.Rates.ToList();
            while (open.SelectMany(r => tracks.Where(t => !moved.Contains(t) && t.Takes(r, s.To)).Select(t => (Row: r, Track: t))).OrderBy(x => x.Track.Off(x.Row, s.To)).FirstOrDefault() is { Track: { } track } best)
            {
                track.Move(best.Row, s.To);
                moved.Add(track);
                open.RemoveAt(open.FindIndex(r => ReferenceEquals(r, best.Row)));
            }
            foreach (var row in open) tracks.Add(new(row, s.To));
        }
        // the first rate stands in the statement of the purchase or in the one after it
        foreach (var (start, on) in ordered.SelectMany(s => s.Starts.Select(x => (x, s.To))))
            if (tracks.FirstOrDefault(t => t.Seen >= on && MonthsBetween(on, t.Seen) <= 2 && t.Begins(start)) is { } track) (track.Total, track.Bought, track.Interest) = (start.Amount, start.Day, start.Interest ?? track.Interest);
        // a purchase is given to one plan; the nearest day first
        var free = sales.ToList();
        foreach (var t in tracks.Where(t => t.Total is not null))
        {
            var day = t.Bought!.Value;
            if (free.Where(b => b.Amount == -t.Total && b.Day <= day && b.Day >= day.AddDays(-SaleDays) && SameName(t.Key, NameKey(b.Counterparty))).OrderByDescending(b => b.Day).ThenBy(b => b.Id).FirstOrDefault() is not { } sale) continue;
            t.Booking = sale.Id;
            free.Remove(sale);
        }
        var newest = ordered.Count > 0 ? ordered[^1].To : default;
        return [.. tracks.Select(t => new CardPlan(t.Merchant, t.Rate, t.Paid, t.Months, t.Interest, t.Total, t.Seen, t.Last, t.Paid < t.Months && t.Last == newest, t.Booking))
            .OrderByDescending(p => p.Open).ThenBy(p => p.Open ? p.EndsIn.DayNumber : -p.LastStatement.DayNumber).ThenBy(p => p.Merchant, StringComparer.Ordinal).ThenBy(p => p.Months)];
    }

    /// <summary>Where a statement is missing: the total before is not the total the statement before it ends with.</summary>
    public static List<CardGap> Gaps(IEnumerable<(DateOnly From, DateOnly To, decimal Before, decimal After)> statements)
    {
        var ordered = statements.OrderBy(s => s.To).ToList();
        return [.. ordered.Zip(ordered.Skip(1)).Where(p => p.First.After != p.Second.Before).Select(p => new CardGap(p.First.To, p.Second.From))];
    }
}
