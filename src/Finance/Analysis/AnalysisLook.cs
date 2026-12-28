using Finance.Categories;
using Finance.Rates;

namespace Finance.Analysis;

/// <summary>A month of the picture: what came in and what went out.</summary>
public sealed record LookMonth(DateOnly Month, decimal Income, decimal Spending, long N);

/// <summary>A merchant inside a category: how often, the last day and the sum of the period, and the sum of the time before.</summary>
public sealed record LookMerchant(Guid? Id, long N, DateOnly LastDay, decimal Total);

/// <summary>One category (a root of the tree) of the period: what it took, its share, what it took before (null without a time before), its merchants, the six months up to the period's end and its subcategories.</summary>
public sealed record LookCategory(Guid? Id, decimal Total, decimal? Share, decimal? Before, IReadOnlyList<LookMerchant> Merchants, IReadOnlyList<decimal> Months, IReadOnlyList<CategoryNode> Children, Guid[] Subtree);

/// <summary>A category that differs clearly from the time before, and why as far as the bookings say it for certain.</summary>
public sealed record LookChange(Guid? Id, decimal Now, decimal Before, LookReason? Reason);

/// <summary>
/// The merchant that makes the most of a change. <see cref="Kind"/>: <see cref="Gone"/> one booking of the time before and nothing at all of this merchant now, <see cref="New"/> nothing at all of it before, else its sum is <see cref="Changed"/>.
/// </summary>
public sealed record LookReason(Guid Merchant, string Kind, decimal Now, decimal Before)
{
    public const string Gone = "gone", New = "new", Changed = "changed";

    /// <summary>
    /// Why a category differs by <paramref name="diff"/>, or null when no single merchant makes more than half of it. <paramref name="mine"/> and <paramref name="theirs"/> are the category's merchants now and before,
    /// <paramref name="seenNow"/> and <paramref name="seenBefore"/> every merchant with a booking anywhere in that time.
    /// </summary>
    public static LookReason? Explain(decimal diff, IReadOnlyList<LookMerchant> mine, IReadOnlyList<LookMerchant> theirs, IReadOnlySet<Guid> seenNow, IReadOnlySet<Guid> seenBefore)
    {
        var most = mine.Concat(theirs).Where(m => m.Id is not null).Select(m => m.Id!.Value).Distinct()
            .Select(id => (Id: id, Now: mine.FirstOrDefault(x => x.Id == id)?.Total ?? 0m, Before: theirs.FirstOrDefault(x => x.Id == id)?.Total ?? 0m))
            .Where(m => Math.Sign(m.Now - m.Before) == Math.Sign(diff)).OrderByDescending(m => Math.Abs(m.Now - m.Before)).FirstOrDefault();
        if (most.Id == Guid.Empty || Math.Abs(most.Now - most.Before) * 2 <= Math.Abs(diff)) return null;
        var kind = !seenNow.Contains(most.Id) && theirs.First(x => x.Id == most.Id).N == 1 ? Gone : !seenBefore.Contains(most.Id) ? New : Changed;
        return new(most.Id, kind, most.Now, most.Before);
    }
}

/// <summary>The page Auswertung: the figures of the period and of the time before (the same sums as <see cref="AnalysisAnswer"/>), twelve months, the categories, what differs and the largest bookings.</summary>
public sealed record AnalysisLookData(PeriodDto Period, PeriodDto? Previous, string Currency, Figures Figures, Figures? Before, IReadOnlyList<LookMonth> Months, DateOnly FirstMonth,
    IReadOnlyList<LookCategory> Categories, IReadOnlyList<MerchantNode> Merchants, IReadOnlyList<LookChange> Changes, IReadOnlyList<LargeRow> Largest, long Pending, IReadOnlyList<string> Missing,
    IReadOnlyList<LookIncome> Income);

public sealed partial class AnalysisService
{
    public const int ChartMonths = 12, CategoryMonths = 6;

    /// <summary>A change is worth a line when it is at least this much in the report currency and a fifth of the larger of the two.</summary>
    private const decimal ClearChange = 20m;

