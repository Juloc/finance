using Base.Core;
using Base.Web;
using Base.Web.Auth;
using Finance.Accounts;
using Finance.Jobs;

namespace Finance.Depot;

public sealed record TradeRequest(Guid? SecurityId, string? Isin, string? Wkn, string? Name, string? Type, DateOnly? Day, decimal? Quantity, decimal? Price, decimal? Amount, decimal? Fees, decimal? Taxes, string? Currency, decimal? CostPrice, string? Note);
public sealed record TradeDto(Guid Id, Guid AccountId, Guid? SecurityId, string Type, DateOnly Day, string? Quantity, string? Price, string? Amount, string Fees, string Taxes, string Currency, string? CostPrice, string Source, Guid? BookingId, string Note);
public sealed record AcceptItem(Guid? BookingId, decimal? Quantity);
public sealed record AcceptRequest(AcceptItem[]? Items);
public sealed record DismissRequest(Guid[]? BookingIds);
public sealed record SecurityRequest(string? Name, string? PriceSymbol);
public sealed record ManualPriceRequest(DateOnly? Day, decimal? Price, string? Currency);
public sealed record SecurityDto(Guid Id, string? Isin, string? Wkn, string Name, string? PriceSymbol, string? PriceError);
public sealed record PerformanceDto(DateOnly From, DateOnly To, string? Twr, string? Mwr, string? Reason);

/// <summary>The depots, their ledger, the proposals, the securities and their prices (ARCHITECTURE 15.7). A depot is an account of kind <c>depot</c>: any other id of an account is "not found" here.</summary>
internal static class DepotEndpoints
{
    private static TradeDto ToDto(Trade t) => new(t.Id, t.AccountId, t.SecurityId, t.Type, t.Day, t.Quantity is { } q ? MoneyJson.Text(q) : null, t.Price is { } p ? MoneyJson.Text(p) : null, t.Amount is { } a ? MoneyJson.Text(a) : null,
        MoneyJson.Text(t.Fees), MoneyJson.Text(t.Taxes), t.Currency, t.CostPrice is { } c ? MoneyJson.Text(c) : null, t.Source, t.BookingId, t.Note);

    private static bool Plain(decimal value, int digits) => decimal.Round(value, digits) == value;

