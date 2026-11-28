using System.Globalization;
using System.Security.Cryptography;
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

/// <summary>
/// A row of a dry run as the page shows it: what the file says and what will happen to it, never the raw row. <see cref="Row"/> is the row of the
/// plan (what an apply's "keep" names); a row the reader refused has none, and its <see cref="Line"/> and <see cref="Text"/> as the file had them.
/// </summary>
public sealed record ImportRowDto(
    Guid RunId, int? Row, int? Line, string Outcome, string? Reason, IReadOnlyList<Guid> Matches, DateOnly? Day, string? Amount, string? Currency,
    string Counterparty, string Purpose, int Lines, string? Text);

public sealed record PlanDto(Guid Id, string Digest, ImportCounts Counts, string? Balance, string? BalanceReason, IReadOnlyList<ImportRowDto> Rows);

/// <summary>The answer when the plan changed before it was applied: the usual error shape (code and message) and the new plan to look at.</summary>
public sealed record ChangedBody(string Error, string Message, PlanDto Plan);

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
internal static class ImportEndpoints
{
    /// <summary>The largest file (ARCHITECTURE 5, SEC-04); the form around it is small.</summary>
    private const int MaxFile = 20 * 1024 * 1024;
    private const int PreviewRows = 10, MaxFileName = 200;

    private const string Coming = "coming", ProbablySame = "probably_same", Refused = "refused";
    private static readonly string[] Lists = [Coming, ProbablySame, Refused];

    public static void MapImports(this IEndpointRouteBuilder app)
    {
        app.MapGet("/api/imports", async (int? limit, string? cursor, HttpContext ctx, ImportStore imports) =>
            await imports.ListAsync(ctx.Person().UserId, PageRequest.From(limit, cursor), ctx.RequestAborted));

        // the file (multipart "file"); for a CSV the roles of its columns ("roles", comma separated) and the account ("accountId"), without roles
        // the answer is the column step; for a statement of one account "accountId" may name its account
        app.MapPost("/api/imports", async (HttpContext ctx, ImportStore imports, AccountStore accounts, TimeProvider time) =>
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
                ImportFile.Mt940 => Mt940Reader.Read(ImportFile.Decode(bytes).Text),
                ImportFile.Camt => CamtReader.Read(bytes),
                _ => FinanzguruReader.Read(bytes, DateOnly.FromDateTime(time.GetLocalNow().DateTime)),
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
            return Results.Ok(DryRun(upload.Id, format, runs));
        }).WithMaxBody(MaxFile + 64 * 1024);

        app.MapPut("/api/imports/{id:guid}/accounts", async (Guid id, MappingRequest body, HttpContext ctx, ImportStore imports) =>
        {
            var v = new Validator();
            if (body.Accounts is not { Length: > 0 } mappings) v.Fail("accounts", Validator.Required);
            else if (mappings.Any(m => string.IsNullOrEmpty(m.SourceKey)) || mappings.DistinctBy(m => m.SourceKey).Count() != mappings.Length) v.Fail("accounts", Validator.NotValid);
            if (v.Error is { } error) return error.ToHttp();
            var targets = body.Accounts!.ToDictionary(m => m.SourceKey!, m => m.AccountId, StringComparer.Ordinal);
            return (await imports.MapAsync(ctx.Person().UserId, id, targets, ctx.RequestAborted)).ToHttp(runs => Results.Ok(DryRun(id, runs[0].Plan.Format, runs)));
        });

        // the lists of a dry run page by page (LIST-01): show = coming (new and enriching rows), probably_same or refused
        app.MapGet("/api/imports/{id:guid}/rows", async (Guid id, string? show, int? limit, string? cursor, HttpContext ctx, ImportStore imports) =>
        {
            var v = new Validator();
            var list = show is null ? Coming : v.OneOf("show", show, Lists);
            if (v.Error is { } error) return error.ToHttp();
            return (await imports.PreviewAsync(ctx.Person().UserId, id, ctx.RequestAborted)).ToHttp(runs => Results.Ok(Paged(RowsOf(runs, list), PageRequest.From(limit, cursor))));
        });

        app.MapPost("/api/imports/{id:guid}/apply", async (Guid id, ApplyRequest body, HttpContext ctx, ImportStore imports) =>
        {
            var v = new Validator();
            byte[] digest = [];
            if (string.IsNullOrEmpty(body.Digest)) v.Fail("digest", Validator.Required);
            else if (body.Digest.Length != 64 || !body.Digest.All(char.IsAsciiHexDigit)) v.Fail("digest", Validator.NotValid);
            else digest = Convert.FromHexString(body.Digest);
            if (v.Error is { } error) return error.ToHttp();
            return (await imports.ApplyAsync(ctx.Person().UserId, id, digest, (body.Keep ?? []).ToHashSet(), ctx.RequestAborted)).ToHttp(outcome => outcome switch
            {
                Changed changed => Changed(changed.Run),
                Applied applied => Results.Ok(applied.Counts),
                _ => throw new InvalidOperationException("An apply ends applied or changed."),
            });
        });

