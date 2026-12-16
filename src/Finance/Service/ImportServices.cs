using Base.Core;
using Base.Service;
using Base.Data;
using Finance.Imports;
using Finance.Jobs;

namespace Finance.Services;

/// <summary>The file of an upload and what goes with it: for a CSV the roles of its columns (comma separated) and the account; or, in <see cref="From"/>, the id of the upload whose file waits for them (the column step answered).</summary>
public sealed record ImportUploadIn(byte[]? File, string? FileName, Guid? AccountId, string? Roles, Guid? From);

/// <summary>A new mapping of the accounts of an upload: per source key the account it goes to, or none to make the account the file names.</summary>
public sealed record ImportMapIn(Guid Upload, SourceMapping[]? Accounts);

/// <summary>The runs of an upload to apply, each with the digest the person saw and the rows taken in anyway.</summary>
public sealed record ImportApplyIn(Guid Upload, ApplyRun[]? Runs);

/// <summary>A page of the runs of the person, newest first.</summary>
public sealed record ImportRunsQuery(string? Cursor = null, int? Limit = null);

/// <summary>One list of a dry run, page by page (LIST-01): <c>coming</c>, <c>probably_same</c> or <c>refused</c>.</summary>
public sealed record ImportRowsQuery(Guid Upload, string? Show = null, string? Cursor = null, int? Limit = null);

// Every service of this file that STARTS something is an Op.Execute: a job runs beside the request on connections of its own (the stores below own them), so there is nothing for the request's connection to count (PERF-01).

/// <summary>Starts the read of a file (an upload, or the column step answered): the job is the upload, its id is the upload's id. The page that follows shows its progress.</summary>
[NoTool("import, export and restore are done on their own pages")]
public sealed class StartImportUpload(ImportFlow flow, ImportPending pending, JobRegistry jobs, Zones zones, TimeProvider time) : Service<ImportUploadIn, Guid>
{
    public override ServiceInfo Info => new(Op.Execute, FinanzenHost.Perm.Write);

    protected override Error? Validate(ImportUploadIn input)
    {
        var v = new Validator();
        if (input.From is null)
        {
            if (input.File is not { Length: > 0 }) v.Fail("file", Validator.Required);
            else if (input.File.Length > ImportFlow.MaxFile) v.Fail("file", Validator.TooLong);
        }
        else if (string.IsNullOrEmpty(input.Roles)) v.Fail("roles", Validator.Required);
        return v.Error;
    }

    protected override ValueTask<Result<Guid>> Run(Call<ImportUploadIn> c)
    {
        var (userId, input) = (c.UserId, c.In);
        var today = PersonDay.Of(zones, time, c.Caller);
        var id = Ids.New();
        bool started;
        if (input.From is { } from)
        {
            if (pending.Find(userId, from) is not { } waiting) return ValueTask.FromResult<Result<Guid>>(Error.Conflict("import.expired", "The file is not waiting any more; choose it again."));
            var v = new Validator();
            ImportFlow.CheckRoles(v, [.. input.Roles!.Split(',').Select(r => r.Trim())], waiting.Columns.Headers.Count);
            if (input.AccountId is null) v.Fail("accountId", Validator.Required);
            if (v.Error is { } wrong) return ValueTask.FromResult<Result<Guid>>(wrong);
            started = jobs.Start(userId, id, (job, ct) => flow.UploadWaitingAsync(userId, id, waiting, from, input.AccountId, input.Roles, today, job, ct));
        }
        else
        {
            // the job lets go of the file as soon as it has read it: nothing but this one variable (given away at the start) holds it, not the input record
            var (file, name, account, roles) = (input.File, input.FileName ?? "", input.AccountId, input.Roles);
            started = jobs.Start(userId, id, (job, ct) =>
            {
                var given = file!;
                file = null;
                return flow.UploadAsync(userId, id, given, name, account, roles, today, job, ct);
            });
        }
        return ValueTask.FromResult<Result<Guid>>(started ? id : JobBusy);
    }

    internal static readonly Error JobBusy = Error.Conflict("job.busy", "Too many jobs of yours are running; wait for one to end.");
}

