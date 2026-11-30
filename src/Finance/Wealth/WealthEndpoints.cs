using Base.Core;
using Base.Web;
using Base.Web.Auth;

namespace Finance.Wealth;

/// <summary>The net worth today and its history (ARCHITECTURE 15.3, 15.7). Nothing here takes an id: it is the person's own.</summary>
internal static class WealthEndpoints
{
    public static void MapWealth(this IEndpointRouteBuilder app)
    {
        app.MapGet("/api/wealth", async (string? currency, HttpContext ctx, WealthService wealth) =>
        {
            var v = new Validator();
            Currency(v, currency);
            return v.Error is { } error ? error.ToHttp() : Results.Ok(await wealth.TodayAsync(ctx.Person().UserId, currency, ctx.RequestAborted));
        });

        app.MapGet("/api/wealth/history", async (DateOnly? from, DateOnly? to, string? step, string? currency, string? parts, HttpContext ctx, WealthService wealth, TimeProvider time) =>
        {
            var v = new Validator();
            Currency(v, currency);
            if (step is not null && !WealthService.Steps.Contains(step)) v.Fail("step", Validator.NotValid);
            if (parts is not (null or "0" or "1" or "true" or "false")) v.Fail("parts", Validator.NotValid);
            // a window from the year 1 would be centuries of days: the floor of every fact (2000-01-01), and a day to come is no history (a `to` after today is read as today, as before)
            var today = DateOnly.FromDateTime(time.GetLocalNow().DateTime);
            PlanDates.CheckPast(v, "from", from, today);
            if (to is { } end && end < PlanDates.Earliest) v.Fail("to", PlanDates.DateRange);
            if (from is { } f && to is { } t && t < f) v.Fail("to", Validator.OutOfRange);
            return v.Error is { } error ? error.ToHttp() : Results.Ok(await wealth.HistoryAsync(ctx.Person().UserId, from, to, step, currency, parts is "1" or "true", ctx.RequestAborted));
        });
    }

    private static void Currency(Validator v, string? currency)
    {
        if (currency is not null && (currency.Length != 3 || !currency.All(char.IsAsciiLetterUpper))) v.Fail("currency", Validator.NotValid);
    }
}
