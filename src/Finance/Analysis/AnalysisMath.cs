using Finance.Categories;
using Finance.Rates;

namespace Finance.Analysis;

/// <summary>
/// One cell of the analysis (ARCHITECTURE 16.1): what <c>counted_rows</c> holds for one key (a bucket, a category, a merchant), one currency and, for a foreign currency, one day (so each day
/// converts at its own rate). <see cref="Spend"/> is the outgoing net of rows that are not set aside (an expense with the refunds that reduce it: negative while it is spending), <see cref="Saved"/> the same for
/// the category tree <c>savings</c>, <see cref="Incoming"/> the positive rows that are no refund. <see cref="Debt"/> is the principal of loan payments that <see cref="LoanSplitBook"/> took out of <see cref="Spend"/> (15.12): positive, 0 when the split is off.
/// </summary>
public sealed record Cell(string? Key, string Currency, DateOnly? RateDay, decimal Spend, decimal Saved, decimal Incoming, long N, decimal Debt = 0);

/// <summary>Income, spending and what is set aside for a set of cells, each a <see cref="Total"/> that says what it leaves out; <see cref="Rate"/> is null when income is 0 or anything is incomplete.</summary>
/// <see cref="Debt"/> is what loan payments paid the debt down by (null without any, or with the split off): it is already part of <see cref="Saved"/> (income minus spending), shown on its own.
public sealed record Figures(Total Income, Total Spending, Total Saved, Total SetAside, decimal? Rate, Total? Debt = null);

public sealed record FigureDto(TotalDto Income, TotalDto Spending, TotalDto Saved, TotalDto SetAside, string? SavingsRate, TotalDto? Debt = null);
public sealed record ChangeDto(string? Income, string? Spending, string? Saved, string? SetAside, string? SavingsRate);
public sealed record BucketDto(string Bucket, TotalDto Income, TotalDto Spending, long N);
public sealed record CategoryNode(Guid? Id, Guid? Parent, TotalDto Total, string? Share, long N, IReadOnlyList<CategoryNode> Children);
public sealed record MerchantNode(Guid? Id, bool Other, TotalDto Total, long N);

/// <summary>The sums of the analysis, pure: cells and a <see cref="RateBook"/> in, totals out. No clock and no database; a missing rate leaves a part out and names it (15.2), and nothing derived is computed from an incomplete total.</summary>
public static class AnalysisMath
{
    public const int TopMerchants = 10;

    private static Total NonNegative(Total t) => t.Amount < 0 ? t with { Amount = 0 } : t;

    /// <summary>
    /// The figures of the cells. <b>Spending is the unclamped net over all cells, then <c>max(0, …)</c></b>: a refund of December's purchase reduces January's total and is not lost by a clamp per category.
    /// The savings rate is <c>(income − spending) / income</c>: what was set aside and what was simply left over, may be negative and is not capped.
    /// </summary>
    public static Figures Totals(IEnumerable<Cell> cells, RateBook book, string currency, DateOnly through)
    {
        var (income, spending, setAside, debt) = (new Sum(currency), new Sum(currency), new Sum(currency), new Sum(currency));
        var anyDebt = false;
        foreach (var c in cells)
        {
            if (c.Debt != 0) { debt.Add(book.Convert(c.Debt, c.Currency, currency, c.RateDay ?? through)); anyDebt = true; }
            var day = c.RateDay ?? through;
            // a part that is 0 needs no rate: a currency that only spent is not missing from the income
            if (c.Incoming != 0) income.Add(book.Convert(c.Incoming, c.Currency, currency, day));
            if (c.Spend != 0) spending.Add(book.Convert(-c.Spend, c.Currency, currency, day));
            if (c.Saved != 0) setAside.Add(book.Convert(-c.Saved, c.Currency, currency, day));
        }
        var (i, s, a) = (income.Total(), NonNegative(spending.Total()), NonNegative(setAside.Total()));
        var complete = i.Complete && s.Complete;
        var missing = i.Missing.Concat(s.Missing).GroupBy(m => m.Key).ToDictionary(g => g.Key, g => g.Max(m => m.Value));
        var saved = new Total(i.Amount - s.Amount, currency, complete, new SortedDictionary<string, int>(missing, StringComparer.Ordinal), i.OldestFixing, i.Stale || s.Stale, [.. i.Fixings.Concat(s.Fixings)]);
        decimal? rate = complete && a.Complete && i.Amount != 0 ? (i.Amount - s.Amount) / i.Amount : null;
        return new(i, s, saved, a, rate, anyDebt ? debt.Total() : null);
    }

    public static FigureDto Dto(Figures f) => new(TotalDto.From(f.Income), TotalDto.From(f.Spending), TotalDto.From(f.Saved), TotalDto.From(f.SetAside), f.Rate is { } r ? Ratio(r) : null, f.Debt is { } d ? TotalDto.From(d) : null);

    public static string Ratio(decimal r) => MoneyJson.Text(decimal.Round(r, 4, MidpointRounding.AwayFromZero));

    /// <summary>The change from <paramref name="before"/> to <paramref name="now"/>: null when either side is incomplete (a difference of a lower bound is not a change).</summary>
    public static ChangeDto Change(Figures now, Figures before)
    {
        string? Diff(Total a, Total b) => a.Complete && b.Complete ? MoneyJson.Text(new Derived(a.Amount - b.Amount, a.Currency).Rounded) : null;
        return new(Diff(now.Income, before.Income), Diff(now.Spending, before.Spending), Diff(now.Saved, before.Saved), Diff(now.SetAside, before.SetAside),
            now.Rate is { } a && before.Rate is { } b ? Ratio(a - b) : null);
    }

