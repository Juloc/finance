using System.Text.Json;
using Base.Core;
using Base.Web;
using Base.Web.Auth;

namespace Finance.Wealth;

public sealed record AssetRequest(string? Name, string? Kind, string? Currency, decimal? SharePercent, bool? InNetWorth, DateOnly? AcquiredOn, decimal? PurchasePrice, JsonElement? Facts, string? Note,
    decimal? Amount, DateOnly? ValuedOn, string? Method);
public sealed record ValuationRequest(decimal? Amount, DateOnly? ValuedOn, string? Method, string? Note);
public sealed record DebtRequest(Guid? LoanId, decimal? AllocationPercent, string? Relation);
public sealed record DebtsRequest(DebtRequest[]? Debts);

/// <summary>The assets (ARCHITECTURE 15.4, 15.7). A valuation names the day it is true for: the API requires it, so Finanzen never stamps today on a value the person did not date.</summary>
internal static class AssetEndpoints
{
    public static void MapAssets(this IEndpointRouteBuilder app)
    {
        // a person's assets are a short list (at most 500) the page keeps whole, so it is not paged
        app.MapGet("/api/assets", async (HttpContext ctx, AssetService assets) => Results.Ok(new { items = await assets.ListAsync(ctx.Person().UserId, ctx.RequestAborted) }));

        app.MapGet("/api/assets/{id:guid}", async (Guid id, HttpContext ctx, AssetService assets) =>
            await assets.GetAsync(ctx.Person().UserId, id, ctx.RequestAborted) is { } a ? Results.Ok(a) : Error.NotFound().ToHttp());

        app.MapPost("/api/assets", async (AssetRequest body, HttpContext ctx, AssetStore store, AssetService assets, TimeProvider time) =>
        {
            var v = new Validator();
            var fields = Fields(v, body);
            Valuation? first = null;
            if (body.Amount is not null || body.ValuedOn is not null)
            {
                var money = MoneyJson.Read(v, body.Amount, body.Currency);
                var method = v.OneOf("method", body.Method ?? "manual", AssetStore.Methods);
                first = ValuationOf(v, money, body.ValuedOn, method, "", time);
            }
            if (v.Error is { } error || fields is null) return v.Error!.ToHttp();
            var made = await store.CreateAsync(ctx.Person().UserId, fields, first, ctx.RequestAborted);
            return made.Ok ? Results.Ok(await assets.GetAsync(ctx.Person().UserId, made.Value.Id, ctx.RequestAborted)) : made.Error!.ToHttp();
        });

        app.MapPut("/api/assets/{id:guid}", async (Guid id, AssetRequest body, HttpContext ctx, AssetStore store, AssetService assets) =>
        {
            var v = new Validator();
            if (Fields(v, body) is not { } fields) return v.Error!.ToHttp();
            var done = await store.UpdateAsync(ctx.Person().UserId, id, fields, ctx.RequestAborted);
            return done.Ok ? Results.Ok(await assets.GetAsync(ctx.Person().UserId, id, ctx.RequestAborted)) : done.Error!.ToHttp();
        });

        app.MapDelete("/api/assets/{id:guid}", async (Guid id, HttpContext ctx, AssetStore store) =>
            await store.DeleteAsync(ctx.Person().UserId, id, ctx.RequestAborted) ? Results.NoContent() : Error.NotFound().ToHttp());

        app.MapPost("/api/assets/{id:guid}/valuations", async (Guid id, ValuationRequest body, HttpContext ctx, AssetStore store, AssetService assets, TimeProvider time) =>
        {
            var userId = ctx.Person().UserId;
            if (await store.GetAsync(userId, id, ctx.RequestAborted) is not { } asset) return Error.NotFound().ToHttp();
            var v = new Validator();
            var money = MoneyJson.Read(v, body.Amount, asset.Fields.Currency);
            var method = v.OneOf("method", body.Method ?? "manual", AssetStore.Methods);
            var note = v.OptionalText("note", body.Note, 500, multiline: true);
            var valuation = ValuationOf(v, money, body.ValuedOn, method, note, time);
            if (v.Error is { } error || valuation is null) return v.Error!.ToHttp();
            var done = await store.AddValuationAsync(userId, id, valuation, ctx.RequestAborted);
            return done.Ok ? Results.Ok(await assets.GetAsync(userId, id, ctx.RequestAborted)) : done.Error!.ToHttp();
        });

        app.MapDelete("/api/assets/{id:guid}/valuations/{valuationId:guid}", async (Guid id, Guid valuationId, HttpContext ctx, AssetStore store, AssetService assets) =>
        {
            var done = await store.DeleteValuationAsync(ctx.Person().UserId, id, valuationId, ctx.RequestAborted);
            return done.Ok ? Results.Ok(await assets.GetAsync(ctx.Person().UserId, id, ctx.RequestAborted)) : done.Error!.ToHttp();
        });

        app.MapPut("/api/assets/{id:guid}/debts", async (Guid id, DebtsRequest body, HttpContext ctx, AssetStore store, AssetService assets) =>
        {
            var v = new Validator();
            var debts = new List<(Guid, decimal, string)>();
            if ((body.Debts?.Length ?? 0) > 20) v.Fail("debts", Validator.OutOfRange);
            foreach (var d in body.Debts ?? [])
            {
                if (d.LoanId is not { } loan || d.AllocationPercent is not (> 0 and <= 100)) { v.Fail("debts", Validator.NotValid); continue; }
                debts.Add((loan, d.AllocationPercent!.Value, v.OneOf("debts", d.Relation ?? "mortgage", AssetStore.Relations)));
            }
            if (debts.DistinctBy(d => d.Item1).Count() != debts.Count) v.Fail("debts", Validator.NotValid);
            if (v.Error is { } error) return error.ToHttp();
            var done = await store.SetDebtsAsync(ctx.Person().UserId, id, debts, ctx.RequestAborted);
            return done.Ok ? Results.Ok(await assets.GetAsync(ctx.Person().UserId, id, ctx.RequestAborted)) : done.Error!.ToHttp();
        });
    }

