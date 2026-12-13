using System.Globalization;
using Base.Core;
using Base.Service;
using Base.Ui;
using Finance.Export;
using Finance.Jobs;
using Finance.Services;
using Finance.Tax;

namespace Finance.Pages;

/// <summary>
/// The file of a tax year: the format and whether the suggestions come too (marked as such). The button IS the confirmation of the step (decision 465): the service declares the step-up, so the person presses once.
/// </summary>
[Page("/tax/{year:int}/export", FinanzenHost.Perm.Write)]
public sealed class TaxExportPage(ExportTaxYear export) : Page
{
    private int _year;

    public override ValueTask Load(PageContext c) { _year = c.RouteInt("year"); return ValueTask.CompletedTask; }

    public override async ValueTask<PageResult> Post(PageContext c, FormData form)
    {
        var year = c.RouteInt("year");
        var done = await c.Run(export, new TaxExportAsk(year, form.Get("format"), form.Get("with_suggestions") == "1"));
        return done.Ok ? PageResult.Redirect(TaxText.Year(year) + "/export/" + done.Value.Id.ToString("D")) : PageResult.From(done.Error!);
    }

    public override void Define(PageBody page)
    {
        var back = TaxText.Year(_year);
        var form = new Form(back + "/export",
            new El(Tag.P, new T("tax.export.text")),
            new FormSegmented("format", "tax.export.format", Form, [new Choice("csv", "tax.export.csv"), new Choice("json", "tax.export.json")], "csv"),
            new FormSwitch("with_suggestions", "tax.export.with_suggestions", Form, false, "tax.export.with_suggestions_hint"),
            new El(Tag.P, new T("tax.disclaimer")).Class("rm"))
        { Id = "tax-export", Confirms = "tax.export" };
        page.Title("tax.export.title").AddDialog(new DialogCard("tax.export.title", back, [form], [], [new LinkButton(back, "common.cancel", ButtonKind.Quiet) { IconName = Ic.X }, new Button("tax.export.go", ButtonKind.Primary) { FormId = "tax-export", IconName = Ic.Down }]));
    }
}

/// <summary>The file is made: one button that fetches it (once; the file goes when it was sent whole).</summary>
[Page("/tax/{year:int}/export/{id:guid}", FinanzenHost.Perm.Write)]
public sealed class TaxExportedPage(ReadJob read) : Page
{
    private int _year;
    private Guid _id;
    private ExportDownload? _file;

    public override async ValueTask Load(PageContext c)
    {
        (_year, _id) = (c.RouteInt("year"), c.RouteGuid("id") ?? Guid.Empty);
        var r = await c.Run(read, new ById(_id));
        _file = r.Ok ? r.Value.Result as ExportDownload : null;
    }

    public override void Define(PageBody page)
    {
        var back = TaxText.Year(_year);
        IComponent body = _file is null ? new EmptyState(Ic.Info, "tax.export.title", "job.gone") : new El(Tag.Div, new El(Tag.P, new T("tax.export.done")), new LinkButton("/settings/data/export/" + _id.ToString("D") + "/file", "tax.export.go", ButtonKind.Primary) { IconName = Ic.Down });
        page.Title("tax.export.title").AddDialog(new DialogCard("tax.export.title", back, [body], [], [new LinkButton(back, "common.close", ButtonKind.Quiet) { IconName = Ic.X }]));
    }
}

/// <summary>
/// The print view: the confirmed cases of a year as a plain table, to print or to save as PDF with the browser. Nothing else on the page prints (its style hides the frame); the sum is the chosen share, and a sum that lacks a rate says so.
/// Two hundred cases a page; the next page is a link that does not print.
/// </summary>
[Page("/tax/{year:int}/print", FinanzenHost.Perm.Read)]
[Budget(Trips = 10)]    // measured: the cases, the overview and the settings are three services that read on their own connections (the stopgap of M6c)
public sealed class TaxPrintPage(ReadTaxCandidates read, ReadTaxYear overview, ReadTaxSettings settings) : Page
{
    private static readonly Attr PrintMark = Attr.Of("data-print");

