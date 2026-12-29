namespace Finance.Depot;

public sealed record PriceRow(Guid SecurityId, DateOnly Day, string Source, decimal Price, string Currency);

/// <summary>
/// Which price counts for a day (ARCHITECTURE 15.4): <b>the newest price at or before the day, however old</b>, a later day beating an earlier one and, on the same day, <c>manual</c> beating <c>bank</c>
/// beating <c>market</c>. Only a security with no price yet on that day is unpriced. A price more than 5 days old is stale, and every place that shows a figure made with it says from which day the price is.
/// The one place of this rule: the positions, the net worth and its history, the start page and the tools all ask here.
/// </summary>
public sealed class PriceBook
{
    public const int StaleAfterDays = 5;
    /// <summary>How old a price may be to guess from it how many pieces a booking bought: a guess from an old price would be wrong.</summary>
    public const int GuessDays = 10;
    private static readonly string[] Order = ["manual", "bank", "market"];

    private readonly Dictionary<Guid, PriceRow[]> _by;

    public PriceBook(IEnumerable<PriceRow> rows) =>
        _by = rows.GroupBy(r => r.SecurityId).ToDictionary(g => g.Key, g => g.OrderBy(r => r.Day).ThenByDescending(r => Array.IndexOf(Order, r.Source)).ToArray());

    /// <summary>The currencies a security was ever priced in.</summary>
    public IEnumerable<string> CurrenciesOf(Guid security) => _by.TryGetValue(security, out var rows) ? rows.Select(r => r.Currency).Distinct() : [];

    public IEnumerable<string> Currencies(IEnumerable<Guid> securities) => securities.SelectMany(CurrenciesOf).Distinct();

    /// <summary>The days a security has a price of its own on, from <paramref name="from"/> to <paramref name="to"/>.</summary>
    public IEnumerable<DateOnly> Days(Guid security, DateOnly from, DateOnly to) => _by.TryGetValue(security, out var rows) ? rows.Select(r => r.Day).Where(d => d >= from && d <= to).Distinct() : [];

    public PricePoint? At(Guid security, DateOnly day)
    {
        if (!_by.TryGetValue(security, out var rows)) return null;
        // the rows are ordered by day and, inside a day, the weakest source first: the last row at or before the day is the one that counts
        var best = rows.LastOrDefault(r => r.Day <= day);
        if (best is null) return null;
        return new(best.Price, best.Currency, best.Day, best.Source, day.DayNumber - best.Day.DayNumber > StaleAfterDays);
    }
}

/// <summary>A quote currency in major units (ARCHITECTURE 15.4): pence and cents are divided by 100 and named by their currency; anything that is not three capital letters is refused.</summary>
public static class QuoteCurrency
{
    public static (string Currency, decimal Divisor)? Read(string? raw) => raw switch
    {
        "GBp" or "GBX" => ("GBP", 100m),
        "ZAc" => ("ZAR", 100m),
        { Length: 3 } r when r.All(char.IsAsciiLetterUpper) => (r, 1m),
        _ => null,
    };
}
