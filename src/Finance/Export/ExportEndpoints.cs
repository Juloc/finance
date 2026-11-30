using System.IO.Pipelines;
using Base.Accounts;
using Base.Core;
using Base.Data;
using Base.Web;
using Base.Web.Auth;
using Finance.Accounts;
using Finance.Audit;
using Finance.Jobs;
using Npgsql;

namespace Finance.Export;

/// <summary>
/// The export and its restore (ARCHITECTURE 18.6). An export is a POST that answers the ZIP itself, streamed and never kept; it asks for a <b>fresh</b> proof that it is the person (AUTH-15). The restore
/// takes the file as the body, so it has its own body limit (SEC-04); it plans first and applies the same file again with the digest of the plan.
/// </summary>
internal static class ExportEndpoints
{
    /// <summary>The body limit of the two upload routes: the largest file and a little more.</summary>
    private const long MaxBody = 256L * 1024 * 1024 + 64 * 1024;

    public static void MapExport(this IEndpointRouteBuilder app)
    {
        app.MapGet("/api/export/info", async (HttpContext ctx, NpgsqlDataSource db) => Results.Ok(await InfoAsync(db, ctx.Person().UserId, ctx.RequestAborted)));

        app.MapPost("/api/export", async (HttpContext ctx, ExportWriter writer, ExportLimiter limiter, ExportLimits limits, AccountService accounts, StepUp stepUp, NpgsqlDataSource db, AppAuditStore audit, TimeProvider time) =>
        {
            var who = ctx.Person();
            // the base's window is five minutes: this app asks for the younger proof itself until the base can say "this once" (a stopgap, ARCHITECTURE 18.3)
            if (await stepUp.RequireAsync(ctx, "export") is { Ok: false } refused) return refused.Error!.ToHttp();
            if (await accounts.StepUpStateAsync(who, ctx.RequestAborted) is not { Until: { } until } || time.GetUtcNow() - (until - AccountService.StepUpWindow) > limits.FreshProof)
                return Error.Forbidden("stepup.needed", "Confirm it is you first.").ToHttp();
            await using var hold = await PersonLock.TryHoldScanAsync(db, who.UserId, ctx.RequestAborted, "export");
            if (hold is null) return Error.Conflict("export.running", "An export or a restore of yours is running.").ToHttp();
            if (limiter.Try(who.UserId, limits.PerHour) is > 0 and var wait) return new Error(ErrorKind.TooMany, "export.rate_limited", "Too many exports. Try again later.", RetryAfter: wait).ToHttp();

            using var job = ctx.Job();
            ctx.Response.ContentType = "application/zip";
            ctx.Response.Headers.ContentDisposition = $"attachment; filename=\"finanzen-export-{time.GetUtcNow():yyyy-MM-dd}.zip\"";
            ctx.Response.Headers.CacheControl = "no-store";
            ctx.Response.Headers.XContentTypeOptions = "nosniff";
            ctx.Features.Get<Microsoft.AspNetCore.Http.Features.IHttpResponseBodyFeature>()?.DisableBuffering();

            // the ZIP is written by a thread of its own into a pipe that the answer reads from: a slow reader holds the writer back, so nothing is ever kept.
            // When the answer ends early (the client left) the pipe is completed and the writer told to stop, so no snapshot, connection or lock stays held by a writer that waits for a reader that is gone.
            using var stop = CancellationTokenSource.CreateLinkedTokenSource(ctx.RequestAborted);
            var pipe = new Pipe(new PipeOptions(pauseWriterThreshold: 256 * 1024, resumeWriterThreshold: 64 * 1024));
            var producer = Task.Run(async () =>
            {
                try
                {
                    var result = await writer.WriteAsync(who.UserId, pipe.Writer.AsStream(), stop.Token, job);
                    await pipe.Writer.CompleteAsync(result.Ok ? null : new ExportFailed(result.Error!.Code));
                    return result;
                }
                catch (Exception e)
                {
                    await pipe.Writer.CompleteAsync(e);
                    throw;
                }
            });
            try
            {
                await pipe.Reader.CopyToAsync(ctx.Response.Body, stop.Token);
                var done = await producer;
                await db.InTransactionAsync((conn, tx) => audit.AddAsync(conn, tx, who.UserId, "export.written", null, Detail(done.Value), CancellationToken.None));
            }
            catch (Exception e)
            {
                await stop.CancelAsync();
                await pipe.Reader.CompleteAsync(e);
                try { await producer; } catch { /* the reason is the code that is written below, never the text of an exception */ }
                // a ZIP that was cut has no manifest; the connection is dropped so that no client takes it for a finished one
                var code = e is ExportFailed failed ? failed.Code : e is OperationCanceledException ? "cancelled" : "failed";
                await db.InTransactionAsync((conn, tx) => audit.AddAsync(conn, tx, who.UserId, "export.failed", null, new Dictionary<string, string> { ["code"] = code }, CancellationToken.None));
                ctx.Abort();
            }
            return Results.Empty;
        });

        app.MapPost("/api/export/import/plan", (HttpContext ctx, ExportRestore restore, ExportLimits limits, ExportLimiter limiter, NpgsqlDataSource db) => RestoreAsync(ctx, restore, limits, limiter, db, null, false)).RequireStepUp("export.import").WithMaxBody(MaxBody);
        app.MapPost("/api/export/import/apply", (string? digest, HttpContext ctx, ExportRestore restore, ExportLimits limits, ExportLimiter limiter, NpgsqlDataSource db) => RestoreAsync(ctx, restore, limits, limiter, db, digest, true)).RequireStepUp("export.import").WithMaxBody(MaxBody);
    }

