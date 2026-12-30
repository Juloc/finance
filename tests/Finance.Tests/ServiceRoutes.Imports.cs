using System.Collections.Specialized;
using System.Net;
using System.Text.Json;
using System.Text.RegularExpressions;
using Base.Core;
using Base.Service;
using Finance.Export;
using Finance.Imports;
using Finance.Jobs;
using Finance.Services;
using Microsoft.Extensions.DependencyInjection;

namespace Finance.Tests;

/// <summary>A file of an upload as the page posts it: its name, its bytes and the form fields beside it.</summary>
public sealed record UploadBody(string FileName, byte[] Bytes, (string Name, string Value)[] Fields);

/// <summary>A restore's file as the page posts it.</summary>
public sealed record RestoreBody(byte[] Zip, bool Cut = false);

/// <summary>An upload that breaks off while it is read (the connection was cut).</summary>
internal sealed class CutStream : MemoryStream
{
    public override int Read(byte[] buffer, int offset, int count) => throw new IOException("cut");
    public override int Read(Span<byte> buffer) => throw new IOException("cut");
    public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken ct = default) => throw new IOException("cut");
    public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken ct) => throw new IOException("cut");
}

/// <summary>
/// What the addresses of the import, the export and the jobs were in 0.x (the second step of the move), as the services and the jobs the pages of 1.0 use: a test host starts the same service as a person with the same session, waits for the job the
/// page would show the progress of, and answers in the shape the test was written against. Nothing is weaker than before: the guard is the framework's, the rules under it are the ones the endpoints had, and the jobs are the real jobs.
/// </summary>
public sealed partial class ServiceRoutes
{
    public static readonly string[] ImportAddresses =
    [
        "GET /api/imports?limit&cursor", "POST /api/imports", "PUT /api/imports/{id:guid}/accounts", "GET /api/imports/{id:guid}/rows?show&limit&cursor",
        "POST /api/imports/{id:guid}/apply", "POST /api/imports/{id:guid}/replay", "POST /api/imports/{id:guid}/rollback",
        "GET /api/jobs/{id:guid}", "GET /api/export/info", "POST /api/export", "POST /api/export/import/plan", "POST /api/export/import/apply?digest",
    ];

    [GeneratedRegex(@"^/api/(imports|jobs|export)(?:/([0-9a-fA-F-]{36}))?(?:/([a-z/]+))?$")]
    private static partial Regex M2Path();

    private Task<(HttpStatusCode Status, JsonElement Body)>? TryM2(string cookie, HttpMethod method, string path, NameValueCollection query, object? body)
    {
        var m = M2Path().Match(path);
        if (!m.Success) return null;
        var id = m.Groups[2].Success ? Guid.Parse(m.Groups[2].Value) : (Guid?)null;
        var tail = m.Groups[3].Success ? m.Groups[3].Value : "";
        var key = $"{method.Method} {m.Groups[1].Value}{(id is null ? "" : "/{id}")}{(tail == "" ? "" : "/" + tail)}";
        return key switch
        {
            "GET imports" => RunAsync(cookie, async (scope, sp) => Answer(await scope.Run(sp.GetRequiredService<ReadImportRuns>(), new ImportRunsQuery(query["cursor"], int.TryParse(query["limit"], out var l) ? l : null), CancellationToken.None))),
            "POST imports" => RunAsync(cookie, (scope, sp) => UploadAsync(scope, sp, body as UploadBody ?? new UploadBody("", [], []))),
            "PUT imports/{id}/accounts" => RunAsync(cookie, (scope, sp) => MapAsync(scope, sp, id!.Value, Json2<MappingBody>(body))),
            "GET imports/{id}/rows" => RunAsync(cookie, async (scope, sp) => Answer(await scope.Run(sp.GetRequiredService<ReadImportRows>(), new ImportRowsQuery(id!.Value, query["show"], query["cursor"], int.TryParse(query["limit"], out var l) ? l : null), CancellationToken.None))),
            "POST imports/{id}/replay" => RunAsync(cookie, (scope, sp) => ReplayAsync(scope, sp, id!.Value)),
            "POST imports/{id}/apply" => RunAsync(cookie, (scope, sp) => ApplyAsync(scope, sp, id!.Value, Json2<ApplyBody>(body))),
            "POST imports/{id}/rollback" => RunAsync(cookie, (scope, sp) => RollbackAsync(scope, sp, id!.Value)),
            "GET jobs/{id}" => RunAsync(cookie, async (scope, sp) => Answer(await scope.Run(sp.GetRequiredService<ReadJob>(), new ById(id!.Value), CancellationToken.None), v => new { v.State, v.Step, v.Done, v.Total })),
            "GET export/info" => RunAsync(cookie, async (scope, sp) => Answer(await scope.Run(sp.GetRequiredService<ReadExportInfo>(), default, CancellationToken.None))),
            "POST export" => RunAsync(cookie, async (scope, sp) => Answer(await scope.Run(sp.GetRequiredService<StartExport>(), default, CancellationToken.None), jobId => new { id = jobId })),
            "POST export/import/plan" => RunAsync(cookie, (scope, sp) => RestoreAsync(scope, sp, (body as RestoreBody)?.Zip ?? [], null, (body as RestoreBody)?.Cut ?? false)),
            "POST export/import/apply" => RunAsync(cookie, (scope, sp) => RestoreAsync(scope, sp, (body as RestoreBody)?.Zip ?? [], query["digest"] ?? "", (body as RestoreBody)?.Cut ?? false)),
            _ => null,
        };
    }