    /// <summary>The buckets of a period (a month, or a day in a short one), each with its income and spending, oldest first.</summary>
    public static List<BucketDto> Buckets(IEnumerable<Cell> cells, RateBook book, string currency, DateOnly through) =>
        [.. cells.GroupBy(c => c.Key ?? "").OrderBy(g => g.Key, StringComparer.Ordinal).Select(g =>
        {
            var f = Totals(g, book, currency, through);
            return new BucketDto(g.Key, TotalDto.From(f.Income), TotalDto.From(f.Spending), g.Sum(c => c.N));
        })];

    /// <summary>
    /// The spending per category as a tree: a root's figure is its own cell plus its subtree's, "Ohne Kategorie" (id null) is a root of its own, an archived category still shows what it holds, and the
    /// tree <c>savings</c> is left out (it is its own figure). A category with more refunds than spending shows 0, never negative, so the roots can add up to a little more than the total.
    /// </summary>
    public static List<CategoryNode> Categories(IReadOnlyList<Cell> cells, IReadOnlyList<Category> categories, ISet<Guid> savings, RateBook book, string currency, DateOnly through, Total totalSpending)
    {
        var byId = categories.ToDictionary(c => c.Id);
        var (sums, counts, own) = (new Dictionary<Guid, Sum>(), new Dictionary<Guid, long>(), new Dictionary<Guid, long>());
        Sum none = new(currency);
        long noneCount = 0;
        foreach (var c in cells)
        {
            if (c.Spend == 0) continue;      // income and set-aside rows are no spending: a category that only received money is not a row
            var conversion = book.Convert(-c.Spend, c.Currency, currency, c.RateDay ?? through);
            if (c.Key is null || !Guid.TryParse(c.Key, out var id) || !byId.ContainsKey(id)) { none.Add(conversion); noneCount += c.N; continue; }
            if (savings.Contains(id)) continue;
            for (Guid? at = id; at is { } step && byId.TryGetValue(step, out var cat); at = cat.ParentId)
            {
                if (!sums.TryGetValue(step, out var sum)) sums[step] = sum = new(currency);
                sum.Add(conversion);
                counts[step] = counts.GetValueOrDefault(step) + c.N;
            }
            own[id] = own.GetValueOrDefault(id) + c.N;
        }
        string? Share(Total t) => t.Complete && totalSpending.Complete && totalSpending.Amount > 0 ? Ratio(t.Amount / totalSpending.Amount) : null;
        CategoryNode Node(Category cat)
        {
            var total = NonNegative(sums[cat.Id].Total());
            var children = categories.Where(k => k.ParentId == cat.Id && counts.GetValueOrDefault(k.Id) > 0).OrderByDescending(k => sums[k.Id].Total().Amount).ThenBy(k => k.Sort).Select(Node).ToList();
            return new(cat.Id, cat.ParentId, TotalDto.From(total), Share(total), counts[cat.Id], children);
        }
        var roots = categories.Where(k => k.ParentId is null && counts.GetValueOrDefault(k.Id) > 0 && !savings.Contains(k.Id)).OrderByDescending(k => sums[k.Id].Total().Amount).ThenBy(k => k.Sort).Select(Node).ToList();
        if (noneCount > 0) roots.Add(new(null, null, TotalDto.From(NonNegative(none.Total())), Share(NonNegative(none.Total())), noneCount, []));
        return roots;
    }

    /// <summary>The ten merchants with the most spending, then "Weitere" (the rest) and "Ohne Händler" (none) last; each figure is a net of its refunds.</summary>
    public static List<MerchantNode> Merchants(IReadOnlyList<Cell> cells, RateBook book, string currency, DateOnly through)
    {
        var groups = cells.Where(c => c.N > 0).GroupBy(c => c.Key).Select(g =>
        {
            var sum = new Sum(currency);
            foreach (var c in g) if (c.Spend != 0) sum.Add(book.Convert(-c.Spend, c.Currency, currency, c.RateDay ?? through));
            return (Key: g.Key, Total: NonNegative(sum.Total()), N: g.Sum(c => c.N), Spent: g.Any(c => c.Spend != 0));
        }).Where(g => g.Spent).ToList();
        var named = groups.Where(g => g.Key is not null).OrderByDescending(g => g.Total.Amount).ThenBy(g => g.Key, StringComparer.Ordinal).ToList();
        var result = named.Take(TopMerchants).Select(g => new MerchantNode(Guid.Parse(g.Key!), false, TotalDto.From(g.Total), g.N)).ToList();
        if (named.Count > TopMerchants)
        {
            var rest = new Sum(currency);
            foreach (var g in named.Skip(TopMerchants)) foreach (var c in cells.Where(c => c.Key == g.Key && c.Spend != 0)) rest.Add(book.Convert(-c.Spend, c.Currency, currency, c.RateDay ?? through));
            result.Add(new(null, true, TotalDto.From(NonNegative(rest.Total())), named.Skip(TopMerchants).Sum(g => g.N)));
        }
        if (groups.FirstOrDefault(g => g.Key is null) is { Spent: true } none) result.Add(new(null, false, TotalDto.From(none.Total), none.N));
        return result;
    }
}