    public async Task<AnalysisLookData?> LookAsync(Guid userId, AnalysisQuery q, IReadOnlyList<Category> all, CancellationToken ct)
    {
        if (await ResolveAsync(userId, q, ct) is not { } range) return null;
        var currency = await report.ResolveAsync(userId, q.Currency, ct);
        var savings = SavingsTree(all);
        var filter = new AnalysisFilter(q.Accounts, q.CollectionId);
        var split = await LoanSplitsAsync(userId, ct);
        var today = Today(time);
        static DateOnly FirstOf(DateOnly d) => new(d.Year, d.Month, 1);

        // the picture ends with the current month as long as the period lies in its twelve months, else with the period's own month
        var endMonth = range.From >= FirstOf(today).AddMonths(1 - ChartMonths) ? FirstOf(today) : FirstOf(range.Through);
        var firstMonth = endMonth.AddMonths(1 - ChartMonths);
        var sixFirst = FirstOf(range.Through).AddMonths(1 - CategoryMonths);
        var from = new[] { firstMonth, sixFirst, range.From, range.PreviousFrom ?? range.From }.Min();
        var chartEnd = endMonth.AddMonths(1).AddDays(-1);
        var to = chartEnd > today ? today : chartEnd;
        if (range.Through > to) to = range.Through;

        (DateOnly, DateOnly)? before = range.PreviousFrom is { } a && range.PreviousThrough is { } b ? (a, b) : null;
        var rows = await store.DetailAsync(userId, from, to, (range.From, range.Through), before, filter, currency, [.. savings], ct, split);
        var pending = await store.PendingAsync(userId, range.From, range.Through, filter, ct);
        var largest = await store.LargestAsync(userId, range.From, range.Through, filter, [.. savings], ct);
        var book = await rates.LoadAsync(rows.Select(r => r.Currency).Append(currency), from, to, ct);

        var nowRows = rows.Where(r => r.Now).ToList();
        var oldRows = before is null ? [] : rows.Where(r => r.Before).ToList();
        var figures = AnalysisMath.Totals(nowRows.Select(r => r.Cell(null)), book, currency, range.Through);
        var previous = before is null || oldRows.Count == 0 ? null : AnalysisMath.Totals(oldRows.Select(r => r.Cell(null)), book, currency, before.Value.Item2);

        var months = new List<LookMonth>(ChartMonths);
        for (var m = firstMonth; m <= endMonth; m = m.AddMonths(1))
        {
            var key = m.ToString("yyyy-MM", System.Globalization.CultureInfo.InvariantCulture);
            var mine = rows.Where(r => r.Month == key).ToList();
            var f = AnalysisMath.Totals(mine.Select(r => r.Cell(null)), book, currency, m.AddMonths(1).AddDays(-1) > today ? today : m.AddMonths(1).AddDays(-1));
            months.Add(new(m, f.Income.Amount, f.Spending.Amount, mine.Sum(r => r.N)));
        }

        List<CategoryNode> Tree(IEnumerable<DetailRow> of, DateOnly through, Total total) =>
            AnalysisMath.Categories([.. of.Select(r => r.Cell(r.Category))], all, savings, book, currency, through, total);

        var tree = Tree(nowRows, range.Through, figures.Spending);
        var oldTree = previous is null ? [] : Tree(oldRows, before!.Value.Item2, previous.Spending);
        var oldTotals = oldTree.ToDictionary(n => n.Id ?? Guid.Empty, n => Num(n.Total));
        var sixTrees = new List<Dictionary<Guid, decimal>>(CategoryMonths);
        for (var m = sixFirst; m <= range.Through; m = m.AddMonths(1))
        {
            var key = m.ToString("yyyy-MM", System.Globalization.CultureInfo.InvariantCulture);
            var mine = rows.Where(r => r.Month == key).ToList();
            var spent = AnalysisMath.Totals(mine.Select(r => r.Cell(null)), book, currency, range.Through).Spending;
            sixTrees.Add(Tree(mine, range.Through, spent).ToDictionary(n => n.Id ?? Guid.Empty, n => Num(n.Total)));
        }

        var byId = all.ToDictionary(c => c.Id);
        Guid Root(string? category)
        {
            if (category is null || !Guid.TryParse(category, out var id) || !byId.ContainsKey(id)) return Guid.Empty;
            while (byId[id].ParentId is { } p && byId.ContainsKey(p)) id = p;
            return id;
        }
        Dictionary<Guid, List<LookMerchant>> Merchants(List<DetailRow> of, DateOnly through) => of.Where(r => r.Spend != 0 && !(r.Category is { } c && Guid.TryParse(c, out var g) && savings.Contains(g)))
            .GroupBy(r => Root(r.Category)).ToDictionary(g => g.Key, g => g.GroupBy(r => r.Merchant).Select(m =>
            {
                var sum = new Sum(currency);
                foreach (var r in m) sum.Add(book.Convert(-r.Spend, r.Currency, currency, r.RateDay ?? through));
                return new LookMerchant(m.Key is null ? null : Guid.Parse(m.Key), m.Sum(r => r.N), m.Max(r => r.LastDay), sum.Total().Amount);
            }).OrderByDescending(m => m.Total).ToList());

        var merchants = Merchants(nowRows, range.Through);
        var oldMerchants = before is null ? [] : Merchants(oldRows, before.Value.Item2);
        var categories = tree.Select(n =>
        {
            var id = n.Id ?? Guid.Empty;
            return new LookCategory(n.Id, Num(n.Total), n.Share is { } s ? Ratio(s) : null, previous is null ? null : oldTotals.GetValueOrDefault(id),
                merchants.GetValueOrDefault(id) ?? [], [.. sixTrees.Select(t => t.GetValueOrDefault(id))], n.Children, Subtree(n));
        }).ToList();

        static HashSet<Guid> Seen(List<DetailRow> of) => [.. of.Where(r => r.Merchant is not null).Select(r => Guid.Parse(r.Merchant!))];
        var (seenNow, seenBefore) = (Seen(nowRows), Seen(oldRows));
        var changes = new List<LookChange>();
        if (previous is { Spending.Complete: true } && figures.Spending.Complete)
            foreach (var id in tree.Concat(oldTree).Select(n => n.Id ?? Guid.Empty).Distinct())
            {
                var (now, was) = (tree.FirstOrDefault(n => (n.Id ?? Guid.Empty) == id) is { } t ? Num(t.Total) : 0m, oldTotals.GetValueOrDefault(id));
                var diff = now - was;
                if (Math.Abs(diff) < ClearChange || Math.Abs(diff) < Math.Max(now, was) / 5) continue;
                changes.Add(new(id == Guid.Empty ? null : id, now, was, LookReason.Explain(diff, merchants.GetValueOrDefault(id) ?? [], oldMerchants.GetValueOrDefault(id) ?? [], seenNow, seenBefore)));
            }

        var missing = figures.Income.Missing.Keys.Concat(figures.Spending.Missing.Keys).Concat(figures.SetAside.Missing.Keys).Distinct().Order(StringComparer.Ordinal).ToList();
        return new(new(range.Kind, range.From, range.To, range.Through, range.Partial),
            before is null ? null : new(range.Kind, range.PreviousFrom!.Value, range.PreviousThrough!.Value, range.PreviousThrough!.Value, false), currency, figures, previous, months, firstMonth,
            categories, AnalysisMath.Merchants([.. nowRows.Select(r => r.Cell(r.Merchant))], book, currency, range.Through), [.. changes.OrderByDescending(c => Math.Abs(c.Now - c.Before)).Take(3)], largest, pending, missing, Sources(nowRows, book, currency, range.Through));
    }

