using System.Security.Cryptography;
using Base.Core;
using Finance.Accounts;
using Finance.Jobs;
using Finance.Secrets;

namespace Finance.Imports;

/// <summary>
/// The work of an import that is a job beside the request (docs/MOVE-1.0.md, decision 6) and what the pages read of it: the upload that makes a dry run from a file, a new mapping of its accounts, the apply of its runs, the rollback of a
/// run, and the dry run as the page shows it. The services of <c>ImportServices</c> start these in the registry of jobs; the stores below keep the plans and the rules (ARCHITECTURE 3).
/// </summary>
public sealed class ImportFlow(ImportStore imports, AccountStore accounts, DryRunLists lists, IbanToken tokens, ImportPending pending, AccountIdStore ids, Banks.BankStore banks, Finance.Sources.SourceStore keptFiles, Base.Ocr.IOcr ocr, ILogger<ImportFlow> log)
{
    /// <summary>The largest file (ARCHITECTURE 5, SEC-04); the form around it is small.</summary>
    public const int MaxFile = 20 * 1024 * 1024;
    private const int PreviewRows = CsvReader.PreviewRows, MaxFileName = 200;

    /// <summary>The plan changed since the person looked: nothing was written, the new dry run is shown and applied again with its digest (409).</summary>
    public static readonly Error Changed = Error.Conflict("import.changed", "The account changed since the dry run; look at the new plan.");

    /// <summary>Counts per reason as a log shows them ("a=1, b=2"): the reasons are our own codes, never a text of the file.</summary>
    private static string Reasons(IEnumerable<KeyValuePair<string, int>> counts) =>
        counts.Where(p => p.Value > 0).OrderBy(p => p.Key, StringComparer.Ordinal).Select(p => $"{p.Key}={p.Value}") is var list && list.Any() ? string.Join(", ", list) : "none";

    /// <summary>One role per column, a known one, exactly one amount, at least one day, and every role but the purpose and "not used" once.</summary>
    public static void CheckRoles(Validator v, string[] roles, int columns)
    {
        if (roles.Length != columns) v.Fail("roles", "import.roles_count");
        else if (roles.Any(r => !CsvReader.Roles.Contains(r))) v.Fail("roles", Validator.NotValid);
        else if (roles.Count(r => r == CsvReader.Amount) != 1) v.Fail("roles", "import.roles_amount");
        else if (!roles.Any(r => r is CsvReader.BookingDay or CsvReader.ValueDay)) v.Fail("roles", "import.roles_day");
        else if (roles.Where(r => r is not (CsvReader.Purpose or CsvReader.Ignore)).GroupBy(r => r).Any(g => g.Count() > 1)) v.Fail("roles", "import.roles_twice");
    }

    /// <summary>
    /// The name of the file as the list of runs shows it, which is kept in the clear: without a directory (either kind of separator), without control characters, and without anything that looks like an IBAN or an account number,
    /// which becomes "…" (banks name their exports after the account, and an IBAN is not stored in the clear, ARCHITECTURE 1.3). Not longer than it can show.
    /// </summary>
    public static string FileName(string name)
    {
        var plain = string.Concat(name[(name.LastIndexOfAny(['/', '\\']) + 1)..].Where(c => !char.IsControl(c))).Trim();
        plain = IbanMask.Mask(plain);
        return plain.Length == 0 ? "import" : plain.Length > MaxFileName ? plain[..MaxFileName] : plain;
    }

