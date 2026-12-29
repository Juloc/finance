using System.Globalization;
using Base.Core;
using Base.Service;
using Base.Ui;
using Finance.Bookings;
using Finance.Jobs;
using Finance.Services;
using Finance.Tax;

namespace Finance.Pages;

internal static class TaxBack
{
    /// <summary>The page a dialog goes back to: a path of the tax pages the person came from, else the year's own page.</summary>
    public static string To(string? back, int year) => back is { Length: > 0 and < 200 } && back.StartsWith("/tax/", StringComparison.Ordinal) && !back.StartsWith("//", StringComparison.Ordinal) && !back.Contains('\\') ? back : year == 0 ? "/tax" : TaxText.Year(year);
}

/// <summary>One case as a dialog over its list: what the booking is, why it is suggested and the decision (confirm, not relevant, reopen) with the code, the share and a note; "always like this" makes the decision a rule for the suggestions to come.</summary>
[Page("/tax/case/{id:guid}", FinanzenHost.Perm.Read)]
public sealed class TaxCasePage(ReadTaxCandidate read, ChangeTaxCandidate change) : Page
{
    private TaxCandidateDto _case = null!;
    private string _back = "/tax";
    private bool _write;

    public override async ValueTask Load(PageContext c)
    {
        _write = c.Allows(FinanzenHost.Perm.Write);
        var r = await c.Run(read, new ById(c.RouteGuid("id") ?? Guid.Empty));
        if (!r.Ok) { c.Fail(r.Error!); return; }
        _case = r.Value;
        _back = TaxBack.To(c.Query("back"), _case.Year);
    }

    public override async ValueTask<PageResult> Post(PageContext c, FormData form)
    {
        var id = c.RouteGuid("id") ?? Guid.Empty;
        var back = TaxBack.To(form.Get("back"), int.TryParse(form.Get("year"), NumberStyles.None, CultureInfo.InvariantCulture, out var y) ? y : 0);
        var action = form.Get("do");
        var status = action switch { "confirm" => "confirmed", "reject" => "rejected", "reopen" => "suggested", "save" => null, _ => "?" };
        if (status == "?") return PageResult.Fail(Error.Invalid("invalid", "Unknown action."));
        var quick = form.Get("code").Length == 0;             // a button of a row posts only the decision
        decimal? percent = null;
        if (!quick && form.Get("percent").Length > 0)
        {
            if (!PlanText.TryNum(form.Get("percent").Replace(',', '.'), out var p)) return PageResult.Again(TaxInput.Fields("percent", Validator.NotValid));
            percent = p;
        }
        var learn = (action == "confirm" && form.Get("learn_include") == "1") || (action == "reject" && form.Get("learn_never") == "1");
        var done = await c.Run(change, new TaxChange(id, status, quick ? null : form.Get("code"), percent, quick ? null : form.Get("note"), learn));
        if (!done.Ok) return done.Error!.Fields is { Count: > 0 } || quick ? PageResult.From(done.Error!) : PageResult.Fail(done.Error!);
        return PageResult.Redirect(back, done.Value.Learned ? "tax.dialog.learned" : "tax.dialog.saved");
    }