/// <summary>Another account for some of the file's accounts: every open run of the upload is planned again, as a job. Its id is the job's (the upload keeps its own).</summary>
[NoTool("import, export and restore are done on their own pages")]
public sealed class StartImportMap(ImportFlow flow, JobRegistry jobs, Zones zones, TimeProvider time) : Service<ImportMapIn, Guid>
{
    public override ServiceInfo Info => new(Op.Execute, FinanzenHost.Perm.Write);

    protected override Error? Validate(ImportMapIn input)
    {
        var v = new Validator();
        if (input.Accounts is not { Length: > 0 } mappings) v.Fail("accounts", Validator.Required);
        else if (mappings.Any(m => string.IsNullOrEmpty(m.SourceKey)) || mappings.DistinctBy(m => m.SourceKey).Count() != mappings.Length) v.Fail("accounts", Validator.NotValid);
        return v.Error;
    }

    protected override ValueTask<Result<Guid>> Run(Call<ImportMapIn> c)
    {
        var (userId, input) = (c.UserId, c.In);
        var today = PersonDay.Of(zones, time, c.Caller);
        var targets = input.Accounts!.ToDictionary(m => m.SourceKey!, m => m.Skip ? null : m.AccountId, StringComparer.Ordinal);
        var skips = input.Accounts!.Where(m => m.Skip).Select(m => m.SourceKey!).ToHashSet(StringComparer.Ordinal);
        var id = Ids.New();
        return ValueTask.FromResult<Result<Guid>>(jobs.Start(userId, id, (job, ct) => flow.MapAsync(userId, input.Upload, targets, skips, today, job, ct), input.Upload) ? id : StartImportUpload.JobBusy);
    }
}

/// <summary>Applies the runs of an upload, as a job: the digest of each is what the person saw, "keep" are the probably-same rows taken in anyway.</summary>
[NoTool("import, export and restore are done on their own pages")]
public sealed class StartImportApply(ImportFlow flow, JobRegistry jobs, Zones zones, TimeProvider time) : Service<ImportApplyIn, Guid>
{
    public override ServiceInfo Info => new(Op.Execute, FinanzenHost.Perm.Write);

    protected override Error? Validate(ImportApplyIn input)
    {
        var v = new Validator();
        if (input.Runs is not { Length: > 0 } runs) v.Fail("runs", Validator.Required);
        else if (runs.Any(r => r is null || r.Digest is not { Length: 64 } d || !d.All(char.IsAsciiHexDigit))) v.Fail("digest", Validator.NotValid);
        // IMP-3: a post without "keep" (the page always sends it) is a bad request, not a thrown exception in the job
        else if (runs.Any(r => r.Keep is null)) v.Fail("keep", Validator.Required);
        return v.Error;
    }

    protected override ValueTask<Result<Guid>> Run(Call<ImportApplyIn> c)
    {
        var (userId, input) = (c.UserId, c.In);
        var today = PersonDay.Of(zones, time, c.Caller);
        var id = Ids.New();
        return ValueTask.FromResult<Result<Guid>>(jobs.Start(userId, id, (job, ct) => flow.ApplyAsync(userId, input.Upload, input.Runs!, today, job, ct), input.Upload) ? id : StartImportUpload.JobBusy);
    }
}

/// <summary>"Neu einlesen": the kept original of an earlier upload is read again with today's reader and planned as a new dry run, exactly like an upload (the same job, the same pages), without the file being sent again. The id is the kept file's.</summary>
[NoTool("import, export and restore are done on their own pages")]
public sealed class StartImportReplay(ImportFlow flow, Finance.Sources.SourceStore kept, JobRegistry jobs, Zones zones, TimeProvider time) : Service<ById, Guid>
{
    public override ServiceInfo Info => new(Op.Execute, FinanzenHost.Perm.Write);