    /// <summary>
    /// The upload job: reads the file (the format is told by its content), for a CSV without roles ends at the column step (the file waits in memory, <see cref="ImportPending"/>), else plans every account of the file, each as a run under
    /// the lock-free plan of its own, and keeps the lists of the dry run for the page that follows. The job's id is the upload's id.
    /// </summary>
    public async Task<JobEnd> UploadAsync(Guid userId, Guid uploadId, byte[] bytes, string fileName, Guid? accountId, string? rolesText, DateOnly today, JobProgress job, CancellationToken ct, Guid? keptSource = null)
    {
        job.Step("reading");
        var sha = SHA256.HashData(bytes);
        var v = new Validator();
        var format = ImportFile.Detect(bytes);
        // the old Excel format (an OLE2 file) is no text and no XLSX: it is refused with a plain way out instead of being read as a CSV of garbage
        if (bytes.AsSpan().StartsWith((ReadOnlySpan<byte>)[0xD0, 0xCF, 0x11, 0xE0, 0xA1, 0xB1, 0x1A, 0xE1]))
        {
            log.LogWarning("Import: a file was refused: {Code}", "import.old_excel");
            return JobEnd.Failed(Error.Invalid("import.old_excel", "The old Excel format (.xls) cannot be read: save the file as .xlsx or CSV."));
        }
        string[]? roles = null;
        Result<IReadOnlyList<SourceRows>> read;
        if (format == ImportFile.Csv)
        {
            var table = CsvReader.Table(bytes);
            if (!table.Ok) { log.LogWarning("Import: a {Format} file was refused: {Code}", format, table.Error!.Code); return JobEnd.Failed(table.Error!); }
            var csv = table.Value;
            if (string.IsNullOrEmpty(rolesText))
            {
                var remembered = (await imports.RememberedAsync(userId, format, [csv.Fingerprint], ct)).GetValueOrDefault(csv.Fingerprint);
                var proposed = remembered?.Roles is { } known && known.Count == csv.Headers.Count ? known : CsvReader.Propose(csv.Headers);
                var columns = new ColumnsDto("columns", format, csv.Encoding, csv.Separator.ToString(), csv.Headers, proposed,
                    [.. csv.Records.Take(PreviewRows).Select(r => CsvReader.Cells(r.Text, csv.Separator))], accountId ?? remembered?.AccountId);
                pending.Keep(userId, uploadId, bytes, fileName, columns);
                return new JobEnd("columns", columns);
            }
            roles = [.. rolesText.Split(',').Select(r => r.Trim())];
            CheckRoles(v, roles, csv.Headers.Count);
            if (accountId is null) v.Fail("accountId", Validator.Required);
            if (v.Error is { } wrong) return JobEnd.Failed(wrong);
            if (await accounts.FindAsync(userId, accountId!.Value, ct) is not { } account) return JobEnd.Failed(Error.NotFound());
            read = new[] { CsvReader.Rows(csv, roles, account.Currency) };
        }
        else if (format == ImportFile.Pdf)
        {
            var card = await ReadPdfAsync(bytes, ct);
            if (card.Source is not { } statement)
            {
                log.LogWarning("Import: a {Format} file was refused: {Code}", format, card.Error!.Code);
                return new JobEnd("failed", card.Problem, card.Error);
            }
            read = new[] { statement };
        }
        else read = format switch
        {
            ImportFile.Mt940 => Mt940Reader.Read(ImportFile.Decode(bytes).Text, today, tokens),
            ImportFile.Camt => CamtReader.Read(bytes, tokens),
            ImportFile.Revolut => RevolutReader.Read(bytes, today),
            _ => FinanzguruReader.Read(bytes, today, tokens),
        };
        if (!read.Ok) { log.LogWarning("Import: a {Format} file was refused: {Code}", format, read.Error!.Code); return JobEnd.Failed(read.Error!); }
        var sources = read.Value;
        // the original stays (once per content): the runs point at it, so an import can be read again with today's reader without uploading the file again
        var sourceId = keptSource ?? await keptFiles.KeepAsync(userId, Finance.Sources.SourceKinds.ImportFile, format, FileName(fileName), Convert.ToBase64String(bytes), null, null, null, ct);
        log.LogInformation("Import: read a {Format} file: {Accounts} accounts, {Rows} rows read, {Skipped} rows skipped ({Reasons})", format, sources.Count,
            sources.Sum(s => s.Candidates.Count), sources.Sum(s => s.Refused.Count), Reasons(sources.SelectMany(s => s.Refused).GroupBy(r => r.Reason).Select(g => KeyValuePair.Create(g.Key, g.Count()))));
        if (format != ImportFile.Csv && accountId is not null && sources.Count > 1)
        {
            v.Fail("accountId", "import.several_accounts");
            return JobEnd.Failed(v.Error!);
        }

        // the upload's form buffered the file and this job copied it (two to three copies of it stand in the heap as garbage); what is read is all that is needed from here, and the planning below is the largest thing the app holds
        // (the heap ceiling, docs/DECISIONS.md): the garbage is let go first, while the heap is small and a collection costs a few milliseconds
        bytes = [];
        GC.Collect(2, GCCollectionMode.Forced, blocking: true, compacting: false);
        // each account of the file goes where the person said, else where it went the last time, else to the account with its IBAN, else to a new account made on apply
        var remembers = await imports.RememberedAsync(userId, format, [.. sources.Select(s => s.Key)], ct);
        // else to the account the file's reference finds among all the ids of the person's accounts (IBAN, e-mail, account or depot number, another id), only when it is one account
        var found = await ids.FindAsync(userId, [.. sources.SelectMany(s => s.Matches?.Select(m => m.Token) ?? [s.Key]).Distinct()], ct);
        var byIds = AccountMatching.ByIds(sources, found);
        var targets = new Dictionary<string, (Guid? Account, string? By)>(StringComparer.Ordinal);
        foreach (var source in sources)
            targets[source.Key] = accountId is not null ? (accountId, null) : remembers.TryGetValue(source.Key, out var kept) ? (kept.AccountId, null)
                : byIds.TryGetValue(source.Key, out var match) ? (match.AccountId, match.Via) : (null, null);
        var turnOn = new Dictionary<string, Banks.BankAccountOffer>(StringComparer.Ordinal);
        var named = format != ImportFile.Csv && accountId is null ? await ids.NamedAsync(userId, ct) : [];
        // else, for a file that names its accounts: an e-mail goes to the PayPal bank account (turned on or not), and one whose name fits is suggested (both marked, for the person to confirm)
        var offers = format != ImportFile.Csv && accountId is null && sources.Any(s => targets[s.Key].Account is null) ? await banks.OffersAsync(userId, ct) : [];
        if (accountId is null && format != ImportFile.Csv && targets.Values.Any(t => t.Account is null))
        {
            var taken = targets.Values.Where(t => t.Account is not null).Select(t => t.Account!.Value).ToHashSet();
            var takenBank = new HashSet<Guid>();
            foreach (var source in sources.Where(s => targets[s.Key].Account is null && IsEmail(s)))
                if (AccountMatching.ByProviderOf(offers, taken, takenBank) is { } offer)
                {
                    if (offer.AccountId is { } turnedOn) { targets[source.Key] = (turnedOn, AccountMatching.ByProvider); taken.Add(turnedOn); }
                    else { turnOn[source.Key] = offer; targets[source.Key] = (null, AccountMatching.ByProvider); takenBank.Add(offer.BankAccountId); }
                }
            // "Kreditkarte" is what most cards are called: a card's statement goes by its name only to an account of the same bank
            var ofBank = format != ImportFile.Pdf ? named : [.. named.Where(a => Finance.Cards.CardDebits.FromBank(a.Name, CardStatementReader.Bank) || Finance.Cards.CardDebits.FromBank(a.Institution ?? "", CardStatementReader.Bank))];
            var wanted = sources.ToDictionary(s => s.Key, s => turnOn.ContainsKey(s.Key) ? Guid.Empty : targets[s.Key].Account, StringComparer.Ordinal);
            foreach (var (key, bank) in AccountMatching.ByBanks(sources, wanted, named)) { targets[key] = (bank, AccountMatching.ByBank); wanted[key] = bank; }
            foreach (var (key, suggested) in AccountMatching.ByNames(sources, wanted, ofBank)) targets[key] = (suggested, AccountMatching.ByName);
        }
        // what an account made from a source is, and at which bank: the bank of the file's other accounts with the same bank code (the codes are public)
        var institutionOf = named.ToDictionary(a => a.Id, a => a.Institution);
        var others = sources.Select(s => (s.BankCode, Institution: turnOn.TryGetValue(s.Key, out var o) ? o.Institution : targets[s.Key].Account is { } t ? institutionOf.GetValueOrDefault(t) : null)).ToList();
        var upload = new ImportUpload(uploadId, format, FileName(fileName), sha, roles, sourceId);
        var runs = new List<PlannedRun>();
        foreach (var fromFile in sources)
        {
            job.Step("planning", runs.Count + 1, sources.Count);
            var (target, by) = targets[fromFile.Key];
            var made = fromFile with
            {
                Matches = null, MatchedBy = by, FileAccountNames = format == Ingest.Finanzguru ? [.. sources.Select(s => s.Name)] : null, MadeKind = fromFile.MadeKind ?? AccountMatching.KindOf(fromFile.Name, IsEmail(fromFile)),
                ReferenceToken = fromFile.Matches?.FirstOrDefault(m => m.Via == AccountIds.Iban)?.Token,
                TurnOn = turnOn.TryGetValue(fromFile.Key, out var offer) ? offer.BankAccountId : null,
            };
            var source = made with { MadeInstitution = offer?.Institution ?? made.MadeInstitution ?? AccountMatching.InstitutionOf(made, others) };
            var planned = await imports.PlanAsync(userId, upload, source, target, ct, today);
            if (!planned.Ok) { log.LogWarning("Import: a {Format} file could not be planned: {Code}", format, planned.Error!.Code); return JobEnd.Failed(planned.Error!); }
            runs.Add(planned.Value);
        }
        LogDryRun("dry run", format, runs);
        var view = lists.Keep(userId, uploadId, DryRunView.Of(runs));
        lists.KeepSummary(userId, uploadId, view.Digest, DryRun(uploadId, new UploadView(format, [.. runs.Select(RunSummary.Of)], view)));
        return new JobEnd("dry");
    }