    public override void Define(PageBody page)
    {
        var c = _case;
        var open = c.Status == "suggested";
        var body = new List<IComponent>
        {
            new El(Tag.P, new Piece((ref Html h) => { h.Open(Tag.B); h.Text(TaxText.Name(h, c)); h.Close(Tag.B); if (c.Purpose.Length > 0) { h.Open(Tag.Span); h.Class("tax-reason"u8); h.Text(c.Purpose); h.Close(Tag.Span); } })),
            new Muted(new Piece((ref Html h) =>
            {
                h.T("tax.dialog.amount"); h.Text(": " + PlanText.Money(h, Math.Abs(PlanText.Num(c.Amount)), c.Currency));
                h.Text(" · "); h.T("tax.dialog.eligible"); h.Text(": " + PlanText.Money(h, Math.Abs(PlanText.Num(c.Eligible)), c.Currency));
                h.Text(" · "); h.T("tax.status." + c.Status);
            })),
            new El(Tag.P, new Piece((ref Html h) => { h.Open(Tag.B); h.T("tax.dialog.why"); h.Close(Tag.B); h.Text(": "); h.T("tax.reason." + c.Reason); })),
            new LinkButton("/bookings/" + c.BookingId.ToString("D"), "tax.dialog.open_booking", ButtonKind.Quiet) { IconName = Ic.Right },
        };
        var (confirm, reject, reopen, save) = (new Button("tax.dialog.confirm", ButtonKind.Primary) { FormId = "tax-case", Name = "do", Value = "confirm", IconName = Ic.Check }, new Button("tax.dialog.reject", ButtonKind.Quiet) { FormId = "tax-case", Name = "do", Value = "reject", IconName = Ic.X },
            new Button("tax.dialog.reopen", ButtonKind.Quiet) { FormId = "tax-case", Name = "do", Value = "reopen", IconName = Ic.Refresh }, new Button("tax.dialog.save", ButtonKind.Tonal) { FormId = "tax-case", Name = "do", Value = "save", IconName = Ic.Check });
        IComponent[] end = !_write ? [new LinkButton(_back, "common.close", ButtonKind.Quiet) { IconName = Ic.X }]
            : c.Status switch { "suggested" => [new LinkButton(_back, "common.cancel", ButtonKind.Quiet) { IconName = Ic.X }, reject, confirm], "confirmed" => [new LinkButton(_back, "common.cancel", ButtonKind.Quiet) { IconName = Ic.X }, reopen, reject, save], _ => [new LinkButton(_back, "common.cancel", ButtonKind.Quiet) { IconName = Ic.X }, reopen, confirm] };
        if (_write)
        {
            var codes = GermanyTax.Catalogue.Select(e => new Choice(e.Code, "tax.code." + e.Code)).ToArray();
            var fields = new List<IComponent>
            {
                new HiddenField("back", _back), new HiddenField("year", c.Year.ToString(CultureInfo.InvariantCulture)),
                new FormSelect("code", "tax.dialog.code", Form, codes, c.Code) { Dropdown = true },
                new FormControl("percent", "tax.dialog.percent", Form, ControlKind.Number, 6, PlanText.Num(c.Percent).ToString("0.##", CultureInfo.InvariantCulture)).Range("0", "100").Hint("tax.dialog.percent_hint"),
                new FormControl("note", "tax.dialog.note", Form, ControlKind.Multiline, 500, c.Note),
            };
            if (c.Status != "confirmed") fields.Add(new FormCheck("learn_include", "tax.dialog.learn_include", Form) { PlainLabel = null });
            if (c.Status != "rejected") fields.Add(new FormCheck("learn_never", "tax.dialog.never", Form));
            if (c.Status != "confirmed") fields.Add(new El(Tag.P, new T("tax.dialog.learn_hint")).Class("field-hint"));
            body.Add(new Form(TaxText.CaseAction(c.Id), [.. fields]) { Id = "tax-case" });
        }
        page.Title("tax.dialog.title").AddDialog(new DialogCard("tax.dialog.title", _back, [.. body], [], end) { Over = false });
        _ = open;
    }
}

/// <summary>Several open cases at once: a list with a box each and the two decisions (confirm, not relevant). No rule is learned from them.</summary>
[Page("/tax/{year:int}/bulk", FinanzenHost.Perm.Write)]
public sealed class TaxBulkPage(ReadTaxCandidates read, BulkTaxCandidates bulk) : Page
{
    private int _year;
    private Page<TaxCandidateDto> _open = null!;

    public override async ValueTask Load(PageContext c)
    {
        _year = c.RouteInt("year");
        var r = await c.Run(read, new TaxCandidatesQuery(_year, null, "suggested", null, TaxBulkLimit, Similar: false));
        if (!r.Ok) { c.Fail(r.Error!); return; }
        _open = r.Value;
    }

    private const int TaxBulkLimit = 100;

    private CheckRow[] Rows(in Html h)
    {
        var rows = new CheckRow[_open.Items.Count];
        for (var n = 0; n < rows.Length; n++)
        {
            var i = _open.Items[n];
            rows[n] = new(i.Id.ToString("D"), null, false, i.Merchant.Length > 0 ? i.Merchant : i.Counterparty.Length > 0 ? i.Counterparty : h.Plain("tax.no_name"), End: PlanText.Money(h, PlanText.Num(i.Amount), i.Currency));
        }
        return rows;
    }

