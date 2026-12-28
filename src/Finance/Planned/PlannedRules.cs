using Finance.Bookings;
using Finance.Expected;

namespace Finance.Planned;

/// <summary>
/// A booking that could be a planned payment. <see cref="Regular"/>: it is linked to a contract and has that contract's amount, so it is probably one of its regular payments. <see cref="SeenAt"/> is when the app first had it.
/// </summary>
public sealed record PlannedCandidate(Guid Id, Guid AccountId, DateOnly Day, decimal Amount, string Currency, string Counterparty, bool Transfer, bool Ignored, bool Regular, DateTimeOffset SeenAt);

/// <summary>What the app found for one planned payment: a booking that is it (<see cref="Sure"/>), or one to ask about.</summary>
public sealed record PlannedFind(PlannedPayment Payment, PlannedCandidate Booking, bool Sure);

/// <summary>
/// The rules of a planned payment (ARCHITECTURE 14.13). Pure: no clock, no database. When it counts and for how long, which booking can be it, and when the app may say so by itself.
/// </summary>
public static class PlannedRules
{
    /// <summary>How long a payment that did not come still counts, and how far from its day a booking can lie.</summary>
    public const int LateDays = 14, NearDays = 14;
    /// <summary>How far an amount that is known only roughly may be off.</summary>
    public const decimal AboutShare = 0.20m;

    /// <summary>The first and the last day the payment can be due: its day, or its whole month.</summary>
    public static (DateOnly From, DateOnly To) Span(PlannedFields f) => f.Day is { } day ? (day, day) : (f.Month!.Value, f.Month!.Value.AddMonths(1).AddDays(-1));

    /// <summary>
    /// The day the payment counts on. Of a month only: money going out on its first day (in the running month today), money coming in on its last. A payment whose time is over is dated its last day: it is late.
    /// </summary>
    public static DateOnly DueOn(PlannedFields f, DateOnly today)
    {
        var (from, to) = Span(f);
        return f.Income || to < today ? to : from < today ? today : from;
    }

    public static bool Late(PlannedFields f, DateOnly today) => Span(f).To < today;

    /// <summary>It was not seen for more than <see cref="LateDays"/> days: it no longer counts, and the person is asked.</summary>
    public static bool Missing(PlannedFields f, DateOnly today) => Span(f).To.AddDays(LateDays) < today;

    /// <summary>The rows of the open payments for the one list of what is coming (14.4). A late one keeps its day and is marked late: every reader counts it as a payment of today.</summary>
    public static IEnumerable<ExpectedItem> Rows(IEnumerable<PlannedPayment> payments, DateOnly today, DateOnly to) =>
        from p in payments
        where p.Open && !Missing(p.Fields, today)
        let f = p.Fields
        let day = DueOn(f, today)
        where day <= to
        select new ExpectedItem(ExpectedGenerator.PlannedSource, p.Id, day, f.Income ? f.Amount : -f.Amount, f.Currency, f.AccountId, f.CategoryId, f.Name, day < today, ContractId: f.ContractId, About: f.About);

    /// <summary>Whether the booking can be the payment: direction, currency, the account when one was named, the amount (to the cent, or within a fifth), and a day near the planned one. A transfer and a booking that does not count never are.</summary>
    public static bool Fits(PlannedFields f, PlannedCandidate b)
    {
        if (b.Transfer || b.Ignored || b.Amount == 0 || b.Amount > 0 != f.Income || b.Currency != f.Currency || f.AccountId is { } account && account != b.AccountId) return false;
        var off = Math.Abs(Math.Abs(b.Amount) - f.Amount);
        if (off > (f.About ? f.Amount * AboutShare : 0)) return false;
        var (from, to) = Span(f);
        return b.Day >= from.AddDays(-NearDays) && b.Day <= to.AddDays(NearDays);
    }

    /// <summary>Words that many names share say nothing about who it is.</summary>
    private static readonly HashSet<string> Common = new(StringComparer.Ordinal)
        { "GMBH", "OHG", "MBH", "INC", "LTD", "LLC", "PLC", "UND", "AND", "DER", "DIE", "DAS", "DEN", "DEM", "VON", "VOM", "FUER", "MIT", "BEI", "THE", "FOR", "EUR", "AUS" };