    private int _year;
    private bool _enabled = true;
    private Page<TaxCandidateDto> _rows = new([], null);
    private TaxOverview? _overview;

    public override async ValueTask Load(PageContext c)
    {
        _year = c.RouteInt("year");
        var s = await c.Run(settings, new None());
        if (!s.Ok) { c.Fail(s.Error!); return; }
        _enabled = s.Value.Enabled;
        if (!_enabled) return;
        var o = await c.Run(overview, new TaxYearQuery(_year));
        if (!o.Ok) { c.Fail(o.Error!); return; }
        _overview = o.Value;
        var r = await c.Run(read, new TaxCandidatesQuery(_year, null, "confirmed", string.IsNullOrEmpty(c.Query("after")) ? null : c.Query("after"), 200));
        if (!r.Ok) { c.Fail(r.Error!); return; }
        _rows = r.Value;
    }

    public override void Define(PageBody page)
    {
        var back = TaxText.Year(_year);
        page.Title("tax.print.title").WithoutHead();
        if (!_enabled) { page.Add(new Card(null, new EmptyState(Ic.Lock, "tax.disabled.title", "tax.disabled.text", "/settings/tax", "tax.disabled.go", Ic.Right))); return; }
        var (rows, total, year) = (_rows, _overview!.Confirmed, _year);
        page.Add(new Piece((ref Html h) =>
        {
            h.Open(Tag.Div); h.Class("tax-print"u8);
            h.Open(Tag.H1); h.T("tax.print.title", "year", year.ToString(CultureInfo.InvariantCulture)); h.Close(Tag.H1);
            h.Open(Tag.P); h.T("tax.disclaimer"); h.Close(Tag.P);
            if (rows.Items.Count == 0) { h.Open(Tag.P); h.T("tax.print.empty"); h.Close(Tag.P); h.Close(Tag.Div); return; }
            h.Use("p/TaxPrintPage.js");
            h.Open(Tag.Table);
            h.Open(Tag.Thead); h.Open(Tag.Tr);
            foreach (var (key, number) in new[] { ("tax.print.date", false), ("tax.print.who", false), ("tax.print.code", false), ("tax.print.amount", true), ("tax.print.eligible", true) })
            { h.Open(Tag.Th); if (number) h.Class("num"u8); h.T(key); h.Close(Tag.Th); }
            h.Close(Tag.Tr); h.Close(Tag.Thead);
            h.Open(Tag.Tbody);
            foreach (var r in rows.Items)
            {
                h.Open(Tag.Tr);
                h.Open(Tag.Td); h.Text(r.Day is { } d ? PlanText.Day(d) : ""); h.Close(Tag.Td);
                h.Open(Tag.Td); h.Text(TaxText.Name(h, r)); h.Close(Tag.Td);
                h.Open(Tag.Td); h.T("tax.code." + r.Code); h.Close(Tag.Td);
                h.Open(Tag.Td); h.Class("num"u8); h.Text(PlanText.Money(h, Math.Abs(PlanText.Num(r.Amount)), r.Currency)); h.Close(Tag.Td);
                h.Open(Tag.Td); h.Class("num"u8); h.Text(PlanText.Money(h, Math.Abs(PlanText.Num(r.Eligible)), r.Currency)); h.Close(Tag.Td);
                h.Close(Tag.Tr);
            }
            h.Close(Tag.Tbody); h.Close(Tag.Table);
            h.Open(Tag.P); h.Open(Tag.B); h.T("tax.print.sum"); h.Text(": " + TaxText.Amount(h, total)); h.Close(Tag.B); h.Close(Tag.P);
            TaxText.Incomplete(ref h, total);
            h.Close(Tag.Div);
        }));
        if (rows.Next is { } next) page.Add(new LinkButton(back + "/print?after=" + Uri.EscapeDataString(next), "tax.more", ButtonKind.Quiet) { IconName = Ic.Down });
        page.Add(new ActionBar(null, null, new Piece((ref Html h) => { h.Open(Tag.Button); h.Class("btn"u8); h.Class("primary"u8); h.Set(Attr.Type, "button"); h.Set(PrintMark, "1"); Icon.Write(ref h, "file"); h.Open(Tag.Span); h.T("tax.print.go"); h.Close(Tag.Span); h.Close(Tag.Button); }), new LinkButton(back, "common.back", ButtonKind.Quiet) { IconName = Ic.Left }));
    }
}

