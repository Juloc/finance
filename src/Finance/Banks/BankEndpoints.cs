using Base.Core;
using Base.Web;
using Base.Web.Auth;
using Finance.Banks.EnableBanking;

namespace Finance.Banks;

/// <summary>
/// The routes of bank connections (ARCHITECTURE 6.12). They translate: the person comes from the session (SEC-03), the work is the service's. Nothing
/// that is a secret is in any answer: not the key, not the session, not the state, not the code. An id of somebody else is "not found".
/// </summary>
internal static class BankEndpoints
{
    public static void MapBank(this IEndpointRouteBuilder app)
    {
        var bank = app.MapGroup("/api/bank");

        bank.MapGet("/profile", async (HttpContext ctx, BankService banks) => await banks.GetProfileAsync(ctx.Person().UserId, ctx.RequestAborted));
        bank.MapPut("/profile", async (ProfileRequest body, HttpContext ctx, BankService banks) =>
            (await banks.SetProfileAsync(ctx.Person(), ctx.ClientIp(), body, ctx.RequestAborted)).ToHttp(p => Results.Ok(p)));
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
