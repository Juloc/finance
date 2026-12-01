using Base.Core;
using Base.Web;
using Base.Web.Auth;
using Finance.Accounts;
using Finance.Collections;

namespace Finance.Analysis;

/// <summary>The analysis (ARCHITECTURE 16.1): one read-only route. The accounts and the collection are the person's own or "not found".</summary>
internal static class AnalysisEndpoints
{
    public static void MapAnalysis(this IEndpointRouteBuilder app)
    {
        app.MapGet("/api/analysis", async (string? period, DateOnly? at, DateOnly? from, DateOnly? to, string? accounts, Guid? collection, string? compare, string? currency,
            HttpContext ctx, AnalysisService analysis, AccountStore accountStore, CollectionExists collections, TimeProvider time) =>
        {
            var userId = ctx.Person().UserId;
            var v = new Validator();
            var kind = v.OneOf("period", period ?? "month", Periods.Kinds);
            if (currency is not null && (currency.Length != 3 || !currency.All(char.IsAsciiLetterUpper))) v.Fail("currency", Validator.NotValid);
            if (compare is not (null or "0" or "1" or "true" or "false")) v.Fail("compare", Validator.NotValid);
            // a day outside the plan window would be centuries of buckets (or an overflow of the calendar) for one request
            var today = AnalysisService.Today(time);
            foreach (var (field, day) in new[] { ("at", at), ("from", from), ("to", to) }) PlanDates.Check(v, field, day, today);
            if (kind == "custom" && (from is null || to is null)) v.Fail(from is null ? "from" : "to", Validator.Required);
            else if (from is { } f && to is { } t && t < f) v.Fail("to", Validator.OutOfRange);
            Guid[]? accountIds = null;
            if (!string.IsNullOrEmpty(accounts))
            {
                var parsed = accounts.Split(',', 50).Select(x => Guid.TryParse(x, out var g) ? g : Guid.Empty).Distinct().ToArray();
                if (parsed.Contains(Guid.Empty)) v.Fail("accounts", Validator.NotValid);
                else accountIds = parsed;
            }
            if (v.Error is { } error) return error.ToHttp();
            if (accountIds is not null && (await accountStore.AllAsync(userId, ctx.RequestAborted)).Count(a => accountIds.Contains(a.Id)) != accountIds.Length) return Error.NotFound().ToHttp();
            if (collection is { } c && !await collections.ExistsAsync(userId, c, ctx.RequestAborted)) return Error.NotFound().ToHttp();
            var answer = await analysis.AnalyzeAsync(userId, new(kind, at, from, to, accountIds, collection, compare is not ("0" or "false"), currency), ctx.RequestAborted);
            if (answer is null) { v.Fail("period", "analysis.no_pay_day"); return v.Error!.ToHttp(); }
            return Results.Ok(answer);
        });
    }
}