/// <summary>Einstellungen › Steuern: the two switches, what the assistant is and is not, the years it has rules for and the way to what it learned and to deleting its data.</summary>
[Page("/settings/tax", FinanzenHost.Perm.Read)]
public sealed class SettingsTaxPage(ReadTaxSettings read, SetTaxSettings save) : Page
{
    private TaxSettingsView _view = null!;
    private bool _write;

    public override async ValueTask Load(PageContext c)
    {
        _write = c.Allows(FinanzenHost.Perm.Write);
        var r = await c.Run(read, new None());
        if (!r.Ok) { c.Fail(r.Error!); return; }
        _view = r.Value;
    }

    public override async ValueTask<PageResult> Post(PageContext c, FormData form)
    {
        var done = await c.Run(save, new TaxSettingsChange(form.Get("enabled") == "1", form.Get("auto") == "1"));
        return done.Ok ? PageResult.Redirect("/settings/tax", "tax.settings.saved") : PageResult.From(done.Error!);
    }

    public override void Define(PageBody page)
    {
        page.Title("tax.settings.title").Back("/settings").Layout("narrow stack");
        var years = string.Join(", ", _view.SupportedYears.OrderBy(y => y));
        page.Add(new Card(null, new El(Tag.P, new T("tax.settings.intro")),
            new Form("/settings/tax",
                new FormSwitch("enabled", "tax.settings.enabled", Form, _view.Enabled, "tax.settings.enabled_hint"),
                new FormSwitch("auto", "tax.settings.auto", Form, _view.AutoSuggest, "tax.settings.auto_hint"),
                _write ? new El(Tag.Div, new Button("common.save") { IconName = Ic.Check }).Class("form-actions") : new El(Tag.Span)) { Id = "tax-settings" }));
        page.Add(new Card(null,
            new El(Tag.H3, new T("tax.settings.is")), new El(Tag.P, new T("tax.settings.is_text")),
            new El(Tag.H3, new T("tax.settings.is_not")), new El(Tag.P, new T("tax.settings.is_not_text")),
            new El(Tag.P, new Piece((ref Html h) => h.T("tax.settings.years", "years", years))).Class("muted")));
        List<IComponent> actions = [new LinkButton("/tax/mappings", "tax.settings.mappings", ButtonKind.Quiet) { IconName = Ic.List }];
        if (_write) actions.Add(new LinkButton("/settings/tax/delete", "tax.settings.delete", ButtonKind.QuietDanger) { IconName = Ic.Trash });
        page.Add(new ActionBar(null, null, [.. actions]));
    }
}

/// <summary>"Steuerdaten löschen": asks what goes, and the button is the confirmation of the step-up (decision 465).</summary>
[Page("/settings/tax/delete", FinanzenHost.Perm.Write)]
public sealed class SettingsTaxDeletePage(DeleteTaxData delete) : Page
{
    public override ValueTask Load(PageContext c) => ValueTask.CompletedTask;

    public override async ValueTask<PageResult> Post(PageContext c, FormData form)
    {
        var done = await c.Run(delete, new None());
        return done.Ok ? PageResult.Redirect("/settings/tax", "tax.settings.deleted", [("n", (int)Math.Min(done.Value.Candidates, int.MaxValue))]) : PageResult.From(done.Error!);
    }

    public override void Define(PageBody page)
    {
        var form = new Form("/settings/tax/delete", new El(Tag.P, new T("tax.settings.delete_text")), new El(Tag.P, new T("tax.settings.delete_confirm")).Class("muted")) { Id = "tax-delete", Confirms = "tax.delete" };
        page.Title("tax.settings.delete_title").AddDialog(new DialogCard("tax.settings.delete_title", "/settings/tax", [form], [], [new LinkButton("/settings/tax", "common.cancel", ButtonKind.Quiet) { IconName = Ic.X }, new Button("tax.settings.delete", ButtonKind.Danger) { FormId = "tax-delete", IconName = Ic.Trash }]));
    }
}
