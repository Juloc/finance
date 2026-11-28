using Base.Core;
using Base.Web;
using Base.Web.Auth;

namespace Finance.Banks.FinTs;

/// <summary>
/// The routes of the FinTS bank (ARCHITECTURE 6.9, 6.12), mapped under <c>/api/bank</c> with the others. They translate: the person comes from the
/// session (SEC-03) and the work is the service's. The login, the PIN and the TAN go in; nothing of them comes out, and an id of somebody else is "not found".
/// </summary>
internal static class FinTsEndpoints
{
    public static void MapFinTs(this RouteGroupBuilder bank)
    {
        // connecting hands the bank's login and PIN to the app: removing the bank and connecting it again must not skip the confirmation
        bank.MapPost("/fints/connect", async (FinTsConnectRequest body, HttpContext ctx, StepUp stepUp, FinTsService fints) =>
        {
            if (await stepUp.RequireAsync(ctx, BankEndpoints.BankKeyPurpose, body.Current) is { Ok: false } refused) return refused.Error!.ToHttp();
            return (await fints.ConnectAsync(ctx.Person().UserId, body, ctx.RequestAborted)).ToHttp(a => Results.Ok(a));
        });
        bank.MapGet("/connections/{id:guid}/challenge", async (Guid id, HttpContext ctx, FinTsService fints) =>
            (await fints.ChallengeAsync(ctx.Person().UserId, id, ctx.RequestAborted)).ToHttp(c => Results.Ok(c)));
        bank.MapPost("/connections/{id:guid}/tan", async (Guid id, TanRequest body, HttpContext ctx, FinTsService fints) =>
            (await fints.SubmitTanAsync(ctx.Person().UserId, id, body, ctx.RequestAborted)).ToHttp(a => Results.Ok(a)));
        bank.MapPost("/connections/{id:guid}/poll", async (Guid id, HttpContext ctx, FinTsService fints) =>
            (await fints.PollAsync(ctx.Person().UserId, id, ctx.RequestAborted)).ToHttp(a => Results.Ok(a)));
        bank.MapPost("/connections/{id:guid}/cancel", async (Guid id, HttpContext ctx, FinTsService fints) =>
            (await fints.CancelAsync(ctx.Person().UserId, id, ctx.RequestAborted)).ToHttp(a => Results.Ok(a)));
        bank.MapPut("/connections/{id:guid}/pin", async (Guid id, PinRequest body, HttpContext ctx, StepUp stepUp, FinTsService fints) =>
        {
            if (await stepUp.RequireAsync(ctx, BankEndpoints.BankKeyPurpose, body.Current) is { Ok: false } refused) return refused.Error!.ToHttp();
            return (await fints.ChangePinAsync(ctx.Person().UserId, id, body, ctx.RequestAborted)).ToHttp(a => Results.Ok(a));
        });
    }
}