    /// <summary>
    /// The PDF is handed to <see cref="Base.Ocr.IOcr"/> by path (it reads a file, not bytes): a private temp file, gone in every case. A digital PDF is read from its text layer in a moment.
    /// </summary>
    private async Task<CardRead> ReadPdfAsync(byte[] bytes, CancellationToken ct)
    {
        var path = Path.Combine(Path.GetTempPath(), "finance-" + Guid.NewGuid().ToString("N") + ".pdf");
        try
        {
            await File.WriteAllBytesAsync(path, bytes, ct);
            var lines = await ocr.ReadAsync(path, "application/pdf", ct);
            return lines.Ok ? CardStatementReader.Read(lines.Value.Lines, tokens) : new(null, lines.Error);
        }
        finally { try { File.Delete(path); } catch (IOException) { } }
    }

    private static bool IsEmail(SourceRows s) => s.Matches?.Any(m => m.Via == AccountIds.Email) == true;

    /// <summary>One line for a dry run: the accounts (matched to one that exists, to be made, found by name) and the rows by outcome; counts only.</summary>
    private void LogDryRun(string what, string format, IReadOnlyList<PlannedRun> runs)
    {
        var counts = runs.Select(r => r.Plan.Counts()).ToArray();
        log.LogInformation("Import: {What} of a {Format} file: {Accounts} accounts ({Matched} matched to an existing one, {NewAccounts} to be made, {ByName} suggested by name), rows new {New}, enriched {Enriched}, same {Same}, probably same {Probably}, balances {Balances}, refused ({Refused}), {Named} rows name a category",
            what, format, runs.Count, runs.Count(r => r.AccountId is not null), runs.Count(r => r.AccountId is null), runs.Count(r => r.Source.MatchedBy is not null),
            counts.Sum(c => c.New), counts.Sum(c => c.Enriched), counts.Sum(c => c.Same), counts.Sum(c => c.ProbablySame), counts.Sum(c => c.Balances),
            Reasons(counts.SelectMany(c => c.Refused).GroupBy(p => p.Key).Select(g => KeyValuePair.Create(g.Key, g.Sum(p => p.Value)))), runs.Sum(r => r.Source.Candidates.Count(c => c.MainCategory is not null)));
    }