    public static void MapDepots(this IEndpointRouteBuilder app)
    {
        app.MapGet("/api/depots", async (string? currency, HttpContext ctx, DepotService depots) =>
            Currency(currency) is { } error ? error.ToHttp() : Results.Ok(new { items = await depots.ListAsync(ctx.Person().UserId, currency, ctx.RequestAborted) }));

        app.MapGet("/api/depots/{accountId:guid}", async (Guid accountId, DateOnly? on, string? currency, HttpContext ctx, DepotService depots) =>
            Currency(currency) is { } error ? error.ToHttp() : await depots.GetAsync(ctx.Person().UserId, accountId, on, currency, ctx.RequestAborted) is { } view ? Results.Ok(view) : Error.NotFound().ToHttp());

        app.MapGet("/api/depots/{accountId:guid}/trades", async (Guid accountId, int? limit, string? cursor, HttpContext ctx, DepotStore store, AccountStore accounts) =>
        {
            if (!await IsDepotAsync(accounts, ctx, accountId)) return Error.NotFound().ToHttp();
            var page = await store.ListAsync(ctx.Person().UserId, accountId, PageRequest.From(limit, cursor), ctx.RequestAborted);
            return Results.Ok(new Page<TradeDto>([.. page.Items.Select(ToDto)], page.Next));
        });

        app.MapPost("/api/depots/{accountId:guid}/trades", async (Guid accountId, TradeRequest body, HttpContext ctx, DepotStore store, SecurityStore securities, AccountStore accounts, TimeProvider time) =>
        {
            var userId = ctx.Person().UserId;
            if (!await IsDepotAsync(accounts, ctx, accountId)) return Error.NotFound().ToHttp();
            var (fields, failure) = await FieldsAsync(body, userId, securities, time, ctx.RequestAborted);
            if (fields is null) return failure!;
            return (await store.AddAsync(userId, accountId, fields, "manual", null, ctx.RequestAborted)).ToHttp(t => Results.Ok(ToDto(t)));
        });

        app.MapPut("/api/depots/{accountId:guid}/trades/{id:guid}", async (Guid accountId, Guid id, TradeRequest body, HttpContext ctx, DepotStore store, SecurityStore securities, TimeProvider time) =>
        {
            var userId = ctx.Person().UserId;
            if (await store.FindAsync(userId, id, ctx.RequestAborted) is not { } existing || existing.AccountId != accountId) return Error.NotFound().ToHttp();
            if (existing.Source == "booking" && body.Type != "buy") return Error.Invalid("depot.booking_trade", "A trade made from a booking stays a buy.").ToHttp();
            var (fields, failure) = await FieldsAsync(body, userId, securities, time, ctx.RequestAborted);
            if (fields is null) return failure!;
            return (await store.UpdateAsync(userId, id, fields, ctx.RequestAborted)).ToHttp(t => Results.Ok(ToDto(t)));
        });

        app.MapDelete("/api/depots/{accountId:guid}/trades/{id:guid}", async (Guid accountId, Guid id, HttpContext ctx, DepotStore store) =>
        {
            if (await store.FindAsync(ctx.Person().UserId, id, ctx.RequestAborted) is not { } existing || existing.AccountId != accountId) return Error.NotFound().ToHttp();
            return (await store.DeleteAsync(ctx.Person().UserId, id, ctx.RequestAborted)).ToHttp();
        });

        app.MapGet("/api/depots/{accountId:guid}/proposals", async (Guid accountId, HttpContext ctx, DepotService depots, AccountStore accounts) =>
            await IsDepotAsync(accounts, ctx, accountId) ? Results.Ok(new { items = await depots.ProposalsAsync(ctx.Person().UserId, accountId, ctx.RequestAborted) }) : Error.NotFound().ToHttp());

        app.MapPost("/api/depots/{accountId:guid}/proposals/accept", async (Guid accountId, AcceptRequest body, HttpContext ctx, DepotService depots, AccountStore accounts) =>
        {
            var v = new Validator();
            if (body.Items is not { Length: > 0 and <= 200 } items) v.Fail("items", Validator.OutOfRange);
            else if (items.Any(i => i.BookingId is null || i.Quantity is <= 0 || i.Quantity is { } q && !Plain(q, 8))) v.Fail("items", Validator.NotValid);
            if (v.Error is { } error) return error.ToHttp();
            if (!await IsDepotAsync(accounts, ctx, accountId)) return Error.NotFound().ToHttp();
            return (await depots.AcceptAsync(ctx.Person().UserId, accountId, [.. body.Items!.Select(i => (i.BookingId!.Value, i.Quantity))], ctx.RequestAborted)).ToHttp(n => Results.Ok(new { made = n }));
        });

        app.MapPost("/api/depots/{accountId:guid}/proposals/dismiss", async (Guid accountId, DismissRequest body, HttpContext ctx, DepotStore store, AccountStore accounts) =>
        {
            if (body.BookingIds is not { Length: > 0 and <= 200 }) return Error.Invalid("invalid", "Some fields are not valid.").ToHttp();
            if (!await IsDepotAsync(accounts, ctx, accountId)) return Error.NotFound().ToHttp();
            await store.DismissAsync(ctx.Person().UserId, body.BookingIds, ctx.RequestAborted);
            return Results.NoContent();
        });

        app.MapGet("/api/depots/{accountId:guid}/performance", async (Guid accountId, DateOnly? from, DateOnly? to, Guid? securityId, HttpContext ctx, DepotService depots, AccountStore accounts, TimeProvider time) =>
        {
            if (!await IsDepotAsync(accounts, ctx, accountId)) return Error.NotFound().ToHttp();
            var today = DateOnly.FromDateTime(time.GetLocalNow().DateTime);
            var (end, begin) = (to ?? today, from ?? (to ?? today).AddYears(-1));
            var v = new Validator();
            PlanDates.CheckPast(v, "from", begin, today);
            PlanDates.CheckPast(v, "to", end, today);
            if (v.Error is { } dates) return dates.ToHttp();
            if (begin >= end) return Error.Invalid("invalid", "Some fields are not valid.").ToHttp();
            var (result, start) = await depots.PerformanceAsync(ctx.Person().UserId, accountId, securityId, begin, end, ctx.RequestAborted);
            string? Fraction(decimal? x) => x is { } d ? MoneyJson.Text(Math.Round(d, 8)) : null;
            return Results.Ok(new PerformanceDto(start, end, Fraction(result.Twr), Fraction(result.Mwr), result.Reason));
        });

        // ---- securities and prices

        app.MapGet("/api/securities", async (HttpContext ctx, SecurityStore store) =>
            Results.Ok(new { items = (await store.ListAsync(ctx.Person().UserId, ctx.RequestAborted)).Select(s => new SecurityDto(s.Id, s.Isin, s.Wkn, s.Name, s.PriceSymbol, s.PriceError)) }));

        app.MapPut("/api/securities/{id:guid}", async (Guid id, SecurityRequest body, HttpContext ctx, SecurityStore store) =>
        {
            var v = new Validator();
            var name = v.Text("name", body.Name, 200);
            var symbol = string.IsNullOrWhiteSpace(body.PriceSymbol) ? null : body.PriceSymbol.Trim();
            if (symbol is not null && !PriceFeed.IsSymbol(symbol)) v.Fail("priceSymbol", Validator.NotValid);
            if (v.Error is { } error) return error.ToHttp();
            if (await store.UpdateAsync(ctx.Person().UserId, id, name, symbol, ctx.RequestAborted) == 0) return Error.NotFound().ToHttp();
            var s = (await store.GetAsync(ctx.Person().UserId, id, ctx.RequestAborted))!;
            return Results.Ok(new SecurityDto(s.Id, s.Isin, s.Wkn, s.Name, s.PriceSymbol, s.PriceError));
        });

        app.MapDelete("/api/securities/{id:guid}", async (Guid id, HttpContext ctx, SecurityStore store) =>
            await store.DeleteAsync(ctx.Person().UserId, id, ctx.RequestAborted) switch
            {
                true => Results.NoContent(),
                false => Error.Conflict("security.in_use", "A trade or a report still names this security.").ToHttp(),
                null => Error.NotFound().ToHttp(),
            });

        app.MapPost("/api/securities/{id:guid}/prices", async (Guid id, ManualPriceRequest body, HttpContext ctx, SecurityStore store, TimeProvider time) =>
        {
            var v = new Validator();
            if (body.Day is not { } day) v.Fail("day", Validator.Required);
            else PlanDates.CheckPast(v, "day", day, DateOnly.FromDateTime(time.GetLocalNow().DateTime));
            if (body.Price is not (> 0m and < 1_000_000_000m) || !Plain(body.Price.Value, 6)) v.Fail("price", Validator.OutOfRange);
            var currency = MoneyJson.Currency(v, body.Currency);
            if (v.Error is { } error) return error.ToHttp();
            return (await store.AddManualPriceAsync(ctx.Person().UserId, id, body.Day!.Value, body.Price!.Value, currency, ctx.RequestAborted)).ToHttp();
        });

        app.MapPost("/api/depots/prices/refresh", async (HttpContext ctx, PriceService prices) =>
        {
            using var job = ctx.Job();
            return (await prices.RefreshAsync(ctx.Person().UserId, ctx.RequestAborted, job)).ToHttp(n => Results.Ok(new { asked = n }));
        });
    }

