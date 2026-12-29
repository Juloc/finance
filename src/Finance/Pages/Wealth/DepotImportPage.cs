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
        page.Title("depot.import.title").Back(DepotPage.Address(_account)).Layout(_view is null ? "narrow stack" : "stack");
        if (Form.Problem is { } p) page.Add(new Notice("danger", new ProblemText(p)));
        var here = $"/wealth/depots/{_account:D}/import";
        if (_view is not { } view)
        {
            page.Add(new Card(null, new FileDrop(here, "file") { HintKey = "depot.import.formats", Accept = ".csv,.xlsx,.pdf", TitleKey = "import.drop", SendOnChoose = true }));
            return;
        }
        var plan = view.Plan;
        page.Add(new Notice(plan.New > 0 && plan.OversellName is null ? "ok" : "", new Say("depot.import.summary", ("file", view.FileName), ("new", plan.New.ToString(CultureInfo.InvariantCulture)), ("known", plan.Known.ToString(CultureInfo.InvariantCulture)), ("refused", plan.Refused.Count.ToString(CultureInfo.InvariantCulture)))));
        if (plan.OversellName is { } name) page.Add(new Notice("danger", new Say("depot.import.oversell", ("name", name), ("day", plan.OversellDay is { } d ? PlanText.Day(d) : ""))));
        // what was not taken asks for a look, so it stands before the long list
        if (plan.Refused.Count > 0)
            page.Add(new ResultPart("depot.import.refused", PartRow.Rows(plan.Refused.Take(ShownRefused).Select(r => new PartRow(PartRow.Tile(Ic.Alert, 3),
                new Piece((ref Html h) => { if (!h.TryT("depot.import.reason." + r.Reason)) h.T("depot.import.reason.other"); }),
                new Piece((ref Html h) => { h.T("depot.import.row", ("n", r.Row)); h.Text(" · " + r.Text); }), new Text("")) { Edge = true }), two: true)) { Bare = true });
        if (plan.Rows.Count == 0) page.Add(new EmptyState(Ic.List, "depot.import.none"));
        else
            page.Add(new ResultPart("depot.import.trades", PartRow.Rows(plan.Rows.OrderByDescending(r => r.Trade.Day).Take(Shown).Select(Row), two: true)) { Bare = true });
        if (plan.Rows.Count > Shown) page.Add(new Notice("", new Say("depot.import.more", ("n", (plan.Rows.Count - Shown).ToString(CultureInfo.InvariantCulture)))));
        var apply = plan.New > 0 && plan.OversellName is null;
        var cancel = new LinkButton(DepotPage.Address(_account), "common.cancel", ButtonKind.Quiet) { IconName = Ic.X };
        const string id = "take";
        if (apply) page.Add(new Form($"{here}?p={view.Id:D}") { Id = id, Layout = "" });
        page.Add(apply
            ? new ActionBar(null, null, new Button("depot.import.apply", ButtonKind.Primary) { FormId = id, IconName = Ic.Check }, cancel) { Pill = true }
            : new ActionBar(null, null, cancel) { Pill = true });
    }

    /// <summary>One trade of the file: what it is and of which security, its day and pieces, its amount and whether it is new.</summary>
    private static PartRow Row(PlannedTrade r)
    {
        var t = r.Trade;
        return new(PartRow.Tile(r.IsNew ? Ic.Plus : Ic.Check, r.IsNew ? 2 : 0),
            new Piece((ref Html h) => { if ((t.Name ?? t.Isin ?? t.Wkn) is { } who) h.Text(SecurityName.Readable(who)); else h.T("trade.type." + t.Type); }),
            new Piece((ref Html h) =>
            {
                h.T("trade.type." + t.Type); h.Text(" · " + PlanText.Day(t.Day));
                if (t.Quantity is { } q) { h.Text(" · "); h.T("depot.import.pieces", ("n", DepotText.Pieces(h, q))); }
                if (!r.IsNew) { h.Text(" · "); h.T("depot.import.known"); }
            }),
            new Piece((ref Html h) => { if (t.Amount is { } a) h.Text(PlanText.Money(h, a, t.Currency)); })) { Edge = true, Quiet = !r.IsNew };
    }
}
