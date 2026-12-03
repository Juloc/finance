using System.Globalization;
using Base.Core;

namespace Finance.Forecast;

/// <summary>
/// What a person asks of the forecast as the address says it: the horizon, the accounts and the contracts to leave out as lists of ids, the one-off payments as <c>day:amount</c> pairs (in the report currency), the step and the
/// currency. <see cref="Read"/> checks every part and makes the <see cref="ForecastQuery"/>; the scenario is the address and nothing is saved.
/// </summary>
public sealed record ForecastAsk(DateOnly? To = null, string? Accounts = null, string? Skip = null, string? Extra = null, string? Step = null, string? Currency = null, DateOnly? Day = null)
{
    /// <summary>The query, or the error that names every wrong field. A day or a horizon beyond the cap, an unknown step, a currency that is no code, ids that are none, a one-off payment that is past, zero, too large or too many, are wrong.</summary>
    public Error? Read(DateOnly today, DateOnly cap, out ForecastQuery? query)
    {
        query = null;
        var v = new Validator();
        if (Step is not null) v.OneOf("step", Step, ForecastService.Steps);
        if (To > cap) v.Fail("to", Validator.OutOfRange);
        if (Day > cap) v.Fail("day", Validator.OutOfRange);
        if (Currency is not null && (Currency.Length != 3 || !Currency.All(char.IsAsciiLetterUpper))) v.Fail("currency", Validator.NotValid);
        var accountIds = Guids(v, "accounts", Accounts);
        var skipIds = Guids(v, "skip", Skip);
        var extras = new List<(DateOnly, decimal)>();
        if (!string.IsNullOrEmpty(Extra))
        {
            foreach (var part in Extra.Split(',', ForecastService.MaxExtra + 1))
            {
                var bits = part.Split(':');
                // a one-off payment lies in the future and is an amount a person can make: not past, and under the limit no sum of money reaches
                if (bits.Length == 2 && DateOnly.TryParseExact(bits[0], "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var day) && Amount(bits[1]) is { } amount and not 0 && Math.Abs(amount) <= Money.Limit
                    && day >= today && day <= cap)
                    extras.Add((day, amount));
                else v.Fail("extra", Validator.NotValid);
            }
            if (extras.Count > ForecastService.MaxExtra) v.Fail("extra", Validator.TooLong);
        }
        if (v.Error is { } error) return error;
        query = new(To, accountIds, skipIds, extras, Step, Currency);
        return null;
    }

    private static decimal? Amount(string text)
    {
        try { return ImportNumber.TryParse(text, ImportNumber.ThreeDigitTail.Grouping); }
        catch (FormatException) { return null; }
    }

    private static Guid[]? Guids(Validator v, string field, string? text)
    {
        if (string.IsNullOrEmpty(text)) return null;
        var parsed = text.Split(',', 50).Select(x => Guid.TryParse(x, out var g) ? g : Guid.Empty).Distinct().ToArray();
        if (parsed.Contains(Guid.Empty)) { v.Fail(field, Validator.NotValid); return null; }
        return parsed;
    }
}