    public override async ValueTask<PageResult> Post(PageContext c, FormData form)
    {
        var year = c.RouteInt("year");
        var r = await c.Run(read, new TaxCandidatesQuery(year, null, "suggested", null, TaxBulkLimit, Similar: false));
        if (!r.Ok) return PageResult.From(r.Error!);
        var rows = r.Value.Items.Select(i => new CheckRow(i.Id.ToString("D"), null)).ToArray();
        if (!CheckList.TryRead(form, "ids", rows, out var ticked)) return PageResult.Again(TaxInput.Fields("ids", Validator.NotValid));
        var done = await c.Run(bulk, new TaxBulk([.. ticked.Select(Guid.Parse)], form.Get("do")));
        return done.Ok ? PageResult.Redirect(TaxText.Year(year), "tax.bulk.done", [("n", done.Value.Changed)]) : PageResult.From(done.Error!);
    }

    public override void Define(PageBody page)
    {
        var back = TaxText.Year(_year);
        IComponent body = _open.Items.Count == 0 ? new EmptyState(Ic.Check, "tax.empty_list.title", "tax.empty_list.text")
            : new Form(back + "/bulk", new Piece((ref Html h) => new CheckList("ids", "tax.status.suggested", Form, Rows(h)).Write(ref h))) { Id = "tax-bulk" };
        IComponent[] end = _open.Items.Count == 0 ? [new LinkButton(back, "common.close", ButtonKind.Quiet) { IconName = Ic.X }]
            : [new LinkButton(back, "common.cancel", ButtonKind.Quiet) { IconName = Ic.X }, new Button("tax.bulk.reject", ButtonKind.Quiet) { FormId = "tax-bulk", Name = "do", Value = "reject", IconName = Ic.X }, new Button("tax.bulk.confirm", ButtonKind.Primary) { FormId = "tax-bulk", Name = "do", Value = "confirm", IconName = Ic.Check }];
        page.Title("tax.select").AddDialog(new DialogCard("tax.select", back, [body], [], end));
    }
}

/// <summary>"Jahr prüfen": the page of the run; the job panel while it works, then back to the year with what it found.</summary>
[Page("/tax/{year:int}/check", FinanzenHost.Perm.Write)]
public sealed class TaxCheckPage(StartTaxCheck start) : Page
{
    private int _year;

    public override ValueTask Load(PageContext c) { _year = c.RouteInt("year"); return ValueTask.CompletedTask; }

    public override void Define(PageBody page)
    {
        var back = TaxText.Year(_year);
        page.Title("tax.run").AddDialog(new DialogCard("tax.run", back, [new Form(back + "/check", new El(Tag.P, new T("tax.run_text"))) { Id = "dialog-form" }], [],
            [new LinkButton(back, "common.cancel", ButtonKind.Quiet) { IconName = Ic.X }, new Button("tax.run", ButtonKind.Primary) { IconName = Ic.Refresh, FormId = "dialog-form" }]));
    }

    public override async ValueTask<PageResult> Post(PageContext c, FormData form)
    {
        var year = c.RouteInt("year");
        var r = await c.Run(start, new TaxYearQuery(year));
        return r.Ok ? PageResult.Redirect(TaxText.Year(year) + "/check/" + r.Value.ToString("D")) : PageResult.From(r.Error!);
    }
}

/// <summary>A run of the year, as a page of its own address: the job panel while it works, what it found when it ended.</summary>
[Page("/tax/{year:int}/check/{job:guid}", FinanzenHost.Perm.Write)]
public sealed class TaxRunPage(ReadJob read) : Page
{
    private int _year;
    private Guid _job;
    private JobView? _view;

    public override async ValueTask Load(PageContext c)
    {
        (_year, _job) = (c.RouteInt("year"), c.RouteGuid("job") ?? Guid.Empty);
        var r = await c.Run(read, new ById(_job));
        _view = r.Ok ? r.Value : null;
    }

