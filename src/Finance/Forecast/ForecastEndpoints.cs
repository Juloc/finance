using System.Globalization;
using Base.Core;
using Base.Web;
using Base.Web.Auth;
using Finance.Accounts;
using Finance.Contracts;

namespace Finance.Forecast;

/// <summary>The forecast (ARCHITECTURE 16.3, 16.6): two read-only routes. The scenario is in the address: <c>skip=&lt;contract ids&gt;</c> and <c>extra=&lt;day&gt;:&lt;amount&gt;,…</c> (in the report currency), and nothing is saved.</summary>
internal static class ForecastEndpoints
{
    public static void MapForecast(this IEndpointRouteBuilder app)
    {
        app.MapGet("/api/forecast", async (DateOnly? to, string? accounts, string? skip, string? extra, string? step, string? currency, HttpContext ctx, ForecastService forecast, AccountStore accountStore, ContractStore contracts, TimeProvider time) =>
        {
            var userId = ctx.Person().UserId;
            var v = new Validator();
            if (step is not null) v.OneOf("step", step, ForecastService.Steps);
            if (to is { } t && t > forecast.Cap) v.Fail("to", Validator.OutOfRange);
            return await Query(v, userId, to, accounts, skip, extra, step, currency, ctx, forecast, accountStore, contracts, time) is { } q ? Results.Ok(await forecast.ForecastAsync(userId, q, ctx.RequestAborted)) : v.Error is { } e ? e.ToHttp() : Error.NotFound().ToHttp();
        });

        // without a day the answer is the first day that has a move (the page opens on it), under the same accounts and scenario as the chart
        app.MapGet("/api/forecast/day", async (DateOnly? day, DateOnly? to, string? accounts, string? skip, string? extra, string? currency, HttpContext ctx, ForecastService forecast, AccountStore accountStore, ContractStore contracts, TimeProvider time) =>
        {
            var userId = ctx.Person().UserId;
            var v = new Validator();
            if (day > forecast.Cap) v.Fail("day", Validator.OutOfRange);
            if (to > forecast.Cap) v.Fail("to", Validator.OutOfRange);
            if (v.Error is { } bad) return bad.ToHttp();
            if (await Query(v, userId, to, accounts, skip, extra, null, currency, ctx, forecast, accountStore, contracts, time) is not { } q) return v.Error is { } e ? e.ToHttp() : Error.NotFound().ToHttp();
            var (found, items) = await forecast.DayAsync(userId, day, q, ctx.RequestAborted);
            return Results.Ok(new { day = found, items });
        });
    }

    /// <summary>The query, or null with the validator's error or, when nothing is wrong with the form, a contract or account that is not the person's (the caller answers "not found").</summary>
    private static async Task<ForecastQuery?> Query(Validator v, Guid userId, DateOnly? to, string? accounts, string? skip, string? extra, string? step, string? currency, HttpContext ctx, ForecastService forecast, AccountStore accountStore, ContractStore contracts, TimeProvider time)
    {
        if (currency is not null && (currency.Length != 3 || !currency.All(char.IsAsciiLetterUpper))) v.Fail("currency", Validator.NotValid);
        var accountIds = Guids(v, "accounts", accounts);
        var skipIds = Guids(v, "skip", skip);
        var extras = new List<(DateOnly, decimal)>();
        if (!string.IsNullOrEmpty(extra))
        {
            foreach (var part in extra.Split(',', ForecastService.MaxExtra + 1))
            {
                var bits = part.Split(':');
                // a one-off payment lies in the future and is an amount a person can make: not past, and under the limit no sum of money reaches
                if (bits.Length == 2 && DateOnly.TryParseExact(bits[0], "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var day) && Amount(bits[1]) is { } amount and not 0 && Math.Abs(amount) <= Money.Limit
                    && day >= DateOnly.FromDateTime(time.GetLocalNow().DateTime) && day <= forecast.Cap)
                    extras.Add((day, amount));
                else v.Fail("extra", Validator.NotValid);
            }
            if (extras.Count > ForecastService.MaxExtra) v.Fail("extra", Validator.TooLong);
        }
        if (v.Error is not null) return null;
        if (accountIds is not null && (await accountStore.AllAsync(userId, ctx.RequestAborted)).Count(a => accountIds.Contains(a.Id)) != accountIds.Length) return null;
        if (skipIds is not null && await contracts.CountOwnedAsync(userId, skipIds, ctx.RequestAborted) != skipIds.Length) return null;
        return new(to, accountIds, skipIds, extras, step, currency);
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
