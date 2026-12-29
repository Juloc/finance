using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Finance.Contracts;
using Finance.Hints;

namespace Finance.Tips;

/// <summary>What a tip says: a contract that costs more than it did, several contracts of one kind, fees paid, or many small payments to one payee. Only the first is a difference; the others are what something costs.</summary>
public enum TipKind { Dearer, Similar, Fees, Small }

/// <summary>A contract as the rules see it: <see cref="Running"/> is an expense that is neither ended, cancelled nor stopped, paid from an account that counts as spending.</summary>
public sealed record TipContract(Guid Id, string Name, Guid? CategoryId, decimal Amount, string Currency, string Cycle, int Interval, bool Running);

/// <summary>One booked payment of a contract, as a positive amount.</summary>
public sealed record TipPayment(Guid ContractId, DateOnly Day, decimal Amount, string Currency);

/// <summary>A category of the person; <see cref="ParentKey"/> is the key of the one above it.</summary>
public sealed record TipCategory(Guid Id, string Key, string Name, Guid? ParentId, string? ParentKey, bool Archived);

/// <summary>
/// One counted row of the spending (transfers, ignored bookings and accounts outside the spending are never here): money out is negative, a refund of it positive. A split booking has one row per line.
/// <see cref="Payee"/> groups the rows of one merchant or counterparty (empty: none).
/// </summary>
public sealed record TipSpend(Guid BookingId, DateOnly Day, decimal Amount, string Currency, Guid? CategoryId, string Payee, string PayeeName, Guid? MerchantId, Guid? ContractId);

/// <summary>One piece of evidence: a payment, a contract, a payee or a month.</summary>
public sealed record TipLine(string Name, decimal Amount, DateOnly? Day = null, int Count = 0, Guid? Contract = null, Guid? Merchant = null, Guid? Booking = null);

/// <summary>
/// One tip. <see cref="Key"/> names the thing with its evidence (what "Passt so" hides), <see cref="PerYear"/> is what it is a year in the report currency: for <see cref="TipKind.Dearer"/> the difference, for <see cref="TipKind.Similar"/>
/// what all cost together (no saving), for <see cref="TipKind.Fees"/> what was paid in the last twelve months, for <see cref="TipKind.Small"/> the rate of the last three months over a year.
/// </summary>
public sealed record Tip(string Key, TipKind Kind, decimal PerYear, string Name, IReadOnlyList<TipLine> Lines)
{
    public Guid[] Contracts { get; init; } = [];
    public Guid[] Categories { get; init; } = [];
    public Guid? Merchant { get; init; }
    public Guid? LastBooking { get; init; }

    /// <summary>Small payments: how many a month and the middle amount of one.</summary>
    public int PerMonth { get; init; }
    public decimal Median { get; init; }

    /// <summary>Small payments: what half as often would be a year.</summary>
    public decimal Half => Math.Round(PerYear / 2m, 2, MidpointRounding.AwayFromZero);

    /// <summary>Dearer: the rhythm the two payments are in.</summary>
    public string Cycle { get; init; } = "";
    public int Interval { get; init; } = 1;
}

/// <summary>The rules of the tips, pure and tested on both sides of each threshold. Where the history is too short there is no tip: nothing is guessed. Only rows and contracts of the report currency are summed.</summary>
public static class TipRules
{
    // dearer: the price now against the one of a year ago
    public const decimal DearerPercent = 5m, DearerPerYear = 12m;
    public const int DearerLookbackMonths = 12, DearerApartMonths = 6;
    /// <summary>A gap between two payments is the contract's rhythm within these parts of one period.</summary>
    public const decimal RhythmLow = 0.75m, RhythmHigh = 1.25m;
    /// <summary>The newest payment still says what the contract costs within this many periods.</summary>
    public const decimal CurrentPeriods = 1.5m;
    /// <summary>A contract paid more often than this needs the old price twice: a first, partial month is no price.</summary>
    public const decimal TwiceBelowDays = 80m;

    public const int SimilarContracts = 2;

    public const decimal FeesAtLeast = 10m;
    public const int FeesPayees = 3;

    public const int SmallMonths = 3, SmallPerMonth = 6;
    public const decimal SmallMedian = 20m;

    public const string FeesKey = "fees";
    private static readonly HashSet<string> SimilarKeys = new(StringComparer.Ordinal) { "subscriptions", "subscriptions.streaming", "subscriptions.software", "housing.internet", "leisure.sports" };
    private static readonly HashSet<string> SimilarParents = new(StringComparer.Ordinal) { "subscriptions", "insurance", "housing.internet" };
    private static readonly HashSet<string> NeverSmall = new(StringComparer.Ordinal) { "food.groceries", "health.pharmacy", "transport.public", "savings" };