    public override void Define(PageBody page)
    {
        var (back, here) = (TaxText.Year(_year), TaxText.Year(_year) + "/check/" + _job.ToString("D"));
        IComponent body = _view is { State: "done", Result: TaxApplied done }
            ? new El(Tag.Div, new El(Tag.P, new Piece((ref Html h) => h.T("tax.ran", ("new", done.New.ToString(CultureInfo.InvariantCulture)), ("refreshed", done.Refreshed.ToString(CultureInfo.InvariantCulture)), ("removed", done.Removed.ToString(CultureInfo.InvariantCulture))))), done.Capped ? new Notice("warn", new T("tax.capped")) : new El(Tag.Span))
            : JobAddress.Region(_job, _view, here, back + "/check");
        page.Title("tax.run").AddDialog(new DialogCard("tax.run", back, [body], [], [new LinkButton(back, "common.close", ButtonKind.Quiet) { IconName = Ic.X }]));
    }
}

/// <summary>What the sorter learned: each assignment with a button that makes it forget it.</summary>
[Page("/tax/mappings", FinanzenHost.Perm.Read)]
public sealed class TaxMappingsPage(ReadTaxMappings read, DeleteTaxMapping forget) : Page
{
    private IReadOnlyList<TaxMappingRow> _rows = [];
    private bool _write;

    public override async ValueTask Load(PageContext c)
    {
        _write = c.Allows(FinanzenHost.Perm.Write);
        var r = await c.Run(read, new None());
        if (!r.Ok) { c.Fail(r.Error!); return; }
        _rows = r.Value.Items;
    }

    public override async ValueTask<PageResult> Post(PageContext c, FormData form)
    {
        if (!Guid.TryParse(form.Get("id"), out var id)) return PageResult.Fail(Error.Invalid("invalid", "Unknown entry."));
        var done = await c.Run(forget, new ById(id));
        return done.Ok ? PageResult.Redirect("/tax/mappings", "tax.mappings.forgotten") : PageResult.From(done.Error!);
    }

    public override void Define(PageBody page)
    {
        page.Title("tax.mappings.title").Back(TaxText.Year(TaxInput.DefaultYear(DateOnly.FromDateTime(DateTime.UtcNow)))).Layout("narrow stack");
        if (_rows.Count == 0) { page.Add(new Card(null, new EmptyState(Ic.Bookmark, "tax.mappings.title", "tax.mappings.empty"))); return; }
        var write = _write;
        page.Add(new Card(null, new RowList(_rows.Select(m => new ListRow(null, new Piece((ref Html h) => h.Text(m.Name)),
            new Piece((ref Html h) => { if (m.Action == "include" && m.Code is not null) h.T("tax.mappings.include", ("code", h.Plain("tax.code." + m.Code)), ("p", m.Percent.ToString("0.##", CultureInfo.InvariantCulture))); else h.T("tax.mappings.exclude"); }),
            new Piece((ref Html h) => { if (write) PostButton.Write(ref h, "/tax/mappings", "tax.mappings.delete", ButtonKind.Quiet, Ic.Trash, false, [("id", m.Id.ToString("D"))]); })))) { }) { Flush = true });
    }
}

/// <summary>Adding by hand, first step: a search over the expenses of the year; each hit leads to the form of its own.</summary>
[Page("/tax/{year:int}/add", FinanzenHost.Perm.Write)]
public sealed class TaxAddPage(ReadBookings read) : Page
{
    private int _year;
    private string _q = "";
    private IReadOnlyList<BookingDto> _hits = [];

    public override async ValueTask Load(PageContext c)
    {
        _year = c.RouteInt("year");
        _q = (c.Query("q") ?? "").Trim();
        if (_q.Length == 0) return;
        var r = await c.Run(read, new BookingsQuery(Q: _q, Direction: "out", From: new DateOnly(_year, 1, 1), To: new DateOnly(_year, 12, 31), Counted: true, NoFuture: true, Limit: 20, WholeDays: false));
        if (!r.Ok) { c.Fail(r.Error!); return; }
        _hits = r.Value.Rows;
    }

