using Finance.Rates;

namespace Finance.Depot;

/// <summary>One day of the course: the depot (its securities plus the dividends received up to it) beside the index, both in the report currency.</summary>
public sealed record ComparePoint(DateOnly Day, decimal Depot, decimal Index);
/// <param name="Earlier">Flows before <paramref name="From"/>, which had no price of the index: amounts as the investor sees them (negative: paid in).</param>
/// <param name="Floored">The first day a sale was more than the index holding was worth: the holding is 0 from there.</param>
/// <param name="Short">What such sales paid out of the depot and the index could not: the investor has it from the depot only, so it counts for the depot.</param>
public sealed record IndexResult(DateOnly From, decimal Depot, decimal Dividends, decimal Index, decimal PaidIn, IReadOnlyList<DatedCashFlow> Earlier, DateOnly? Floored, decimal Short,
    IReadOnlyList<ComparePoint> Course)
{
    /// <summary>What the person has from the depot: its securities, the dividends, and what sales paid out that the index did not have.</summary>
    public decimal DepotSide => Depot + Dividends + Short;
    public decimal Difference => DepotSide - Index;
    /// <summary>The difference as a fraction of what was paid in; null when nothing was.</summary>
    public decimal? Share => PaidIn > 0m ? Difference / PaidIn : null;
}

/// <summary>The figures, or why there are none: <see cref="Reason"/> is a code, never a figure from half the data.</summary>
public sealed record IndexComparison(IndexResult? Result, string? Reason, string? Currency = null, IReadOnlyList<MissingPieces>? Missing = null);

/// <summary>
/// The same money on the same days in an index fund (ARCHITECTURE 15.4), pure. The flows are the depot's own (<see cref="DepotPerformance"/>): money paid in buys pieces of the fund at its price of that day, money taken out sells
/// pieces for the same amount, and a holding that would fall below zero is 0. <b>A price counts for a day when it is the last one at or before it and at most <see cref="PriceDays"/> days old</b>, converted at the day's rate.
/// The comparison starts at the first flow with such a price; what the depot held the evening before is put into the index that day with its value. Dividends are not invested again: they are added to the depot's side.
/// The course has the days the index has a price on (and the first and the last day), at most <see cref="MaxPoints"/> of them, thinned evenly. Its first point is the same money on both sides.
/// </summary>
public static class IndexCompare
{
    public const int PriceDays = 7;
    /// <summary>The most points of the course: more are not seen on a screen.</summary>
    public const int MaxPoints = 180;
    public const string NoFlows = "compare.no_flows", NoPrice = "compare.no_price", PriceGap = "compare.price_gap", NoRate = "compare.rate", NoFlowValue = "compare.flows", NoDepotValue = "compare.depot_value";

    private sealed record Priced(decimal? Value, string? Reason, string? Currency = null);

    public static IndexComparison Compare(IReadOnlyList<DatedCashFlow> flows, IReadOnlyList<DatedCashFlow> dividends, PriceBook book, Guid index, RateBook rates, string currency,
        Func<DateOnly, decimal?> depotValue, DateOnly today)
    {
        var ordered = flows.Where(f => f.Date <= today).OrderBy(f => f.Date).ToList();
        if (ordered.Count == 0) return new(null, NoFlows);
        PricePoint? Quoted(DateOnly day) => book.At(index, day) is { } p && day.DayNumber - p.Day.DayNumber <= PriceDays ? p : null;
        Priced PriceOn(DateOnly day)
        {
            if (Quoted(day) is not { } p) return new(null, PriceGap);
            var c = rates.Convert(p.Price, p.Currency, currency, day);
            return c.Value is { } v ? new(v.Amount, null) : new(null, NoRate, c.MissingCurrency);
        }

        var first = ordered.FindIndex(f => Quoted(f.Date) is not null);
        if (first < 0) return new(null, NoPrice);
        var start = ordered[first].Date;
        var (earlier, counted) = (ordered.Where(f => f.Date < start).ToList(), ordered.Where(f => f.Date >= start).ToList());
        var opening = 0m;
        if (earlier.Count > 0)
        {
            if (depotValue(start.AddDays(-1)) is not { } held) return new(null, NoDepotValue);
            opening = held;
        }
        var startPrice = PriceOn(start);
        if (startPrice.Value is null) return new(null, startPrice.Reason, startPrice.Currency);

        var candidates = new SortedSet<DateOnly>(book.Days(index, start, today)) { start, today };
        // before the depot can be valued there is no line
        var days = Thin([.. candidates.SkipWhile(day => day < today && depotValue(day) is null)], MaxPoints);

        var (units, paidIn, floored, next, missing) = (opening / startPrice.Value.Value, opening, (DateOnly?)null, 0, 0m);
        var course = new List<ComparePoint>();
        var (depotNow, received, worth) = ((decimal?)null, 0m, 0m);
        foreach (var day in days)
        {
            while (next < counted.Count && counted[next].Date <= day)
            {
                var flow = counted[next++];
                var p = PriceOn(flow.Date);
                if (p.Value is not { } price) return new(null, p.Reason, p.Currency);
                var money = -flow.Amount;
                if (money >= 0m)
                {
                    units += money / price;
                    paidIn += money;
                }
                else
                {
                    var wanted = -money / price;
                    // a rounding of the division is not a shortfall
                    if (wanted > units + 0.000001m) { floored ??= flow.Date; missing += -money - units * price; units = 0m; }
                    else units = Math.Max(0m, units - wanted);
                }
            }
            var quote = PriceOn(day);
            if (quote.Value is not { } now) return new(null, quote.Reason, quote.Currency);
            received = dividends.Where(d => d.Date >= start && d.Date <= day).Sum(d => d.Amount);
            worth = units * now;
            depotNow = depotValue(day);
            // a day the depot cannot be valued on is left out of the line, never guessed
            if (depotNow is { } known) course.Add(new(day, day == start && start < today ? worth : known + received + missing, worth));
        }

        if (depotNow is not { } last) return new(null, NoDepotValue);
        return new(new(start, last, received, worth, paidIn, earlier, floored, missing, course), null);
    }

    /// <summary>At most <paramref name="most"/> of them, evenly spread, in their order, the first and the last always among them.</summary>
    public static List<T> Thin<T>(IReadOnlyList<T> all, int most) => all.Count <= most ? [.. all]
        : [.. Enumerable.Range(0, most).Select(i => all[(int)Math.Round((double)i * (all.Count - 1) / (most - 1), MidpointRounding.AwayFromZero)])];
}
