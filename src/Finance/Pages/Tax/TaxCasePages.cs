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

/// <summary>
/// The cases of one merchant and one code, decided together: its bookings with a box each, the category, the share and whether it holds from now on; the keys decide what is ticked. A row of the year posts here too, for all of them.
/// The message after it has an undo.
/// </summary>
[Page("/tax/{year:int}/group/{key}", FinanzenHost.Perm.Read)]
public sealed class TaxGroupPage(ReadTaxGroup read, DecideTaxGroup decide, UndoTaxGroup undo) : Page
{
    private TaxGroupView _view = null!;
    private int _year;
    private string _back = "/tax";
    private bool _write;

    public override async ValueTask Load(PageContext c)
    {
        _write = c.Allows(FinanzenHost.Perm.Write);
        _year = c.RouteInt("year");
        _back = TaxBack.To(c.Query("back"), _year);
        var r = await c.Run(read, new TaxGroupQuery(_year, c.Route("key") ?? ""));
        if (!r.Ok) { c.Fail(r.Error!); return; }
        _view = r.Value;
    }

    public override async ValueTask<PageResult> Post(PageContext c, FormData form)
    {
        var (year, key) = (c.RouteInt("year"), c.Route("key") ?? "");
        var here = TaxText.Year(year) + "/group/" + key;
        if (long.TryParse(c.Query("undo"), NumberStyles.None, CultureInfo.InvariantCulture, out var at))
        {
            decimal? old = PlanText.TryNum(c.Query("percent") ?? "", out var o) ? o : null;
            var gone = await c.Run(undo, new TaxGroupUndo(at, c.Query("was") ?? "suggested", c.Query("code") is { Length: > 0 } oldCode ? oldCode : null, old));
            return gone.Ok ? PageResult.Redirect(TaxBack.To(c.Query("back"), year), "tax.group.undone") : PageResult.Fail(gone.Error!);
        }
        var back = TaxBack.To(form.Get("back"), year);
        var whole = form.Get("whole") == "1";       // the key of a row decides all of the group as it is
        decimal? percent = null;
        if (!whole && form.Get("percent").Length > 0)
        {
            if (!PlanText.TryNum(form.Get("percent").Replace(',', '.'), out var p)) return PageResult.Again(TaxInput.Fields("percent", Validator.NotValid));
            percent = p;
        }
        var ids = whole ? null : form.GetAll("ids").Select(x => Guid.TryParse(x, out var id) ? id : Guid.Empty).ToArray();
        var done = await c.Run(decide, new TaxGroupDecision(year, key, ids, form.Get("do"), whole || form.Get("code").Length == 0 ? null : form.Get("code"), percent, form.Get("learn") == "1"));
        if (!done.Ok) return !whole && done.Error!.Fields is { Count: > 0 } ? PageResult.Again(done.Error) : done.Error!.Kind == ErrorKind.NotFound ? PageResult.Redirect(back, "tax.group.gone") : PageResult.Fail(done.Error);
        if (form.Get("do") == "reopen") return PageResult.Redirect(back, "tax.group.reopened");
        var d = done.Value;
        var href = $"{here}?undo={d.At.ToString(CultureInfo.InvariantCulture)}&was={d.OldStatus}&back={Uri.EscapeDataString(back)}" + (d.OldCode is { } was ? "&code=" + Uri.EscapeDataString(was) : "") + (d.OldPercent is { } share ? "&percent=" + share.ToString(CultureInfo.InvariantCulture) : "");
        return PageResult.Redirect(back, form.Get("do") == "confirm" ? d.Changed == 1 ? "tax.group.confirmed_one" : "tax.group.confirmed" : d.Changed == 1 ? "tax.group.rejected_one" : "tax.group.rejected", [("n", d.Changed)], d.Undo ? new HintAction(href, "common.undo", Post: true) : null);
    }

    public override void Define(PageBody page)
    {
        var g = _view.Group;
        var name = g.Name.Length > 0 ? g.Name : "–";
        page.TitleOf(name).AddDialog(new DialogCard("tax.group.title", _back, [new TaxGroupForm(_view, _year, _back, Form, _write)], [],
            [new LinkButton(_back, _write ? "common.cancel" : "common.close", ButtonKind.Quiet) { IconName = Ic.X }, .. _write ? TaxGroupForm.Keys(g.Status) : []], 'l') { TitleValues = [("name", name)] });
    }
}

