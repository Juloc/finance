using System.Globalization;
using Base.Core;
using Base.Service;
using Base.Ui;
using Finance.Export;
using Finance.Imports;
using Finance.Jobs;
using Finance.Services;

namespace Finance.Pages;

/// <summary>
/// Einstellungen › Daten (PAGES.md, ARCHITECTURE 18): everything of a person in one file, and the way back. "Exportieren" asks for the proof first (the confirm page of the base and back), then makes the file as a job with its
/// progress and offers it once; "Wiederherstellen" leads to the page that reads a file in. What an export holds is said in numbers before it is asked for, with the time of the last one; what it does not hold is a folded list.
/// </summary>
[Page("/settings/data", FinanzenHost.Perm.Write, MaxBody = 4096)]
public sealed class DataPage(ReadExportInfo read, StartExport export) : Page
{
    private static readonly string[] Main = ["accounts", "bookings", "categories", "merchants", "category_rules", "contracts", "budgets", "loans", "assets"];
    private ExportInfo _info = new(new Dictionary<string, long>(), null);

    public override async ValueTask Load(PageContext c)
    {
        var found = await c.Run(read, default);
        if (!found.Ok) { c.Fail(found.Error!); return; }
        _info = found.Value;
    }

    public override async ValueTask<PageResult> Post(PageContext c, FormData form)
    {
        var started = await c.Run(export, default);
        return started.Ok ? PageResult.Redirect("/settings/data/export/" + started.Value.ToString("D")) : PageResult.Again(started.Error!);
    }

    private static readonly Dictionary<string, (string Icon, int Cat)> Marks = new() { ["accounts"] = ("bank", 5), ["bookings"] = (Ic.List, 1), ["categories"] = (Sym.Tag, 6), ["merchants"] = ("cart", 4), ["category_rules"] = (Ic.Spark, 2), ["contracts"] = (Ic.Refresh, 7), ["budgets"] = (Ic.Clock, 3), ["loans"] = (Ic.Down, 9), ["assets"] = ("home", 8) };

    /// <summary>What an export holds, a row per kind; what it does not hold and why stands behind the last one.</summary>
    private sealed class Counts(ExportInfo info) : IComponent
    {
        public void Write(ref Html h)
        {
            List<IComponent> rows = [];
            foreach (var kind in Main)
                if (info.Counts.TryGetValue(kind, out var n))
                    rows.Add(new PartRow(PartRow.Tile(Marks[kind].Icon, Marks[kind].Cat), new T("data.kind." + kind), null, new Text(TidyShell.Number(n))));
            PartRow.Tray(ref h, rows, two: true);
        }
    }

    private sealed class NotExported : IComponent
    {
        public void Write(ref Html h) => PartRow.Tray(ref h, ExportKinds.NotExported().Select(k =>
            new PartRow(PartRow.Tile(Ic.Lock, 9), new Piece((ref Html w) => { if (!w.TryT("export.not." + k.Code)) w.Text(k.Code); }), new Piece((ref Html w) => w.TryT("export.not." + k.Code + ".why")), new Text(""))), two: true);
    }

    public override void Define(PageBody page)
    {
        page.Title("data.title").Back("/settings").Layout("stack");
        if (ImportAddress.Problem(Form) is { } problem) page.Add(problem);
        page.Add(new Card("data.export_title", new El(Tag.P, new T("data.export_text")), new Form("/settings/data") { Id = "export", Layout = "" }));
        page.Add(new Counts(_info));
        if (_info.LastExport is { } last) page.Add(new Muted(new Piece((ref Html h) => h.T("data.last_export", ("when", h.When(last))))));
        page.Add(new FoldCard("data.not_included", new NotExported()));
        page.Add(new ActionBar(null, null, [new Button("data.export", ButtonKind.Primary) { IconName = "download", FormId = "export" }, new LinkButton("/settings/data/restore", "data.restore_title", ButtonKind.Quiet) { IconName = Sym.Upload }]) { Pill = true });
    }
}

/// <summary>
/// The export's page: its progress while the job writes the file (the kinds, k of n), and when it ended the file, offered once. The file waits on the disk for ten minutes (or until it is sent) and is never kept
/// beyond that; the person's own browser asks for it with a plain link, so the save dialog and the progress of the download are the browser's.
/// </summary>
[Page("/settings/data/export/{id:guid}", FinanzenHost.Perm.Write)]
public sealed class ExportJobPage(ReadJob read) : Page
{
    private Guid _id;
    private JobView? _job;

    public override async ValueTask Load(PageContext c)
    {
        _id = c.RouteGuid("id") ?? Guid.Empty;
        if (await c.Run(read, new ById(_id)) is { Ok: true } found) _job = found.Value;
    }

