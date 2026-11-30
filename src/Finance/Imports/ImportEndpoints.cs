using System.Globalization;
using System.Security.Cryptography;
using System.Text.RegularExpressions;
using Base.Core;
using Base.Web;
using Base.Web.Auth;
using Finance.Accounts;
using Microsoft.AspNetCore.Http.Features;

namespace Finance.Imports;

public sealed record ApplyRequest(string? Digest, int[]? Keep);

public sealed record SourceMapping(string? SourceKey, Guid? AccountId);

/// <summary>A new mapping of the accounts of a file: per source key the account it goes to, or none to make the account the file names.</summary>
public sealed record MappingRequest(SourceMapping[]? Accounts);

/// <summary>The answer when the plan changed before it was applied: the usual error shape (code and message) and the new dry run of the file to look at.</summary>
public sealed record ChangedBody(string Error, string Message, DryRunDto Plan);

/// <summary>The figure of the file for an account and whether it recomputes (ARCHITECTURE 4): <c>new</c> or <c>same</c> anchors, <c>refused</c> says why not.</summary>
public sealed record BalanceCheckDto(string Outcome, string? Reason, string Amount, string Currency, DateOnly AsOf);

/// <summary>An account of the file in the dry run: how the file names it, the account it goes to (null: made on apply from the name and currency here), its run and counts.</summary>
public sealed record DryAccountDto(
    Guid RunId, string Digest, string SourceKey, string Name, string? Currency, string? IbanLast4, Guid? AccountId, ImportCounts Counts, BalanceCheckDto? Balance);

/// <summary>
/// The dry run of a file (PAGES, Import): the counts, per account the mapping and the balance check, and the first page of each list the page shows
/// in its tabs (the coming bookings, the probably-same rows, the refused rows); further pages come from <c>GET /api/imports/{id}/rows</c>.
/// </summary>
public sealed record DryRunDto(
    string Step, Guid Id, string Format, ImportCounts Counts, IReadOnlyList<DryAccountDto> Accounts, Page<ImportRowDto> Coming, Page<ImportRowDto> ProbablySame,
    Page<ImportRowDto> Refused);

/// <summary>The column step of a CSV (PAGES, Import): what was recognised, the proposed (or remembered) roles, the first rows, the remembered account.</summary>
public sealed record ColumnsDto(
    string Step, string Format, string Encoding, string Separator, IReadOnlyList<string> Headers, IReadOnlyList<string> Roles, IReadOnlyList<IReadOnlyList<string>> Rows,
    Guid? AccountId);

/// <summary>
/// The imports of the person: the upload that makes a dry run from a file, a new mapping of its accounts, its rows page by page, the list, apply and
/// rollback. Same pattern as the other endpoints: the person from the session, an id of somebody else is "not found".
/// </summary>
internal static partial class ImportEndpoints
{
    /// <summary>The largest file (ARCHITECTURE 5, SEC-04); the form around it is small.</summary>
    private const int MaxFile = 20 * 1024 * 1024;
    private const int PreviewRows = 10, MaxFileName = 200;

