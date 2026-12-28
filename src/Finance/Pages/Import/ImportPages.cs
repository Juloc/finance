using System.Globalization;
using Base.Core;
using Base.Service;
using Base.Ui;
using Finance.Accounts;
using Finance.Imports;
using Finance.Jobs;
using Finance.Services;

namespace Finance.Pages;

/// <summary>What the pages of the import share: where "back" leads (a checked local address, else the settings), the steps of the flow, and the notice of a failed post.</summary>
internal static class ImportAddress
{
    public static string Back(string? back) => RequestChecks.LocalOrNull(back) ?? "/settings";

    /// <summary>The address of a page of the import with the way back kept (and more of the query).</summary>
    public static string To(string path, string back, params (string Name, string Value)[] more) =>
        path + "?" + string.Join('&', [.. more.Select(x => x.Name + "=" + Uri.EscapeDataString(x.Value)), "back=" + Uri.EscapeDataString(back)]);

    /// <summary>
    /// The four steps of the wizard: Datei, Zuordnen (Spalten for a CSV), Doppelte, Prüfen. A step that was skipped (nothing to ask, no probable doubles) comes before the current one, so it is marked done. A done step leads back to its page
    /// when it has one: <paramref name="upload"/> is the upload's id (none on the start page), <paramref name="doubles"/> says whether there are doubles to decide (and <paramref name="decisions"/> what was decided, kept in the address).
    /// </summary>
    public static FlowSteps Steps(string current, bool csv, string back, string? upload, bool doubles, string? decisions = null) =>
        new("import.steps", current,
            new FlowStep("file", "import.step.file", To("/settings/import", back)),
            new FlowStep(ImportWizard.Accounts, csv ? "import.step.columns" : "import.step.accounts", upload is not null && !csv ? To("/settings/import/" + upload, back, ("step", ImportWizard.Accounts), ("all", "1")) : null),
            new FlowStep(ImportWizard.Dups, "import.step.dups", upload is not null && doubles ? To("/settings/import/" + upload, back, [("step", ImportWizard.Dups), .. decisions is null ? Array.Empty<(string, string)>() : [("dec", decisions)]]) : null),
            new FlowStep(ImportWizard.Review, "import.step.dry", upload is not null ? To("/settings/import/" + upload, back, ("step", ImportWizard.Review)) : null));

    public static IComponent? Problem(FormState form) => form.Problem is { } p ? new Notice("danger", new ProblemText(p)) : null;

    public static string Day(DateOnly? day) => day?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) ?? "";
}

/// <summary>
/// Einstellungen › Import aus Datei (PAGES.md): step one of four, the file: "Weitermachen" (the newest open upload), "Neue Datei" and "Frühere Dateien" (the earlier imports with "Zurücknehmen", an open upload that a newer one replaced with the badge "ersetzt"). A file is a form post that answers at once with a redirect to the page of its upload, whose job reads it
/// (docs/MOVE-1.0.md, decision 6); a rollback's job shows here. Opened from Konten or an account (<c>?account=</c>), the file goes to that account; <c>?back=</c> is where the person returns to after "übernehmen" (a checked local address).
/// </summary>
[Page("/settings/import", FinanzenHost.Perm.Write, MaxBody = ImportFlow.MaxFile + 64 * 1024)]
public sealed class ImportPage(StartImportUpload start, ReadImportRuns runs, ReadJob readJob, ReadAccountForm account, ReadKeptFiles keptFiles, ReadImportDryRun readDry, ReadBookingChoices choices) : Page
{
    private const int Rows = 40;   // runs, not files: an upload makes one run per account, and the list below shows one row per upload
    private readonly Dictionary<Guid, int> _runsOf = [];   // a row of the list that stands for an upload of several runs: how many
    private string _back = "/settings";
    private Guid? _jobId;
    private JobView? _job;
    private Page<ImportRun> _runs = new([], null);
    private string? _accountName;
    private IReadOnlyList<Finance.Sources.KeptFile> _kept = [];
    private string? _afterCursor;
    private ImportRun? _resume;
    private DryRunDto? _resumeDry;
    private string _resumeStep = ImportWizard.Review;
    private int _resumeAsked;

