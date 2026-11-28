using System.Globalization;
using Base.Core;
using Base.Web;
using Base.Web.Auth;
using Finance.Accounts;

namespace Finance.Balances;

public sealed record DayEndDto(DateOnly Day, string? Amount, bool Complete);
public sealed record DayEndsDto(string Currency, IReadOnlyList<DayEndDto> Days);

/// <summary>The balance at the end of given days: what the heads of the days in the booking list show. Same pattern as <see cref="AccountEndpoints"/>.</summary>
internal static class BalanceEndpoints
{
    private const int MaxDays = 200;

    public static void MapBalances(this IEndpointRouteBuilder app)
    {
        // one account (its own currency), or without one every account that is not hidden and declared in "currency" (no rates in milestone 1)
        app.MapGet("/api/balances/day-ends", async (Guid? accountId, string? currency, string? days, HttpContext ctx, AccountStore accounts, BalanceHistory history) =>
        {
            var userId = ctx.Person().UserId;
            var v = new Validator();
            var list = (days ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .Select(d => DateOnly.TryParseExact(d, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var day) ? day : (DateOnly?)null).ToArray();
            if (list.Length is 0 or > MaxDays || list.Any(d => d is null)) v.Fail("days", Validator.NotValid);
            var code = accountId is null ? MoneyJson.Currency(v, currency) : "";
            if (v.Error is { } error) return error.ToHttp();
            if (accountId is { } id)
            {
                if (await accounts.FindAsync(userId, id, ctx.RequestAborted) is not { } account) return Error.NotFound().ToHttp();
                code = account.Currency;
            }
            var scope = await accounts.ScopeAsync(userId, accountId, code, ctx.RequestAborted);
            var ends = await history.DayEndsAsync(userId, [.. scope], code, [.. list.Select(d => d!.Value).Distinct().Order()], ctx.RequestAborted);
            return Results.Ok(new DayEndsDto(code, [.. ends.Select(e => new DayEndDto(e.Day, e.Amount is { } a ? MoneyJson.Text(a) : null, e.Complete))]));
        });
    }
}