    public override void Define(PageBody page)
    {
        var back = TaxText.Year(_year);
        List<IComponent> body = [new Form(back + "/add", new FormControl("q", "tax.manual.search", Form, ControlKind.Search, 200, _q).Hint("tax.manual.search_hint"), new El(Tag.Div, new Button("common.search", ButtonKind.Tonal) { IconName = Ic.Search }).Class("cluster").Class("end")) { Get = true }];
        if (_q.Length > 0)
            body.Add(_hits.Count == 0 ? new Muted(new T("tax.manual.none"))
                : new RowList(_hits.Select(b => new ListRow(null, new Piece((ref Html h) => h.Text(b.Counterparty.Length > 0 ? b.Counterparty : h.Plain("tax.no_name"))),
                    new Piece((ref Html h) => { h.Text(PlanText.Money(h, Math.Abs(PlanText.Num(b.Amount)), b.Currency)); if (b.Day is { } d) h.Text(" · " + PlanText.Day(d)); }))
                { Href = back + "/add/" + b.Id.ToString("D") })));
        page.Title("tax.manual.title").AddDialog(new DialogCard("tax.manual.title", back, [.. body], [], [new LinkButton(back, "common.close", ButtonKind.Quiet) { IconName = Ic.X }]));
    }
}

/// <summary>Adding by hand, second step: the code and the share of the booking (or of one line of it), then it stands confirmed.</summary>
[Page("/tax/{year:int}/add/{id:guid}", FinanzenHost.Perm.Write)]
public sealed class TaxAddFormPage(ReadBooking read, AddTaxCandidate add) : Page
{
    private int _year;
    private BookingView _view = null!;

    public override async ValueTask Load(PageContext c)
    {
        _year = c.RouteInt("year");
        var r = await c.Run(read, new ById(c.RouteGuid("id") ?? Guid.Empty));
        if (!r.Ok) { c.Fail(r.Error!); return; }
        _view = r.Value;
    }

    public override async ValueTask<PageResult> Post(PageContext c, FormData form)
    {
        var year = c.RouteInt("year");
        if (!PlanText.TryNum(form.Get("percent").Replace(',', '.'), out var percent)) return PageResult.Again(TaxInput.Fields("percent", Validator.Required));
        Guid? line = Guid.TryParse(form.Get("line"), out var l) ? l : null;
        var done = await c.Run(add, new TaxAdd(c.RouteGuid("id"), line, form.Get("code"), percent));
        return done.Ok ? PageResult.Redirect(TaxText.Year(done.Value.Year == 0 ? year : done.Value.Year), "tax.manual.added") : PageResult.From(done.Error!);
    }

    public override void Define(PageBody page)
    {
        var (back, b) = (TaxText.Year(_year), _view.Booking);
        var action = back + "/add/" + b.Id.ToString("D");
        List<IComponent> fields = [new El(Tag.P, new Piece((ref Html h) => { h.Open(Tag.B); h.Text(b.Counterparty.Length > 0 ? b.Counterparty : h.Plain("tax.no_name")); h.Close(Tag.B); h.Text(" · " + PlanText.Money(h, Math.Abs(PlanText.Num(b.Amount)), b.Currency)); }))];
        if (_view.Lines.Count > 0)
            fields.Add(new Piece((ref Html h) =>
            {
                var lines = new List<Choice>();
                foreach (var x in _view.Lines) lines.Add(new(x.Id.ToString("D"), "tax.manual.line", null, (lines.Count + 1).ToString(CultureInfo.InvariantCulture) + " · " + PlanText.Money(h, PlanText.Num(x.Amount), b.Currency)));
                new FormSelect("line", "tax.manual.line", Form, [.. lines], _view.Lines[0].Id.ToString("D")) { Dropdown = true }.Write(ref h);
            }));
        fields.Add(new FormSelect("code", "tax.dialog.code", Form, [.. GermanyTax.Catalogue.Select(e => new Choice(e.Code, "tax.code." + e.Code))], GermanyTax.Catalogue[0].Code) { Dropdown = true });
        fields.Add(new FormControl("percent", "tax.dialog.percent", Form, ControlKind.Number, 6, "100").Range("0", "100").Hint("tax.dialog.percent_hint"));
        page.Title("tax.manual.title").AddDialog(new DialogCard("tax.manual.title", back + "/add", [new Form(action, [.. fields]) { Id = "tax-add" }], [],
            [new LinkButton(back + "/add", "common.cancel", ButtonKind.Quiet) { IconName = Ic.X }, new Button("tax.dialog.confirm", ButtonKind.Primary) { FormId = "tax-add", IconName = Ic.Check }]));
    }
}
