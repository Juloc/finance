using Base.Core;
using Base.Data;
using Base.Service;
using Finance.Accounts;
using Finance.Audit;
using Finance.Export;
using Finance.Jobs;
using Npgsql;

namespace Finance.Services;

/// <summary>What an export would hold (the rows of the main kinds) and when the last one was written, so the page can say "12 304 Buchungen" before it asks.</summary>
public sealed record ExportInfo(IReadOnlyDictionary<string, long> Counts, DateTimeOffset? LastExport);

/// <summary>The file of a restore: the ZIP as the browser sent it. The service reads it into a temporary file of its own while the request lives (the job that checks it outlives the request).</summary>
public sealed record RestoreUpload(Stream? File);

/// <summary>The file of a restore again, with the digest of the dry run it applies (the server keeps no copy of the file, so the person sends it a second time).</summary>
public sealed record RestoreApplyIn(Stream? File, string? Digest);

/// <summary>An export that is made and waits to be sent once: the file on the disk (deleted when it is sent, or ten minutes after the job ended) and what to call it.</summary>
public sealed class ExportDownload(string path, string name, long bytes) : IDisposable
{
    public string Path { get; } = path;

    public const string Csv = "text/csv";

    /// <summary>What the file is: a personal export is a ZIP, a tax export a CSV or a JSON. Without parameters: the base's file answer refuses them, so a wrong type fails when the file is made and not when it is fetched.</summary>
    public string ContentType { get; init => field = value.Contains(';') ? throw new ArgumentException("A type without parameters.", nameof(value)) : value; } = "application/zip";
    public string Name { get; } = name;
    public long Bytes { get; } = bytes;

    public void Dispose()
    {
        try { File.Delete(Path); } catch (IOException) { /* a file that is gone is gone */ }
    }

    /// <summary>The temporary files an export or a restore upload leaves when the server stops in the middle of one: any older than an hour is gone at the next start (a restore's file is up to 256 MB).</summary>
    public static void SweepOld(TimeProvider time)
    {
        foreach (var pattern in new[] { "finanzen-export-*.zip", "finanzen-export-analysis-*.csv", "finanzen-import-*.zip" })
            foreach (var file in Directory.EnumerateFiles(System.IO.Path.GetTempPath(), pattern))
                try { if (File.GetLastWriteTimeUtc(file) < time.GetUtcNow().UtcDateTime.AddHours(-1)) File.Delete(file); } catch (IOException) { /* in use, or gone */ }
    }
}

/// <summary>The rows an export would hold, and the time of the last one (from the audit). One trip.</summary>
[Tool]
public sealed class ReadExportInfo : Service<None, ExportInfo>
{
    private static readonly string[] Kinds = ["accounts", "bookings", "categories", "merchants", "category_rules", "collections", "contracts", "budgets", "loans", "assets", "securities", "depot_trades"];

    public override ServiceInfo Info => new(Op.Read, FinanzenHost.Perm.Read);

    protected override async ValueTask<Result<ExportInfo>> Run(Call<None> c)
    {
        var batch = c.Sql.Batch();
        var counts = Kinds.Select(kind => (Kind: kind, Rows: batch.Add($"select count(*) from \"{ExportKinds.All.Single(k => k.Name == kind).Table}\" where user_id = $1", r => r.GetInt64(0), c.UserId))).ToArray();
        var last = batch.Add("select max(at) from app_audit where user_id = $1 and action = 'export.written'", r => r.IsDBNull(0) ? (DateTimeOffset?)null : new DateTimeOffset(DateTime.SpecifyKind(r.GetDateTime(0), DateTimeKind.Utc)), c.UserId);
        await batch.RunAsync(c.Ct);
        return new ExportInfo(counts.ToDictionary(x => x.Kind, x => x.Rows.Items[0]), last.Items.FirstOrDefault());
    }
}