    /// <summary>The column step answered: the waiting file is planned with the roles and the account the person chose, as a new upload (the job's id).</summary>
    public async Task<JobEnd> UploadWaitingAsync(Guid userId, Guid uploadId, PendingCsv waiting, Guid waitingId, Guid? accountId, string? roles, DateOnly today, JobProgress job, CancellationToken ct)
    {
        var end = await UploadAsync(userId, uploadId, waiting.Bytes, waiting.FileName, accountId, roles, today, job, ct);
        if (end.Outcome == "dry") pending.Forget(userId, waitingId);
        return end;
    }

    /// <summary>A new mapping of the accounts of the upload: every open run is planned again (a plan of 100 000 rows takes a while), and the lists of the dry run are made again.</summary>
    public async Task<JobEnd> MapAsync(Guid userId, Guid uploadId, IReadOnlyDictionary<string, Guid?> targets, IReadOnlySet<string> skips, DateOnly today, JobProgress job, CancellationToken ct)
    {
        job.Step("planning");
        lists.Forget(userId, uploadId);
        var mapped = await imports.MapAsync(userId, uploadId, targets, ct, today, skips);
        if (!mapped.Ok) { log.LogWarning("Import: a new mapping failed: {Code}", mapped.Error!.Code); return JobEnd.Failed(mapped.Error!); }
        LogDryRun("new mapping", mapped.Value[0].Plan.Format, mapped.Value);
        var view = lists.Keep(userId, uploadId, DryRunView.Of(mapped.Value));
        lists.KeepSummary(userId, uploadId, view.Digest, DryRun(uploadId, new UploadView(mapped.Value[0].Plan.Format, [.. mapped.Value.Select(RunSummary.Of)], view)));
        return new JobEnd("dry");
    }