    private Column<ImportRun>[] Columns =>
    [
        new("import.col.file", static (ref Html h, ImportRun r) => { h.Text(r.FileName); if (r.State == "rolled_back") { h.Text(" "); Badge.Write(ref h, "import.rolled_back", ""); } else if (r.State is "previewed" or "expired") { h.Text(" "); Badge.Write(ref h, r.State == "previewed" ? "import.state_open" : "import.state_expired", ""); } }) { Link = (ref Html h, ImportRun r) => { if (r.State is "previewed" or "expired" && r.UploadId is { } upload) h.SetUrl(Attr.Href, "/settings/import/", upload, "?back=" + Uri.EscapeDataString("/settings")); } },
        // an open upload shows its time too, so two uploads of one file are told apart (on a phone as well)
        new("import.col.when", static (ref Html h, ImportRun r) => { if (r.State is "previewed" or "expired") h.At(r.CreatedAt); else h.On(r.AppliedAt ?? r.CreatedAt); }),
        // the second line: what the run did, and how many times the kept original of this file was applied (the former card "Gespeicherte Dateien" is folded in here)
        new("import.col.counts", (ref Html h, ImportRun r) =>
        {
            var any = false;
            if (r.State is "applied" or "rolled_back") { h.T("import.run_counts", ("n", r.Counts.New.ToString(CultureInfo.InvariantCulture)), ("e", r.Counts.Enriched.ToString(CultureInfo.InvariantCulture))); any = true; }
            if (KeptOf(r) is { } kept) { if (any) h.Text(" · "); h.T("import.kept_applied", ("n", kept.RunsApplied.ToString(CultureInfo.InvariantCulture))); }
        }) { OwnLine = true },
    ];

    /// <summary>The kept original of the file a run came from (the same file name): its id is what "Neu einlesen" takes.</summary>
    private Finance.Sources.KeptFile? KeptOf(ImportRun r) => _kept.Where(k => k.Name == r.FileName).OrderByDescending(k => k.RunsApplied).ThenByDescending(k => k.ReceivedAt).FirstOrDefault();   // the same name kept more than once: the copy that was applied

    /// <summary>
    /// One row per upload: the runs of one upload (one per account of its file, newest first in the list) become the newest of them with the sums of all, the day of the last one applied, "applied" when any is (taking
    /// back is per run, so the row has "Details"). A run with no upload stands alone.
    /// </summary>
    internal static IEnumerable<ImportRun> Grouped(IEnumerable<ImportRun> runs, Dictionary<Guid, int>? sizes = null)
    {
        foreach (var group in runs.GroupBy(r => r.UploadId ?? r.Id))
        {
            var all = group.ToArray();
            if (all.Length == 1) { yield return all[0]; continue; }
            var first = all[0];
            var counts = new ImportCounts(all.Sum(r => r.Counts.New), all.Sum(r => r.Counts.Enriched), all.Sum(r => r.Counts.Same), all.Sum(r => r.Counts.ProbablySame), all.Sum(r => r.Counts.Kept), all.Sum(r => r.Counts.Balances), new Dictionary<string, int>());
            sizes?.Add(first.Id, all.Length);
            yield return first with { Counts = counts, State = all.Any(r => r.State == "applied") ? "applied" : "rolled_back", AppliedAt = all.Max(r => r.AppliedAt), AccountId = null };
        }
    }

