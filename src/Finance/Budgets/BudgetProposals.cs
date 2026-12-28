namespace Finance.Budgets;

/// <summary>What one category spent in one closed month, in one currency: the month's first day and the net spend (refunds taken off), as the store reads it; <paramref name="Fixed"/> is the part of it that belongs to contracts.</summary>
public sealed record CategorySpend(Guid CategoryId, string Name, string Currency, DateOnly Month, decimal Spent, decimal Fixed = 0m);

/// <summary>A category as the proposals need it: its name, the one above it and the sign it wears.</summary>
public sealed record CategoryNode(Guid Id, string Name, Guid? Parent, BudgetSign? Sign = null);

/// <summary>
/// A budget the app offers: the category, the monthly amount a little below what is usual, what is usual and how much of it contracts take, in how many of the last six closed months something was spent, and each of these
/// months (oldest first). <paramref name="Whole"/>: the category with its subcategories, else only what is booked on it alone. <paramref name="Regular"/>: worth proposing at once (the person did not say no to it).
/// <paramref name="Parts"/>: the same money by subcategory, empty when there are not two of them.
/// </summary>
public sealed record BudgetOffer(Guid CategoryId, string Name, string Currency, decimal Amount, int Months, decimal Usual, decimal Fixed, bool Whole, bool Regular, IReadOnlyList<decimal> Spends, IReadOnlyList<BudgetOffer> Parts)
{
    /// <summary>What names the offer in a form: a category can stand there whole and alone, and in two currencies.</summary>
    public string Key => $"{CategoryId:N}{(Whole ? 'w' : 'a')}{Currency}";

    public BudgetSign Sign { get; init; } = new(null, null);
}

/// <summary>
/// Which budgets are offered (pure): one for every category at the top something was spent on in the last six closed months (the current month is half over and never counts), with its subcategories as parts. Usual is the damped
/// average of <see cref="BudgetSuggestion"/>, what contracts take and the rest each for itself; the amount is a little less (<see cref="BudgetSuggestion.Less"/>). A category only contracts spend on is none: nothing there can be
/// spent less. A category a budget counts already is none either; when that is only a part of a tree, the other parts are offered one by one, so that no money is in two budgets. Regular ones come first, then the largest.
/// </summary>
public static class BudgetProposals
{
    /// <summary>The closed months that are looked at, the months with spending that make a category a regular one, and how many Budgets shows.</summary>
    public const int Window = 6, MinMonths = 4, Most = 3;
    /// <summary>How much less than usual is offered, in percent, and what a person can choose.</summary>
    public const int Less = 10;
    public static readonly int[] Levels = [0, 5, 10, 20];
    /// <summary>A smaller usual amount is no budget worth keeping ("etwa 2 € im Monat").</summary>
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

    public static List<BudgetOffer> All(IReadOnlyList<CategorySpend> rows, IReadOnlyList<CategoryNode> categories, DateOnly today, IReadOnlySet<Guid> covered, IReadOnlySet<Guid> dismissed, int less = Less)
    {
        var months = ClosedMonths(today);
        var children = categories.Where(c => c.Parent is not null).ToLookup(c => c.Parent!.Value);
        List<BudgetOffer> found = [];
        foreach (var money in rows.GroupBy(r => r.Currency))
        {
            var spent = money.ToLookup(r => r.CategoryId);
            foreach (var top in categories.Where(c => c.Parent is null))
            {
                // a budget counts a part of it: the rest is offered part by part
                if (Below(top).Any(c => covered.Contains(c.Id))) found.AddRange(Parts(top));
                else if (Offer(top, true) is { } offer) found.Add(offer with { Parts = Parts(top) is { Count: > 1 } parts ? parts : [] });
            }

            List<BudgetOffer> Parts(CategoryNode top) =>
                [.. children[top.Id].Where(c => !Below(c).Any(b => covered.Contains(b.Id))).Select(c => Offer(c, true)).Append(covered.Contains(top.Id) || !children[top.Id].Any() ? null : Offer(top, false)).OfType<BudgetOffer>()
                    .OrderByDescending(p => p.Usual).ThenBy(p => p.Name, StringComparer.CurrentCultureIgnoreCase)];

            BudgetOffer? Offer(CategoryNode c, bool whole)
            {
                var own = (whole ? Below(c) : [c]).SelectMany(b => spent[b.Id]).ToList();
                var bound = months.Select(m => Math.Max(0m, own.Where(r => r.Month == m).Sum(r => r.Fixed))).ToList();
                var free = months.Select(m => Math.Max(0m, own.Where(r => r.Month == m).Sum(r => r.Spent - r.Fixed))).ToList();
                var active = free.Count(s => s > 0m);
                var open = BudgetSuggestion.Propose(free, "monthly").Average;
                if (active == 0 || open < MinAmount) return null;
                var fixedPart = BudgetSuggestion.Propose(bound, "monthly").Average;
                return new(c.Id, c.Name, money.Key, BudgetSuggestion.Less(open + fixedPart, fixedPart, less), active, open + fixedPart, fixedPart, whole, active >= MinMonths && !dismissed.Contains(c.Id),
                    [.. bound.Zip(free, (a, b) => a + b)], []) { Sign = c.Sign ?? new BudgetSign(null, null) };
            }
        }
        return [.. found.OrderByDescending(p => p.Regular).ThenByDescending(p => p.Usual).ThenBy(p => p.Name, StringComparer.CurrentCultureIgnoreCase).ThenBy(p => p.CategoryId)];

        IEnumerable<CategoryNode> Below(CategoryNode c) => children[c.Id].SelectMany(Below).Prepend(c);
    }

    /// <summary>The few Budgets shows: only regular ones.</summary>
    public static List<BudgetOffer> First(IReadOnlyList<BudgetOffer> all) => [.. all.Where(o => o.Regular).Take(Most)];
}