    /// <summary>
    /// Applies the runs of an upload one after the other (the rows of each report their own progress). A plan that changed since the person looked ends the job as "changed": the new dry run of the file is kept and shown, and the
    /// person applies again with its digest. Nothing is written for a run after the one that changed.
    /// </summary>
    public async Task<JobEnd> ApplyAsync(Guid userId, Guid uploadId, IReadOnlyList<ApplyRun> runs, DateOnly today, JobProgress job, CancellationToken ct, bool keepIban = false)
    {
        // the kept view of the file is stale after an apply, and it holds every row of it while the apply needs the room: let go of it first
        lists.Forget(userId, uploadId);
        ImportCounts total = new(0, 0, 0, 0, 0, 0, new Dictionary<string, int>());
        var applied = 0;
        // one source says what is shown: "Konto X von Y · N Buchungen" and a bar that only grows (the rows of an account start again at 0 with the next one)
        var progress = new ApplyProgress(job, runs.Count);
        for (var i = 0; i < runs.Count; i++)
        {
            progress.StartAccount(i);
            var run = runs[i];
            var outcome = await imports.ApplyAsync(userId, run.RunId, Convert.FromHexString(run.Digest), run.Keep.ToHashSet(), ct, job, today, run.Same, progress, keepIban);
            // each account is its own transaction: what the runs before this one wrote stays, so the end names what was applied and what was not
            if (!outcome.Ok) log.LogWarning("Import: applying run {Number} of {Runs} failed: {Code} ({Applied} applied before)", i + 1, runs.Count, outcome.Error!.Code, applied);
            if (!outcome.Ok) return applied == 0 ? JobEnd.Failed(outcome.Error!) : new JobEnd("partial", new ApplyResult(total, applied, Rest(i), outcome.Error));
            if (outcome.Value is Changed changed)
            {
                log.LogInformation("Import: apply stopped, the plan changed since the dry run ({Applied} of {Runs} applied before)", applied, runs.Count);
                var upload = await imports.ViewAsync(userId, changed.UploadId, ct);
                if (!upload.Ok) return JobEnd.Failed(upload.Error!);
                lists.Keep(userId, changed.UploadId, upload.Value.View);
                return new JobEnd("changed", applied == 0 ? null : new ApplyResult(total, applied, Rest(i)));
            }
            var counts = ((Applied)outcome.Value).Counts;
            progress.EndAccount(counts.New);
            total = new ImportCounts(total.New + counts.New, total.Enriched + counts.Enriched, total.Same + counts.Same, total.ProbablySame + counts.ProbablySame, total.Kept + counts.Kept, total.Balances + counts.Balances,
                total.Refused.Concat(counts.Refused).GroupBy(p => p.Key).ToDictionary(g => g.Key, g => g.Sum(p => p.Value)), total.Booked + counts.Booked, total.Dropped + counts.Dropped);
            applied++;
        }
        log.LogInformation("Import: applied {Runs} accounts: new {New}, enriched {Enriched}, same {Same}, probably same {Probably} (kept {Kept}), balances {Balances}, refused ({Refused})",
            applied, total.New, total.Enriched, total.Same, total.ProbablySame, total.Kept, total.Balances, Reasons(total.Refused));
        return new JobEnd("applied", new ApplyResult(total, applied, []));

        List<Guid> Rest(int from) => [.. runs.Skip(from).Select(r => r.RunId)];
    }