    public override async ValueTask Load(PageContext c)
    {
        _back = ImportAddress.Back(c.Query("back"));
        if (c.QueryGuid("job") is { } job)
        {
            _jobId = job;
            if (await c.Run(readJob, new ById(job)) is { Ok: true } found) _job = found.Value;
        }
        _afterCursor = c.Query("after");
        var list = await c.Run(runs, new ImportRunsQuery(c.Query("after"), Rows));
        if (!list.Ok) { c.Fail(list.Error!); return; }
        _runs = list.Value;
        // the newest open upload that no newer upload replaced is the one to go on with, on the first page of the list only; the others stay in "Frühere Dateien"
        // an upload with at least one applied run is not open: it is in "Frühere Dateien" and never offered here
        var appliedUploads = _runs.Items.Where(r => r.State is "applied" or "rolled_back" && r.UploadId is not null).Select(r => r.UploadId!.Value).ToHashSet();
        if (c.Query("after") is null && _runs.Items.FirstOrDefault(r => r.State == "previewed" && !r.Superseded && r.UploadId is { } u && !appliedUploads.Contains(u)) is { } newest
            && await c.Run(readDry, new ById(newest.UploadId!.Value)) is { Ok: true } dry && dry.Value.Accounts.Count > 0)
        {
            var currencies = await c.Run(choices, new ChoiceQuery());
            var currencyOf = currencies.Ok ? currencies.Value.Accounts.Where(a => a.Currency is not null).ToDictionary(a => a.Id, a => a.Currency!) : [];
            (_resume, _resumeDry) = (newest, dry.Value);
            _resumeAsked = ImportWizard.Asked(dry.Value, id => currencyOf.GetValueOrDefault(id)).Count;
            _resumeStep = ImportWizard.Next(dry.Value, _resumeAsked, dry.Value.Format == ImportFile.Csv);
        }
        if (await c.Run(keptFiles, new None()) is { Ok: true } files) _kept = files.Value;
        if (c.QueryGuid("account") is { } id && await c.Run(account, new AccountLookup(id)) is { Ok: true, Value.Account: { } found2 }) _accountName = found2.Name;
    }

    public override async ValueTask<PageResult> Post(PageContext c, FormData form)
    {
        var back = ImportAddress.Back(c.Query("back"));
        if (c.Request.Form.Files.GetFile("file") is not { Length: > 0 } file) return PageResult.Again(Error.Invalid("import.no_file", "Choose a file."));
        if (file.Length > ImportFlow.MaxFile) return PageResult.Again(Error.Invalid("import.file_too_large", "The file is too large."));
        // a bank file stays in memory and is never stored (ARCHITECTURE 5)
        var bytes = new byte[file.Length];
        await using (var stream = file.OpenReadStream()) await stream.ReadExactlyAsync(bytes, c.Ct);
        var started = await c.Run(start, new ImportUploadIn(bytes, file.FileName, c.QueryGuid("account"), null, null));
        return started.Ok ? PageResult.Redirect(ImportAddress.To("/settings/import/" + started.Value.ToString("D"), back)) : PageResult.Again(started.Error!);
    }