    private static Error? Currency(string? currency) => currency is not null && (currency.Length != 3 || !currency.All(char.IsAsciiLetterUpper)) ? Error.Invalid("invalid", "Some fields are not valid.") : null;

    private static async Task<bool> IsDepotAsync(AccountStore accounts, HttpContext ctx, Guid accountId) =>
        await accounts.FindAsync(ctx.Person().UserId, accountId, ctx.RequestAborted) is { Kind: "depot" };

    /// <summary>The fields of a trade, the security found or made by its ISIN; or the answer that says what is wrong.</summary>
    private static async Task<(TradeFields? Fields, IResult? Failure)> FieldsAsync(TradeRequest b, Guid userId, SecurityStore securities, TimeProvider time, CancellationToken ct)
    {
        var v = new Validator();
        var type = v.OneOf("type", b.Type, TradeTypes.All);
        var currency = MoneyJson.Currency(v, b.Currency);
        if (b.Day is not { } day) v.Fail("day", Validator.Required);
        else PlanDates.CheckPast(v, "day", day, DateOnly.FromDateTime(time.GetLocalNow().DateTime));
        var needsSecurity = TradeTypes.WithSecurity.Contains(type);
        var isin = string.IsNullOrWhiteSpace(b.Isin) ? null : b.Isin.Trim().ToUpperInvariant();
        var wkn = string.IsNullOrWhiteSpace(b.Wkn) ? null : b.Wkn.Trim().ToUpperInvariant();
        if (isin is not null && !Isin.IsValid(isin)) v.Fail("isin", Validator.NotValid);
        if (wkn is not null && !Isin.IsWkn(wkn)) v.Fail("wkn", Validator.NotValid);
        if (needsSecurity && b.SecurityId is null && isin is null && wkn is null) v.Fail("isin", Validator.Required);
        if (!needsSecurity && (b.SecurityId is not null || isin is not null || wkn is not null)) v.Fail("isin", Validator.NotValid);
        var name = v.OptionalText("name", b.Name, 200);
        decimal? quantity = null;
        if (TradeTypes.WithQuantity.Contains(type))
        {
            if (b.Quantity is not (> 0m and < 1_000_000_000_000m) || !Plain(b.Quantity.Value, 8)) v.Fail("quantity", Validator.OutOfRange); else quantity = b.Quantity;
        }
        else if (b.Quantity is not null) v.Fail("quantity", Validator.NotValid);
        if (b.Price is not null && (b.Price <= 0m || b.Price >= 1_000_000_000m || !Plain(b.Price.Value, 6))) v.Fail("price", Validator.OutOfRange);
        if (b.CostPrice is not null && (b.CostPrice <= 0m || b.CostPrice >= 1_000_000_000m || !Plain(b.CostPrice.Value, 6))) v.Fail("costPrice", Validator.OutOfRange);
        decimal? amount = null;
        if (b.Amount is not null) { amount = MoneyJson.Read(v, b.Amount, b.Currency)?.Amount; if (b.Amount < 0m) v.Fail("amount", Validator.OutOfRange); }
        else if (type is "dividend" or "interest" or "fee" or "tax" or "deposit" or "withdrawal") v.Fail("amount", Validator.Required);
        if (b.Amount == 0m && type is not "buy" and not "sell") v.Fail("amount", Validator.OutOfRange);
        var fees = MoneyJson.Read(v, b.Fees ?? 0m, b.Currency)?.Amount ?? 0m;
        var taxes = MoneyJson.Read(v, b.Taxes ?? 0m, b.Currency)?.Amount ?? 0m;
        if (b.Fees < 0m) v.Fail("fees", Validator.OutOfRange);
        if (b.Taxes < 0m) v.Fail("taxes", Validator.OutOfRange);
        var note = v.OptionalText("note", b.Note, 500, multiline: true);
        if (v.Error is { } error) return (null, error.ToHttp());
        Guid? security = b.SecurityId;
        if (needsSecurity && security is null)
        {
            var made = await securities.EnsureAsync(userId, isin, wkn, name.Length > 0 ? name : isin ?? wkn!, ct);
            if (!made.Ok) return (null, made.Error!.ToHttp());
            security = made.Value.Id;
        }
        return (new TradeFields(security, type, b.Day!.Value, quantity, b.Price, amount, fees, taxes, currency, b.CostPrice, note), null);
    }
}