    /// <summary>Takes an applied run back: what it created is deleted, what it enriched put back, unless a person changed that booking since.</summary>
    public async Task<JobEnd> RollbackAsync(Guid userId, Guid runId, JobProgress job, CancellationToken ct)
    {
        job.Step("rolling_back");
        if (await imports.UploadOfAsync(userId, runId, ct) is { } uploadId) lists.Forget(userId, uploadId);
        var done = await imports.RollbackAsync(userId, runId, ct);
        return done.Ok ? new JobEnd("rolled_back", done.Value) : JobEnd.Failed(done.Error!);
    }

    /// <summary>The lists of the open dry runs of an upload: the kept ones while the plans they were cut from are the current ones (the stored digests say so without opening a plan), else made again from the stored plans.</summary>
    public async Task<Result<DryRunView>> ViewAsync(Guid userId, Guid uploadId, CancellationToken ct)
    {
        var open = await imports.OpenDigestsAsync(userId, uploadId, ct);
        if (!open.Ok) return open.Error!;
        if (lists.Find(userId, uploadId, DryRunView.DigestOf(open.Value)) is { } kept) return kept;
        var upload = await imports.ViewAsync(userId, uploadId, ct);
        return upload.Ok ? lists.Keep(userId, uploadId, upload.Value.View) : upload.Error!;
    }

    /// <summary>The dry run as a page shows it: the totals, per account the mapping and the balance check, and the first page of each list.</summary>
    public async Task<Result<DryRunDto>> DryRunAsync(Guid userId, Guid uploadId, CancellationToken ct)
    {
        // the common case: the page that follows the job reads what the job made (the digests of the stored plans say whether it is still the current one, without opening a plan)
        var open = await imports.OpenDigestsAsync(userId, uploadId, ct);
        if (!open.Ok) return open.Error!;
        var digest = DryRunView.DigestOf(open.Value);
        if (open.Value.Count > 0 && lists.FindSummary(userId, uploadId, digest) is { } kept) return kept;
        // the kept lists hold every row of the file: let go of them before they are made again, so the two never stand together in memory (the heap ceiling)
        lists.Forget(userId, uploadId);
        var upload = await imports.ViewAsync(userId, uploadId, ct);
        if (!upload.Ok) return upload.Error!;
        var view = lists.Keep(userId, uploadId, upload.Value.View);
        var dto = DryRun(uploadId, upload.Value);
        lists.KeepSummary(userId, uploadId, view.Digest, dto);
        return dto;
    }