    public override void Define(PageBody page)
    {
        page.Title("import.title").Back(_back).Layout("narrow stack");
        page.Add(ImportAddress.Steps("file", false, _back, null, false));
        if (ImportAddress.Problem(Form) is { } problem) page.Add(problem);
        var here = ImportAddress.To("/settings/import", _back);
        if (_jobId is { } job)
        {
            if (_job is null or { State: "running" or "failed" }) page.Add(JobAddress.Region(job, _job, here, here));
            else if (_job.Result is RolledBack undone) page.Add(new Notice("ok", new Say("import.rolled_back_done_counts", ("deleted", undone.Deleted.ToString(CultureInfo.InvariantCulture)), ("restored", undone.Restored.ToString(CultureInfo.InvariantCulture)), ("kept", undone.Kept.Count.ToString(CultureInfo.InvariantCulture)))));
        }
        if (_accountName is not null) page.Add(new Notice("", new Say("import.for_account", ("name", _accountName))));
        if (_resume is { UploadId: { } upload } resume && _resumeDry is { } dry)
        {
            var counts = ImportWizard.Rows(dry.Counts);
            page.Add(new Card("import.resume",
                new RowList(new ListRow(new Lead(Ic.Archive, "f"), new Piece((ref Html h) => h.Text(resume.FileName)),
                    new Piece((ref Html h) => { h.T("import.resume_meta", ("rows", Fmt.Number(ref h, counts, 0)), ("accounts", Fmt.Number(ref h, dry.Accounts.Count, 0))); h.Text(" · "); h.T("import.uploaded_at"); h.Text(" "); h.At(resume.CreatedAt); }))),
                new Notice("accent", new Piece((ref Html h) => { h.T("import.resume_next"); h.Text(" "); h.T("import.next." + _resumeStep); h.Text("."); })),
                new El(Tag.Div, new LinkButton(ImportAddress.To("/settings/import/" + upload.ToString("D"), _back, ("step", _resumeStep)), "common.next", true) { IconName = Ic.Right }).Class("cluster").Class("end")));
        }
        page.Add(new Card("import.new_file",
            new Muted(new T("import.new_file_text")),
            new FileDrop(ImportAddress.To("/settings/import", _back), "file") { HintKey = "import.formats", Accept = ".csv,.txt,.sta,.mt940,.940,.camt,.xml,.xlsx,.xls,.zip,.pdf", TitleKey = "import.drop" }));
        // "Frühere Dateien": only what was applied at least once (an applied or taken back run; a kept file that was applied). An upload that was never applied is not listed: the newest is "Weitermachen" above, the others are of no use
        string? c0 = _afterCursor;
        _runsOf.Clear();
        var shown = Grouped(_runs.Items.Where(r => r.State is "applied" or "rolled_back"), _runsOf).ToArray();
        // a kept file that was applied but has no entry of its own above is a row too (one row per file): its state is "kept", its id the kept file's
        if (_runs.Next is null && c0 is null)
            shown = [.. shown, .. _kept.Where(k => k.RunsApplied > 0 && !shown.Any(r => r.FileName == k.Name)).Select(k => new ImportRun(k.Id, null, null, k.Format, k.Name, "kept", new ImportCounts(0, 0, 0, 0, 0, 0, new Dictionary<string, int>()), k.ReceivedAt, null))];
        if (shown.Length > 0 || _runs.Next is not null)
        {
            page.Add(new Card("import.history", new Table<ImportRun>(shown, Columns, "import.history_empty")
            {
                LabelKey = "import.history",
                Actions = (ref Html h, ImportRun r) =>
                {
                    if (r.State is "previewed" or "expired" && r.UploadId is { } upload) RowAction.Link(ref h, "/settings/import/", upload, "?back=" + Uri.EscapeDataString(_back), "import.continue", Ic.Edit);
                    if (r.State is "previewed" or "expired" && KeptOf(r) is { } keptFile) RowAction.Post(ref h, "/settings/import/replay/", keptFile.Id, "", "import.replay", Ic.Refresh, RowKind.Quiet, "do", "replay", ImportAddress.To("/settings/import", _back));
                    if (r.AccountId is not null && !_runsOf.ContainsKey(r.Id) && r.State is "applied" or "rolled_back") RowAction.Link(ref h, "/accounts/", r.AccountId.Value, "", "menu.bookings", Ic.List);
                    if (r.State is "applied" or "rolled_back" or "kept") RowAction.Post(ref h, "/settings/import/replay/", KeptOf(r)?.Id ?? r.Id, "", "import.replay", Ic.Refresh, RowKind.Quiet, "do", "replay", ImportAddress.To("/settings/import", _back));
                    if (_runsOf.ContainsKey(r.Id) && r.UploadId is { } files) RowAction.Link(ref h, "/settings/import/files/", files, "?back=" + Uri.EscapeDataString(_back), "import.details", Ic.List);
                    else if (r.State == "applied") RowAction.Link(ref h, "/settings/import/runs/", r.Id, "/rollback?back=" + Uri.EscapeDataString(_back), "import.rollback", Ic.Refresh, RowKind.Danger);
                },
            }) { Flush = true });
            page.Add(new Pager(_runs.Next is { } next ? ImportAddress.To("/settings/import", _back, ("after", next)) : null));
        }
    }
}

/// <summary>The details of a row of "Frühere Dateien": the runs of one upload, one per account of its file, each with its counts and its own "Zurücknehmen" (taking back is per run).</summary>
[Page("/settings/import/files/{id:guid}", FinanzenHost.Perm.Write, MaxBody = 4096)]
public sealed class ImportFilePage(ReadUploadRuns read) : Page
{
    private UploadRun[] _runs = [];
    private string _back = "/settings";