    protected override async ValueTask<Result<Guid>> Run(Call<ById> c)
    {
        var (userId, sourceId) = (c.UserId, c.In.Id);
        // the id of a kept file, or of a run that was made from one
        if (await kept.FileNameAsync(userId, sourceId, c.Ct) is null && await kept.SourceOfRunAsync(userId, c.In.Id, c.Ct) is { } ofRun) sourceId = ofRun;
        if (await kept.FileNameAsync(userId, sourceId, c.Ct) is not { } name) return Error.NotFound();
        if (await kept.OpenAsync(userId, sourceId, c.Ct) is not { } body) return Error.Conflict("import.kept_unreadable", "The kept file cannot be opened.");
        var today = PersonDay.Of(zones, time, c.Caller);
        var id = Ids.New();
        var started = jobs.Start(userId, id, (job, ct) => flow.UploadAsync(userId, id, Convert.FromBase64String(body), name, null, null, today, job, ct, sourceId));
        return started ? id : StartImportUpload.JobBusy;
    }
}

/// <summary>The kept import files of the person: name, day, size and how many runs of each are applied.</summary>
[NoTool("import, export and restore are done on their own pages")]
public sealed class ReadKeptFiles(Finance.Sources.SourceStore kept) : Service<None, IReadOnlyList<Finance.Sources.KeptFile>>
{
    public override ServiceInfo Info => new(Op.Execute, FinanzenHost.Perm.Read);

    protected override async ValueTask<Result<IReadOnlyList<Finance.Sources.KeptFile>>> Run(Call<None> c) => await kept.FilesAsync(c.UserId, c.Ct);
}

/// <summary>Takes an applied run back, as a job (a run of 100 000 rows takes a while).</summary>
[NoTool("import, export and restore are done on their own pages")]
public sealed class StartImportRollback(ImportFlow flow, JobRegistry jobs) : Service<ById, Guid>
{
    public override ServiceInfo Info => new(Op.Execute, FinanzenHost.Perm.Write) { Danger = Danger.Dangerous };

    protected override ValueTask<Result<Guid>> Run(Call<ById> c)
    {
        var (userId, runId) = (c.UserId, c.In.Id);
        var id = Ids.New();
        return ValueTask.FromResult<Result<Guid>>(jobs.Start(userId, id, (job, ct) => flow.RollbackAsync(userId, runId, job, ct)) ? id : StartImportUpload.JobBusy);
    }
}

/// <summary>Where a job is (what its page shows while it runs and how it ended); another person's id is "not found". The id of an upload answers its latest apply or map first, running or ended (a page opened without the job's id). Reads the memory of the registry, no database.</summary>
[NoTool("import, export and restore are done on their own pages")]
public sealed class ReadJob(JobRegistry jobs) : Service<ById, JobView>
{
    public override ServiceInfo Info => new(Op.Execute, FinanzenHost.Perm.Read);

    protected override ValueTask<Result<JobView>> Run(Call<ById> c) => ValueTask.FromResult<Result<JobView>>((jobs.FindLatestAbout(c.UserId, c.In.Id) ?? jobs.Find(c.UserId, c.In.Id)) is { } view ? view : Error.NotFound());
}

/// <summary>The runs of the person, newest first, page by page (LIST-01). A plan older than its lifetime counts as expired here before anything has written that down: a read does not write.</summary>
[NoTool("import, export and restore are done on their own pages")]
public sealed class ReadImportRuns(TimeProvider time) : Service<ImportRunsQuery, Page<ImportRun>>
{
    private static readonly TimeSpan PlanLifetime = TimeSpan.FromHours(24);

    public override ServiceInfo Info => new(Op.Read, FinanzenHost.Perm.Read);