/// <summary>
/// Starts an export as a job (ARCHITECTURE 18.3): the whole export in one snapshot, written as a stream into a temporary file that the page offers once, and deleted when it was sent. Asks for a proof that it is the person (AUTH-15).
/// <b>The proof is the base's, five minutes:</b> 0.x asked for one of the last minute; the confirm page of 1.0 leads straight on while any proof stands, so a younger one cannot be asked for (it would loop). The base should offer a proof
/// that is used up by one step; until then this is the window (docs/DECISIONS.md, stopgap of base 1.x: "this once"). One at a time per person and three an hour; both are answered before the job starts.
/// </summary>
[Tool]
public sealed class StartExport(ExportWriter writer, ExportLimiter limiter, ExportLimits limits, Npgsql.NpgsqlDataSource db, AppAuditStore audit, JobRegistry jobs, TimeProvider time) : Service<None, Guid>
{
    // an execute service: the job runs beside the request on connections of its own, and the file it writes is no row of the request's connection
    public override ServiceInfo Info => new(Op.Execute, FinanzenHost.Perm.Write) { GoesOut = false };

    protected override async ValueTask<Result<Guid>> Run(Call<None> c)
    {
        var userId = c.UserId;
        var hold = await PersonLock.TryHoldScanAsync(db, userId, c.Ct, "export");
        if (hold is null) return Error.Conflict("export.running", "An export or a restore of yours is running.");
        if (limiter.Try(userId, limits.PerHour) is > 0 and var wait)
        {
            await hold.DisposeAsync();
            return new Error(ErrorKind.TooMany, "export.rate_limited", "Too many exports. Try again later.", RetryAfter: wait);
        }
        var id = Ids.New();
        var path = Path.Combine(Path.GetTempPath(), "finanzen-export-" + id.ToString("N") + ".zip");
        var name = $"finanzen-export-{time.GetUtcNow():yyyy-MM-dd}.zip";
        var started = jobs.Start(userId, id, async (job, ct) =>
        {
            await using (hold)
            {
                try
                {
                    ExportResult done;
                    job.Step("exporting");
                    var fileOptions = new FileStreamOptions { Mode = FileMode.CreateNew, Access = FileAccess.Write, Share = FileShare.None, BufferSize = 64 * 1024 };
                    if (!OperatingSystem.IsWindows()) fileOptions.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
                    await using (var file = new FileStream(path, fileOptions))
                    {
                        var written = await writer.WriteAsync(userId, file, ct, job);
                        if (!written.Ok) { await Failed(userId, written.Error!.Code); File.Delete(path); return JobEnd.Failed(written.Error!); }
                        done = written.Value;
                    }
                    await db.InTransactionAsync((conn, tx) => audit.AddAsync(conn, tx, userId, "export.written", null, Detail(done), CancellationToken.None));
                    return new JobEnd("file", new ExportDownload(path, name, done.Bytes));
                }
                catch (Exception e)
                {
                    // a ZIP that was cut has no manifest and is never offered: the audit says why in a code, never the text of an exception
                    File.Delete(path);
                    await Failed(userId, e is OperationCanceledException ? "cancelled" : "failed");
                    throw;
                }
            }
        });
        if (started) return id;
        await hold.DisposeAsync();
        return StartImportUpload.JobBusy;
    }

    private Task Failed(Guid userId, string code) =>
        db.InTransactionAsync((conn, tx) => audit.AddAsync(conn, tx, userId, "export.failed", null, new Dictionary<string, string> { ["code"] = code }, CancellationToken.None));

    private static Dictionary<string, string> Detail(ExportResult r)
    {
        var detail = r.Rows.ToDictionary(x => x.Key, x => x.Value.ToString());
        detail["bytes"] = r.Bytes.ToString();
        return detail;
    }
}

/// <summary>
/// The step of a restore that needs the proof, asked for before the file is chosen: the confirm page leads back here, and the person picks the file with the proof standing (a file does not survive a trip to the confirm page). The post of the
/// file asks again, and a proof that ran out meanwhile (a very slow upload) is a new trip to the confirm page.
/// </summary>
[NoTool("the proof before a restore is the person's own, on the page")]
public sealed class ReadRestoreGate : Service<None, None>
{
    // no database: it only says whether the proof stands
    public override ServiceInfo Info => new(Op.Execute, FinanzenHost.Perm.Write);

    protected override ValueTask<Result<None>> Run(Call<None> c) => ValueTask.FromResult<Result<None>>(new None());
}