    public sealed record MappingBody(MappingAccount[]? Accounts);
    public sealed record MappingAccount(string? SourceKey, Guid? AccountId);
    public sealed record ApplyBody(string? Digest, int[]? Keep);

    private static T Json2<T>(object? body) => JsonSerializer.SerializeToElement(body, Json).Deserialize<T>(Json)!;

    private static (HttpStatusCode Status, JsonElement Body) Answer<T>(Result<T> result) => Answer(result, v => v);

    private static (HttpStatusCode Status, JsonElement Body) Answer<T>(Result<T> result, Func<T, object?> shape) =>
        result.Ok ? (HttpStatusCode.OK, JsonSerializer.SerializeToElement(shape(result.Value), Json)) : Fail(result.Error!);

    /// <summary>The job the person started, waited for until it ended (the page shows its progress meanwhile): how it ended, and the error of a job that failed.</summary>
    private static async Task<(JobView View, Error? Failure)> EndAsync(IServiceProvider sp, Guid userId, Guid job)
    {
        var jobs = sp.GetRequiredService<JobRegistry>();
        var until = DateTime.UtcNow.AddMinutes(5);
        while (DateTime.UtcNow < until)
        {
            if (jobs.Find(userId, job) is { State: not "running" } view) return (view, jobs.Failure(userId, job));
            await Task.Delay(10);
        }
        throw new TimeoutException("A job did not end in five minutes.");
    }

    private async Task<(HttpStatusCode Status, JsonElement Body)> UploadAsync(RequestScope scope, IServiceProvider sp, UploadBody upload)
    {
        if (scope.Caller is not { } caller) return Fail(Error.Unauthorized());
        string? Field(string name) => upload.Fields.FirstOrDefault(f => f.Name == name).Value;
        var v = new Validator();
        Guid? accountId = null;
        if (Field("accountId") is { Length: > 0 } text)
        {
            if (Guid.TryParse(text, out var parsed)) accountId = parsed;
            else v.Fail("accountId", Validator.NotValid);
        }
        if (upload.Bytes.Length == 0) v.Fail("file", Validator.Required);
        if (v.Error is { } wrong) return Fail(wrong);
        var started = await scope.Run(sp.GetRequiredService<StartImportUpload>(), new ImportUploadIn(upload.Bytes, upload.FileName, accountId, Field("roles"), null), CancellationToken.None);
        if (!started.Ok) return Fail(started.Error!);
        var (view, failure) = await EndAsync(sp, caller.UserId, started.Value);
        if (failure is not null) return Fail(failure);
        return view.Outcome == "columns"
            ? Answer(await scope.Run(sp.GetRequiredService<ReadImportColumns>(), new ById(started.Value), CancellationToken.None))
            : Answer(await scope.Run(sp.GetRequiredService<ReadImportDryRun>(), new ById(started.Value), CancellationToken.None));
    }

    /// <summary>"Neu einlesen": the kept file (or the run made from it) read again, and the new dry run it makes.</summary>
    private async Task<(HttpStatusCode Status, JsonElement Body)> ReplayAsync(RequestScope scope, IServiceProvider sp, Guid kept)
    {
        if (scope.Caller is not { } caller) return Fail(Error.Unauthorized());
        var started = await scope.Run(sp.GetRequiredService<StartImportReplay>(), new ById(kept), CancellationToken.None);
        if (!started.Ok) return Fail(started.Error!);
        var (_, failure) = await EndAsync(sp, caller.UserId, started.Value);
        if (failure is not null) return Fail(failure);
        var dry = Answer(await scope.Run(sp.GetRequiredService<ReadImportDryRun>(), new ById(started.Value), CancellationToken.None));
        return (dry.Status, dry.Body);
    }

