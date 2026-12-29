using Finance.Rates;

namespace Finance.Depot;

/// <summary>One day of the course: the depot (its securities plus the dividends received up to it) beside the index, both in the report currency.</summary>
public sealed record ComparePoint(DateOnly Day, decimal Depot, decimal Index);
/// <summary>What a year brought on each side (value at its end less value at its start less the money put in, the depot with its dividends); null when a value at one end is unknown.</summary>
public sealed record CompareYear(int Year, decimal? Depot, decimal? Index);

/// <param name="Earlier">Flows before <paramref name="From"/>, which had no price of the index: amounts as the investor sees them (negative: paid in).</param>
/// <param name="Floored">The first day a sale was more than the index holding was worth: the holding is 0 from there.</param>
/// <param name="Short">What such sales paid out of the depot and the index could not: the investor has it from the depot only, so it counts for the depot.</param>
public sealed record IndexResult(DateOnly From, decimal Depot, decimal Dividends, decimal Index, decimal PaidIn, IReadOnlyList<DatedCashFlow> Earlier, DateOnly? Floored, decimal Short,
    IReadOnlyList<ComparePoint> Course, IReadOnlyList<CompareYear> Years)
{
    public decimal Difference => Depot + Dividends + Short - Index;
    /// <summary>The difference as a fraction of what was paid in; null when nothing was.</summary>
    public decimal? Share => PaidIn > 0m ? Difference / PaidIn : null;
}

/// <summary>The figures, or why there are none: <see cref="Reason"/> is a code, never a figure from half the data.</summary>
public sealed record IndexComparison(IndexResult? Result, string? Reason, string? Currency = null, IReadOnlyList<MissingPieces>? Missing = null);

/// <summary>
/// The same money on the same days in an index fund (ARCHITECTURE 15.4), pure. The flows are the depot's own (<see cref="DepotPerformance"/>): money paid in buys pieces of the fund at its price of that day, money taken out sells
/// pieces for the same amount, and a holding that would fall below zero is 0. <b>A price counts for a day when it is the last one at or before it and at most <see cref="PriceDays"/> days old</b>, converted at the day's rate.
/// The comparison starts at the first flow with such a price; what the depot held the evening before is put into the index that day with its value. Dividends are not invested again: they are added to the depot's side.
/// </summary>
public static class IndexCompare
{
    public const int PriceDays = 7;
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

        var days = new SortedSet<DateOnly> { start, today };
        for (var month = new DateOnly(start.Year, start.Month, 1); month <= today; month = month.AddMonths(1))
            if (month.AddMonths(1).AddDays(-1) is var end && end >= start && end < today) days.Add(end);

        var (units, paidIn, netIn, floored, next) = (opening / startPrice.Value.Value, opening, 0m, (DateOnly?)null, 0);
        var course = new List<ComparePoint>();
        // per day of the course: the depot's value without dividends, the index, and the money and dividends up to it
        var at = new Dictionary<DateOnly, (decimal? Depot, decimal Index, decimal DepotIn, decimal IndexIn, decimal Dividends)>();
        var (depotIn, missing) = (0m, 0m);
        foreach (var day in days)
        {
            while (next < counted.Count && counted[next].Date <= day)
            {
                var flow = counted[next++];
                var p = PriceOn(flow.Date);
                if (p.Value is not { } price) return new(null, p.Reason, p.Currency);
                var money = -flow.Amount;
                depotIn += money;
                if (money >= 0m)
                {
                    units += money / price;
                    (paidIn, netIn) = (paidIn + money, netIn + money);
                }
                else
                {
                    var wanted = -money / price;
                    // a rounding of the division is not a shortfall
                    if (wanted > units + 0.000001m) { floored ??= flow.Date; missing += -money - units * price; netIn -= units * price; units = 0m; }
                    else { units = Math.Max(0m, units - wanted); netIn += money; }
                }
            }
            var quote = PriceOn(day);
            if (quote.Value is not { } now) return new(null, quote.Reason, quote.Currency);
            var received = dividends.Where(d => d.Date >= start && d.Date <= day).Sum(d => d.Amount);
            var value = depotValue(day);
            var worth = units * now;
            at[day] = (value, worth, depotIn, netIn, received);
            // a month end the depot cannot be valued on is left out of the line, never guessed
            if (value is { } known) course.Add(new(day, known + received, worth));
        }

        var last = at[today];
        if (last.Depot is not { } depotNow) return new(null, NoDepotValue);
        var years = new List<CompareYear>();
        var before = (Depot: (decimal?)opening, Index: opening, DepotIn: 0m, IndexIn: 0m, Dividends: 0m);
        for (var year = start.Year; year <= today.Year; year++)
        {
            var end = year == today.Year ? today : new DateOnly(year, 12, 31);
            var now = at[end];
            decimal? depot = before.Depot is { } a && now.Depot is { } b ? b - a - (now.DepotIn - before.DepotIn) + (now.Dividends - before.Dividends) : null;
            years.Add(new(year, depot, depot is null ? null : now.Index - before.Index - (now.IndexIn - before.IndexIn)));
            before = (now.Depot, now.Index, now.DepotIn, now.IndexIn, now.Dividends);
        }
        return new(new(start, depotNow, last.Dividends, last.Index, paidIn, earlier, floored, missing, course, years), null);
    }
}
