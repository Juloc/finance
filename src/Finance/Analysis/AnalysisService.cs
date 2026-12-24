using Finance.Accounts;
using Base.Web.Settings;
using Finance.Categories;
using Finance.Loans;
using Finance.Rates;

namespace Finance.Analysis;

public sealed record AnalysisQuery(string Period, DateOnly? At, DateOnly? From, DateOnly? To, Guid[]? Accounts, Guid? CollectionId, bool Compare, string? Currency);
public sealed record PeriodDto(string Kind, DateOnly From, DateOnly To, DateOnly Through, bool Partial);
public sealed record IncompleteDto(IReadOnlyList<string> Missing);

/// <summary>
/// The analysis in one answer (ARCHITECTURE 16.1): the page shows all of it at once and each part is a small query over the same cells. Nothing is stored and nothing is refreshed: a booking that arrives or a category that
/// is corrected is in the next answer. <see cref="ByMonth"/> holds the buckets of the period (a month, or a day when the period is shorter than about two months, see <see cref="BucketUnit"/>).
/// </summary>
public sealed record AnalysisAnswer(PeriodDto Period, PeriodDto? PreviousPeriod, string Currency, FigureDto Figures, FigureDto? Previous, ChangeDto? Change, string BucketUnit, IReadOnlyList<BucketDto> ByMonth,
    IReadOnlyList<CategoryNode> Categories, IReadOnlyList<MerchantNode> Merchants, long PendingNotCounted, IncompleteDto Incomplete);

/// <summary>The figures of a period without its tables: what the start page needs (two reads of the cells, none of the categories, merchants or pending rows).</summary>
public sealed record PeriodFigures(PeriodDto Period, FigureDto Figures, FigureDto? Previous, ChangeDto? Change, IncompleteDto Incomplete);

public sealed partial class AnalysisService(AnalysisStore store, CategoryStore categories, RateStore rates, ReportCurrency report, LoanStore loans, SettingsStore settings, TimeProvider time)
{
    /// <summary>The splits of the person's loan payments when their switch "Kreditraten aufteilen" is on (the default), else null: the sums then count a payment whole (ARCHITECTURE 15.12).</summary>
    public async Task<LoanSplitBook?> LoanSplitsAsync(Guid userId, CancellationToken ct) =>
        await LoanSettings.OnAsync(settings, userId, ct) && await loans.SplitBookAsync(userId, ct) is { Any: true } book ? book : null;

    public const int DayBucketsUpTo = 62;

    public static DateOnly Today(TimeProvider time) => DateOnly.FromDateTime(time.GetLocalNow().DateTime);

    /// <summary>The ids of the category tree <c>savings</c> (by key, never by name): set aside, not spent.</summary>
    public static HashSet<Guid> SavingsTree(IReadOnlyList<Category> all)
    {
        var tree = new HashSet<Guid>(all.Where(c => c.Key == "savings").Select(c => c.Id));
        for (var grown = true; grown;)
        {
            grown = false;
            foreach (var c in all) if (c.ParentId is { } p && tree.Contains(p) && tree.Add(c.Id)) grown = true;
        }
        return tree;
    }

    /// <summary>The range a query asks for, or null when it cannot be (a pay cycle without an income contract, a custom range that ends before it begins).</summary>
    public async Task<PeriodRange?> ResolveAsync(Guid userId, AnalysisQuery q, CancellationToken ct) =>
        Periods.Resolve(q.Period, q.At, Today(time), q.From, q.To, q.Period == "pay_cycle" ? await store.PayDayAsync(userId, ct) : null, q.Period == "all" ? await store.FirstDayAsync(userId, ct) : null);

    /// <summary>The file of the period a query asks for, with its first and last day and how many rows it holds; null when the period cannot be.</summary>
    public async Task<(byte[] Bytes, PeriodRange Range, int Rows)?> ExportAsync(Guid userId, AnalysisQuery q, CancellationToken ct)
    {
        if (await ResolveAsync(userId, q, ct) is not { } range) return null;
        var all = await categories.ListAsync(userId, ct);
        var rows = await store.RowsAsync(userId, range.From, range.Through, new AnalysisFilter(q.Accounts, q.CollectionId), ct);
        return (AnalysisExport.Csv(rows, all.ToDictionary(c => c.Id, c => c.Name), SavingsTree(all)), range, rows.Count);
    }