    private async Task<(HttpStatusCode Status, JsonElement Body)> MapAsync(RequestScope scope, IServiceProvider sp, Guid upload, MappingBody body)
    {
        if (scope.Caller is not { } caller) return Fail(Error.Unauthorized());
        var started = await scope.Run(sp.GetRequiredService<StartImportMap>(), new ImportMapIn(upload, body.Accounts?.Select(a => new SourceMapping(a.SourceKey, a.AccountId)).ToArray()), CancellationToken.None);
        if (!started.Ok) return Fail(started.Error!);
        var (_, failure) = await EndAsync(sp, caller.UserId, started.Value);
        return failure is not null ? Fail(failure) : Answer(await scope.Run(sp.GetRequiredService<ReadImportDryRun>(), new ById(upload), CancellationToken.None));
    }

    private async Task<(HttpStatusCode Status, JsonElement Body)> ApplyAsync(RequestScope scope, IServiceProvider sp, Guid run, ApplyBody body)
    {
        if (scope.Caller is not { } caller) return Fail(Error.Unauthorized());
        var v = new Validator();
        if (string.IsNullOrEmpty(body.Digest)) v.Fail("digest", Validator.Required);
        else if (body.Digest.Length != 64 || !body.Digest.All(char.IsAsciiHexDigit)) v.Fail("digest", Validator.NotValid);
        if (v.Error is { } wrong) return Fail(wrong);
        if (await sp.GetRequiredService<ImportStore>().UploadOfAsync(caller.UserId, run, CancellationToken.None) is not { } upload) return Fail(Error.NotFound());
        var started = await scope.Run(sp.GetRequiredService<StartImportApply>(), new ImportApplyIn(upload, [new ApplyRun(run, body.Digest!, body.Keep ?? [])]), CancellationToken.None);
        if (!started.Ok) return Fail(started.Error!);
        var (view, failure) = await EndAsync(sp, caller.UserId, started.Value);
        if (failure is not null) return Fail(failure);
        if (view.Outcome == "changed")
        {
            // a plan that changed is answered with the new dry run of its file, as it was
            var plan = await scope.Run(sp.GetRequiredService<ReadImportDryRun>(), new ById(upload), CancellationToken.None);
            return plan.Ok ? ((HttpStatusCode)409, JsonSerializer.SerializeToElement(new { error = "import.changed", message = ImportFlow.Changed.Message, plan = plan.Value }, Json)) : Fail(plan.Error!);
        }
        return (HttpStatusCode.OK, JsonSerializer.SerializeToElement(((ApplyResult)view.Result!).Counts, Json));
    }

    private async Task<(HttpStatusCode Status, JsonElement Body)> RollbackAsync(RequestScope scope, IServiceProvider sp, Guid run)
    {
        if (scope.Caller is not { } caller) return Fail(Error.Unauthorized());
        var started = await scope.Run(sp.GetRequiredService<StartImportRollback>(), new ById(run), CancellationToken.None);
        if (!started.Ok) return Fail(started.Error!);
        var (view, failure) = await EndAsync(sp, caller.UserId, started.Value);
        return failure is not null ? Fail(failure) : (HttpStatusCode.OK, JsonSerializer.SerializeToElement(view.Result, Json));
    }

    private async Task<(HttpStatusCode Status, JsonElement Body)> RestoreAsync(RequestScope scope, IServiceProvider sp, byte[] zip, string? digest, bool cut)
    {
        if (scope.Caller is not { } caller) return Fail(Error.Unauthorized());
        await using var file = cut ? new CutStream() : new MemoryStream(zip);
        var started = digest is null
            ? await scope.Run(sp.GetRequiredService<StartRestoreCheck>(), new RestoreUpload(file), CancellationToken.None)
            : await scope.Run(sp.GetRequiredService<StartRestoreApply>(), new RestoreApplyIn(file, digest), CancellationToken.None);
        if (!started.Ok) return Fail(started.Error!);
        var (view, failure) = await EndAsync(sp, caller.UserId, started.Value);
        if (failure is not null) return Fail(failure);
        return view.Outcome == "digest_changed"
            ? (HttpStatusCode.Conflict, JsonSerializer.SerializeToElement(new { error = "export.digest_changed", message = "The file or your data is not what the plan was made from.", plan = view.Result }, Json))
            : (HttpStatusCode.OK, JsonSerializer.SerializeToElement(view.Result, Json));
    }
}
