using System.Globalization;
using Base.Core;
using Base.Service;
using Base.Ui;
using Finance.Depot;
using Finance.Imports;
using Finance.Services;

namespace Finance.Pages;

/// <summary>
/// Vermögen › Depot › "Depot aus Datei" (docs/DECISIONS.md, "Depot aus Datei"): the trades of a broker's CSV, workbook or PDF statement (one PDF per upload). Two steps on one page: the file (a form post that reads it and answers with a redirect to the preview) and the preview
/// ("neu" and "schon da" per trade, what could not be read, and a yes that writes only the new ones). A file is never stored; what it said waits in memory for fifteen minutes. Nothing here focuses a field.
/// </summary>
[Page("/wealth/depots/{id:guid}/import", FinanzenHost.Perm.Write, MaxBody = ImportFlow.MaxFile + 64 * 1024)]
[Budget(Trips = 12)]
public sealed class DepotImportPage(PrepareDepotImport prepare, ReadDepotImport read, ApplyDepotImport apply) : Page
{
    private const int Shown = 200, ShownRefused = 20;
    private Guid _account;
    private Guid? _waiting;
    private DepotImportView? _view;

    public override async ValueTask Load(PageContext c)
    {
        _account = c.RouteGuid("id") ?? Guid.Empty;
        _waiting = c.QueryGuid("p");
        if (_waiting is { } id)
        {
            var r = await c.Run(read, new DepotImportRef(_account, id));
            if (!r.Ok) { c.Fail(r.Error!); return; }
            _view = r.Value;
        }
    }

    public override async ValueTask<PageResult> Post(PageContext c, FormData form)
    {
        var account = c.RouteGuid("id") ?? Guid.Empty;
        if (c.QueryGuid("p") is { } waiting)
        {
            var done = await c.Run(apply, new DepotImportRef(account, waiting));
            return done.Ok ? PageResult.Redirect(DepotPage.Address(account), done.Value.Written == 0 ? "depot.import_nothing" : "depot.import_done") : PageResult.Fail(done.Error!);
        }
        if (c.Request.Form.Files.GetFile("file") is not { Length: > 0 } file) return PageResult.Again(Error.Invalid("import.no_file", "Choose a file."));
        if (file.Length > ImportFlow.MaxFile) return PageResult.Again(Error.Invalid("import.file_too_large", "The file is too large."));
        // a broker's file stays in memory and is never stored (ARCHITECTURE 5)
        var bytes = new byte[file.Length];
        await using (var stream = file.OpenReadStream()) await stream.ReadExactlyAsync(bytes, c.Ct);
        var read = await c.Run(prepare, new DepotFileIn(account, bytes, file.FileName));
        return read.Ok ? PageResult.Redirect($"/wealth/depots/{account:D}/import?p={read.Value:D}") : PageResult.Again(read.Error!);
    }

    public override void Define(PageBody page)
    {
        page.Title("depot.import.title").Back(DepotPage.Address(_account)).Layout("narrow stack");
        if (Form.Problem is { } p) page.Add(new Notice("danger", new ProblemText(p)));
        var here = $"/wealth/depots/{_account:D}/import";
        if (_view is not { } view)
        {
            page.Add(new Card(null, new FileDrop(here, "file") { HintKey = "depot.import.formats", Accept = ".csv,.xlsx,.pdf", TitleKey = "import.drop" }));
            return;
        }
        var plan = view.Plan;
        page.Add(new Notice(plan.New > 0 && plan.OversellName is null ? "ok" : "", new Say("depot.import.summary", ("file", view.FileName), ("new", plan.New.ToString(CultureInfo.InvariantCulture)), ("known", plan.Known.ToString(CultureInfo.InvariantCulture)), ("refused", plan.Refused.Count.ToString(CultureInfo.InvariantCulture)))));
        if (plan.OversellName is { } name) page.Add(new Notice("danger", new Say("depot.import.oversell", ("name", name), ("day", plan.OversellDay is { } d ? PlanText.Day(d) : ""))));
        var columns = new Column<PlannedTrade>[]
        {
            new("depot.import.col.day", static (ref Html h, PlannedTrade r) => h.Text(PlanText.Day(r.Trade.Day))),
            new("depot.import.col.trade", static (ref Html h, PlannedTrade r) =>
            {
                h.T("trade.type." + r.Trade.Type);
                if ((r.Trade.Name ?? r.Trade.Isin ?? r.Trade.Wkn) is { } who) { h.Open(Tag.Span); h.Class("rm"u8); h.Text(" · " + SecurityName.Readable(who)); h.Close(Tag.Span); }
            }),
            new("depot.import.col.pieces", static (ref Html h, PlannedTrade r) => { if (r.Trade.Quantity is { } q) h.Text(DepotText.Pieces(h, q)); }) { End = true, PhoneHide = true },
            new("depot.import.col.amount", static (ref Html h, PlannedTrade r) => { if (r.Trade.Amount is { } a) h.Text(PlanText.Money(h, a, r.Trade.Currency)); }) { End = true },
            new("depot.import.col.state", static (ref Html h, PlannedTrade r) => { if (r.IsNew) Badge.Write(ref h, "depot.import.new", "ok"); else Badge.Write(ref h, "depot.import.known", ""); }) { OwnLine = true },
        };
        var shown = plan.Rows.OrderByDescending(r => r.Trade.Day).Take(Shown).ToArray();
        page.Add(new Card("depot.import.trades", new Table<PlannedTrade>(shown, columns, "depot.import.none") { LabelKey = "depot.import.trades" }) { Flush = true });
        if (plan.Rows.Count > Shown) page.Add(new Notice("", new Say("depot.import.more", ("n", (plan.Rows.Count - Shown).ToString(CultureInfo.InvariantCulture)))));
        if (plan.Refused.Count > 0)
        {
            var refused = plan.Refused.Take(ShownRefused).Select(r => (IComponent)new ListRow(new Lead(Ic.X), new Piece((ref Html h) => h.Text(r.Row.ToString(CultureInfo.InvariantCulture))),
                new Piece((ref Html h) => { if (!h.TryT("depot.import.reason." + r.Reason)) h.T("depot.import.reason.other"); h.Text(" · " + r.Text); }), [])).ToArray();
            page.Add(new Card("depot.import.refused", new RowList(refused)));
        }
        var apply = plan.New > 0 && plan.OversellName is null;
        var cancel = new LinkButton(DepotPage.Address(_account), "common.cancel", ButtonKind.Quiet) { IconName = Ic.X };
        page.Add(apply
            ? new ActionBar(null, null, cancel, new PostButton($"{here}?p={view.Id:D}", "depot.import.apply") { Kind = ButtonKind.Primary, IconName = Ic.Check, Mini = false })
            : new ActionBar(null, null, cancel));
    }
}