    public static void MapImports(this IEndpointRouteBuilder app)
    {
        app.MapGet("/api/imports", async (int? limit, string? cursor, HttpContext ctx, ImportStore imports) =>
            await imports.ListAsync(ctx.Person().UserId, PageRequest.From(limit, cursor), ctx.RequestAborted));

        // the file (multipart "file"); for a CSV the roles of its columns ("roles", comma separated) and the account ("accountId"), without roles
        // the answer is the column step; for a statement of one account "accountId" may name its account
        app.MapPost("/api/imports", async (HttpContext ctx, ImportStore imports, AccountStore accounts, DryRunLists lists, IbanToken tokens, TimeProvider time) =>
        {
            var userId = ctx.Person().UserId;
            var ct = ctx.RequestAborted;
            var v = new Validator();
            if (!ctx.Request.HasFormContentType) { v.Fail("file", Validator.Required); return v.Error!.ToHttp(); }
            // a bank file stays in memory and is never stored (ARCHITECTURE 5); above the form's usual threshold it would be buffered to a temporary file
            ctx.Features.Set<IFormFeature>(new FormFeature(ctx.Request, new FormOptions { MemoryBufferThreshold = MaxFile, MultipartBodyLengthLimit = MaxFile }));
            IFormCollection form;
            try { form = await ctx.Request.ReadFormAsync(ct); }
            // a file section over the limit, or a form that is not one
            catch (InvalidDataException) { return new Error(ErrorKind.TooLarge, "too_large", "The request is too large.").ToHttp(); }
            if (form.Files.GetFile("file") is not { Length: > 0 } file) { v.Fail("file", Validator.Required); return v.Error!.ToHttp(); }
            var bytes = new byte[file.Length];
            await using (var stream = file.OpenReadStream()) await stream.ReadExactlyAsync(bytes, ct);
            Guid? accountId = null;
            if (form["accountId"].ToString() is { Length: > 0 } accountText)
            {
                if (Guid.TryParse(accountText, out var parsed)) accountId = parsed;
                else v.Fail("accountId", Validator.NotValid);
            }
            if (v.Error is { } invalid) return invalid.ToHttp();

            var format = ImportFile.Detect(bytes);
            string[]? roles = null;
            Result<IReadOnlyList<SourceRows>> read;
            if (format == ImportFile.Csv)
            {
                var table = CsvReader.Table(bytes);
                if (!table.Ok) return table.Error!.ToHttp();
                var csv = table.Value;
                if (form["roles"].ToString() is not { Length: > 0 } rolesText)
                {
                    var remembered = (await imports.RememberedAsync(userId, format, [csv.Fingerprint], ct)).GetValueOrDefault(csv.Fingerprint);
                    var proposed = remembered?.Roles is { } known && known.Count == csv.Headers.Count ? known : CsvReader.Propose(csv.Headers);
                    return Results.Ok(new ColumnsDto("columns", format, csv.Encoding, csv.Separator.ToString(), csv.Headers, proposed,
                        [.. csv.Records.Take(PreviewRows).Select(r => CsvReader.Cells(r.Text, csv.Separator))], remembered?.AccountId));
                }
                roles = [.. rolesText.Split(',').Select(r => r.Trim())];
                CheckRoles(v, roles, csv.Headers.Count);
                if (accountId is null) v.Fail("accountId", Validator.Required);
                if (v.Error is { } wrong) return wrong.ToHttp();
                if (await accounts.FindAsync(userId, accountId!.Value, ct) is not { } account) return Error.NotFound().ToHttp();
                read = new[] { CsvReader.Rows(csv, roles, account.Currency) };
            }
            else read = format switch
            {
                ImportFile.Mt940 => Mt940Reader.Read(ImportFile.Decode(bytes).Text, Today(time), tokens),
                ImportFile.Camt => CamtReader.Read(bytes, tokens),
                _ => FinanzguruReader.Read(bytes, Today(time), tokens),
            };
            if (!read.Ok) return read.Error!.ToHttp();
            var sources = read.Value;
            if (format != ImportFile.Csv && accountId is not null && sources.Count > 1)
            {
                v.Fail("accountId", "import.several_accounts");
                return v.Error!.ToHttp();
            }

            // each account of the file goes where the person said, else where it went the last time, else to a new account made on apply
            var remembers = await imports.RememberedAsync(userId, format, [.. sources.Select(s => s.Key)], ct);
            var upload = new ImportUpload(Ids.New(), format, FileName(file.FileName), SHA256.HashData(bytes), roles);
            var runs = new List<PlannedRun>();
            foreach (var source in sources)
            {
                var planned = await imports.PlanAsync(userId, upload, source, accountId ?? remembers.GetValueOrDefault(source.Key)?.AccountId, ct);
                if (!planned.Ok) return planned.Error!.ToHttp();
                runs.Add(planned.Value);
            }
            return Results.Ok(DryRun(upload.Id, new(format, [.. runs.Select(RunSummary.Of)], lists.Keep(userId, upload.Id, DryRunView.Of(runs)))));
        }).WithMaxBody(MaxFile + 64 * 1024);

        app.MapPut("/api/imports/{id:guid}/accounts", async (Guid id, MappingRequest body, HttpContext ctx, ImportStore imports, DryRunLists lists) =>
        {
            var v = new Validator();
            if (body.Accounts is not { Length: > 0 } mappings) v.Fail("accounts", Validator.Required);
            else if (mappings.Any(m => string.IsNullOrEmpty(m.SourceKey)) || mappings.DistinctBy(m => m.SourceKey).Count() != mappings.Length) v.Fail("accounts", Validator.NotValid);
            if (v.Error is { } error) return error.ToHttp();
            var targets = body.Accounts!.ToDictionary(m => m.SourceKey!, m => m.AccountId, StringComparer.Ordinal);
            var userId = ctx.Person().UserId;
            return (await imports.MapAsync(userId, id, targets, ctx.RequestAborted)).ToHttp(runs =>
                Results.Ok(DryRun(id, new(runs[0].Plan.Format, [.. runs.Select(RunSummary.Of)], lists.Keep(userId, id, DryRunView.Of(runs))))));
        });

        // the lists of a dry run page by page (LIST-01): show = coming (new and enriching rows), probably_same or refused
        app.MapGet("/api/imports/{id:guid}/rows", async (Guid id, string? show, int? limit, string? cursor, HttpContext ctx, ImportStore imports, DryRunLists lists) =>
        {
            var v = new Validator();
            var list = show is null ? DryRunView.Coming : v.OneOf("show", show, DryRunView.Names);
            if (v.Error is { } error) return error.ToHttp();
            var view = await ViewAsync(ctx.Person().UserId, id, imports, lists, ctx.RequestAborted);
            return view.Ok ? view.Value.Page(list, PageRequest.From(limit, cursor)).ToHttp(page => Results.Ok(page)) : view.Error!.ToHttp();
        });

        app.MapPost("/api/imports/{id:guid}/apply", async (Guid id, ApplyRequest body, HttpContext ctx, ImportStore imports, DryRunLists lists) =>
        {
            var v = new Validator();
            byte[] digest = [];
            if (string.IsNullOrEmpty(body.Digest)) v.Fail("digest", Validator.Required);
            else if (body.Digest.Length != 64 || !body.Digest.All(char.IsAsciiHexDigit)) v.Fail("digest", Validator.NotValid);
            else digest = Convert.FromHexString(body.Digest);
            if (v.Error is { } error) return error.ToHttp();
            var userId = ctx.Person().UserId;
            // the kept view of the file is stale after an apply, and it holds every row of it while the apply needs the room: let go of it first
            if (await imports.UploadOfAsync(userId, id, ctx.RequestAborted) is { } uploadId) lists.Forget(userId, uploadId);
            var applied = await imports.ApplyAsync(userId, id, digest, (body.Keep ?? []).ToHashSet(), ctx.RequestAborted);
            // a plan that changed is answered with the new dry run of its file, as an upload is: the person looks at it and applies again with its digest
            if (applied is { Ok: true, Value: Changed changed })
            {
                var upload = await imports.ViewAsync(userId, changed.UploadId, ctx.RequestAborted);
                if (!upload.Ok) return upload.Error!.ToHttp();
                lists.Keep(userId, changed.UploadId, upload.Value.View);
                return Changed(DryRun(changed.UploadId, upload.Value));
            }
            return applied.ToHttp(outcome => Results.Ok(((Applied)outcome).Counts));
        });

        app.MapPost("/api/imports/{id:guid}/rollback", async (Guid id, HttpContext ctx, ImportStore imports, DryRunLists lists) =>
        {
            var userId = ctx.Person().UserId;
            if (await imports.UploadOfAsync(userId, id, ctx.RequestAborted) is { } uploadId) lists.Forget(userId, uploadId);
            return (await imports.RollbackAsync(userId, id, ctx.RequestAborted)).ToHttp(rolledBack => Results.Ok(rolledBack));
        });
    }

