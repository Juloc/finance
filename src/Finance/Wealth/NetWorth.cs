using System.Globalization;
using Finance.Rates;

namespace Finance.Wealth;

/// <summary>One thing that counts toward the net worth on one day, in its own currency (ARCHITECTURE 15.3): an account (or a depot), an asset (its value times the share) or a loan (a debt, negative). <see cref="Amount"/> is null when it could not be valued (a price was missing): it is then left out of a total and named.</summary>
public sealed record SourceValue(string Kind, string Group, Guid? AccountId, Guid? AssetId, Guid? LoanId, string Name, string Currency, decimal? Amount, string? Unvalued = null)
{
    public (string Kind, Guid Id) Key => (Kind, AccountId ?? AssetId ?? LoanId!.Value);

    /// <summary>For a depot: the oldest day of an old price its amount was made with.</summary>
    public DateOnly? PriceOf { get; init; }

    /// <summary>For an account: the bank it is at.</summary>
    public string Bank { get; init; } = "";
}

/// <summary>One thing of the net worth as a page lists it: its amount in the report currency (null when nothing of it could be valued) and whether that is all of it.</summary>
public sealed record WealthItem(string Group, Guid Id, string Name, string Bank, decimal? Amount, bool Complete);

public sealed record WealthPart(string Group, TotalDto Total, int Count);
public sealed record Holding(string Currency, string Amount);
public sealed record WealthToday(string Currency, TotalDto Total, IReadOnlyList<WealthPart> Parts, IReadOnlyList<Holding> Holdings)
{
    /// <summary>The oldest day of an old price in the total: "Kurs vom ...".</summary>
    public DateOnly? PriceOf { get; init; }

    /// <summary>Every thing that counts, once, whatever its currencies: together they are the parts.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public IReadOnlyList<WealthItem> Items { get; init; } = [];
}

/// <summary>
/// The one function that adds the net worth up (ARCHITECTURE 15.3, P0-3): the headline, the page, the start tile and the sparkline all take their figure from here. Pure: the sources and the rates come in.
/// Every part is a <see cref="Total"/>, so the headline says "ohne …" the moment one rate or price is missing. <b>Negative balances count</b>, and a debt is a part of its own, not a hidden subtraction.
/// </summary>
public static class NetWorth
{
    public static readonly string[] Groups = ["accounts", "depots", "assets", "debts"];

    /// <summary>
    /// The change of the net worth over a history: the last point less the first, less what accounts that are known only from a later day brought with them (<paramref name="joined"/>), which is no gain.
    /// Nothing when either end is not a whole figure, or when there is one day alone.
    /// </summary>
    public static decimal? Change(IReadOnlyList<SeriesPoint> points, decimal joined) =>
        points.Count < 2 || points[0].Total is not { } first || points[^1].Total is not { } last ? null : decimal.Parse(last, CultureInfo.InvariantCulture) - decimal.Parse(first, CultureInfo.InvariantCulture) - joined;

    public static WealthToday Today(IReadOnlyList<SourceValue> sources, RateBook book, string currency, DateOnly day)
    {
        var all = new Sum(currency);
        var parts = Groups.ToDictionary(g => g, _ => new Sum(currency));
        foreach (var s in sources)
        {
            foreach (var sum in new[] { all, parts[s.Group] })
                if (s.Amount is { } amount) sum.Add(book.Convert(amount, s.Currency, currency, day));
                else sum.Leave(s.Unvalued ?? s.Currency);
        }
        var counts = sources.GroupBy(s => s.Group).ToDictionary(g => g.Key, g => g.Count());
        return new(currency, TotalDto.From(all.Total()), [.. Groups.Where(counts.ContainsKey).Select(g => new WealthPart(g, TotalDto.From(parts[g].Total()), counts[g]))],
            [.. sources.Where(s => s.Amount is not null).GroupBy(s => s.Currency).OrderBy(g => g.Key, StringComparer.Ordinal).Select(g => new Holding(g.Key, MoneyJson.Text(decimal.Round(g.Sum(s => s.Amount!.Value), Money.Digits(g.Key), MidpointRounding.AwayFromZero))))])
        {
            PriceOf = sources.Min(s => s.PriceOf),
            Items = [.. sources.GroupBy(s => (s.Group, s.Key)).Select(g => Item([.. g], book, currency, day))],
        };
    }

    private static WealthItem Item(IReadOnlyList<SourceValue> sources, RateBook book, string currency, DateOnly day)
    {
        var amounts = sources.Select(s => s.Amount is { } a ? book.Convert(a, s.Currency, currency, day).Value?.Amount : null).ToList();
        var first = sources[0];
        return new(first.Group, first.Key.Id, first.Name, first.Bank, amounts.Any(a => a is not null) ? amounts.Sum() : null, amounts.All(a => a is not null));
    }
}