    /// <summary>
    /// The rows that are probably there already, from the place <paramref name="skip"/> on, each with the stored booking it matches when <paramref name="details"/> (the first of its matches; the dry run keeps only their ids). Without details the
    /// rows alone, however many (the apply needs every one of them to say which the person took as new).
    /// </summary>
    public async Task<Result<ImportPairs>> PairsAsync(Guid userId, Guid uploadId, int skip, int take, bool details, CancellationToken ct)
    {
        var view = await ViewAsync(userId, uploadId, ct);
        if (!view.Ok) return view.Error!;
        var (total, rows) = view.Value.Slice(DryRunView.ProbablySame, skip, take);
        var existing = details ? await imports.ExistingAsync(userId, [.. rows.Select(r => r.Matches.FirstOrDefault()).Where(m => m != Guid.Empty).Distinct()], ct) : [];
        return new ImportPairs(total, [.. rows.Select((r, i) => new ImportPair(skip + i, r, r.Matches.Count > 0 ? existing.GetValueOrDefault(r.Matches[0]) : null, Math.Max(0, r.Matches.Count - 1)))]);
    }

    /// <summary>The bookings that come in new (or enriched) for one account of the file, a piece of them by position: what the review shows when a row of an account is opened.</summary>
    public async Task<Result<ImportPairs>> RunRowsAsync(Guid userId, Guid uploadId, Guid runId, int skip, int take, CancellationToken ct)
    {
        var view = await ViewAsync(userId, uploadId, ct);
        if (!view.Ok) return view.Error!;
        var (total, rows) = view.Value.SliceOfRun(DryRunView.Coming, runId, skip, take);
        return new ImportPairs(total, [.. rows.Select((r, i) => new ImportPair(skip + i, r, null, 0))]);
    }

    public async Task<Result<Page<ImportRowDto>>> RowsAsync(Guid userId, Guid uploadId, string list, PageRequest page, CancellationToken ct)
    {
        var view = await ViewAsync(userId, uploadId, ct);
        return view.Ok ? view.Value.Page(list, page) : view.Error!;
    }

    private static DryRunDto DryRun(Guid uploadId, UploadView upload)
    {
        var counts = upload.Runs.Select(r => r.Counts).ToArray();
        var total = new ImportCounts(counts.Sum(c => c.New), counts.Sum(c => c.Enriched), counts.Sum(c => c.Same), counts.Sum(c => c.ProbablySame), 0,
            counts.Sum(c => c.Balances), counts.SelectMany(c => c.Refused).GroupBy(p => p.Key).ToDictionary(g => g.Key, g => g.Sum(p => p.Value)), counts.Sum(c => c.Booked), counts.Sum(c => c.Dropped));
        var first = PageRequest.From(null, null);
        var view = upload.View;
        return new DryRunDto("dry_run", uploadId, upload.Format, total, [.. upload.Runs.Select(r =>
        {
            var balance = r.Balance is { } b && r.Figure is { } figure ? new BalanceCheckDto(b.Outcome, b.Reason, MoneyJson.Text(figure.Money.Amount), figure.Money.Currency, figure.AsOf) : null;
            return new DryAccountDto(r.Id, r.Digest, r.Source.Key, r.Source.Name, r.Source.Currency, r.Source.IbanLast4, r.AccountId, r.Counts, balance, r.Source.MatchedBy,
                r.AccountId is null ? r.Source.MadeKind : null, r.AccountId is null && r.Source.MadeInstitution is { Length: > 0 } inst ? inst : null, r.Source.TurnOn, r.From, r.To, r.Source.Skipped, r.Source.Card is { } card ? Finance.Services.DryCardDto.Of(card) : null, r.Source is { Skipped: false, Iban: not null });
        })], view.Page(DryRunView.Coming, first).Value, view.Page(DryRunView.ProbablySame, first).Value, view.Page(DryRunView.Refused, first).Value);
    }
}