    /// <summary>One role per column, a known one, exactly one amount, at least one day, and every role but the purpose and "not used" once.</summary>
    private static void CheckRoles(Validator v, string[] roles, int columns)
    {
        if (roles.Length != columns) v.Fail("roles", "import.roles_count");
        else if (roles.Any(r => !CsvReader.Roles.Contains(r))) v.Fail("roles", Validator.NotValid);
        else if (roles.Count(r => r == CsvReader.Amount) != 1) v.Fail("roles", "import.roles_amount");
        else if (!roles.Any(r => r is CsvReader.BookingDay or CsvReader.ValueDay)) v.Fail("roles", "import.roles_day");
        else if (roles.Where(r => r is not (CsvReader.Purpose or CsvReader.Ignore)).GroupBy(r => r).Any(g => g.Count() > 1)) v.Fail("roles", "import.roles_twice");
    }

    /// <summary>An IBAN, with or without its groups of four.</summary>
    [GeneratedRegex(@"[A-Za-z]{2}\d{2}(?:[ _-]?[A-Za-z0-9]{4}){2,7}(?:[ _-]?[A-Za-z0-9]{1,3})?", RegexOptions.CultureInvariant, 100)]
    private static partial Regex IbanShaped();

    /// <summary>Ten digits or more in a row (an account number, a card number), also with the spaces or dashes a name puts between them.</summary>
    [GeneratedRegex(@"\d(?:[ _-]?\d){9,}", RegexOptions.CultureInvariant, 100)]
    private static partial Regex LongNumber();