/// <summary>The form of a group: what it is and why, its bookings, and what is decided about them. It stands in the window of a group and, in the look with two sides, beside the list.</summary>
internal sealed class TaxGroupForm(TaxGroupView view, int year, string back, FormState state, bool write) : IComponent
{
    public const string Id = "tax-group";

    public static IComponent[] Keys(string status)
    {
        Button Do(string value, string key, ButtonKind kind, string icon) => new(key, kind) { FormId = Id, Name = "do", Value = value, IconName = icon };
        var (confirm, reject, reopen) = (Do("confirm", "tax.dialog.confirm", ButtonKind.Primary, Ic.Check), Do("reject", "tax.dialog.reject", ButtonKind.Quiet, Ic.X), Do("reopen", "tax.dialog.reopen", ButtonKind.Quiet, Ic.Undo));
        return status switch { "suggested" => [reject, confirm], "confirmed" => [reopen, reject, Do("confirm", "tax.dialog.save", ButtonKind.Primary, Ic.Check)], _ => [reopen, confirm] };
    }

    public void Write(ref Html h)
    {
        h.Use(TaxHead.Css);
        var g = view.Group;
        var rows = new CheckRow[view.Items.Count];
        for (var n = 0; n < rows.Length; n++)
        {
            var i = view.Items[n];
            var said = new List<string>();
            if (i.Purpose.Length > 0 && !i.Purpose.Equals(g.Name, StringComparison.OrdinalIgnoreCase)) said.Add(i.Purpose);
            if (i.Receipt is { } receipt) said.Add(h.Plain("tax.receipt." + receipt));
            if (i.Note.Length > 0) said.Add(i.Note);
            rows[n] = new(i.Id.ToString("D"), null, true, i.Day is { } day ? PlanText.Day(day) : h.Plain("tax.no_day"), said.Count > 0 ? string.Join(" · ", said) : null, PlanText.Money(h, PlanText.Num(i.Amount), i.Currency));
        }
        var why = new Piece((ref Html w) =>
        {
            w.Open(Tag.P); w.Class("tax-why"u8);
            w.T("tax.reason." + g.Reason);
            if (GermanyTax.Find(g.Code)?.NeedsShare == true) { w.Text(" "); w.T("tax.group.share_note"); }
            w.Close(Tag.P);
        });
        if (!write) { why.Write(ref h); new CheckList("ids", "tax.group.bookings", state, rows).Write(ref h); return; }
        var codes = GermanyTax.Catalogue.Select(e => new Choice(e.Code, "tax.code." + e.Code)).ToArray();
        var fields = new List<IComponent>
        {
            new FormSelect("code", "tax.dialog.code", state, codes, g.Code) { Dropdown = true },
            new FormControl("percent", "tax.dialog.percent", state, ControlKind.Number, 6, g.Percent is { } p ? p.ToString("0.##", CultureInfo.InvariantCulture) : "").Range("0", "100"),
        };
        new Form(TaxText.Year(year) + "/group/" + g.Key, new HiddenField("back", back), why, new FormGrid([.. fields]), new FormCheck("learn", g.Status == "rejected" ? "tax.group.learn_again" : "tax.group.learn", state),
            new El(Tag.Div, new CheckList("ids", "tax.group.bookings", state, rows)).Class("tax-scroll")) { Id = Id }.Write(ref h);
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
        page.Title("tax.mappings.title").Back(TaxText.Year(TaxInput.DefaultYear(DateOnly.FromDateTime(DateTime.UtcNow)))).Layout("stack");
        if (_rows.Count == 0) { page.Add(new Card(null, new EmptyState(Ic.Bookmark, "tax.mappings.none", "tax.mappings.empty"))); return; }
        var write = _write;
        page.Add(new Piece((ref Html h) => PartRow.Tray(ref h, _rows.Select(m =>
        {
            var (icon, cat) = m.Action == "include" && m.Code is { } code ? TaxText.Mark(code) : (Ic.X, 9);
            return new PartRow(PartRow.Tile(icon, cat), new Text(m.Name),
                new Piece((ref Html s) => { if (m.Action == "include" && m.Code is not null) s.T("tax.mappings.include", ("code", s.Plain("tax.code." + m.Code)), ("p", m.Percent.ToString("0.##", CultureInfo.InvariantCulture))); else s.T("tax.mappings.exclude"); }),
                new Piece((ref Html s) => { if (write) PostButton.Write(ref s, "/tax/mappings", "tax.mappings.delete", ButtonKind.Quiet, Ic.Trash, false, [("id", m.Id.ToString("D"))]); }));
        }))));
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