    public override void Define(PageBody page)
    {
        page.Title("data.export_title").Back("/settings/data").Layout("narrow stack");
        var here = "/settings/data/export/" + _id.ToString("D");
        if (_job is { State: "done", Result: ExportDownload file })
        {
            page.Add(new Card("data.export_ready", new El(Tag.P, new Say("data.export_ready_text", ("name", file.Name))),
                new El(Tag.Div, new LinkButton(here + "/file", "data.download", true) { IconName = Ic.Down }, new LinkButton("/settings/data", "common.back", false) { IconName = Ic.Left }).Class("cluster").Class("end")));
            return;
        }
        if (_job is { State: "done" }) page.Add(new Card("data.export_title", new El(Tag.P, new T("data.export_sent")), new El(Tag.Div, new LinkButton("/settings/data", "common.back", true) { IconName = Ic.Left }).Class("cluster").Class("end")));
        else page.Add(JobAddress.Region(_id, _job, here, "/settings/data"));
    }
}

/// <summary>
/// Wiederherstellen: three named steps, Datei · Probelauf · Fertig, like the file import. The file is read in a job (the guard of a ZIP, then the whole restore in a transaction that is rolled back): the dry run shows what a restore would
/// add, never what it would change ("Anders" stays as it is for the person). The server keeps no copy of the file, so "wiederherstellen" asks for the same file again, with the digest of the dry run. A restore adds what is missing and
/// never changes what is there. The proof (the confirm page) is asked before the file is chosen: a file does not survive a trip to the confirm page.
/// </summary>
[Page("/settings/data/restore", FinanzenHost.Perm.Write, MaxBody = 256 * 1024 * 1024 + 64 * 1024)]
public sealed class RestorePage(ReadRestoreGate gate, ReadJob readJob, StartRestoreCheck check, StartRestoreApply apply, TimeProvider time, Zones zones) : Page
{
    private enum State { File, Job, Plan, Done }

    private State _state;
    private Guid? _jobId;
    private JobView? _job;
    private RestorePlan? _plan;
    private bool _changed;
    private DateOnly _today;

    public override async ValueTask Load(PageContext c)
    {
        _today = PersonDay.Of(zones, time, c.Caller);
        if (c.QueryGuid("job") is { } id)
        {
            _jobId = id;
            if (await c.Run(readJob, new ById(id)) is { Ok: true } found) _job = found.Value;
            if (_job is { State: "done", Result: RestorePlan plan })
            {
                _plan = plan;
                _changed = _job.Outcome == "digest_changed";
                _state = _job.Outcome == "restored" ? State.Done : State.Plan;
                return;
            }
            _state = State.Job;
            return;
        }
        _state = State.File;
        // the proof first (the confirm page and back), so the file is chosen with it standing
        await c.Run(gate, default);
    }

    public override async ValueTask<PageResult> Post(PageContext c, FormData form)
    {
        if (c.Request.Form.Files.GetFile("file") is not { Length: > 0 } file) return PageResult.Again(Error.Invalid("import.no_file", "Choose a file."));
        await using var stream = file.OpenReadStream();
        var digest = c.Query("digest");
        var started = digest is { Length: > 0 }
            ? await c.Run(apply, new RestoreApplyIn(stream, digest))
            : await c.Run(check, new RestoreUpload(stream));
        return started.Ok ? PageResult.Redirect("/settings/data/restore?job=" + started.Value.ToString("D")) : PageResult.Again(started.Error!);
    }

    private static FlowSteps Steps(string current) => new("data.steps", current,
        new FlowStep("file", "data.step.file", "/settings/data/restore"), new FlowStep("dry", "data.step.dry"), new FlowStep("done", "data.step.done"));

    public override void Define(PageBody page)
    {
        page.Title("data.restore_title").Back("/settings/data").Layout("narrow stack");
        if (ImportAddress.Problem(Form) is { } problem) page.Add(problem);
        switch (_state)
        {
            case State.File:
                page.Add(Steps("file"));
                page.Add(new Card(null, new El(Tag.P, new T("data.restore_text")),
                    new FileDrop("/settings/data/restore", "file") { TitleKey = "data.drop", HintKey = "data.hint", Accept = ".zip,application/zip" }));
                break;
            case State.Job:
                var here = "/settings/data/restore?job=" + _jobId!.Value.ToString("D");
                page.Add(Steps("dry"));
                page.Add(JobAddress.Region(_jobId.Value, _job, here, "/settings/data/restore"));
                break;
            case State.Plan:
                page.Add(Steps("dry"));
                PlanCard(page);
                break;
            default:
                page.Add(Steps("done"));
                var total = _plan!.Kinds.Sum(k => k.New);
                page.Add(new Card("data.done_title", new El(Tag.P, new Say("data.done", ("n", total.ToString(CultureInfo.InvariantCulture)))), new Muted(new T("data.done_banks"))));
                page.Add(new RestoreKinds(_plan));
                if (Reasons(_plan) is { } reasons) page.Add(reasons);
                page.Add(new El(Tag.Div, new LinkButton("/settings/data/restore", "data.again", false) { IconName = Ic.Refresh }, new LinkButton("/settings/data", "common.back", true) { IconName = Ic.Left }).Class("cluster").Class("end"));
                break;
        }
    }