    protected override async ValueTask<Result<Page<ImportRun>>> Run(Call<ImportRunsQuery> c)
    {
        var page = PageRequest.From(c.In.Limit, c.In.Cursor);
        Guid? after = Cursor.TryDecode(page.Cursor, out var id) ? id : null;
        var rows = await c.Sql.QueryAsync(
            """
            select id, upload_id, account_id, format, file_name, case when state = 'previewed' and created_at < $4 then 'expired' else state end, counts, created_at, applied_at,
              -- an open upload is replaced when a newer upload of the person (any state) has the same file name or the same content: the start page does not offer it to go on with
              (state not in ('applied', 'rolled_back') and exists (select 1 from import_runs n where n.user_id = r.user_id and n.id > r.id and n.upload_id is distinct from r.upload_id and (n.file_name = r.file_name or n.file_sha256 = r.file_sha256)))
            from import_runs r where user_id = $1 and ($2::uuid is null or id < $2)
              -- an upload not applied yet is one entry, however many accounts its file has (its newest run stands for it); paging stays on these entries (seen live 15 Dec)
              and (state in ('applied', 'rolled_back') or upload_id is null
                   or id = (select o.id from import_runs o where o.user_id = r.user_id and o.upload_id = r.upload_id and o.state not in ('applied', 'rolled_back') order by o.id desc limit 1))
            order by id desc limit $3
            """,
            ImportStore.RunRow, c.Ct, c.UserId, after, page.Limit + 1, time.GetUtcNow() - PlanLifetime);
        return Page<ImportRun>.From(rows, page.Limit, r => Cursor.Encode(r.Id));
    }
}

/// <summary>The column step of a CSV that waits (its first rows, the roles proposed or remembered): memory only, the file is never stored.</summary>
[NoTool("import, export and restore are done on their own pages")]
public sealed class ReadImportColumns(ImportPending pending) : Service<ById, ColumnsDto>
{
    public override ServiceInfo Info => new(Op.Execute, FinanzenHost.Perm.Read);

    protected override ValueTask<Result<ColumnsDto>> Run(Call<ById> c) => ValueTask.FromResult<Result<ColumnsDto>>(pending.Find(c.UserId, c.In.Id) is { } waiting ? waiting.Columns : Error.NotFound());
}

/// <summary>The bank accounts of the person's live connections, which the account step offers beside the accounts (one not turned on yet is turned on when the import is applied).</summary>
[NoTool("import, export and restore are done on their own pages")]
public sealed class ReadImportBankAccounts(Finance.Banks.BankStore banks) : Service<None, IReadOnlyList<Finance.Banks.BankAccountOffer>>
{
    public override ServiceInfo Info => new(Op.Execute, FinanzenHost.Perm.Read);

    protected override async ValueTask<Result<IReadOnlyList<Finance.Banks.BankAccountOffer>>> Run(Call<None> c) => await banks.OffersAsync(c.UserId, c.Ct);
}

/// <summary>The dry run of an upload as the page shows it, read from the stored plans (sealed, in pieces: opening them is the work of this call, not a plain statement). Not found for an upload that is not the person's.</summary>
[NoTool("import, export and restore are done on their own pages")]
public sealed class ReadImportDryRun(ImportFlow flow) : Service<ById, DryRunDto>
{
    public override ServiceInfo Info => new(Op.Execute, FinanzenHost.Perm.Read);

    protected override async ValueTask<Result<DryRunDto>> Run(Call<ById> c) => await flow.DryRunAsync(c.UserId, c.In.Id, c.Ct);
}

/// <summary>One list of a dry run, a page of it (the coming days beyond a cursor, the rows probably the same, the rows refused). A cursor cut from other plans is refused (409), never read against a list it does not belong to.</summary>
[NoTool("import, export and restore are done on their own pages")]
public sealed class ReadImportRows(ImportFlow flow) : Service<ImportRowsQuery, Page<ImportRowDto>>
{
    public override ServiceInfo Info => new(Op.Execute, FinanzenHost.Perm.Read);

    protected override Error? Validate(ImportRowsQuery input)
    {
        var v = new Validator();
        if (input.Show is not null) v.OneOf("show", input.Show, DryRunView.Names);
        return v.Error;
    }

    protected override async ValueTask<Result<Page<ImportRowDto>>> Run(Call<ImportRowsQuery> c) =>
        await flow.RowsAsync(c.UserId, c.In.Upload, c.In.Show ?? DryRunView.Coming, PageRequest.From(c.In.Limit, c.In.Cursor), c.Ct);
}

/// <summary>The rows probably there already, by position (<c>Skip</c>, <c>Take</c>): with <c>Details</c> each with the stored booking it matches (the step Doppelte), without the rows alone (the apply).</summary>
public sealed record ImportPairsQuery(Guid Upload, int Skip, int Take, bool Details);

