using System.Globalization;
using Finance.Rates;

namespace Finance.Analysis;

/// <summary>What one category of a <see cref="ThingMonths"/> took over its months.</summary>
public sealed record ThingPart(Guid Category, decimal Spending, decimal Income);

/// <summary>
/// The last twelve months of one merchant or one category (with everything under it), this month last, in the report currency: what was paid and what came in, every booking that counts, also a payment into savings and the
/// whole payment of a loan. It is what went to this merchant, not what Auswertung calls spending.
/// </summary>
public sealed record ThingMonths(string Currency, IReadOnlyList<LookMonth> Months, IReadOnlyList<ThingPart> Parts, IReadOnlyList<string> Missing, long Received = 0)
{
    /// <summary>More bookings came in than went out: the page speaks of income. By their number, so one large repayment does not turn a shop into a source of income.</summary>
    public bool Incoming => Received * 2 > Bookings;

    public decimal Of(LookMonth m) => Incoming ? m.Income : m.Spending;

    public decimal ThisMonth => Months.Count == 0 ? 0 : Of(Months[^1]);

    public decimal Year => Months.Sum(Of);

    /// <summary>What went the other way in the twelve months: what a shop paid back, what an income cost.</summary>
    public decimal Other => Months.Sum(m => Incoming ? m.Spending : m.Income);

    public long Bookings => Months.Sum(m => m.N);

    /// <summary>What a whole month took on average: over the months that are over, from the first one with a booking, and how many those are. Null while there is none.</summary>
    public (decimal Amount, int Months)? Average
    {
        get
        {
            var over = Months.Take(Months.Count - 1).SkipWhile(m => m.N == 0).ToList();
            return over.Count == 0 ? null : (Math.Round(over.Sum(Of) / over.Count, Money.Digits(Currency), MidpointRounding.AwayFromZero), over.Count);
        }
    }
}

/// <summary>What a collection was spent on, by category.</summary>
public sealed record CollectionParts(string Currency, IReadOnlyList<ThingPart> Parts, IReadOnlyList<string> Missing);

public sealed partial class AnalysisService
{
    /// <summary>The months of a merchant, or of the categories <paramref name="categories"/> (one and everything under it).</summary>
    public async Task<ThingMonths> ThingAsync(Guid userId, Guid? merchant, Guid[]? categories, CancellationToken ct)
    {
        var today = days.Today;
        var first = new DateOnly(today.Year, today.Month, 1).AddMonths(1 - ChartMonths);
        var currency = await report.ResolveAsync(userId, null, ct);
        var cells = await store.ThingAsync(userId, first, today, merchant, categories, currency, ct);
        var book = await rates.LoadAsync(cells.Select(c => c.Currency).Append(currency), first, today, ct);
        var missing = new SortedSet<string>(StringComparer.Ordinal);
        (decimal Spending, decimal Income) Totals(IEnumerable<ThingCell> of)
        {
            var (spent, income) = (new Sum(currency), new Sum(currency));
            foreach (var c in of)
            {
                if (c.Out != 0) spent.Add(book.Convert(-c.Out, c.Currency, currency, c.RateDay ?? today));
                if (c.In != 0) income.Add(book.Convert(c.In, c.Currency, currency, c.RateDay ?? today));
            }
            var (a, b) = (spent.Total(), income.Total());
            missing.UnionWith(a.Missing.Keys); missing.UnionWith(b.Missing.Keys);
            return (Math.Max(0, a.Amount), b.Amount);
        }
        var months = Enumerable.Range(0, ChartMonths).Select(i =>
        {
            var month = first.AddMonths(i);
            var mine = cells.Where(c => c.Month == month.ToString("yyyy-MM", CultureInfo.InvariantCulture)).ToList();
            var (spent, income) = Totals(mine);
            return new LookMonth(month, income, spent, mine.Sum(c => c.N));
        }).ToList();
        List<ThingPart> parts = [.. cells.Where(c => c.Category is not null).GroupBy(c => c.Category!.Value).Select(g => { var (spent, income) = Totals(g); return new ThingPart(g.Key, spent, income); })];
        return new(currency, months, parts, [.. missing], cells.Sum(c => c.NIn));
    }

    /// <summary>What a collection was spent on over all its time: each category with what it took, in the report currency, and the currencies without a rate. The id is empty for the bookings without a category.</summary>
    public async Task<CollectionParts> CollectionPartsAsync(Guid userId, Guid collection, CancellationToken ct)
    {
        var today = days.Today;
        var currency = await report.ResolveAsync(userId, null, ct);
        var cells = (await store.ThingAsync(userId, new DateOnly(1900, 1, 1), new DateOnly(2999, 12, 31), null, null, currency, ct, collection)).Where(c => c.Out != 0).ToList();
        var rateDays = cells.Select(c => c.RateDay ?? today).Append(today).ToList();
        var book = await rates.LoadAsync(cells.Select(c => c.Currency).Append(currency), rateDays.Min(), rateDays.Max(), ct);
        var missing = new SortedSet<string>(StringComparer.Ordinal);
        List<ThingPart> parts = [.. cells.GroupBy(c => c.Category ?? Guid.Empty).Select(g =>
        {
            var sum = new Sum(currency);
            foreach (var c in g) sum.Add(book.Convert(-c.Out, c.Currency, currency, c.RateDay ?? today));
            var total = sum.Total();
            missing.UnionWith(total.Missing.Keys);
            return new ThingPart(g.Key, total.Amount, 0);
        })];
        return new(currency, parts, [.. missing]);
    }
}
