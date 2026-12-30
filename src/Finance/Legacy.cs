using Base.Accounts;
using Base.Core;
using Base.Service;
using Base.Web;
using Finance.Banks;
using Finance.Merchants;

namespace Finance;

// STOPGAP: the base has no guarded raw door for bytes (C-14), so the two picture addresses of Finanzen are mapped here, with the checks a service gets: security headers, the session, the permission
// (finance.read; finance.write and the checks of SEC-04 for anything that would change), then the person for the handler. It goes when the base has that door (docs/BASE-SWITCH.md).

/// <summary>Marks an endpoint that the guard below covers (every endpoint mapped by <see cref="LegacyApi.MapLegacy"/>).</summary>
internal sealed record LegacyEndpoint;

internal static class LegacyApi
{
    private const string IdentityKey = "finance.legacy.person";

    public static void MapLegacy(this WebApplication app)
    {
        app.UseMiddleware<LegacyGuard>();
        var api = app.MapGroup("").WithMetadata(new LegacyEndpoint());
        api.MapPictures();
        api.MapBankPictures();
    }

    /// <summary>The signed-in person of the guard. Only behind the guard.</summary>
    public static SessionIdentity Person(this HttpContext ctx) =>
        ctx.Items[IdentityKey] as SessionIdentity ?? throw new InvalidOperationException("No session: this path is not guarded by the legacy guard.");

    internal static void SetPerson(HttpContext ctx, Caller c) =>
        ctx.Items[IdentityKey] = new SessionIdentity(c.UserId, c.Name, [c.Role], "", null, c.SessionId, c.ViaHub ? "hub" : null);
}

/// <summary>The guard of these addresses (SEC-03, SEC-04): the order is the same as the base's service endpoints, the answers are the same shape.</summary>
internal sealed class LegacyGuard(RequestDelegate next, AppId app)
{
    public async Task InvokeAsync(HttpContext ctx)
    {
        var endpoint = ctx.GetEndpoint();
        if (endpoint?.Metadata.GetMetadata<LegacyEndpoint>() is null) { await next(ctx); return; }
        var request = ctx.Request;
        var changes = !HttpMethods.IsGet(request.Method) && !HttpMethods.IsHead(request.Method);
        Base.Service.SecurityHeaders.Apply(ctx);
        ctx.Response.Headers.CacheControl = "no-store";
        if (changes && (request.Headers[RequestChecks.Header] != "1" || !RequestChecks.SameOrigin(request) || !RequestChecks.FetchSiteOk(request)))
        {
            await HttpErrors.WriteAsync(ctx, Error.Forbidden("request.refused", "Request refused."));
            return;
        }
        var scope = ctx.RequestServices.GetRequiredService<RequestScope>();
        // the base's own reading: in a window of the desk (JulOS) the session is the framed cookie, never only the normal one
        var read = Cookies.ReadSession(app, request);
        var caller = await scope.ResolveCallerAsync(read.Value, ctx.RequestAborted);
        if (scope.NewSessionToken is { } fresh) Cookies.WriteSession(ctx.Response, request, app, fresh, read.Framed);
        if (caller is null) { await HttpErrors.WriteAsync(ctx, Error.Unauthorized()); return; }
        if (!scope.Allows(changes ? FinanzenHost.Perm.Write : FinanzenHost.Perm.Read)) { await HttpErrors.WriteAsync(ctx, Error.Forbidden()); return; }
        LegacyApi.SetPerson(ctx, caller);
        await next(ctx);
    }
}
