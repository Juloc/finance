using Base.Core;
using Base.Web;
using Base.Web.Auth;
using Base.Web.Settings;
using Finance.Shares;
using Microsoft.Net.Http.Headers;

namespace Finance.Merchants;

public sealed record MerchantRequest(string? Name, int? Color, string? Icon, Guid? CategoryId, string[]? Spellings);
public sealed record SpellingRequest(string? Text);
public sealed record ProposalRequest(string? Spelling, bool? Accept);
public sealed record FetchRequest(string? Domain);
public sealed record MergeMerchantRequest(Guid? TargetId);

/// <summary>The merchants, their spellings and proposals, and their pictures (ARCHITECTURE 13.5, 13.7). Another person's merchant is "not found", never "forbidden".</summary>
internal static class MerchantEndpoints
{
    private const int MaxName = 100, MaxSpelling = 200;

    public static void MapMerchants(this IEndpointRouteBuilder app)
    {
        // a person's merchants are a short list the page keeps whole (ARCHITECTURE 13.5), so it is not paged; lite is what the booking list keeps in memory
        app.MapGet("/api/merchants", async (bool? lite, HttpContext ctx, MerchantStore merchants) =>
        {
            var all = await merchants.ListAsync(ctx.Person().UserId, ctx.RequestAborted);
            return Results.Ok(new { items = lite == true ? all.Select(m => new { m.Id, m.Name, m.Color, m.Icon, m.PictureVersion }).ToArray<object>() : [.. all] });
        });

        app.MapGet("/api/merchants/proposals", async (HttpContext ctx, MerchantStore merchants) =>
            Results.Ok(new { items = await merchants.CommonWithoutMerchantAsync(ctx.Person().UserId, ctx.RequestAborted) }));

        app.MapPost("/api/merchants", async (MerchantRequest body, HttpContext ctx, MerchantStore merchants) =>
        {
            if (Fields(body, out var error) is not { } fields) return error!.ToHttp();
            return (await merchants.CreateAsync(ctx.Person().UserId, fields, ctx.RequestAborted)).ToHttp(m => Results.Ok(m));
        });

        app.MapGet("/api/merchants/{id:guid}", async (Guid id, HttpContext ctx, MerchantStore merchants) =>
            await merchants.GetAsync(ctx.Person().UserId, id, ctx.RequestAborted) is { } m ? Results.Ok(m) : Error.NotFound().ToHttp());

        app.MapPut("/api/merchants/{id:guid}", async (Guid id, MerchantRequest body, HttpContext ctx, MerchantStore merchants) =>
        {
            if (Fields(body, out var error) is not { } fields) return error!.ToHttp();
            return (await merchants.UpdateAsync(ctx.Person().UserId, id, fields, ctx.RequestAborted)).ToHttp(m => Results.Ok(m));
        });

        app.MapDelete("/api/merchants/{id:guid}", async (Guid id, HttpContext ctx, MerchantStore merchants) =>
            (await merchants.DeleteAsync(ctx.Person().UserId, id, ctx.RequestAborted)).ToHttp());

        app.MapPost("/api/merchants/{id:guid}/merge", async (Guid id, MergeMerchantRequest body, HttpContext ctx, MerchantStore merchants) =>
        {
            if (body.TargetId is not { } target) { var v = new Validator(); v.Fail("targetId", Validator.Required); return v.Error!.ToHttp(); }
            return (await merchants.MergeAsync(ctx.Person().UserId, id, target, ctx.RequestAborted)).ToHttp();
        });

        app.MapPost("/api/merchants/{id:guid}/spellings", async (Guid id, SpellingRequest body, HttpContext ctx, MerchantStore merchants) =>
        {
            var v = new Validator();
            var text = v.Text("text", body.Text, MaxSpelling);
            if (v.Error is { } error) return error.ToHttp();
            return (await merchants.AddSpellingAsync(ctx.Person().UserId, id, text, ctx.RequestAborted)).ToHttp(m => Results.Ok(m));
        });

        app.MapDelete("/api/merchants/{id:guid}/spellings", async (Guid id, string? spelling, HttpContext ctx, MerchantStore merchants) =>
        {
            var v = new Validator();
            var text = v.Text("spelling", spelling, MaxSpelling);
            if (v.Error is { } error) return error.ToHttp();
            return (await merchants.RemoveSpellingAsync(ctx.Person().UserId, id, text, ctx.RequestAborted)).ToHttp(m => Results.Ok(m));
        });

        app.MapPost("/api/merchants/{id:guid}/proposals", async (Guid id, ProposalRequest body, HttpContext ctx, MerchantStore merchants) =>
        {
            var v = new Validator();
            var spelling = v.Text("spelling", body.Spelling, MaxSpelling);
            if (v.Error is { } error) return error.ToHttp();
            return (await merchants.AnswerProposalAsync(ctx.Person().UserId, id, spelling, body.Accept ?? false, ctx.RequestAborted)).ToHttp(m => Results.Ok(m));
        });

        // the picture is served by the app itself, with the exact type, nosniff and a policy that lets nothing run (ARCHITECTURE 13.7); `v` is the version in the page's address
        app.MapGet("/api/merchants/{id:guid}/picture", async (Guid id, string? v, HttpContext ctx, PictureStore pictures, SharedReadStore shared) =>
        {
            var userId = ctx.Person().UserId;
            // the picture of a merchant a shared booking names is served to the person it is shared with, from the owner's slot (ARCHITECTURE 17.1); nothing else of that merchant is
            var picture = await pictures.GetAsync(userId, id, ctx.RequestAborted);
            if (picture is null && await shared.MerchantOwnerAsync(userId, id, ctx.RequestAborted) is { } owner) picture = await pictures.GetAsync(owner, id, ctx.RequestAborted);
            if (picture is null) return Error.NotFound().ToHttp();
            var etag = $"\"{Convert.ToHexStringLower(picture.Sha256)}\"";
            var headers = ctx.Response.Headers;
            headers.XContentTypeOptions = "nosniff";
            headers.ContentSecurityPolicy = "default-src 'none'; sandbox";
            headers.ETag = etag;
            headers.CacheControl = v == picture.Version ? "private, max-age=31536000, immutable" : "private, max-age=0, must-revalidate";
            if (ctx.Request.Headers.IfNoneMatch == etag) return Results.StatusCode(StatusCodes.Status304NotModified);
            return Results.File(picture.Bytes, picture.ContentType);
        }).SharedAction(SharedAction.Read);

        app.MapPut("/api/merchants/{id:guid}/picture", async (Guid id, HttpContext ctx, MerchantStore merchants, PictureStore pictures) =>
        {
            var userId = ctx.Person().UserId;
            if (!await merchants.ExistsAsync(userId, id, ctx.RequestAborted)) return Error.NotFound().ToHttp();
            using var kept = new MemoryStream();
            var buffer = new byte[16 * 1024];
            int n;
            while ((n = await ctx.Request.Body.ReadAsync(buffer, ctx.RequestAborted)) > 0)
            {
                kept.Write(buffer, 0, n);
                if (kept.Length > PictureCheck.MaxBytes) return new Error(ErrorKind.TooLarge, "picture.too_large", "The picture is larger than 256 KB.").ToHttp();
            }
            var bytes = kept.ToArray();
            var (facts, refusal) = PictureCheck.Check(bytes, fetched: false);
            if (facts is null) return Error.Invalid(refusal!, "That picture cannot be used.").ToHttp();
            return (await pictures.SetAsync(userId, id, bytes, facts, "upload", null, ctx.RequestAborted)).ToHttp(p => Results.Ok(new { version = p.Version }));
        }).WithMaxBody(PictureCheck.MaxBytes + 1024);

        app.MapDelete("/api/merchants/{id:guid}/picture", async (Guid id, HttpContext ctx, PictureStore pictures) =>
            (await pictures.RemoveAsync(ctx.Person().UserId, id, ctx.RequestAborted)).ToHttp());

        app.MapPost("/api/merchants/{id:guid}/picture/fetch", async (Guid id, FetchRequest body, HttpContext ctx, MerchantStore merchants, PictureStore pictures, PictureFetcher fetcher, SettingsStore settings) =>
        {
            var userId = ctx.Person().UserId;
            if (!await merchants.ExistsAsync(userId, id, ctx.RequestAborted)) return Error.NotFound().ToHttp();
            // an administrator can switch every call of this kind off (OPS-03)
            if ((await settings.GetInstanceAsync(ctx.RequestAborted)).TryGetValue(MerchantSettings.LogoFetch, out var on) && on == "false")
                return Error.Conflict("picture.fetch_off", "Fetching logos is switched off on this installation.").ToHttp();
            var fetched = await fetcher.FetchAsync(userId, body.Domain, ctx.RequestAborted);
            if (!fetched.Ok) return fetched.Error!.ToHttp();
            var (bytes, facts, host) = fetched.Value;
            return (await pictures.SetAsync(userId, id, bytes, facts, "fetched", host, ctx.RequestAborted)).ToHttp(p => Results.Ok(new { version = p.Version, host }));
        });
    }

    private static MerchantFields? Fields(MerchantRequest b, out Error? error)
    {
        var v = new Validator();
        var name = v.Text("name", b.Name, MaxName);
        if (b.Color is { } c && c is < 0 or > 9) v.Fail("color", Validator.OutOfRange);
        if (!string.IsNullOrEmpty(b.Icon) && !Categories.CategoryDefaults.Symbols.Contains(b.Icon)) v.Fail("icon", Validator.NotValid);
        var spellings = (b.Spellings ?? []).Select(s => v.Text("spellings", s, MaxSpelling)).ToArray();
        if (spellings.Length > MerchantStore.MaxSpellings) v.Fail("spellings", Validator.OutOfRange);
        error = v.Error;
        return v.Ok ? new MerchantFields(name, b.Color, string.IsNullOrEmpty(b.Icon) ? null : b.Icon, b.CategoryId, spellings) : null;
    }
}

/// <summary>The one setting of the merchants: whether the app may fetch logos at all.</summary>
public static class MerchantSettings
{
    public const string LogoFetch = "merchants.logo_fetch";
    public static readonly SettingRule Rule = SettingRule.Bool(LogoFetch, SettingScope.Instance);
}