    /// <summary>
    /// The name of the file as the list of runs shows it, which is kept in the clear: without a directory (either kind of separator), without control
    /// characters, and without anything that looks like an IBAN or an account number, which becomes "…" (banks name their exports after the account,
    /// and an IBAN is not stored in the clear, ARCHITECTURE 1.3). Not longer than it can show.
    /// </summary>
    private static string FileName(string name)
    {
        var plain = string.Concat(name[(name.LastIndexOfAny(['/', '\\']) + 1)..].Where(c => !char.IsControl(c))).Trim();
        plain = LongNumber().Replace(IbanShaped().Replace(plain, "…"), "…");
        return plain.Length == 0 ? "import" : plain.Length > MaxFileName ? plain[..MaxFileName] : plain;
    }

    private static DateOnly Today(TimeProvider time) => DateOnly.FromDateTime(time.GetLocalNow().DateTime);

    /// <summary>
    /// The lists of the open dry runs of an upload: the kept ones while the plans they were cut from are the current ones (the stored digests say so
    /// without opening a plan), else made again from the stored plans.
    /// </summary>
    private static async Task<Result<DryRunView>> ViewAsync(Guid userId, Guid uploadId, ImportStore imports, DryRunLists lists, CancellationToken ct)
    {
        var open = await imports.OpenDigestsAsync(userId, uploadId, ct);
        if (!open.Ok) return open.Error!;
        if (lists.Find(userId, uploadId, DryRunView.DigestOf(open.Value)) is { } kept) return kept;
        var upload = await imports.ViewAsync(userId, uploadId, ct);
        return upload.Ok ? lists.Keep(userId, uploadId, upload.Value.View) : upload.Error!;
    }

    private static DryRunDto DryRun(Guid uploadId, UploadView upload)
    {
        var counts = upload.Runs.Select(r => r.Counts).ToArray();
        var total = new ImportCounts(counts.Sum(c => c.New), counts.Sum(c => c.Enriched), counts.Sum(c => c.Same), counts.Sum(c => c.ProbablySame), 0,
            counts.Sum(c => c.Balances), counts.SelectMany(c => c.Refused).GroupBy(p => p.Key).ToDictionary(g => g.Key, g => g.Sum(p => p.Value)));
        var first = PageRequest.From(null, null);
        var view = upload.View;
        return new DryRunDto("dry_run", uploadId, upload.Format, total, [.. upload.Runs.Select(r =>
        {
            var balance = r.Balance is { } b && r.Figure is { } figure ? new BalanceCheckDto(b.Outcome, b.Reason, MoneyJson.Text(figure.Money.Amount), figure.Money.Currency, figure.AsOf) : null;
            return new DryAccountDto(r.Id, r.Digest, r.Source.Key, r.Source.Name, r.Source.Currency, r.Source.IbanLast4, r.AccountId, r.Counts, balance);
        })], view.Page(DryRunView.Coming, first).Value, view.Page(DryRunView.ProbablySame, first).Value, view.Page(DryRunView.Refused, first).Value);
    }

    /// <summary>The new dry run, answered as a conflict: the person looks at it and applies again with its digest.</summary>
    private static IResult Changed(DryRunDto dryRun)
    {
        var error = Error.Conflict("import.changed", "The account changed since the dry run; look at the new plan.");
        return Results.Json(new ChangedBody(error.Code, error.Message, dryRun), statusCode: error.Status);
    }
}
