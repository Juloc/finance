namespace Finance.Budgets;

/// <summary>What one category spent in one closed month, in one currency: the month's first day and the net spend (refunds taken off), as the store reads it.</summary>
public sealed record CategorySpend(Guid CategoryId, string Name, string Currency, DateOnly Month, decimal Spent);

/// <summary>A budget Budgets offers: the category, the monthly amount (<see cref="BudgetSuggestion"/>) and in how many of the last six closed months the category was spent in.</summary>
public sealed record BudgetOffer(Guid CategoryId, string Name, string Currency, decimal Amount, int Months);

/// <summary>
/// Which categories get a budget proposal (pure). A category qualifies when it had spending in at least four of the last six closed months (the current month is half over and
/// never counts); the amount is the monthly suggestion over those six months (zero months included), so it is the same figure "Vorschlag aus meinen Ausgaben" would give.
/// What the store hands in has left out transfers and bookings linked to a contract (those are fixed costs); categories that a budget already counts and those the person said
/// no to are left out here. The largest amounts first, at most <see cref="Most"/>.
/// </summary>
public static class BudgetProposals
{
    public const int Window = 6, MinMonths = 4, Most = 6;
    /// <summary>A smaller monthly amount is no budget worth keeping ("etwa 2 € im Monat").</summary>
    public const decimal MinAmount = 10m;

    /// <summary>The six closed months before the month of <paramref name="today"/>, oldest first, as their first days.</summary>
    public static DateOnly[] ClosedMonths(DateOnly today)
    {
        var first = new DateOnly(today.Year, today.Month, 1);
        return [.. Enumerable.Range(1, Window).Reverse().Select(n => first.AddMonths(-n))];
    }

    /// <summary>The categories a budget counts: each budget's categories, a ticked "with subcategories" with its whole subtree.</summary>
    public static HashSet<Guid> Covered(IEnumerable<ScopeCategory> scopes, ILookup<Guid, Guid> children) =>
        [.. BudgetStore.Expand(new BudgetScope([.. scopes], [], [], []), children).Categories];

    public static List<BudgetOffer> Pick(IEnumerable<CategorySpend> rows, DateOnly today, IReadOnlySet<Guid> covered, IReadOnlySet<Guid> dismissed)
    {
        var months = ClosedMonths(today);
        var found = new List<BudgetOffer>();
        foreach (var g in rows.Where(r => !covered.Contains(r.CategoryId) && !dismissed.Contains(r.CategoryId)).GroupBy(r => (r.CategoryId, r.Currency)))
        {
            var spends = months.Select(m => Math.Max(0m, g.Where(r => r.Month == m).Sum(r => r.Spent))).ToList();
            var active = spends.Count(s => s > 0m);
            if (active < MinMonths) continue;
            var amount = BudgetSuggestion.Propose(spends, "monthly").Suggested;
            if (amount >= MinAmount) found.Add(new(g.Key.CategoryId, g.First().Name, g.Key.Currency, amount, active));
        }
        return [.. found.OrderByDescending(p => p.Amount).ThenBy(p => p.Name, StringComparer.CurrentCultureIgnoreCase).ThenBy(p => p.CategoryId).Take(Most)];
    }
}