    public async Task<AnalysisAnswer?> AnalyzeAsync(Guid userId, AnalysisQuery q, CancellationToken ct)
    {
        if (await ResolveAsync(userId, q, ct) is not { } range) return null;
        var currency = await report.ResolveAsync(userId, q.Currency, ct);
        var all = await categories.ListAsync(userId, ct);
        var savings = SavingsTree(all);
        var filter = new AnalysisFilter(q.Accounts, q.CollectionId);
        var unit = range.Days <= DayBucketsUpTo ? AnalysisStore.ByBucketDay : AnalysisStore.ByBucketMonth;
        var savingsIds = savings.ToArray();
        var split = await LoanSplitsAsync(userId, ct);

        var (buckets, byCategory, byMerchant) = await store.CellsAllAsync(userId, unit, range.From, range.Through, filter, currency, savingsIds, ct, split);
        List<Cell>? before = q.Compare && range.PreviousFrom is { } pf && range.PreviousThrough is { } pt ? await store.CellsAsync(userId, unit, pf, pt, filter, currency, savingsIds, ct, split) : null;
        var pending = await store.PendingAsync(userId, range.From, range.Through, filter, ct);

        var currencies = buckets.Concat(byCategory).Concat(before ?? []).Select(c => c.Currency).Append(currency);
        var book = await rates.LoadAsync(currencies, range.PreviousFrom ?? range.From, range.Through, ct);
        var now = AnalysisMath.Totals(buckets, book, currency, range.Through);
        var previous = before is null ? null : AnalysisMath.Totals(before, book, currency, range.PreviousThrough!.Value);
        var missing = now.Income.Missing.Keys.Concat(now.Spending.Missing.Keys).Concat(now.SetAside.Missing.Keys).Distinct().Order(StringComparer.Ordinal).ToList();
        return new(new(range.Kind, range.From, range.To, range.Through, range.Partial),
            before is null ? null : new(range.Kind, range.PreviousFrom!.Value, range.PreviousThrough!.Value, range.PreviousThrough!.Value, false), currency,
            AnalysisMath.Dto(now), previous is null ? null : AnalysisMath.Dto(previous), previous is null ? null : AnalysisMath.Change(now, previous), unit,
            AnalysisMath.Buckets(buckets, book, currency, range.Through), AnalysisMath.Categories(byCategory, all, savings, book, currency, range.Through, now.Spending),
            AnalysisMath.Merchants(byMerchant, book, currency, range.Through), pending, new(missing));
    }

    /// <summary>The figures of the month that holds today against the same days of the one before (the report currency and the set-aside categories of a caller that has them already; the start page does): the same <see cref="AnalysisMath"/> as <see cref="AnalyzeAsync"/> over the same cells, so the two agree to the cent.</summary>
    public async Task<PeriodFigures> MonthFiguresAsync(Guid userId, CancellationToken ct, string? reportCurrency = null, Guid[]? savingsIds = null)
    {
        var range = Periods.Resolve("month", null, Today(time))!;
        var currency = reportCurrency ?? await report.ResolveAsync(userId, null, ct);
        var savings = savingsIds ?? [.. await categories.SavingsIdsAsync(userId, ct)];
        var filter = new AnalysisFilter(null, null);
        var unit = range.Days <= DayBucketsUpTo ? AnalysisStore.ByBucketDay : AnalysisStore.ByBucketMonth;
        var split = await LoanSplitsAsync(userId, ct);      // the same split as the analysis: "out" counts the interest, the principal is saved (ARCHITECTURE 15.12)
        var now = await store.CellsAsync(userId, unit, range.From, range.Through, filter, currency, savings, ct, split);
        var before = await store.CellsAsync(userId, unit, range.PreviousFrom!.Value, range.PreviousThrough!.Value, filter, currency, savings, ct, split);
        var book = await rates.LoadAsync(now.Concat(before).Select(c => c.Currency).Append(currency), range.PreviousFrom!.Value, range.Through, ct);
        var (a, b) = (AnalysisMath.Totals(now, book, currency, range.Through), AnalysisMath.Totals(before, book, currency, range.PreviousThrough!.Value));
        var missing = a.Income.Missing.Keys.Concat(a.Spending.Missing.Keys).Concat(a.SetAside.Missing.Keys).Distinct().Order(StringComparer.Ordinal).ToList();
        return new(new(range.Kind, range.From, range.To, range.Through, range.Partial), AnalysisMath.Dto(a), AnalysisMath.Dto(b), AnalysisMath.Change(a, b), new(missing));
    }
}