    private static IEnumerable<string> Words(string text) => Counterparty.ProviderKey(text).Split(' ').Where(w => w.Length >= 3 && !Common.Contains(w) && !w.All(char.IsDigit));

    /// <summary>The counterparty has a whole word in common with the name of the payment, or it is a provider of its contract.</summary>
    public static bool Named(PlannedPayment p, PlannedCandidate b) =>
        Words(p.Fields.Name).Intersect(Words(b.Counterparty), StringComparer.Ordinal).Any() || Counterparty.ProviderKey(b.Counterparty) is var key && p.Keys.Any(k => Counterparty.SameKey(k, key));

    public static string Key(Guid payment, Guid booking) => $"{Prefix}{payment:N}:{booking:N}";
    public const string Prefix = "planned:", LatePrefix = "planned_late:";

    public static string LateKey(PlannedPayment p) => $"{LatePrefix}{p.Id:N}:{Span(p.Fields).To:yyyy-MM-dd}";

    /// <summary>
    /// What was found for the open payments, one booking each. Sure only when it is the one booking that fits, it names the payment, no other payment could claim it, it is no regular payment of a contract and it came after the
    /// payment was planned; everything else is asked. <paramref name="refused"/> are the pairs (<see cref="Key"/>) the person said no to.
    /// </summary>
    public static List<PlannedFind> Find(IEnumerable<PlannedPayment> payments, IReadOnlyCollection<PlannedCandidate> bookings, IReadOnlySet<string> refused)
    {
        var fits = payments.Where(p => p.Open).Select(p => (Payment: p, Of: bookings.Where(b => Fits(p.Fields, b) && !refused.Contains(Key(p.Id, b.Id)))
            .OrderByDescending(b => Named(p, b)).ThenBy(b => Distance(p.Fields, b.Day)).ThenBy(b => b.Day).ThenBy(b => b.Id).ToList())).Where(x => x.Of.Count > 0).ToList();
        var claims = fits.SelectMany(x => x.Of).GroupBy(b => b.Id).ToDictionary(g => g.Key, g => g.Count());
        var found = new List<PlannedFind>();
        var taken = new HashSet<Guid>();
        foreach (var (p, of) in fits)
        {
            var first = of[0];
            var sure = of.Count == 1 && claims[first.Id] == 1 && Named(p, first) && !first.Regular && first.SeenAt >= p.CreatedAt;
            if (of.FirstOrDefault(b => !taken.Contains(b.Id)) is not { } free) continue;
            taken.Add(free.Id);
            found.Add(new(p, free, sure));
        }
        return found;
    }

    private static int Distance(PlannedFields f, DateOnly day)
    {
        var (from, to) = Span(f);
        return day < from ? from.DayNumber - day.DayNumber : day > to ? day.DayNumber - to.DayNumber : 0;
    }

    /// <summary>
    /// The questions and the late payments as hints: "is this the planned payment?" for what the app is not sure of, and "it has not come yet" once it no longer counts. A payment with a question is not called missing as well.
    /// </summary>
    public static IEnumerable<Hints.Hint> Hints(IReadOnlyCollection<PlannedPayment> payments, IReadOnlyCollection<PlannedCandidate> bookings, IReadOnlySet<string> refused, DateOnly today)
    {
        var asked = Find(payments, bookings, refused).ToDictionary(f => f.Payment.Id);
        foreach (var p in payments.Where(p => p.Open).OrderBy(p => Span(p.Fields).To).ThenBy(p => p.Id))
        {
            var args = Finance.Hints.HintRules.Args(("name", p.Fields.Name), ("amount", MoneyJson.Text(p.Fields.Amount)), ("currency", p.Fields.Currency));
            if (asked.TryGetValue(p.Id, out var f))
            {
                args["day"] = f.Booking.Day.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture);
                args["amount"] = MoneyJson.Text(Math.Abs(f.Booking.Amount));
                yield return new(Key(p.Id, f.Booking.Id), Finance.Hints.HintRules.Transfers, "hint.planned", args, "/planned/" + p.Id);
            }
            else if (Missing(p.Fields, today)) yield return new(LateKey(p), Finance.Hints.HintRules.Transfers, "hint.planned_late", args, "/planned/" + p.Id);
        }
    }
}
