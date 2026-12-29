namespace Finance.Worth;

/// <summary>A part of a booking with its category: a split line, or the booking itself. The amount is without a sign.</summary>
public readonly record struct WorthPart(Guid? Category, decimal Amount);

/// <summary>A booking as the rules read it. <see cref="Amount"/> is signed, <see cref="Refunded"/> is what came back for it (without a sign), <see cref="InSpending"/> says its account counts in spending.</summary>
public sealed record WorthBooking(string Status, decimal Amount, string Currency, DateOnly? Day, bool Contract, bool Transfer, bool Ignored, bool Refund, decimal Refunded, bool InSpending, IReadOnlyList<WorthPart> Parts);

/// <summary>A category as far as the rules need it.</summary>
public readonly record struct WorthCategory(Guid Id, Guid? ParentId, string? Key);

/// <summary>
/// Which of a person's bookings "Hat es sich gelohnt?" asks about, and what such a booking costs. Pure: no clock, no database.
/// Asked: booked money out in the report currency, at least <see cref="Least"/>, of the last <see cref="Days"/> days, not answered; what is a standing obligation or no purchase is never asked (contracts, transfers, ignored, refunds and
/// fully refunded bookings, the categories of <see cref="NeverKeys"/> with everything under them, accounts outside the spending).
/// </summary>
public static class WorthRules
{
    public const decimal Least = 20m;
    public const int Days = 60;
    public const int Most = 30;

    public const string Yes = "yes", So = "so", No = "no";
    public static readonly string[] Ratings = [Yes, So, No];

    /// <summary>The default categories that are never asked about: rent, energy, food for every day, pharmacy, loan payments, savings, cash, fees, taxes, transfers.</summary>
    public static readonly IReadOnlySet<string> NeverKeys = new HashSet<string>(StringComparer.Ordinal)
    {
        "housing.rent", "housing.mortgage", "housing.electricity", "housing.heating", "food.groceries", "health.pharmacy", "debt", "savings", "cash", "fees", "taxes", "transfers",
    };

    /// <summary>The ids of the categories of <see cref="NeverKeys"/> and of all that stand under them.</summary>
    public static HashSet<Guid> Never(IReadOnlyCollection<WorthCategory> all)
    {
        var never = new HashSet<Guid>(all.Where(c => c.Key is { } k && NeverKeys.Contains(k)).Select(c => c.Id));
        for (var grown = true; grown;)
        {
            grown = false;
            foreach (var c in all) if (c.ParentId is { } p && never.Contains(p) && never.Add(c.Id)) grown = true;
        }
        return never;
    }

    /// <summary>The parts that are asked about.</summary>
    private static IEnumerable<WorthPart> Asked(WorthBooking b, IReadOnlySet<Guid> never) => b.Parts.Where(p => p.Category is not { } c || !never.Contains(c));

    /// <summary>
    /// What the booking cost, without a sign: the parts that are asked about, at most what is left after the refunds. A booking that has no such part (answered on its own page) counts whole. Zero or less: nothing is left.
    /// </summary>
    public static decimal Cost(WorthBooking b, IReadOnlySet<Guid> never)
    {
        var asked = Asked(b, never).Sum(p => p.Amount);
        return Math.Min(asked > 0 ? asked : Math.Abs(b.Amount), Math.Abs(b.Amount) - b.Refunded);
    }

    /// <summary>The category the booking is shown under: that of its largest part that is asked about, else of its largest part.</summary>
    public static Guid? Category(WorthBooking b, IReadOnlySet<Guid> never)
    {
        var parts = Asked(b, never).ToList();
        return (parts.Count > 0 ? parts : b.Parts).OrderByDescending(p => p.Amount).Select(p => p.Category).FirstOrDefault();
    }

    /// <summary>Whether a booking that is not answered yet waits for an answer.</summary>
    public static bool Waits(WorthBooking b, IReadOnlySet<Guid> never, string currency, DateOnly today) =>
        b.Status == "booked" && b.Amount < 0 && b.Currency == currency && b.Day is { } day && day <= today && day >= today.AddDays(-Days)
        && !b.Contract && !b.Transfer && !b.Ignored && !b.Refund && b.InSpending
        && Asked(b, never).Any() && Cost(b, never) >= Least;

    /// <summary>Whether an answered booking is in the sums: booked money out that counts in spending and was not wholly given back.</summary>
    public static bool Counts(WorthBooking b, IReadOnlySet<Guid> never) => b.Status == "booked" && b.Amount < 0 && !b.Transfer && !b.Ignored && b.InSpending && Cost(b, never) > 0;
}