    public override async ValueTask Load(PageContext c)
    {
        _back = ImportAddress.Back(c.Query("back"));
        var found = await c.Run(read, new ById(c.RouteGuid("id") ?? Guid.Empty));
        if (!found.Ok) { c.Fail(found.Error!); return; }
        _runs = found.Value;
    }

    public override void Define(PageBody page)
    {
        var back = ImportAddress.To("/settings/import", _back);
        page.Title("import.details_title").Back(back).Layout("narrow stack");
        page.Add(new Card("import.details_runs", new Table<UploadRun>(_runs,
        [
            new("import.col.account", static (ref Html h, UploadRun r) => { h.Text(r.Account); if (r.Run.State == "rolled_back") { h.Text(" "); Badge.Write(ref h, "import.rolled_back", ""); } }),
            new("import.col.counts", static (ref Html h, UploadRun r) => h.T("import.run_counts", ("n", r.Run.Counts.New.ToString(CultureInfo.InvariantCulture)), ("e", r.Run.Counts.Enriched.ToString(CultureInfo.InvariantCulture)))) { OwnLine = true },
        ], "import.history_empty")
        {
            LabelKey = "import.details_runs",
            Actions = (ref Html h, UploadRun r) =>
            {
                if (r.Run.AccountId is { } account && r.Run.State is "applied" or "rolled_back") RowAction.Link(ref h, "/accounts/", account, "", "menu.bookings", Ic.List);
                if (r.Run.State == "applied") RowAction.Link(ref h, "/settings/import/runs/", r.Run.Id, "/rollback?back=" + Uri.EscapeDataString(_back), "import.rollback", Ic.Refresh, RowKind.Danger);
            },
        }) { Flush = true });
    }
}

/// <summary>The question before an applied import is taken back (DIALOG-01): what it created is deleted and what it enriched put back; a booking the person changed since is kept. The rollback is a job; its page is the history.</summary>
[Page("/settings/import/runs/{id:guid}/rollback", FinanzenHost.Perm.Write, MaxBody = 4096)]
public sealed class ImportRollbackPage(ReadImportRun read, StartImportRollback rollback) : Page
{
    private ImportRun? _run;
    private string _back = "/settings";

    public override async ValueTask Load(PageContext c)
    {
        _back = ImportAddress.Back(c.Query("back"));
        var found = await c.Run(read, new ById(c.RouteGuid("id") ?? Guid.Empty));
        if (!found.Ok) { c.Fail(found.Error!); return; }
        _run = found.Value;
    }

    public override async ValueTask<PageResult> Post(PageContext c, FormData form)
    {
        var back = ImportAddress.Back(c.Query("back"));
        var started = await c.Run(rollback, new ById(c.RouteGuid("id") ?? Guid.Empty));
        return started.Ok ? PageResult.Redirect(ImportAddress.To("/settings/import", back, ("job", started.Value.ToString("D")))) : PageResult.Fail(started.Error!);
    }

    public override void Define(PageBody page) =>
        page.Title("import.rollback_title").AddDialog(new Confirm("import.rollback_title", "import.rollback_text", "name", _run!.FileName, "import.rollback",
            ImportAddress.To("/settings/import/runs/" + _run.Id.ToString("D") + "/rollback", _back), ImportAddress.To("/settings/import", _back)) { IconName = Ic.Refresh });
}

/// <summary>"Neu einlesen" (Bisher): the kept original of an import (the id is a kept file's or a run's) is read again with today's reader and leads to the page of the new dry run, which is the upload's page.</summary>
[Page("/settings/import/replay/{id:guid}", FinanzenHost.Perm.Write, PostOnly = true, MaxBody = 4096)]
public sealed class ImportReplayPage(StartImportReplay replay) : Page
{
    public override ValueTask Load(PageContext c) => ValueTask.CompletedTask;

    public override async ValueTask<PageResult> Post(PageContext c, FormData form)
    {
        var back = ImportAddress.Back(c.Query("back"));
        var started = await c.Run(replay, new ById(c.RouteGuid("id") ?? Guid.Empty));
        return started.Ok ? PageResult.Redirect(ImportAddress.To("/settings/import/" + started.Value.ToString("D"), back)) : PageResult.Fail(started.Error!);
    }

    public override void Define(PageBody page) { }
}