    private static Valuation? ValuationOf(Validator v, Money? money, DateOnly? valuedOn, string method, string note, TimeProvider time)
    {
        if (money is not null && money.Amount < 0) v.Fail("amount", Validator.OutOfRange);
        if (valuedOn is not { } day) v.Fail("valuedOn", Validator.Required);
        else if (day > DateOnly.FromDateTime(time.GetLocalNow().DateTime)) v.Fail("valuedOn", "balance.future");
        return v.Ok ? new Valuation(Guid.Empty, money!.Amount, valuedOn!.Value, default, method, note) : null;
    }

    private static AssetFields? Fields(Validator v, AssetRequest b)
    {
        var name = v.Text("name", b.Name, 100);
        var kind = v.OneOf("kind", b.Kind ?? "other", AssetFacts.Kinds);
        var currency = MoneyJson.Currency(v, b.Currency);
        var share = b.SharePercent ?? 100m;
        if (share is <= 0 or > 100) v.Fail("sharePercent", Validator.OutOfRange);
        var price = b.PurchasePrice is null ? null : MoneyJson.Read(v, b.PurchasePrice, b.Currency)?.Amount;
        if (b.PurchasePrice is < 0) v.Fail("purchasePrice", Validator.OutOfRange);
        var note = v.OptionalText("note", b.Note, 2000, multiline: true);
        var facts = AssetFacts.Check(kind, b.Facts);
        if (!facts.Ok) v.Fail("facts", facts.Error!.Code);
        return v.Ok ? new AssetFields(name, kind, currency, share, b.InNetWorth ?? true, b.AcquiredOn, price, facts.Value, note) : null;
    }
}
