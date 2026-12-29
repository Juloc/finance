using Finance.Contracts;
using Finance.Rates;

namespace Finance.Goals;

/// <summary>A savings account and what stands on it per currency (empty: no figure).</summary>
public sealed record ReserveAccount(Guid Id, string Name, IReadOnlyList<(string Currency, decimal Amount)> Balances);

/// <summary>What a savings goal holds.</summary>
public sealed record ReserveGoal(Guid Id, string Name, decimal Target, decimal Saved, string Currency);

/// <summary>A main category (null: none) and what it costs a month, in the report currency.</summary>
public sealed record ReservePart(Guid? Category, decimal PerMonth);

/// <summary>
/// What a month costs in the report currency. <see cref="PerMonth"/> is null when it cannot be said: no closed month yet, or a rate is missing (<see cref="Missing"/>).
/// <see cref="Months"/> is how many closed months the average is over; 0 for the fixed costs.
/// </summary>
public sealed record ReserveNeed(decimal? PerMonth, int Months, IReadOnlyList<ReservePart> Parts, IReadOnlyList<string> Missing)
{
    /// <summary>What of the month pays loans back: no spending on Auswertung, but it falls due all the same, so a month costs it.</summary>
    public decimal Repaid { get; init; }

    public static readonly ReserveNeed NoMonth = new(null, 0, [], []);
}

/// <summary>An account as the sum counts it, in the report currency; <see cref="Amount"/> null: no balance, or no rate.</summary>
public sealed record ReserveShare(Guid Id, string Name, bool Counts, bool HasBalance, decimal? Amount);