    private void PlanCard(PageBody page)
    {
        var plan = _plan!;
        var totals = (New: plan.Kinds.Sum(k => k.New), Same: plan.Kinds.Sum(k => k.Same), Differs: plan.Kinds.Sum(k => k.Differs), Refused: plan.Kinds.Sum(k => k.Refused.Values.Sum()));
        if (_changed) page.Add(new Notice("warn", new T("err.export.digest_changed")));
        page.Add(new Muted(new Say("data.file_of", ("when", plan.CreatedAt.Length >= 10 ? plan.CreatedAt[..10] : plan.CreatedAt), ("version", plan.Version.ToString(CultureInfo.InvariantCulture)))));
        page.Add(new NumberStrip("data.counts", new NumberBox(Ic.Plus, totals.New, "data.col.new"), new NumberBox(Ic.Copy, totals.Same, "data.col.same"),
            new NumberBox(Ic.Edit, totals.Differs, "data.col.differs"), new NumberBox(Ic.XCircle, totals.Refused, "data.col.refused")));
        page.Add(new RestoreKinds(plan));
        if (Reasons(plan) is { } reasons) page.Add(reasons);
        if (plan.Kinds.Where(k => k.Examples.Count > 0 && k.Kind != "bookings").ToArray() is { Length: > 0 } examples) page.Add(new FoldCard("data.examples", new Examples(examples)));
        if (plan.Coming.Count > 0)
        {
            page.Add(new El(Tag.H2, new T("data.coming")).Class("section-title"));
            page.Add(new DayList<ComingBooking>(plan.Coming, static r => r.Day ?? DateOnly.MinValue, "data.coming", static (ref Html h, ComingBooking r) => { if (r.Counterparty.Length > 0) h.Text(r.Counterparty); else if (r.Purpose.Length > 0) h.Text(r.Purpose); else h.T("booking.no_name"); })
            {
                Sub = static (ref Html h, ComingBooking r) => { if (r.Counterparty.Length > 0 && r.Purpose.Length > 0) { h.Text(r.Purpose); h.Text(" · "); } h.T("import.count.new"); },
                Amount = static (ref Html h, ComingBooking r) => MoneyText.Write(ref h, ImportNumber.Parse(r.Amount, ImportNumber.ThreeDigitTail.Decimal), r.Currency),
                Lead = static (ref Html h, ComingBooking r) => new Avatar(r.Counterparty.Length > 0 ? r.Counterparty : r.Purpose).Write(ref h),
                Today = _today, Id = "coming",
            });
            if (totals.New > plan.Coming.Count && plan.Kinds.FirstOrDefault(k => k.Kind == "bookings")?.New > plan.Coming.Count) page.Add(new Muted(new Say("data.coming_more", ("n", plan.Coming.Count.ToString(CultureInfo.InvariantCulture)))));
        }
        // the server keeps no copy of the file: the same file again, with the digest of this dry run
        if (totals.New > 0)
            page.Add(new Card("data.apply_title", new El(Tag.P, new T("data.apply_text")),
                new FileDrop("/settings/data/restore?digest=" + Uri.EscapeDataString(plan.Digest), "file") { TitleKey = "data.drop_again", HintKey = "data.hint", Accept = ".zip,application/zip", SubmitKey = "data.apply_send", Id = "again" }));
        page.Add(new El(Tag.Div, new LinkButton("/settings/data/restore", totals.New > 0 ? "common.back" : "data.again", totals.New == 0) { IconName = Ic.Left }).Class("cluster").Class("end"));
    }

    private static IComponent? Reasons(RestorePlan plan)
    {
        var any = plan.Kinds.Any(k => k.Refused.Count > 0 || k.NeedsAction.Count > 0 || k.Differs > 0);
        return any ? new Card("data.attention", new Attention(plan)) : null;
    }

