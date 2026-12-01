using Base.Accounts;
using Base.Core;
using Base.Service;
using Base.Web;
using Finance.Accounts;
using Finance.Analysis;
using Finance.Audit;
using Finance.Balances;
using Finance.Banks;
using Finance.Bookings;
using Finance.Budgets;
using Finance.Categories;
using Finance.Collections;
using Finance.Contracts;
using Finance.Depot;
using Finance.Expected;
using Finance.Export;
using Finance.Forecast;
using Finance.Hints;
using Finance.Imports;
using Finance.Jobs;
using Finance.Loans;
using Finance.Merchants;
using Finance.Rates;
using Finance.Shares;
using Finance.Start;
using Finance.Tax;
using Finance.Transfers;
using Finance.Wealth;

namespace Finance;

// STOPGAP of the move to base 1.0 (docs/MOVE-1.0.md, decision 4): the JSON endpoints of 0.x stay mapped while their areas move into services and pages (M1 to M7). 1.0 has no guard for them any
// more (ApiGuard, RequireRole and WithMaxBody are gone with the 0.x kit), so this file brings the same checks back for exactly these endpoints and nothing else: SEC-04 (X-Base and the Origin of a changing
// request), the size of the body, the session and the permission (finance.read for a read, finance.write for a change), then the person for the handler. Each step of the move deletes what it moved;
// the file goes with the last one.

/// <summary>Marks an endpoint that the guard below covers (every endpoint mapped by <see cref="LegacyApi.MapLegacy"/>).</summary>
internal sealed record LegacyEndpoint;

/// <summary>The largest body an endpoint takes instead of the default of 64 KiB (an upload): counts only behind a session and the permission.</summary>
internal sealed record LegacyBodyLimit(long Bytes);

internal static class LegacyApi
{
    private const string IdentityKey = "finance.legacy.person";

    public static void MapLegacy(this WebApplication app)
    {
        app.UseMiddleware<LegacyGuard>();
        var api = app.MapGroup("").WithMetadata(new LegacyEndpoint());
        api.MapAccounts();
        api.MapBalances();
        api.MapBookings();
        api.MapCategories();
        api.MapMerchants();
        api.MapCollections();
        api.MapContracts();
        api.MapBudgets();
        api.MapExpected();
        api.MapAnalysis();
        api.MapForecast();
        api.MapHints();
        api.MapStart();
        api.MapTransfers();
        api.MapImports();
        api.MapBank();
        api.MapRates();
        api.MapLoans();
        api.MapAssets();
        api.MapWealth();
        api.MapDepots();
        api.MapShares();
        api.MapExport();
        api.MapJobs();
        api.MapTax();
    }

    /// <summary>The signed-in person of the guard (what <c>ctx.Person()</c> was in 0.x). Only behind the guard.</summary>
    public static SessionIdentity Person(this HttpContext ctx) =>
        ctx.Items[IdentityKey] as SessionIdentity ?? throw new InvalidOperationException("No session: this path is not guarded by the legacy guard.");

    public static string ClientIp(this HttpContext ctx) => ClientAddress.Key(ctx.Connection.RemoteIpAddress);

    internal static void SetPerson(HttpContext ctx, Caller c) =>
        ctx.Items[IdentityKey] = new SessionIdentity(c.UserId, c.Name, [c.Role], "", null, c.SessionId, c.ViaHub ? "hub" : null);

    /// <summary>The body limit of an upload (0.x <c>WithMaxBody</c>): from 1 byte to 1 GiB.</summary>
    public static T WithMaxBody<T>(this T builder, long bytes) where T : IEndpointConventionBuilder
    {
        if (bytes is <= 0 or > 1L << 30) throw new ArgumentOutOfRangeException(nameof(bytes), bytes, "A body limit is more than 0 and at most 1 GiB.");
        return builder.WithMetadata(new LegacyBodyLimit(bytes));
    }

    /// <summary>The endpoint runs only while the person confirmed it is them in the last five minutes (AUTH-15); else 403 <c>stepup.needed</c>.</summary>
    public static TBuilder RequireStepUp<TBuilder>(this TBuilder builder, string purpose) where TBuilder : IEndpointConventionBuilder =>
        builder.AddEndpointFilter(async (inv, next) =>
        {
            var done = await inv.HttpContext.RequestServices.GetRequiredService<StepUp>().RequireAsync(inv.HttpContext, purpose);
            return done.Ok ? await next(inv) : done.Error!.ToHttp();
        });
}

/// <summary>"Confirm it is you" before a dangerous step (AUTH-15) as 0.x had it: a proof sent with the request confirms first, a wrong one counts like a sign-in. The 1.0 way is a declaration on the service (<c>ServiceInfo(StepUp: ...)</c>).</summary>
public sealed class StepUp(AccountService accounts)
{
    public Task<Result> RequireAsync(HttpContext ctx, string purpose, string? proof = null) =>
        accounts.RequireConfirmedAsync(ctx.Person(), proof, ctx.ClientIp(), purpose, ctx.RequestAborted);
}

/// <summary>The guard of the 0.x endpoints (SEC-03, SEC-04), as <c>ApiGuard</c> was: the order is the same as the base's service endpoints, the answers are the same shape.</summary>
internal sealed class LegacyGuard(RequestDelegate next, AppId app)
{
    private const long MaxSmallBody = 64 * 1024;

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
        var caller = await scope.ResolveCallerAsync(request.Cookies[Cookies.SessionName(app, request.IsHttps)], ctx.RequestAborted);
        if (scope.NewSessionToken is { } fresh) ctx.Response.Cookies.Append(Cookies.SessionName(app, request.IsHttps), fresh, Cookies.Options(request, TimeSpan.FromDays(Cookies.SessionDays)));
        if (caller is null) { await HttpErrors.WriteAsync(ctx, Error.Unauthorized()); return; }
        if (!scope.Allows(changes ? FinanzenHost.Perm.Write : FinanzenHost.Perm.Read)) { await HttpErrors.WriteAsync(ctx, Error.Forbidden()); return; }
        // the body limit comes after the session and the permission (as in 0.x): a larger limit the endpoint declares counts only behind them, an anonymous caller never gets it and never has a body read
        var max = endpoint.Metadata.GetMetadata<LegacyBodyLimit>()?.Bytes ?? MaxSmallBody;
        if (!Limit(ctx, max)) { await HttpErrors.WriteAsync(ctx, TooLarge); return; }
        LegacyApi.SetPerson(ctx, caller);
        // a body that is too large or not the shape the endpoint reads is the JSON error of 0.x, not the page of the base's error boundary (that one is for pages)
        try { await next(ctx); }
        catch (BadHttpRequestException e) when (!ctx.Response.HasStarted)
        {
            await HttpErrors.WriteAsync(ctx, e.StatusCode == StatusCodes.Status413PayloadTooLarge ? TooLarge : Error.Invalid("invalid", "The request is not valid."));
        }
    }

    /// <summary>The body is cut off at the limit however it is sent (a declared length over it is refused at once).</summary>
    private static bool Limit(HttpContext ctx, long max)
    {
        var request = ctx.Request;
        if (request.ContentLength > max) return false;
        if (ctx.Features.Get<Microsoft.AspNetCore.Http.Features.IHttpMaxRequestBodySizeFeature>() is { IsReadOnly: false } feature) feature.MaxRequestBodySize = max;
        request.Body = new LimitedBody(request.Body is LimitedBody l ? l.Inner : request.Body, max);
        return true;
    }

    private static readonly Error TooLarge = new(ErrorKind.TooLarge, "too_large", "The request is too large.");
}