/// <summary>
/// The "Notgroschen" (docs/PAGES.md): how many months the savings would last, what is missing to the aim and when it is reached at what is put aside a month. Pure: no clock, no database.
/// Every figure is in the report currency; one that would need a rate that is not there is null, never a part of itself.
/// </summary>
public sealed record Reserve(string Currency, ReserveChoice Choice, IReadOnlyList<ReserveShare> Accounts, decimal? OnAccounts, decimal? InGoals, decimal? Held,
    ReserveNeed Need, decimal? Aim, decimal? Covered, decimal? Missing, decimal? Saving, DateOnly? ReachedIn, IReadOnlyList<string> MissingRates)
{
    public const int ClosedMonths = 6;

    /// <summary>A month further than this is not named.</summary>
    private const int FarthestMonths = 1200;

    /// <summary>The goals with their names, as they are taken off.</summary>
    public IReadOnlyList<(string Name, decimal? Amount)> TakenByGoals { get; init; } = [];

    /// <summary>Every goal that holds something, and whether it is the reserve itself.</summary>
    public IReadOnlyList<(Guid Id, string Name, bool IsReserve)> Goals { get; init; } = [];

    /// <summary>
    /// The closed months the average is over: the last six before today's, and none before the first whole month there are bookings of (a month that began halfway would make the need too small). Null when there is none.
    /// </summary>
    public static (DateOnly From, DateOnly To, int Months)? Window(DateOnly today, DateOnly? firstDay)
    {
        if (firstDay is not { } first) return null;
        var thisMonth = new DateOnly(today.Year, today.Month, 1);
        var from = thisMonth.AddMonths(-ClosedMonths);
        var began = first.Day == 1 ? first : new DateOnly(first.Year, first.Month, 1).AddMonths(1);
        if (began > from) from = began;
        var months = (thisMonth.Year - from.Year) * 12 + thisMonth.Month - from.Month;
        return months <= 0 ? null : (from, thisMonth.AddDays(-1), months);
    }

    /// <summary>The month's need from the spending of the closed months as Auswertung counts it (the total and its main categories, already in the report currency).</summary>
    public static ReserveNeed Spending(string currency, int months, decimal total, IReadOnlyList<(Guid? Category, decimal Total)> categories, IReadOnlyList<string> missing, decimal repaid = 0)
    {
        if (months <= 0) return ReserveNeed.NoMonth;
        if (missing.Count > 0) return new(null, months, [], missing);
        return new(Round((total + repaid) / months, currency), months, [.. categories.Select(c => new ReservePart(c.Category, Round(c.Total / months, currency))).Where(p => p.PerMonth > 0).OrderByDescending(p => p.PerMonth)], []) { Repaid = Round(repaid / months, currency) };
    }

    /// <summary>The month's need from the fixed costs of the contracts (<see cref="ContractFigures.Shares"/>: a monthly amount per category and currency).</summary>
    public static ReserveNeed Contracts(string currency, IReadOnlyList<CategoryShare> shares, RateBook book, DateOnly today)
    {
        var all = new Sum(currency);
        var parts = new List<ReservePart>();
        foreach (var category in shares.GroupBy(s => s.Category))
        {
            var sum = new Sum(currency);
            foreach (var s in category)
            {
                var converted = book.Convert(s.PerMonth, s.Currency, currency, today);
                sum.Add(converted);
                all.Add(converted);
            }
            parts.Add(new(category.Key, sum.Total().Rounded));
        }
        var total = all.Total();
        if (!total.Complete) return new(null, 0, [], [.. total.Missing.Keys]);
        return new(total.Rounded, 0, [.. parts.Where(p => p.PerMonth > 0).OrderByDescending(p => p.PerMonth)], []);
    }

    /// <summary>The largest parts and what is left of the need after them.</summary>
    public static (IReadOnlyList<ReservePart> Largest, decimal Left) Largest(ReserveNeed need, int most)
    {
        List<ReservePart> largest = [.. need.Parts.Take(most)];
        return (largest, Math.Max(0, (need.PerMonth ?? 0) - need.Repaid - largest.Sum(p => p.PerMonth)));
    }

    public static Reserve Of(ReserveChoice choice, string currency, IReadOnlyList<ReserveAccount> accounts, IReadOnlyList<ReserveGoal> goals, ReserveNeed need, IReadOnlyList<SavingsFigures> savings, RateBook book, DateOnly today)
    {
        var missing = new SortedSet<string>(need.Missing, StringComparer.Ordinal);
        decimal? Total(Sum sum)
        {
            var total = sum.Total();
            missing.UnionWith(total.Missing.Keys);
            return total.Complete ? total.Rounded : null;
        }

        var on = new Sum(currency);
        List<ReserveShare> shares = [];
        foreach (var a in accounts)
        {
            var counts = choice.Off is null || !choice.Off.Contains(a.Id);
            var own = new Sum(currency);
            foreach (var (from, amount) in a.Balances)
            {
                var converted = book.Convert(amount, from, currency, today);
                own.Add(converted);
                if (counts) on.Add(converted);
            }
            var sum = own.Total();
            shares.Add(new(a.Id, a.Name, counts, a.Balances.Count > 0, a.Balances.Count > 0 && sum.Complete ? sum.Rounded : null));
        }

        // what a goal holds is spoken for, also when it is reached and not spent yet; a goal that is the reserve itself is what is counted here
        var spoken = new Sum(currency);
        List<(string, decimal?)> taken = [];
        foreach (var g in goals.Where(g => g.Saved > 0 && !choice.IsReserve(g.Id, g.Name)))
        {
            var converted = book.Convert(g.Saved, g.Currency, currency, today);
            spoken.Add(converted);
            decimal? value = converted.Value is { } v ? Round(v.Amount, currency) : null;
            taken.Add((g.Name, value));
        }
        var (onAccounts, inGoals) = (Total(on), Total(spoken));
        decimal? held = onAccounts is { } o && inGoals is { } t ? Math.Max(0, o - t) : null;

        var aim = need.PerMonth * choice.Months;
        decimal? covered = held is { } h && need.PerMonth is > 0 and var month ? Math.Floor(h / month * 10) / 10 : null;
        decimal? lacking = held is { } have && aim is { } want ? Math.Max(0, want - have) : null;

        var put = new Sum(currency);
        foreach (var s in savings.Where(s => s.PerMonth is not null)) put.Add(book.Convert(s.PerMonth!.Value, s.Currency, currency, today));
        decimal? saving = put.Parts == 0 ? null : Total(put);

        DateOnly? reached = null;
        if (lacking is > 0 and var left && saving is > 0 and var rate && Math.Ceiling(left / rate) is var count && count <= FarthestMonths)
            reached = new DateOnly(today.Year, today.Month, 1).AddMonths((int)count);

        return new(currency, choice, shares, onAccounts, inGoals, held, need, aim, covered, lacking, saving, reached, [.. missing]) { TakenByGoals = taken, Goals = [.. goals.Where(g => g.Saved > 0).Select(g => (g.Id, g.Name, choice.IsReserve(g.Id, g.Name)))] };
    }

    private static decimal Round(decimal amount, string currency) => Math.Round(amount, Money.Digits(currency), MidpointRounding.AwayFromZero);
}
