using Base.Core;
using Base.Web;
using Base.Web.Auth;

namespace Finance.Transfers;

public sealed record LinkRequest(Guid? FirstId, Guid? SecondId);
public sealed record UnlinkRequest(Guid? Id);
public sealed record DetectRequest(bool? Apply);

/// <summary>Transfers between a person's own accounts (ARCHITECTURE 13.5): what is offered, linking and unlinking, looking again, and what was learned.</summary>
internal static class TransferEndpoints
{
    public static void MapTransfers(this IEndpointRouteBuilder app)
    {
        // the pairs that are offered are the ones the app is not sure of: a short list, so it is not paged
        app.MapGet("/api/transfers/candidates", async (HttpContext ctx, TransferService transfers) =>
            Results.Ok(new { items = await transfers.OffersAsync(ctx.Person().UserId, ctx.RequestAborted) }));

        app.MapPost("/api/transfers/link", async (LinkRequest body, HttpContext ctx, TransferService transfers) =>
        {
            var v = new Validator();
            if (body.FirstId is null) v.Fail("firstId", Validator.Required);
            if (body.SecondId is null) v.Fail("secondId", Validator.Required);
            if (v.Error is { } error) return error.ToHttp();
            return (await transfers.LinkAsync(ctx.Person().UserId, body.FirstId!.Value, body.SecondId!.Value, "manual", ctx.RequestAborted)).ToHttp();
        });

        app.MapPost("/api/transfers/unlink", async (UnlinkRequest body, HttpContext ctx, TransferService transfers) =>
        {
            if (body.Id is not { } id) { var v = new Validator(); v.Fail("id", Validator.Required); return v.Error!.ToHttp(); }
            return (await transfers.UnlinkAsync(ctx.Person().UserId, id, ctx.RequestAborted)).ToHttp();
        });

        // look again, for instance after an account got its reference: the preview says how many pairs would link, the apply links them
        app.MapPost("/api/transfers/detect", async (DetectRequest body, HttpContext ctx, TransferService transfers) =>
            Results.Ok((await transfers.DetectAsync(ctx.Person().UserId, null, body.Apply ?? false, ctx.RequestAborted)).Summary));

        app.MapGet("/api/transfers/rules", async (HttpContext ctx, TransferRuleStore rules) => Results.Ok(new { items = await rules.ListAsync(ctx.Person().UserId, ctx.RequestAborted) }));

        app.MapDelete("/api/transfers/rules/{id:guid}", async (Guid id, HttpContext ctx, TransferRuleStore rules) =>
            await rules.DeleteAsync(ctx.Person().UserId, id, ctx.RequestAborted) ? Results.NoContent() : Error.NotFound().ToHttp());
    }
}