    /// <summary>An export that ended with one of its own codes (the snapshot ran too long): the audit names the code, never the text of an exception.</summary>
    private sealed class ExportFailed(string code) : Exception(code)
    {
        public string Code { get; } = code;
    }

    private static Dictionary<string, string> Detail(ExportResult r)
    {
        var detail = r.Rows.ToDictionary(x => x.Key, x => x.Value.ToString());
        detail["bytes"] = r.Bytes.ToString();
        return detail;
    }

    private static async Task<IResult> RestoreAsync(HttpContext ctx, ExportRestore restore, ExportLimits limits, ExportLimiter limiter, NpgsqlDataSource db, string? digest, bool apply)
    {
        var who = ctx.Person();
        if (apply && string.IsNullOrEmpty(digest)) return new Error(ErrorKind.Invalid, "validation", "The digest of the plan is needed.", new Dictionary<string, string> { ["digest"] = "required" }).ToHttp();
        await using var hold = await PersonLock.TryHoldScanAsync(db, who.UserId, ctx.RequestAborted, "export");
        if (hold is null) return Error.Conflict("export.running", "An export or a restore of yours is running.").ToHttp();
        using var job = ctx.Job();
        job.Step("reading");
        var opened = await ExportFile.OpenAsync(ctx.Request.Body, limits, ctx.RequestAborted);
        if (!opened.Ok) return opened.Error!.ToHttp();
        using var file = opened.Value;
        // a file that is a readable export costs a whole restore, dry runs too: those are counted (a file that is refused above cost no more than its upload)
        if (limiter.Try(who.UserId, limits.RestoresPerHour, "restore") is > 0 and var wait) return new Error(ErrorKind.TooMany, "export.rate_limited", "Too many restores. Try again later.", RetryAfter: wait).ToHttp();
        job.Step(apply ? "applying" : "checking");
        var run = await restore.RunAsync(who.UserId, file, apply ? digest : null, ctx.RequestAborted, job);
        if (!run.Ok) return run.Error!.ToHttp();
        if (apply && !run.Value.Applied)
            return Results.Json(new { error = "export.digest_changed", message = "The file or your data is not what the plan was made from.", plan = run.Value.Plan }, statusCode: 409);
        return Results.Ok(run.Value.Plan);
    }

    /// <summary>What an export would hold (the number of rows of the main kinds) and when the last one was written, so the page can say "12 304 Buchungen" before it asks.</summary>
    private static async Task<object> InfoAsync(NpgsqlDataSource db, Guid userId, CancellationToken ct)
    {
        string[] kinds = ["accounts", "bookings", "categories", "merchants", "category_rules", "collections", "contracts", "budgets", "loans", "assets", "securities", "depot_trades"];
        var counts = new Dictionary<string, long>();
        foreach (var kind in kinds)
        {
            var table = ExportKinds.All.Single(k => k.Name == kind).Table;
            counts[kind] = Convert.ToInt64(await db.ScalarAsync<long>($"select count(*) from \"{table}\" where user_id = $1", ct, userId));
        }
        var last = await db.ScalarAsync<DateTime?>("select max(at) from app_audit where user_id = $1 and action = 'export.written'", ct, userId);
        return new { counts, lastExport = last is { } at ? new DateTimeOffset(DateTime.SpecifyKind(at, DateTimeKind.Utc)) : (DateTimeOffset?)null };
    }
}
