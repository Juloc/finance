using Base.Core;
using Base.Web;
using Base.Web.Auth;
using Finance.Accounts;
using Finance.Jobs;
using Finance.Banks.EnableBanking;
using Finance.Banks.FinTs;

namespace Finance.Banks;

/// <summary>
/// The routes of bank connections (ARCHITECTURE 6.12). They translate: the person comes from the session (SEC-03), the work is the service's. Nothing
/// that is a secret is in any answer: not the key, not the session, not the state, not the code. An id of somebody else is "not found".
/// </summary>
internal static class BankEndpoints
{
    /// <summary>What a confirmation is for (AUTH-15): the Enable Banking key and a bank's login or PIN.</summary>
    internal const string BankKeyPurpose = "bank.key";

    public static void MapBank(this IEndpointRouteBuilder app)
    {
        var bank = app.MapGroup("/api/bank");
        bank.MapFinTs();

        bank.MapGet("/profile", async (HttpContext ctx, BankService banks) => await banks.GetProfileAsync(ctx.Person().UserId, ctx.RequestAborted));
        bank.MapPut("/profile", async (ProfileRequest body, HttpContext ctx, StepUp stepUp, BankService banks) =>
        {
            // the person confirms before anything of the key is read (AUTH-15)
            if (await stepUp.RequireAsync(ctx, BankKeyPurpose, body.Current) is { Ok: false } refused) return refused.Error!.ToHttp();
            return (await banks.SetProfileAsync(ctx.Person().UserId, body, ctx.RequestAborted)).ToHttp(p => Results.Ok(p));
        });
        bank.MapPost("/profile/verify", async (HttpContext ctx, BankService banks) =>
            (await banks.VerifyProfileAsync(ctx.Person().UserId, ctx.RequestAborted)).ToHttp(p => Results.Ok(p)));
        bank.MapDelete("/profile", async (HttpContext ctx, BankService banks) => (await banks.DeleteProfileAsync(ctx.Person().UserId, ctx.RequestAborted)).ToHttp());

        bank.MapGet("/institutions", async (string? country, HttpContext ctx, BankService banks) =>
            (await banks.InstitutionsAsync(ctx.Person().UserId, country, ctx.RequestAborted)).ToHttp(l => Results.Ok(l)));

        bank.MapPost("/connect", async (ConnectRequest body, HttpContext ctx, BankService banks) =>
            (await banks.ConnectAsync(ctx.Person().UserId, body, ctx.RequestAborted)).ToHttp(url => Results.Ok(new ConnectAnswer(url))));
        // the callback page posts here from the app's own address, so the session cookie arrives (6.1)
        bank.MapPost("/connect/finish", async (FinishRequest body, HttpContext ctx, BankService banks) =>
            (await banks.FinishAsync(ctx.Person().UserId, PsuContext.Of(ctx), body, ctx.RequestAborted)).ToHttp(c => Results.Ok(c)));

        bank.MapGet("/connections", async (int? limit, string? cursor, HttpContext ctx, BankStore store) =>
            await store.ListAsync(ctx.Person().UserId, PageRequest.From(limit ?? PageRequest.MaxLimit, cursor), ctx.RequestAborted));
        bank.MapGet("/connections/{id:guid}", async (Guid id, HttpContext ctx, BankStore store) =>
            await store.FindAsync(ctx.Person().UserId, id, ctx.RequestAborted) is { } c ? Results.Ok(c) : Error.NotFound().ToHttp());
        bank.MapPut("/connections/{id:guid}/accounts", async (Guid id, ChoiceRequest body, HttpContext ctx, BankService banks) =>
            (await banks.ChooseAsync(ctx.Person().UserId, id, body, ctx.RequestAborted)).ToHttp(c => Results.Ok(c)));
        // "Jetzt aktualisieren": reads now, with the person's own headers; it bypasses the cadence, never the rest after a rate limit (6.8)
        bank.MapPost("/connections/{id:guid}/sync", async (Guid id, HttpContext ctx, BankSyncService sync) =>
        {
            using var job = ctx.Job();
            return (await sync.SyncAsync(ctx.Person().UserId, id, "manual", PsuContext.Of(ctx), null, ctx.RequestAborted, job)).ToHttp(s => Results.Ok(s));
        });
        bank.MapGet("/connections/{id:guid}/runs", async (Guid id, int? limit, HttpContext ctx, BankSyncStore sync) =>
            await sync.RunsAsync(ctx.Person().UserId, id, Math.Clamp(limit ?? 20, 1, 50), ctx.RequestAborted) is { } runs ? Results.Ok(new Page<SyncRun>(runs, null)) : Error.NotFound().ToHttp());
        app.MapPost("/api/accounts/{id:guid}/refresh", async (Guid id, HttpContext ctx, AccountStore accounts, BankSyncStore store, BankSyncService sync) =>
        {
            var userId = ctx.Person().UserId;
            if (await accounts.FindAsync(userId, id, ctx.RequestAborted) is null) return Error.NotFound().ToHttp();
            if (await store.FindBankAccountAsync(userId, id, ctx.RequestAborted) is not { } link) return Error.Conflict("bank.not_linked", "No bank fills this account.").ToHttp();
            using var job = ctx.Job();
            return (await sync.SyncAsync(userId, link.ConnectionId, "manual", PsuContext.Of(ctx), link.BankAccountId, ctx.RequestAborted, job)).ToHttp(s => Results.Ok(s));
        });
        bank.MapDelete("/connections/{id:guid}", async (Guid id, HttpContext ctx, BankService banks) => (await banks.RemoveAsync(ctx.Person().UserId, id, ctx.RequestAborted)).ToHttp());

        // The page the bank sends the browser back to. It is a static page of the app itself, served at the exact address the application registers
        // (the setting bank.redirect_url): it changes nothing, it reads the two values, takes them out of the address bar and posts them to /connect/finish.
        app.MapGet(BankUrls.CallbackPath, (HttpContext ctx, IWebHostEnvironment env) =>
        {
            ctx.Response.Headers.CacheControl = "no-cache";
            return Results.File(env.WebRootFileProvider.GetFileInfo("bank/callback.html").CreateReadStream(), "text/html; charset=utf-8");
        });
    }
}

/// <summary>The address to send the person's browser to: the bank's own page, where they allow the access.</summary>
public sealed record ConnectAnswer(string Url);
