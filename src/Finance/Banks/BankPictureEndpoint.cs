using Base.Core;
using Base.Web;

namespace Finance.Banks;

/// <summary>
/// The picture of a bank, served by the app itself (ARCHITECTURE 13.7): under the guard of <see cref="LegacyApi"/> like a merchant's picture, with the same headers. It is the installation's, not a person's, so every
/// person who may read may see it. An unknown key and a bank without a picture are "not found".
/// </summary>
// stopgap (move to base 1.0): the base has no guarded raw door for bytes, as for PictureEndpoint (C-14)
internal static class BankPictureEndpoint
{
    public static void MapBankPictures(this IEndpointRouteBuilder app) =>
        app.MapGet("/api/banks/pictures/{key}", async (string key, string? v, HttpContext ctx, BankPictures pictures) =>
        {
            var picture = await pictures.GetAsync(key, ctx.RequestAborted);
            if (picture is null) return Error.NotFound().ToHttp();
            var etag = $"\"{Convert.ToHexStringLower(picture.Sha256)}\"";
            var headers = ctx.Response.Headers;
            headers.XContentTypeOptions = "nosniff";
            headers.ContentSecurityPolicy = "default-src 'none'; sandbox";
            headers.ETag = etag;
            headers.CacheControl = v == picture.Version ? "private, max-age=31536000, immutable" : "private, max-age=0, must-revalidate";
            if (ctx.Request.Headers.IfNoneMatch == etag) return Results.StatusCode(StatusCodes.Status304NotModified);
            return Results.File(picture.Bytes, picture.ContentType);
        });
}
