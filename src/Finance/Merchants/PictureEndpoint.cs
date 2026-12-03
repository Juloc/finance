using Base.Core;
using Base.Web;
using Base.Web.Settings;
using Finance.Shares;

namespace Finance.Merchants;

/// <summary>
/// The merchant's picture, served by the app itself (ARCHITECTURE 13.7): the exact type it was checked as, <c>nosniff</c>, a policy that lets nothing run, a private cache; <c>v</c> is the version in the page's address.
/// It is bytes, not a page and not JSON, so it is the one raw endpoint of Finanzen (under the guard of <see cref="LegacyApi"/>: the session and the permission). The picture of a merchant a shared booking names is served to the person it
/// is shared with, from the owner's slot (ARCHITECTURE 17.1); nothing else of that merchant is.
/// </summary>
// stopgap (move to base 1.0): the base has no guarded raw door for bytes (RawDoors lists its own); named to the base chief (C-14)
internal static class PictureEndpoint
{
    public static void MapPictures(this IEndpointRouteBuilder app) =>
        app.MapGet("/api/merchants/{id:guid}/picture", async (Guid id, string? v, HttpContext ctx, PictureStore pictures, SharedReadStore shared) =>
        {
            var userId = ctx.Person().UserId;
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
}

/// <summary>The one setting of the merchants: whether the app may fetch logos at all.</summary>
public static class MerchantSettings
{
    public const string LogoFetch = "merchants.logo_fetch";
    public static readonly SettingRule Rule = SettingRule.Bool(LogoFetch, SettingScope.Instance);
}