/// <summary>The restore's dry run and its apply, which differ in the digest only: opens the file (the guard of a ZIP, the manifest, the hashes), counts the restore against the limit, and runs it as a job.</summary>
public abstract class RestoreService<TIn>(ExportRestore restore, ExportLimits limits, ExportLimiter limiter, NpgsqlDataSource db, JobRegistry jobs) : Service<TIn, Guid>
{
    // an execute service: the file waits on the disk and the job runs on connections of its own
    public override ServiceInfo Info => new(Op.Execute, FinanzenHost.Perm.Write);

    protected async ValueTask<Result<Guid>> StartAsync(Call<TIn> c, Stream file, string? digest)
    {
        var userId = c.UserId;
        var hold = await PersonLock.TryHoldScanAsync(db, userId, c.Ct, "export");
        if (hold is null) return Error.Conflict("export.running", "An export or a restore of yours is running.");
        // until the job owns the hold and the file, anything that goes wrong (a cut upload, a cancelled request) must release both: a held person lock blocks every export of theirs, and the temp file would stay on the disk
        ExportFile? upload = null;
        var started = false;
        try
        {
            var opened = await ExportFile.OpenAsync(file, limits, c.Ct);
            if (!opened.Ok) { await hold.DisposeAsync(); return opened.Error!; }
            upload = opened.Value;
            // a file that is a readable export costs a whole restore, dry runs too: those are counted (a file that is refused above cost no more than its upload)
            if (limiter.Try(userId, limits.RestoresPerHour, "restore") is > 0 and var wait)
            {
                upload.Dispose();
                await hold.DisposeAsync();
                return new Error(ErrorKind.TooMany, "export.rate_limited", "Too many restores. Try again later.", RetryAfter: wait);
            }
            var id = Ids.New();
            started = jobs.Start(userId, id, async (job, ct) =>
            {
                await using (hold)
                using (upload)
                {
                    job.Step(digest is null ? "checking" : "applying");
                    var run = await restore.RunAsync(userId, upload, digest, ct, job);
                    if (!run.Ok) return JobEnd.Failed(run.Error!);
                    return new JobEnd(digest is null ? "plan" : run.Value.Applied ? "restored" : "digest_changed", run.Value.Plan);
                }
            });
            if (started) return id;
            upload.Dispose();
            await hold.DisposeAsync();
        }
        catch
        {
            // a job that started owns both; one that did not leaves them here
            if (!started) { upload?.Dispose(); await hold.DisposeAsync(); }
            throw;
        }
        return StartImportUpload.JobBusy;
    }
}

/// <summary>The dry run of a restore (ARCHITECTURE 18.4): the file is read through the one insert in a transaction that is rolled back; the plan is what an apply would do.</summary>
[NoTool("import, export and restore are done on their own pages")]
public sealed class StartRestoreCheck(ExportRestore restore, ExportLimits limits, ExportLimiter limiter, NpgsqlDataSource db, JobRegistry jobs) : RestoreService<RestoreUpload>(restore, limits, limiter, db, jobs)
{
    protected override Error? Validate(RestoreUpload input) { var v = new Validator(); if (input.File is null) v.Fail("file", Validator.Required); return v.Error; }

    protected override ValueTask<Result<Guid>> Run(Call<RestoreUpload> c) => StartAsync(c, c.In.File!, null);
}

/// <summary>The restore itself: the same file again with the digest of the dry run; if the file or the data is not what the plan was made from, nothing is written and the new plan is shown.</summary>
[NoTool("import, export and restore are done on their own pages")]
public sealed class StartRestoreApply(ExportRestore restore, ExportLimits limits, ExportLimiter limiter, NpgsqlDataSource db, JobRegistry jobs) : RestoreService<RestoreApplyIn>(restore, limits, limiter, db, jobs)
{
    protected override Error? Validate(RestoreApplyIn input)
    {
        var v = new Validator();
        if (input.File is null) v.Fail("file", Validator.Required);
        if (string.IsNullOrEmpty(input.Digest)) v.Fail("digest", Validator.Required);
        return v.Error;
    }

    protected override ValueTask<Result<Guid>> Run(Call<RestoreApplyIn> c) => StartAsync(c, c.In.File!, c.In.Digest);
}
