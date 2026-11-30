using Base.Core;
using Base.Web;
using Base.Web.Auth;
using Finance.Accounts;
using Finance.Bookings;
using Finance.Categories;
using Finance.Contracts;

namespace Finance.Expected;

/// <summary>What is coming (ARCHITECTURE 14.4, 14.6): <c>GET /api/bookings/ahead</c>.</summary>
internal static class ExpectedEndpoints
{
    public static void MapExpected(this IEndpointRouteBuilder app) =>
        app.MapGet("/api/bookings/ahead", async (DateOnly? from, Guid? accountId, string? q, string? direction, string? categoryIds, Guid? contractId, int? limit, string? cursor,
            HttpContext ctx, ExpectedStore expected, AccountStore accounts, CategoryStore categories, ContractStore contracts) =>
        {
            var userId = ctx.Person().UserId;
            var v = new Validator();
            var text = v.OptionalText("q", q, BookingLimits.Counterparty);
            if (direction is not null) v.OneOf("direction", direction, BookingFilter.Directions);
            if (v.Error is { } error) return error.ToHttp();
            if (accountId is { } account && await accounts.FindAsync(userId, account, ctx.RequestAborted) is null) return Error.NotFound().ToHttp();
            if (contractId is { } contract && !await contracts.ExistsAsync(userId, contract, ctx.RequestAborted)) return Error.NotFound().ToHttp();
            Guid[]? ids = null;
            if (!string.IsNullOrEmpty(categoryIds))
            {
                var parsed = categoryIds.Split(',', 50).Select(x => Guid.TryParse(x, out var g) ? g : Guid.Empty).Distinct().ToArray();
                if (parsed.Contains(Guid.Empty)) { v.Fail("categoryIds", Validator.NotValid); return v.Error!.ToHttp(); }
                if (await categories.CountOwnedAsync(userId, parsed, ctx.RequestAborted) != parsed.Length) return Error.NotFound().ToHttp();
                ids = parsed;
            }
            return Results.Ok(await expected.AheadAsync(userId, from, new AheadFilter(accountId, text.Length == 0 ? null : text, direction, ids, contractId), PageRequest.From(limit, cursor), ctx.RequestAborted));
        });
}
