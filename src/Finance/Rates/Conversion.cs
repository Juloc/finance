namespace Finance.Rates;

/// <summary>
/// A converted amount: <b>not <see cref="Money"/></b> (ARCHITECTURE 15.2). Money refuses more digits than its currency has; a converted figure has many and is derived, so it
/// is never stored, never an input of an import, added unrounded and rounded once, at the display (<see cref="Rounded"/>).
/// </summary>
public readonly record struct Derived(decimal Amount, string Currency)
{
    public decimal Rounded => decimal.Round(Amount, Money.Digits(Currency), MidpointRounding.AwayFromZero);
}

/// <summary>The rate a conversion used: the currency, its units per euro, the day of the fixing and whether that day is more than <see cref="RateBook.StaleAfterDays"/> before the day asked.</summary>
public sealed record RateFixing(string Currency, decimal Rate, DateOnly Day, bool Stale);

/// <summary>
/// What a conversion answers (ARCHITECTURE 15.2): the figure with the fixings it used, or <b>missing</b> with the currency that has no rate. Nothing else: never a number for a
/// missing rate, never 1:1, never 0.
/// </summary>
public sealed record Conversion(Derived? Value, string? MissingCurrency, IReadOnlyList<RateFixing> Fixings)
{
    public bool IsMissing => Value is null;
    public static Conversion Missing(string currency) => new(null, currency, []);

    /// <summary>The oldest fixing day used; null when nothing was converted.</summary>
    public DateOnly? OldestFixing => Fixings.Count == 0 ? null : Fixings.Min(f => f.Day);
}

/// <summary>
/// The rates of a window of days, read once (ARCHITECTURE 15.2), and the conversion over them. Pure: no clock, no database. <c>Fixing</c> is the newest stored day at or before
/// the day asked, at most <see cref="LookbackDays"/> back (a weekend and a holiday have no fixing); none means missing.
/// </summary>
public sealed class RateBook
{
    public const int LookbackDays = 14, StaleAfterDays = 4;

    public static readonly RateBook Empty = new([]);

    private readonly Dictionary<string, (DateOnly Day, decimal Rate)[]> _byCurrency;

    public RateBook(IEnumerable<(DateOnly Day, string Currency, decimal Rate)> rows) =>
        _byCurrency = rows.GroupBy(r => r.Currency, StringComparer.Ordinal).ToDictionary(g => g.Key, g => g.Select(r => (r.Day, r.Rate)).OrderBy(r => r.Day).ToArray(), StringComparer.Ordinal);

    /// <summary>The fixing of a currency for a day; null for EUR (it needs none) and for a currency with no rate in the lookback.</summary>
    public RateFixing? Fixing(string currency, DateOnly day)
    {
        if (currency == "EUR" || !_byCurrency.TryGetValue(currency, out var rows)) return null;
        // binary search for the newest row at or before the day
        int lo = 0, hi = rows.Length - 1, found = -1;
        while (lo <= hi)
        {
            var mid = (lo + hi) / 2;
            if (rows[mid].Day <= day) { found = mid; lo = mid + 1; } else hi = mid - 1;
        }
        if (found < 0 || day.DayNumber - rows[found].Day.DayNumber > LookbackDays) return null;
        return new(currency, rows[found].Rate, rows[found].Day, day.DayNumber - rows[found].Day.DayNumber > StaleAfterDays);
    }

    /// <summary>
    /// <paramref name="amount"/> of <paramref name="from"/> in <paramref name="target"/> at the rates of <paramref name="day"/>. The same currency is converted with no fixing (nothing was
    /// converted); a cross rate (neither side EUR) is <c>amount / rate(from) × rate(target)</c> with two fixings, and the older day is the one a total reports.
    /// </summary>
    public Conversion Convert(decimal amount, string from, string target, DateOnly day)
    {
        if (from == target) return new(new Derived(amount, target), null, []);
        var used = new List<RateFixing>(2);
        var eur = amount;
        if (from != "EUR")
        {
            if (Fixing(from, day) is not { } f) return Conversion.Missing(from);
            used.Add(f);
            eur = amount / f.Rate;
        }
        if (target != "EUR")
        {
            if (Fixing(target, day) is not { } t) return Conversion.Missing(target);
            used.Add(t);
            eur *= t.Rate;
        }
        return new(new Derived(eur, target), null, used);
    }

    public Conversion Convert(Money money, string target, DateOnly day) => Convert(money.Amount, money.Currency, target, day);
}

/// <summary>
/// A sum in one currency that says whether it is everything (ARCHITECTURE 15.2): <see cref="Amount"/> is the sum of what could be converted, <see cref="Complete"/> whether that
/// is all of it, <see cref="Missing"/> what is left out (a currency, or the label of an unvalued part, and how many). An incomplete total is never the input of a derived number
/// (a change, a percentage): <see cref="Exact"/> is the amount only when it is complete.
/// </summary>
public sealed record Total(decimal Amount, string Currency, bool Complete, IReadOnlyDictionary<string, int> Missing, DateOnly? OldestFixing, bool Stale, IReadOnlyList<RateFixing> Fixings)
{
    public decimal? Exact => Complete ? Amount : null;
    public decimal Rounded => new Derived(Amount, Currency).Rounded;
}

/// <summary>The accumulator of a <see cref="Total"/>: parts are added unrounded, the rounding happens once, at the display.</summary>
public sealed class Sum(string currency)
{
    private decimal _amount;
    private readonly Dictionary<string, int> _missing = new(StringComparer.Ordinal);
    private readonly Dictionary<(string, DateOnly), RateFixing> _fixings = [];
    private int _parts;

    public int Parts => _parts;

    public Sum Add(Conversion c)
    {
        _parts++;
        if (c.Value is not { } v) return Leave(c.MissingCurrency!);
        _amount += v.Amount;
        foreach (var f in c.Fixings) _fixings[(f.Currency, f.Day)] = f;
        return this;
    }

    /// <summary>A part that could not be valued at all (a position with no price): left out and named.</summary>
    public Sum Leave(string what)
    {
        _missing[what] = _missing.GetValueOrDefault(what) + 1;
        return this;
    }

    public Total Total()
    {
        var fixings = _fixings.Values.OrderBy(f => f.Currency, StringComparer.Ordinal).ThenBy(f => f.Day).ToList();
        return new(_amount, currency, _missing.Count == 0, new SortedDictionary<string, int>(_missing, StringComparer.Ordinal), fixings.Count == 0 ? null : fixings.Min(f => f.Day), fixings.Any(f => f.Stale), fixings);
    }

    /// <summary>A point of a series: a day with any part missing is null, a gap, never a smaller total (P1-9, P1-12).</summary>
    public Total? Point() => _missing.Count == 0 ? Total() : null;
}

public sealed record FixingDto(string Currency, string Rate, DateOnly Day, bool Stale);

/// <summary>A <see cref="Total"/> as the browser sees it: the amount rounded once, to the minor unit of its currency, as text; what is left out; the fixings it used (a rate with four significant digits).</summary>
public sealed record TotalDto(string Amount, string Currency, bool Complete, IReadOnlyDictionary<string, int> Missing, DateOnly? OldestFixing, bool Stale, IReadOnlyList<FixingDto> Fixings)
{
    public static TotalDto From(Total t) => new(MoneyJson.Text(t.Rounded), t.Currency, t.Complete, t.Missing, t.OldestFixing, t.Stale,
        [.. t.Fixings.Select(f => new FixingDto(f.Currency, f.Rate.ToString("G4", System.Globalization.CultureInfo.InvariantCulture), f.Day, f.Stale))]);
}
