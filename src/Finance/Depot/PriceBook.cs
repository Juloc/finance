namespace Finance.Depot;

public sealed record PriceRow(Guid SecurityId, DateOnly Day, string Source, decimal Price, string Currency);

/// <summary>
/// Which price counts for a day (ARCHITECTURE 15.4): the newest price at or before the day <b>within 10 days</b>, a later day beating an earlier one and, on the same day, <c>manual</c> beating <c>bank</c>
/// beating <c>market</c>. Older than that, or none, is unpriced: the position's value is unknown and the net worth says so. A price more than 5 days old is stale and the page says so. A price is never
/// carried forward silently across a long gap.
/// </summary>
public sealed class PriceBook
{
    public const int LookbackDays = 10, StaleAfterDays = 5;
    private static readonly string[] Order = ["manual", "bank", "market"];

    private readonly Dictionary<Guid, PriceRow[]> _by;

    public PriceBook(IEnumerable<PriceRow> rows) =>
        _by = rows.GroupBy(r => r.SecurityId).ToDictionary(g => g.Key, g => g.OrderBy(r => r.Day).ThenByDescending(r => Array.IndexOf(Order, r.Source)).ToArray());

    /// <summary>The currencies a security was ever priced in.</summary>
    public IEnumerable<string> CurrenciesOf(Guid security) => _by.TryGetValue(security, out var rows) ? rows.Select(r => r.Currency).Distinct() : [];

    public IEnumerable<string> Currencies(IEnumerable<Guid> securities) => securities.SelectMany(CurrenciesOf).Distinct();

    public PricePoint? At(Guid security, DateOnly day)
    {
        if (!_by.TryGetValue(security, out var rows)) return null;
        // the rows are ordered by day and, inside a day, the weakest source first: the last row at or before the day is the one that counts
        var best = rows.LastOrDefault(r => r.Day <= day);
        if (best is null || day.DayNumber - best.Day.DayNumber > LookbackDays) return null;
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