/// <summary>The rows of an upload that are probably there already, each next to the booking it is probably the same as. Not found for an upload that is not the person's.</summary>
[NoTool("import, export and restore are done on their own pages")]
public sealed class ReadImportPairs(ImportFlow flow) : Service<ImportPairsQuery, ImportPairs>
{
    public override ServiceInfo Info => new(Op.Execute, FinanzenHost.Perm.Read);

    protected override Error? Validate(ImportPairsQuery input)
    {
        var v = new Validator();
        if (input.Skip < 0) v.Fail("skip", Validator.NotValid);
        if (input.Take < 1) v.Fail("take", Validator.NotValid);
        return v.Error;
    }

    protected override async ValueTask<Result<ImportPairs>> Run(Call<ImportPairsQuery> c) => await flow.PairsAsync(c.UserId, c.In.Upload, c.In.Skip, c.In.Take, c.In.Details, c.Ct);
}

/// <summary>The new bookings of one account of an upload's file, by position (<c>Skip</c>, <c>Take</c>).</summary>
public sealed record ImportRunRowsQuery(Guid Upload, Guid Run, int Skip, int Take);

/// <summary>The bookings that come in for one account of a file (the review opens an account to show them). Not found for an upload that is not the person's.</summary>
[NoTool("import, export and restore are done on their own pages")]
public sealed class ReadImportRunRows(ImportFlow flow) : Service<ImportRunRowsQuery, ImportPairs>
{
    public override ServiceInfo Info => new(Op.Execute, FinanzenHost.Perm.Read);

    protected override Error? Validate(ImportRunRowsQuery input)
    {
        var v = new Validator();
        if (input.Skip < 0) v.Fail("skip", Validator.NotValid);
        if (input.Take is < 1 or > 500) v.Fail("take", Validator.NotValid);
        return v.Error;
    }

    protected override async ValueTask<Result<ImportPairs>> Run(Call<ImportRunRowsQuery> c) => await flow.RunRowsAsync(c.UserId, c.In.Upload, c.In.Run, c.In.Skip, c.In.Take, c.Ct);
}

/// <summary>One run of the person (the question before it is taken back names its file).</summary>
/// <summary>One run of an upload with the name of its account.</summary>
public sealed record UploadRun(ImportRun Run, string Account);

/// <summary>The runs of one upload (one per account of its file), oldest first, each with its account's name: the details of a row of "Frühere Dateien".</summary>
[NoTool("import, export and restore are done on their own pages")]
public sealed class ReadUploadRuns : Service<ById, UploadRun[]>
{
    public override ServiceInfo Info => new(Op.Read, FinanzenHost.Perm.Read);

    protected override async ValueTask<Result<UploadRun[]>> Run(Call<ById> c)
    {
        var rows = await c.Sql.QueryAsync(
            """
            select r.id, r.upload_id, r.account_id, r.format, r.file_name, r.state, r.counts, r.created_at, r.applied_at, false, coalesce(a.name, '')
            from import_runs r left join accounts a on a.user_id = r.user_id and a.id = r.account_id
            where r.user_id = $1 and r.upload_id = $2 and r.state in ('applied', 'rolled_back') order by r.id
            """, r => new UploadRun(ImportStore.RunRow(r), r.GetString(10)), c.Ct, c.UserId, c.In.Id);
        if (rows.Count == 0) return Error.NotFound();
        return rows.ToArray();
    }
}

[NoTool("import, export and restore are done on their own pages")]
public sealed class ReadImportRun : Service<ById, ImportRun>
{
    public override ServiceInfo Info => new(Op.Read, FinanzenHost.Perm.Read);

    protected override async ValueTask<Result<ImportRun>> Run(Call<ById> c)
    {
        var rows = await c.Sql.QueryAsync(
            "select id, upload_id, account_id, format, file_name, state, counts, created_at, applied_at from import_runs where user_id = $1 and id = $2",
            ImportStore.RunRow, c.Ct, c.UserId, c.In.Id);
        return rows.Count == 0 ? Error.NotFound() : rows[0];
    }
}