    /// <summary>What came in by the category of the booking, by its merchant when it has none; what has no rate is left out as in the figure.</summary>
    private static List<LookIncome> Sources(List<DetailRow> rows, RateBook book, string currency, DateOnly through) =>
        [.. rows.Where(r => r.Incoming != 0).GroupBy(r => r.Category is not null ? (r.Category, null) : ((string?)null, r.Merchant)).Select(g =>
        {
            var sum = new Sum(currency);
            foreach (var r in g) sum.Add(book.Convert(r.Incoming, r.Currency, currency, r.RateDay ?? through));
            return new LookIncome(g.Key.Item1 is { } c ? Guid.Parse(c) : null, g.Key.Item2 is { } m ? Guid.Parse(m) : null, sum.Total().Amount);
        }).OrderByDescending(i => i.Total)];

    /// <summary>
    /// What each category took this month, up to today, for the page Kategorien: spending (else what came in) of the category and everything under it, in the report currency. One read of the cells for all categories.
    /// </summary>
    public async Task<(string Currency, Dictionary<Guid, (decimal Spent, decimal Income)> Totals)> CategoryMonthAsync(Guid userId, IReadOnlyList<Category> all, CancellationToken ct)
    {
        var today = Today(time);
        var from = new DateOnly(today.Year, today.Month, 1);
        var currency = await report.ResolveAsync(userId, null, ct);
        var cells = await store.CellsAsync(userId, AnalysisStore.ByCategory, from, today, new AnalysisFilter(null, null), currency, [], ct);
        var book = await rates.LoadAsync(cells.Select(c => c.Currency).Append(currency), from, today, ct);
        var byId = all.ToDictionary(c => c.Id);
        var sums = new Dictionary<Guid, (Sum Spent, Sum Income)>();
        foreach (var cell in cells)
        {
            if (cell.Key is null || !Guid.TryParse(cell.Key, out var id)) continue;
            for (Guid? at = id; at is { } step && byId.TryGetValue(step, out var cat); at = cat.ParentId)
            {
                if (!sums.TryGetValue(step, out var sum)) sums[step] = sum = (new Sum(currency), new Sum(currency));
                if (cell.Spend != 0) sum.Spent.Add(book.Convert(-cell.Spend, cell.Currency, currency, cell.RateDay ?? today));
                if (cell.Incoming != 0) sum.Income.Add(book.Convert(cell.Incoming, cell.Currency, currency, cell.RateDay ?? today));
            }
        }
        return (currency, sums.ToDictionary(x => x.Key, x => (Math.Max(0, x.Value.Spent.Total().Amount), x.Value.Income.Total().Amount)));
    }

    private static decimal Num(TotalDto t) => ImportNumber.Parse(t.Amount, ImportNumber.ThreeDigitTail.Decimal);

    private static decimal Ratio(string ratio) => ImportNumber.Parse(ratio, ImportNumber.ThreeDigitTail.Decimal);

    private static Guid[] Subtree(CategoryNode node)
    {
        var ids = new List<Guid>();
        void Walk(CategoryNode n) { if (n.Id is { } id) ids.Add(id); foreach (var c in n.Children) Walk(c); }
        Walk(node);
        return [.. ids];
    }
}
