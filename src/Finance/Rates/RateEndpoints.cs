using Base.Core;
using Base.Web;
using Base.Web.Auth;

namespace Finance.Rates;

public sealed record RateStatus(bool Enabled, DateOnly? Oldest, DateOnly? Newest, DateTimeOffset? FetchedAt, bool Failing, IReadOnlyList<string> Missing);
public sealed record RateAnswer(string Currency, string? Rate, DateOnly? Day, bool Stale, bool Found);

/// <summary>The rates (ARCHITECTURE 15.2): what is known, and the fixings the app would use. No route writes a rate.</summary>
internal static class RateEndpoints
{
    public static void MapRates(this IEndpointRouteBuilder app)
    {
        // why a total is incomplete: whether the fetch is on, how far the table reaches, the last failure, and which of the person's currencies have no rate near today
        app.MapGet("/api/rates/status", async (HttpContext ctx, RateStore rates, RatesConfig config, Banks.JobStateStore jobs, TimeProvider time) =>
        {
            var (oldest, newest, fetched) = await rates.BoundsAsync(ctx.RequestAborted);
            var covered = (await rates.CoveredAsync(DateOnly.FromDateTime(time.GetLocalNow().DateTime), ctx.RequestAborted)).ToHashSet();
            var held = await rates.HeldAsync(ctx.Person().UserId, ctx.RequestAborted);
            return Results.Ok(new RateStatus(await config.EnabledAsync(ctx.RequestAborted), oldest, newest, fetched, await jobs.IsFailingAsync("rates", ctx.RequestAborted), [.. held.Where(c => !covered.Contains(c))]));
        });

        app.MapGet("/api/rates", async (DateOnly? on, string? currencies, HttpContext ctx, RateStore rates, TimeProvider time) =>
        {
            var v = new Validator();
            var list = (currencies ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Distinct().ToArray();
            if (list.Length is 0 or > 40 || list.Any(c => c.Length != 3 || !c.All(char.IsAsciiLetterUpper))) v.Fail("currencies", Validator.NotValid);
            if (v.Error is { } error) return error.ToHttp();
            var day = on ?? DateOnly.FromDateTime(time.GetLocalNow().DateTime);
            var book = await rates.LoadAsync(list, day, day, ctx.RequestAborted);
            return Results.Ok(new { on = day, items = list.Select(c => book.Fixing(c, day) is { } f ? new RateAnswer(c, f.Rate.ToString("0.####", System.Globalization.CultureInfo.InvariantCulture), f.Day, f.Stale, true) : new RateAnswer(c, null, null, false, c == "EUR")) });
        });
    }
}
