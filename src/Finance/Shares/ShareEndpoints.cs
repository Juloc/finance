using Base.Core;
using Base.Web;
using Base.Web.Auth;

namespace Finance.Shares;

public sealed record InviteRequest(string? Person, string? Mode);
public sealed record ModeRequest(string? Mode);

/// <summary>
/// The owner's side (who has my account, invite, change, take back) and the invited person's side (open invitations, yes, no, leaving) of sharing (ARCHITECTURE 17.3, 17.6).
/// Giving access to a booking list reaches beyond the person, so inviting and raising a share to "may change" ask for the base's step-up (AUTH-15); taking back, declining and leaving never do.
/// </summary>
internal static class ShareEndpoints
{
    private const int MaxName = 100;

    public static void MapShares(this IEndpointRouteBuilder routes)
    {
        // every route here is about sharing itself and has its own four-person test (ShareIsolationTests); the mark tells the generic probe of the other routes to leave them out
        var app = routes.MapGroup("").WithMetadata(new SharingRoute());
        app.MapGet("/api/accounts/{id:guid}/shares", async (Guid id, HttpContext ctx, ShareStore shares) =>
            (await shares.OfAccountAsync(ctx.Person().UserId, id, ctx.RequestAborted)).ToHttp(items => Results.Ok(new { items })));

        app.MapPost("/api/accounts/{id:guid}/shares", async (Guid id, InviteRequest body, HttpContext ctx, ShareStore shares) =>
        {
            var v = new Validator();
            var person = v.Text("person", body.Person, MaxName);
            var mode = v.OneOf("mode", body.Mode, Narrowing.Modes);
            if (v.Error is { } error) return error.ToHttp();
            return (await shares.InviteAsync(ctx.Person().UserId, id, person, mode, ctx.RequestAborted)).ToHttp(s => Results.Ok(s));
        }).RequireStepUp("share");

        app.MapPut("/api/accounts/{id:guid}/shares/{personId:guid}", async (Guid id, Guid personId, ModeRequest body, HttpContext ctx, ShareStore shares, StepUp stepUp) =>
        {
            var v = new Validator();
            var mode = v.OneOf("mode", body.Mode, Narrowing.Modes);
            if (v.Error is { } error) return error.ToHttp();
            // lowering is free; giving the right to change is the step that reaches further, and asks the person again
            if (mode == Narrowing.Editor && await stepUp.RequireAsync(ctx, "share") is { Ok: false } refused) return refused.Error!.ToHttp();
            return (await shares.SetModeAsync(ctx.Person().UserId, id, personId, mode, ctx.RequestAborted)).ToHttp();
        });

        app.MapDelete("/api/accounts/{id:guid}/shares/{personId:guid}", async (Guid id, Guid personId, HttpContext ctx, ShareStore shares) =>
            (await shares.RevokeAsync(ctx.Person().UserId, id, personId, ctx.RequestAborted)).ToHttp());

        // what the person gave away and what was given to them, for Einstellungen
        app.MapGet("/api/shares", async (HttpContext ctx, ShareStore shares) =>
        {
            var me = ctx.Person().UserId;
            return Results.Ok(new { given = await shares.GivenAsync(me, ctx.RequestAborted), received = await shares.ReceivedAsync(me, ctx.RequestAborted) });
        });

        app.MapGet("/api/shares/incoming", async (HttpContext ctx, ShareStore shares) =>
            Results.Ok(new { items = await shares.IncomingAsync(ctx.Person().UserId, ctx.RequestAborted) }));

        // the owner's categories and the merchants of the shared bookings, for the picker and the names of a shared account
        app.MapGet("/api/shares/categories", async (Guid? accountId, HttpContext ctx, SharedReadStore shared) =>
            accountId is { } a && await shared.ModeOnAsync(ctx.Person().UserId, a, ctx.RequestAborted) is null
                ? Error.NotFound().ToHttp() : Results.Ok(new { items = await shared.CategoriesAsync(ctx.Person().UserId, accountId, ctx.RequestAborted) }));

        app.MapGet("/api/shares/merchants", async (Guid? accountId, HttpContext ctx, SharedReadStore shared) =>
            accountId is { } a && await shared.ModeOnAsync(ctx.Person().UserId, a, ctx.RequestAborted) is null
                ? Error.NotFound().ToHttp() : Results.Ok(new { items = await shared.MerchantsAsync(ctx.Person().UserId, accountId, ctx.RequestAborted) }));

        // the yes carries the mode the person saw; one the owner changed meanwhile is 409 share.changed and the page reads the invitation again
        app.MapPost("/api/shares/{accountId:guid}/accept", async (Guid accountId, ModeRequest body, HttpContext ctx, ShareStore shares) =>
        {
            var v = new Validator();
            var mode = v.OneOf("mode", body.Mode, Narrowing.Modes);
            if (v.Error is { } error) return error.ToHttp();
            return (await shares.AcceptAsync(ctx.Person().UserId, accountId, mode, ctx.RequestAborted)).ToHttp();
        });

        // no to an invitation, or leaving a share that was accepted
        app.MapDelete("/api/shares/{accountId:guid}/mine", async (Guid accountId, HttpContext ctx, ShareStore shares) =>
            (await shares.LeaveAsync(ctx.Person().UserId, accountId, ctx.RequestAborted)).ToHttp());
    }
}