    /// <summary>The plan as a table: a row per kind with its numbers.</summary>
    private sealed class RestoreKinds(RestorePlan plan) : IComponent
    {
        private static readonly Column<RestoreKind>[] Columns =
        [
            new("data.col.kind", static (ref Html h, RestoreKind k) => { if (!h.TryT("data.kind." + k.Kind)) h.Text(k.Kind); }),
            new("data.col.new", static (ref Html h, RestoreKind k) => Number(ref h, k.New, "data.col.new")) { End = true },
            new("data.col.same", static (ref Html h, RestoreKind k) => Number(ref h, k.Same, "data.col.same")) { End = true },
            new("data.col.differs", static (ref Html h, RestoreKind k) => Number(ref h, k.Differs, "data.col.differs")) { End = true },
            new("data.col.refused", static (ref Html h, RestoreKind k) => Number(ref h, k.Refused.Values.Sum(), "data.col.refused")) { End = true },
        ];

        private static void Number(ref Html h, int n, string label)
        {
            h.Open(Tag.Span); h.Class("sr-only"u8); h.T(label); h.Close(Tag.Span);
            h.Num(n);
        }

        public void Write(ref Html h)
        {
            var rows = plan.Kinds.Where(k => k.New > 0 || k.Same > 0 || k.Differs > 0 || k.Refused.Count > 0 || k.NeedsAction.Count > 0).ToArray();
            new Table<RestoreKind>(rows, Columns, "data.nothing.title") { LabelKey = "data.plan", Empty = new EmptyState(Ic.Inbox, "data.nothing.title", "data.nothing.text") }.Write(ref h);
        }
    }

    /// <summary>What was refused and what needs the person, in words: "3 Buchungen: Konto fehlt".</summary>
    private sealed class Attention(RestorePlan plan) : IComponent
    {
        public void Write(ref Html h)
        {
            h.Open(Tag.Ul); h.Class("list"u8);
            foreach (var k in plan.Kinds)
            {
                foreach (var (code, n) in k.Refused) Line(ref h, "data.refused_line", k.Kind, code, n, Ic.Alert);
                foreach (var (code, n) in k.NeedsAction) Line(ref h, "data.needs_line", k.Kind, code, n, Ic.Info);
                if (k.Differs > 0)
                {
                    h.Open(Tag.Li); h.Class("row"u8); Icon.Write(ref h, Ic.Info);
                    h.Open(Tag.Span); h.Class("row-main"u8); h.T("data.differs_line", ("n", k.Differs.ToString(CultureInfo.InvariantCulture)), ("kind", Kind(ref h, k.Kind))); h.Close(Tag.Span);
                    h.Close(Tag.Li);
                }
            }
            h.Close(Tag.Ul);
            if (plan.Kinds.Any(k => k.NeedsAction.ContainsKey("iban_needed"))) new LinkButton("/rules", "data.to_rules", false) { IconName = Ic.Right }.Write(ref h);
        }

        private static string Kind(ref Html h, string kind) => h.Texts.Has("data.kind." + kind) ? System.Text.Encoding.UTF8.GetString(h.Texts.Get("data.kind." + kind)) : kind;

        private static void Line(ref Html h, string key, string kind, string code, int n, string icon)
        {
            h.Open(Tag.Li); h.Class("row"u8); Icon.Write(ref h, icon);
            h.Open(Tag.Span); h.Class("row-main"u8);
            h.T(key, ("n", n.ToString(CultureInfo.InvariantCulture)), ("kind", Kind(ref h, kind)), ("reason", h.Texts.Has("export.reason." + code) ? System.Text.Encoding.UTF8.GetString(h.Texts.Get("export.reason." + code)) : code));
            h.Close(Tag.Span);
            h.Close(Tag.Li);
        }
    }

    /// <summary>The first examples of each kind: what would happen to them and their name.</summary>
    private sealed class Examples(RestoreKind[] kinds) : IComponent
    {
        public void Write(ref Html h)
        {
            foreach (var k in kinds)
            {
                h.Open(Tag.Strong); if (!h.TryT("data.kind." + k.Kind)) h.Text(k.Kind); h.Close(Tag.Strong);
                h.Open(Tag.Ul); h.Class("list"u8);
                foreach (var e in k.Examples)
                {
                    h.Open(Tag.Li); h.Class("muted"u8);
                    if (!h.TryT("data.outcome." + e.Outcome)) h.Text(e.Outcome);
                    if (e.Code is { } code) { h.Text(" ("); if (!h.TryT("export.reason." + code)) h.Text(code); h.Text(")"); }
                    h.Text(": "); h.Text(e.Label.Length > 0 ? e.Label : "…");
                    h.Close(Tag.Li);
                }
                h.Close(Tag.Ul);
            }
        }
    }
}