    private static string Number(decimal d) => d.ToString("0.####", CultureInfo.InvariantCulture);
    private static string Hash(string text) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(text)))[..16];

    /// <summary>The ids of the category with the key <paramref name="key"/> and everything under it.</summary>
    public static Guid[] Tree(IReadOnlyCollection<TipCategory> categories, IReadOnlySet<string> keys)
    {
        var found = categories.Where(c => keys.Contains(c.Key)).Select(c => c.Id).ToHashSet();
        for (var grew = true; grew;)
        {
            grew = false;
            foreach (var c in categories)
                if (c.ParentId is { } p && found.Contains(p) && found.Add(c.Id)) grew = true;
        }
        return [.. found.Order()];
    }

    public static List<Tip> Dearer(IEnumerable<TipContract> contracts, IEnumerable<TipPayment> payments, string currency, DateOnly today)
    {
        var by = payments.Where(p => p.Day <= today).ToLookup(p => p.ContractId);
        var tips = new List<Tip>();
        foreach (var c in contracts.Where(c => c.Running && c.Currency == currency))
        {
            var paid = by[c.Id].Where(p => p.Currency == c.Currency).OrderByDescending(p => p.Day).ThenByDescending(p => p.Amount).ToList();
            if (paid.Count < 2) continue;
            var period = 365.25m / ContractCycle.PeriodsPerYear(c.Cycle, c.Interval);
            bool Rhythm(int newer, int older) { decimal gap = paid[newer].Day.DayNumber - paid[older].Day.DayNumber; return gap >= period * RhythmLow && gap <= period * RhythmHigh; }
            var latest = paid[0];
            // one higher payment is no price: the one before says the same, or the person's contract does
            if (today.DayNumber - latest.Day.DayNumber > period * CurrentPeriods || latest.Amount != c.Amount && paid[1].Amount != latest.Amount || !Rhythm(0, 1)) continue;
            var at = paid.FindIndex(p => p.Day <= latest.Day.AddMonths(-DearerLookbackMonths));
            if (at < 0) at = paid[^1].Day <= latest.Day.AddMonths(-DearerApartMonths) ? paid.Count - 1 : -1;
            if (at < 1 || !Rhythm(at - 1, at)) continue;
            var then = paid[at];
            if (period < TwiceBelowDays && paid[at - 1].Amount != then.Amount && (at + 1 >= paid.Count || paid[at + 1].Amount != then.Amount)) continue;
            if (latest.Amount < then.Amount * (1m + DearerPercent / 100m)) continue;
            var more = ContractCycle.PerYear(latest.Amount - then.Amount, c.Cycle, c.Interval);
            if (more < DearerPerYear) continue;
            tips.Add(new Tip("dearer:" + c.Id.ToString("N") + ":" + Number(latest.Amount), TipKind.Dearer, more, c.Name, [new("", then.Amount, then.Day), new("", latest.Amount, latest.Day)]) { Contracts = [c.Id], Cycle = c.Cycle, Interval = c.Interval });
        }
        return tips;
    }

    /// <summary>A category the rule of similar contracts looks at: one without a category under it, of a kind where two of them do the same.</summary>
    public static bool SimilarCategory(TipCategory category, IReadOnlyCollection<TipCategory> all) =>
        !category.Archived && !all.Any(c => c.ParentId == category.Id && !c.Archived)
        && (SimilarKeys.Contains(category.Key) || category.ParentKey is { } parent && SimilarParents.Contains(parent));

    public static List<Tip> Similar(IEnumerable<TipContract> contracts, IReadOnlyCollection<TipCategory> categories, string currency)
    {
        var tips = new List<Tip>();
        var running = contracts.Where(c => c.Running && c.Currency == currency && c.CategoryId is not null).ToLookup(c => c.CategoryId!.Value);
        foreach (var category in categories.Where(c => SimilarCategory(c, categories)))
        {
            var group = running[category.Id].OrderByDescending(c => c.Amount * ContractCycle.PeriodsPerYear(c.Cycle, c.Interval)).ThenBy(c => c.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
            if (group.Count < SimilarContracts) continue;
            var total = Math.Round(group.Sum(c => c.Amount * ContractCycle.PeriodsPerYear(c.Cycle, c.Interval)), 2, MidpointRounding.AwayFromZero);
            var evidence = string.Join(',', group.Select(c => c.Id.ToString("N")).Order(StringComparer.Ordinal)) + "|" + Number(total);
            tips.Add(new Tip("similar:" + category.Id.ToString("N") + ":" + Hash(evidence), TipKind.Similar, total, category.Name,
                [.. group.Select(c => new TipLine(c.Name, ContractCycle.PerYear(c.Amount, c.Cycle, c.Interval), Contract: c.Id))]) { Contracts = [.. group.Select(c => c.Id)], Categories = [category.Id] });
        }
        return tips;
    }

    /// <summary>The first day of the twelve months the fees are counted over.</summary>
    public static DateOnly FeesFrom(DateOnly today) => today.AddMonths(-12).AddDays(1);

    /// <summary>What was paid in the category of fees (and the ones under it) in the last twelve months, refunds taken off.</summary>
    public static Tip? Fees(IEnumerable<TipSpend> rows, IReadOnlyCollection<TipCategory> categories, string currency, DateOnly today)
    {
        var tree = Tree(categories, new HashSet<string>(StringComparer.Ordinal) { "fees" });
        var wanted = tree.ToHashSet();
        var from = FeesFrom(today);
        var mine = rows.Where(r => r.Currency == currency && r.Day >= from && r.Day <= today && r.CategoryId is { } id && wanted.Contains(id)).ToList();
        var total = -mine.Sum(r => r.Amount);
        if (total < FeesAtLeast) return null;
        var payees = mine.GroupBy(r => r.Payee).Select(g => new TipLine(g.OrderByDescending(r => r.Day).First().PayeeName, -g.Sum(r => r.Amount), null,
                g.Where(r => r.Amount < 0).Select(r => r.BookingId).Distinct().Count(), Merchant: g.First().MerchantId, Booking: g.OrderByDescending(r => r.Day).ThenByDescending(r => r.BookingId).First().BookingId))
            .Where(l => l.Amount > 0).OrderByDescending(l => l.Amount).ThenBy(l => l.Name, StringComparer.CurrentCultureIgnoreCase).Take(FeesPayees).ToList();
        return new Tip(FeesKey + ":" + currency, TipKind.Fees, total, "", payees) { Categories = tree };
    }

    /// <summary>The last full months before <paramref name="today"/> the small payments are counted over.</summary>
    public static (DateOnly From, DateOnly To) SmallWindow(DateOnly today)
    {
        var month = new DateOnly(today.Year, today.Month, 1);
        return (month.AddMonths(-SmallMonths), month.AddDays(-1));
    }

    /// <summary>A payee without a contract paid often and little. <paramref name="firstDay"/> is the person's first booked day: a history that does not cover the months says nothing.</summary>
    public static List<Tip> Small(IEnumerable<TipSpend> rows, IReadOnlyCollection<TipCategory> categories, string currency, DateOnly today, DateOnly? firstDay)
    {
        var (from, to) = SmallWindow(today);
        if (firstDay is not { } first || first > from) return [];
        var never = Tree(categories, NeverSmall).ToHashSet();
        var tips = new List<Tip>();
        foreach (var payee in rows.Where(r => r.Currency == currency && r.Day >= from && r.Day <= to && r.Payee.Length > 0).GroupBy(r => r.Payee))
        {
            if (payee.Any(r => r.ContractId is not null || r.CategoryId is { } id && never.Contains(id))) continue;
            // a split booking is one payment: its lines together
            var payments = payee.Where(r => r.Amount < 0).GroupBy(r => r.BookingId).Select(g => (Id: g.Key, g.First().Day, Amount: -g.Sum(r => r.Amount))).ToList();
            var months = payments.GroupBy(p => new DateOnly(p.Day.Year, p.Day.Month, 1)).OrderBy(g => g.Key).ToList();
            if (months.Count < SmallMonths || payments.Count < SmallMonths * SmallPerMonth) continue;
            var median = HintRules.Median([.. payments.Select(p => p.Amount)]);
            if (median > SmallMedian) continue;
            var spent = -payee.Sum(r => r.Amount);
            if (spent <= 0) continue;
            var last = payee.Where(r => r.Amount < 0).OrderByDescending(r => r.Day).ThenByDescending(r => r.BookingId).First();
            tips.Add(new Tip("small:" + Hash(payee.Key), TipKind.Small, Math.Round(spent * 12m / SmallMonths, 2, MidpointRounding.AwayFromZero), last.PayeeName,
                [.. months.Select(m => new TipLine("", m.Sum(p => p.Amount), m.Key, m.Count()))])
            { Merchant = last.MerchantId, LastBooking = last.BookingId, PerMonth = (int)Math.Round((decimal)payments.Count / SmallMonths, MidpointRounding.AwayFromZero), Median = median });
        }
        return tips;
    }

    public static List<Tip> Sorted(IEnumerable<Tip> tips) => [.. tips.OrderByDescending(t => t.PerYear).ThenBy(t => t.Key, StringComparer.Ordinal)];
}
