using Base.Core;
using Base.Service;
using Base.Web;
using Finance.Jobs;
using Finance.Services;

namespace Finance.Export;

/// <summary>
/// The one address that answers a file, not a page: the export a job made, sent (<c>GET /settings/data/export/{id}/file</c>) with <c>attachment</c>, <c>no-store</c> and <c>nosniff</c>, and deleted from the disk when it was
/// sent whole. The base has pages and JSON services and no answer that is a file, so this is the app's own endpoint, guarded as a page is: a session, the permission, and the job must be the person's own (another person's id is "not found",
/// DATA-03). The file is ZIP-streamed from the disk: nothing of it is held in memory (the ceiling of docs/DECISIONS.md). Stopgap of base 1.x: "a service whose answer is a file".
/// </summary>
internal static class ExportDownloadEndpoint
{
    public static void MapExportDownload(this IEndpointRouteBuilder app) =>
        app.MapGet("/settings/data/export/{id:guid}/file", async (Guid id, HttpContext ctx, RequestScope scope, JobRegistry jobs, AppId app) =>
        {
            Base.Service.SecurityHeaders.Apply(ctx);
            var request = ctx.Request;
            var caller = await scope.ResolveCallerAsync(request.Cookies[Cookies.SessionName(app, request.IsHttps)], ctx.RequestAborted);
            if (scope.NewSessionToken is { } fresh) ctx.Response.Cookies.Append(Cookies.SessionName(app, request.IsHttps), fresh, Cookies.Options(request, TimeSpan.FromDays(Cookies.SessionDays)));
            if (caller is null) return Error.Unauthorized().ToHttp();
            if (!scope.Allows(FinanzenHost.Perm.Write)) return Error.Forbidden().ToHttp();
            if (jobs.Find(caller.UserId, id)?.Result is not ExportDownload file) return Error.NotFound().ToHttp();
            ctx.Response.Headers.CacheControl = "no-store";
            ctx.Response.Headers.XContentTypeOptions = "nosniff";
            ctx.Response.Headers.ContentDisposition = $"attachment; filename=\"{file.Name}\"";
            ctx.Response.ContentType = "application/zip";
            ctx.Response.ContentLength = file.Bytes;
            await using (var stream = new FileStream(file.Path, new FileStreamOptions { Mode = FileMode.Open, Access = FileAccess.Read, Share = FileShare.Read, Options = FileOptions.SequentialScan, BufferSize = 64 * 1024 }))
                await stream.CopyToAsync(ctx.Response.Body, ctx.RequestAborted);
            // the file goes only once it was sent whole: an aborted copy leaves it with its job (it still expires with the job), so a retry works
            jobs.Take<ExportDownload>(caller.UserId, id)?.Dispose();
            return Results.Empty;
        }).ExcludeFromDescription();
}