        app.MapPost("/api/imports/{id:guid}/rollback", async (Guid id, HttpContext ctx, ImportStore imports) =>
            (await imports.RollbackAsync(ctx.Person().UserId, id, ctx.RequestAborted)).ToHttp(rolledBack => Results.Ok(rolledBack)));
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

    /// <summary>The name of the file as the list of runs shows it: without a path, without control characters, not longer than it can show.</summary>
    private static string FileName(string name)
    {
        var plain = string.Concat(Path.GetFileName(name).Where(c => !char.IsControl(c))).Trim();
        return plain.Length == 0 ? "import" : plain.Length > MaxFileName ? plain[..MaxFileName] : plain;
    }

    private static DryRunDto DryRun(Guid uploadId, string format, IReadOnlyList<PlannedRun> runs)
    {
        var counts = runs.Select(r => r.Plan.Counts()).ToArray();
        var total = new ImportCounts(counts.Sum(c => c.New), counts.Sum(c => c.Enriched), counts.Sum(c => c.Same), counts.Sum(c => c.ProbablySame), 0,
            counts.Sum(c => c.Balances), counts.SelectMany(c => c.Refused).GroupBy(p => p.Key).ToDictionary(g => g.Key, g => g.Sum(p => p.Value)));
        var first = PageRequest.From(null, null);
        return new DryRunDto("dry_run", uploadId, format, total, [.. runs.Select(r =>
        {
            var balance = r.Plan.Balance is { } b && r.Source.Candidates[b.Row].Balance is { } figure
                ? new BalanceCheckDto(b.Outcome, b.Reason, MoneyJson.Text(figure.Money.Amount), figure.Money.Currency, figure.AsOf) : null;
            return new DryAccountDto(r.Id, r.Digest, r.Source.Key, r.Source.Name, r.Source.Currency, r.Source.IbanLast4, r.AccountId, r.Plan.Counts(), balance);
        })], Paged(RowsOf(runs, Coming), first), Paged(RowsOf(runs, ProbablySame), first), Paged(RowsOf(runs, Refused), first));
    }

    /// <summary>
    /// The rows of one list of a dry run. The coming bookings are a timeline as on Buchungen (the newest day first, days missing last); the other
    /// two keep the order of the file, the rows the reader refused first.
    /// </summary>
    private static List<ImportRowDto> RowsOf(IReadOnlyList<PlannedRun> runs, string list)
    {
        var rows = runs.SelectMany(run => run.Plan.Rows.Select(row => (Run: run, Row: row))).ToArray();
        return list switch
        {
            Coming => [.. rows.Where(x => x.Row.Outcome is Ingest.New or Ingest.Enriches).Select(x => Dto(x.Run, x.Row))
                .OrderByDescending(r => r.Day.HasValue).ThenByDescending(r => r.Day)],
            ProbablySame => [.. rows.Where(x => x.Row.Outcome == Ingest.ProbablySame).Select(x => Dto(x.Run, x.Row))],
            _ => [.. runs.SelectMany(run => run.Source.Refused.Select(r => new ImportRowDto(run.Id, null, r.Line, Ingest.Refused, r.Reason, [], null, null, null, "", "", 0, r.Text))),
                .. rows.Where(x => x.Row.Outcome == Ingest.Refused).Select(x => Dto(x.Run, x.Row))],
        };
    }

    private static ImportRowDto Dto(PlannedRun run, PlanRow r)
    {
        var c = run.Source.Candidates[r.Row];
        return new(run.Id, r.Row, null, r.Outcome, r.Reason, r.Matches, c.Day, MoneyJson.Text(c.Money.Amount), c.Money.Currency, c.Counterparty, c.Purpose, c.Lines?.Count ?? 0, null);
    }

    /// <summary>
    /// A page of a list of a dry run. The list is made from the stored plan and does not change while it is read, so the position in it is the
    /// cursor; a new plan (a mapping change, a refused apply) starts the page from the top again.
    /// </summary>
    private static Page<ImportRowDto> Paged(List<ImportRowDto> rows, PageRequest page)
    {
        var from = Cursor.TryDecode(page.Cursor, 1, out var parts) && int.TryParse(parts[0], NumberStyles.None, CultureInfo.InvariantCulture, out var n) ? n : 0;
        return Page<ImportRowDto>.From([.. rows.Skip(from).Take(page.Limit + 1)], page.Limit, _ => Cursor.Encode((from + page.Limit).ToString(CultureInfo.InvariantCulture)));
    }

    /// <summary>The new plan, answered as a conflict: the person looks at it and applies again with its digest.</summary>
    private static IResult Changed(PlannedRun run)
    {
        var error = Error.Conflict("import.changed", "The account changed since the dry run; look at the new plan.");
        var plan = new PlanDto(run.Id, run.Digest, run.Plan.Counts(), run.Plan.Balance?.Outcome, run.Plan.Balance?.Reason, [.. run.Plan.Rows.Select(r => Dto(run, r))]);
        return Results.Json(new ChangedBody(error.Code, error.Message, plan), statusCode: error.Status);
    }
}
