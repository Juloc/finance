using System.Globalization;
using Base.Core;
using Base.Service;
using Base.Ui;
using Finance.Services;

namespace Finance.Pages;

/// <summary>The words and addresses of a planned payment that more than one page writes.</summary>
internal static class PlannedWords
{
    public static string Href(Guid id) => "/planned/" + id.ToString("D");

    /// <summary>The form with a contract filled in.</summary>
    public static string ForContract(Guid contract) => "/planned/new?contract=" + contract.ToString("D");

    /// <summary>"12. März 2027", or "März 2027" when only the month is known.</summary>
    public static string When(in Html h, PlannedView p) => p.Day is { } day ? ContractWords.Long(h, day) : p.Month is { } month ? BudgetPieces.Month(h, month) + " " + month.Year.ToString(CultureInfo.InvariantCulture) : "";

    public static string Sum(in Html h, PlannedView p) => (p.Direction == "income" ? "+" : "−") + PlanText.Money(h, PlanText.Num(p.Amount), p.Currency);

    /// <summary>"+300,00 €", with "ungefähr" in front when the amount is not known to the cent.</summary>
    public static string Amount(in Html h, PlannedView p)
    {
        var amount = Sum(h, p);
        return p.About ? h.Plain("planned.about_amount").Replace("{amount}", amount, StringComparison.Ordinal) : amount;
    }
}

/// <summary>
/// One planned payment (<c>/planned/{id}</c>, PAGES.md), to read: what is planned, and what is to be answered (the booking that may be it, or that it has not come yet). "Bearbeiten" opens the form. Every answer goes back to where the
/// person was and its message takes it back.
/// </summary>
[Page("/planned/{id:guid}", FinanzenHost.Perm.Read)]
public sealed class PlannedPage(ReadPlannedPayment read, AnswerPlannedPayment answer, DropPlannedPayment drop, UnlinkPlannedPayment unlink, TimeProvider time) : Page
{
    private PlannedPageView _view = null!;
    private bool _write;

    private static string Leave(PageContext c, PlannedView? p) => RequestChecks.LocalOrNull(c.Query("back")) ?? (p?.ContractId is { } contract ? "/contracts/" + contract.ToString("D") : "/bookings");

    public override async ValueTask Load(PageContext c)
    {
        _write = c.Allows(FinanzenHost.Perm.Write);
        var r = await c.Run(read, new ById(c.RouteGuid("id") ?? Guid.Empty));
        if (!r.Ok) { c.Fail(r.Error!); return; }
        _view = r.Value;
    }

    public override async ValueTask<PageResult> Post(PageContext c, FormData form)
    {
        var id = c.RouteGuid("id") ?? Guid.Empty;
        var here = PlannedWords.Href(id);
        if (c.Query("undo") is { } what) return await Undo(c, id, what);
        var booking = Guid.TryParse(form.Get("booking"), out var b) ? b : (Guid?)null;
        HintAction Back(string undo) => new(here + "?undo=" + undo + (booking is { } x ? "&b=" + x.ToString("D") : ""), "contracts.back", Post: true);
        PageResult Done<T>(Result<T> done, string says, string? undo) => done.Ok ? PageResult.Redirect(Leave(c, null), says, action: undo is null ? null : Back(undo)) : PageResult.Fail(done.Error!);
        return form.Get("do") switch
        {
            "yes" => Done(await c.Run(answer, new PlannedAnswer(id, booking, true)), "planned.met", "yes"),
            "no" => Done(await c.Run(answer, new PlannedAnswer(id, booking, false)), "planned.not_met", "no"),
            "unlink" => Done(await c.Run(unlink, new ById(id)), "planned.unlinked", "unlink"),
            "drop" => Done(await c.Run(drop, new PlannedState(id, true)), "planned.dropped", "drop"),
            "keep" => Done(await c.Run(drop, new PlannedState(id, false)), "planned.kept", null),
            _ => PageResult.Fail(Error.Invalid("invalid", "The request is not valid.")),
        };
    }

    /// <summary>The way back of an answer. Only ids travel in the address, never a name or an amount.</summary>
    private async ValueTask<PageResult> Undo(PageContext c, Guid id, string what)
    {
        var booking = c.QueryGuid("b");
        var done = what switch
        {
            "yes" => await c.Run(unlink, new ById(id)),
            "no" => await c.Run(answer, new PlannedAnswer(id, booking, null)),
            "unlink" => await c.Run(answer, new PlannedAnswer(id, booking, true)),
            "drop" => await c.Run(drop, new PlannedState(id, false)),
            _ => Error.Invalid("invalid", "The request is not valid."),
        };
        // a "yes" that is taken back leaves the question open, as it was
        if (done.Ok && what == "yes") done = await c.Run(answer, new PlannedAnswer(id, booking, null));
        return done.Ok ? PageResult.Redirect(PlannedWords.Href(id), "contracts.undone") : PageResult.Fail(done.Error!);
    }

    public override void Define(PageBody page)
    {
        var p = _view.Payment;
        var here = PlannedWords.Href(p.Id);
        var today = DateOnly.FromDateTime(time.GetLocalNow().DateTime);
        var open = p.Status is "open" or "late" or "missing";
        // what is to be answered stands in a tray of its own, first on the page
        List<IComponent> ask = [], keys = [];
        if (open && _view.Asked is { } asked)
        {
            ask.Add(new BlockTitle(new T("planned.is_it")));
            ask.Add(new RowList(Row(asked)));
            keys.Add(new Form(here, new HiddenField("do", "yes"), new HiddenField("booking", asked.Id.ToString("D")), new Button("planned.yes", ButtonKind.Primary) { IconName = Ic.Check }) { Layout = "" });
            keys.Add(new Form(here, new HiddenField("do", "no"), new HiddenField("booking", asked.Id.ToString("D")), new Button("planned.no", ButtonKind.Neutral) { IconName = Ic.X }) { Layout = "" });
        }
        else if (p.Status is "late" or "missing")
        {
            ask.Add(new Notice("warn", new T(p.Status == "late" ? "planned.late_text" : "planned.missing_text")));
            keys.Add(new LinkButton(here + "/edit", "planned.new_day", ButtonKind.Primary) { IconName = Ic.Calendar, Dialog = true });
            keys.Add(new PostKey(here, "drop", "planned.drop", Ic.XCircle));
        }
        if (_view.Booking is { } met)
        {
            ask.Add(new BlockTitle(new T(p.Direction == "income" ? "planned.came" : "planned.went")));
            ask.Add(new RowList(Row(met)));
            keys.Add(new Form(here, new HiddenField("do", "unlink"), new HiddenField("booking", met.Id.ToString("D")), new Button("planned.unlink", ButtonKind.Neutral) { IconName = Ic.X }) { Layout = "" });
        }
        if (p.Status == "dropped")
        {
            ask.Add(new Notice("", new T("planned.dropped_text")));
            keys.Add(new PostKey(here, "keep", "planned.keep", Ic.Repeat));
        }
        if (_write && keys.Count > 0) ask.Add(new El(Tag.Div, [.. keys]).Class("cluster"));
        // a payment nobody asks about has its own quiet key under the facts
        var drop = _write && p.Status == "open" && _view.Asked is null ? new PostKey(here, "drop", "planned.drop", Ic.XCircle) : null;
        var body = new PlannedScreen(_view, today, ask, drop);

        var leave = Leave(p);
        List<IComponent> first = [], last = [];
        if (_write)
        {
            first.Add(new LinkButton(here + "/delete", "common.delete", ButtonKind.QuietDanger) { IconName = Ic.Trash, Dialog = true });
            // while a question stands on top its answer is the main key; "Neuer Tag" of a late one is the form already
            if (open && _view.Asked is not null) last.Add(new LinkButton(here + "/edit", "common.edit", ButtonKind.Quiet) { IconName = Ic.Edit, Dialog = true });
            else if (p.Status == "open") last.Add(new LinkButton(here + "/edit", "common.edit", ButtonKind.Primary) { IconName = Ic.Edit, Dialog = true });
        }
        if (last.Count == 0) last.Add(new LinkButton(leave, "common.close", ButtonKind.Quiet) { IconName = Ic.X });
        page.TitleOf(p.Name).AddDialog(new DialogCard("planned.title_of", leave, [body], [.. first], [.. last]) { TitleValues = [("name", p.Name)] });

        IComponent Row(PlannedBooking b) => new ListRow(new Avatar(b.Counterparty) { IconName = Ic.List, Cat = 0, Square = true }, new Text(b.Counterparty.Length > 0 ? b.Counterparty : "–"),
            new Piece((ref Html h) => { if (b.Day is { } day) { h.Text(ContractWords.Near(h, day, today)); h.Text(" · "); } h.Text(b.Account); }), new Piece((ref Html h) => MoneyText.Write(ref h, PlanText.Num(b.Amount), b.Currency, plusSign: true))) { Href = "/bookings/" + b.Id.ToString("D") };
    }

    private static string Leave(PlannedView p) => p.ContractId is { } contract ? "/contracts/" + contract.ToString("D") : "/bookings";

    /// <summary>A key that posts one answer of this page.</summary>
    private sealed class PostKey(string here, string what, string key, string icon) : IComponent
    {
        public void Write(ref Html h) => new Form(here, new HiddenField("do", what), new Button(key, ButtonKind.Neutral) { IconName = icon }) { Layout = "" }.Write(ref h);
    }
}

/// <summary>
/// The body of the page of one planned payment, built like the page of a booking: the amount large with its day, what is to be answered in a tray, the facts as tiles in a tray under it, so that the parts are told apart at a glance.
/// </summary>
internal sealed class PlannedScreen(PlannedPageView view, DateOnly today, IReadOnlyList<IComponent> ask, IComponent? drop) : IComponent
{
    public void Write(ref Html h)
    {
        var p = view.Payment;
        var income = p.Direction == "income";
        h.Use("p/PlannedPage.css");
        h.Use(BookingScreen.Css);
        h.Open(Tag.Div); h.Class("pv"u8);

        h.Open(Tag.Div); h.Class("pv-top"u8);
        h.Open(Tag.Span); h.Class("bp-sign"u8); new Avatar(p.Name) { IconName = income ? "arrow-down" : "arrow-up", Cat = income ? 2 : 5, Square = true }.Write(ref h); h.Close(Tag.Span);
        h.Open(Tag.Div); h.Class("pv-sum"u8);
        h.Open(Tag.Span); h.Class("rm"u8); h.T(income ? "planned.comes_in" : "planned.goes_out"); if (p.About) { h.Text(" · "); h.T("planned.about"); } h.Close(Tag.Span);
        h.Open(Tag.Span); h.Class("bp-amount"u8); MoneyText.Write(ref h, income ? PlanText.Num(p.Amount) : -PlanText.Num(p.Amount), p.Currency, plusSign: true); h.Close(Tag.Span);
        h.Open(Tag.B); h.Text(PlannedWords.When(h, p));
        if (p.Status == "open" && p.Day is { } day) { h.Text(", "); h.Text(ContractScreen.InDays(h, day.DayNumber - today.DayNumber)); }
        h.Close(Tag.B);
        h.Close(Tag.Div);
        h.Close(Tag.Div);

        if (ask.Count > 0) { h.Open(Tag.Section); h.Class("pv-tray"u8); foreach (var part in ask) part.Write(ref h); h.Close(Tag.Section); }

        // only a month is known: the day it is counted on is said, so the figure of that day can be understood
        var counts = p.Status == "open" && p.Month is not null ? p.CountsOn : null;
        if (counts is not null || view.Account is not null || view.Category is not null || view.Contract is not null || p.Note.Length > 0)
        {
            h.Open(Tag.Section); h.Class("pv-tray"u8);
            h.Open(Tag.Div); h.Class("bp-facts"u8);
            if (counts is { } on) BookingScreen.Fact(ref h, "planned.counts_on", ContractWords.Long(h, on), Ic.Calendar, 5, null);
            if (view.Account is { } account) BookingScreen.Fact(ref h, "contract.account", account, "bank", 0, p.AccountId is { } a ? "/accounts/" + a.ToString("D") : null);
            if (view.Category is { } category) BookingScreen.Fact(ref h, "contract.category", category, "tag", 3, null);
            if (view.Contract is { } contract) BookingScreen.Fact(ref h, "planned.contract", contract, "clock", 6, "/contracts/" + p.ContractId!.Value.ToString("D"));
            if (p.Note.Length > 0) BookingScreen.Fact(ref h, "contract.note", p.Note, "file", 9, null);
            h.Close(Tag.Div);
            h.Close(Tag.Section);
        }
        if (drop is not null) { h.Open(Tag.Div); drop.Write(ref h); h.Close(Tag.Div); }
        h.Close(Tag.Div);
    }
}

/// <summary>The window of the form, new or changed: what both pages share.</summary>
public abstract class PlannedFormPage(ReadBookingChoices choices, ReadPlannedForm version, ChoosePlannedForm choose, TimeProvider time) : Page
{
    private BookingChoices _choices = new([], [], [], []);
    private FormState? _typed;
    private int _version = 1;
    private bool _admin;

    protected BookingChoices Choices => _choices;

    protected async ValueTask<bool> Begin(PageContext c)
    {
        _admin = c.Allows(FinanzenHost.Perm.Admin);
        var r = await c.Run(choices, new ChoiceQuery());
        if (!r.Ok) { c.Fail(r.Error!); return false; }
        _choices = r.Value;
        if (_admin && await c.Run(version, new None()) is { Ok: true } v) _version = v.Value.Version;
        return true;
    }

    /// <summary>The switch "Fassung 1 | 2" was pressed: it is remembered and the form comes again with what was typed. Null when the post was a save.</summary>
    protected async ValueTask<PageResult?> Switched(PageContext c, FormData form)
    {
        if (form.Get(PlannedForm.Version) is not ("1" or "2") || !c.Allows(FinanzenHost.Perm.Admin)) return null;
        var done = await c.Run(choose, new PlannedFormChoice(form.Get(PlannedForm.Version) == "2" ? 2 : 1));
        if (!done.Ok) return PageResult.Fail(done.Error!);
        await Load(c);
        _typed = PlannedForm.Typed(form);
        return PageResult.Render();
    }

    private protected DialogCard Window(string titleKey, string action, string back, PlannedStart start) => new(titleKey, back,
        [new PlannedForm(_typed ?? Form, start, _choices, DateOnly.FromDateTime(time.GetLocalNow().DateTime), _version, _admin, action)], [],
        [new LinkButton(back, "common.cancel", ButtonKind.Quiet) { IconName = Ic.X }, new Button("common.save", ButtonKind.Primary) { IconName = Ic.Check, FormId = PlannedForm.FormId }], 'l');
}

/// <summary>A planned payment by hand; the address may name the contract it belongs to.</summary>
[Page("/planned/new", FinanzenHost.Perm.Write)]
public sealed class PlannedNewPage(ReadBookingChoices choices, ReadPlannedForm version, ChoosePlannedForm choose, ReadContract contract, PlanPayment plan, TimeProvider time) : PlannedFormPage(choices, version, choose, time)
{
    private PlannedStart _start = new();
    private string _back = "/contracts", _query = "";

    public override async ValueTask Load(PageContext c)
    {
        if (!await Begin(c)) return;
        if (c.QueryGuid("contract") is { } id && await c.Run(contract, new ById(id)) is { Ok: true } r)
        {
            var row = r.Value.Contract;
            _start = new PlannedStart(Currency: row.Currency, AccountId: row.AccountId, CategoryId: row.CategoryId, ContractId: row.Id);
            _back = "/contracts/" + row.Id.ToString("D");
            _query = "?contract=" + row.Id.ToString("D");
        }
        else if (RequestChecks.LocalOrNull(c.Query("back")) is { } back) { _back = back; _query = "?back=" + Uri.EscapeDataString(back); }
    }

    public override async ValueTask<PageResult> Post(PageContext c, FormData form)
    {
        if (await Switched(c, form) is { } again) return again;
        var request = PlannedForm.Read(form, out var wrong);
        var made = await c.Run(plan, request);
        if (!made.Ok) return PageResult.From(wrong is { } field ? FormAmount.Wrong(made.Error!, field) : made.Error!);
        var back = c.QueryGuid("contract") is { } id ? "/contracts/" + id.ToString("D") : RequestChecks.LocalOrNull(c.Query("back")) ?? "/contracts";
        return PageResult.Redirect(back, "planned.added", action: new HintAction(PlannedWords.Href(made.Value), "planned.show"));
    }

    public override void Define(PageBody page) => page.Title("planned.new").AddDialog(Window("planned.new", "/planned/new" + _query, _back, _start));
}

/// <summary>The form of one planned payment that is still open.</summary>
[Page("/planned/{id:guid}/edit", FinanzenHost.Perm.Write)]
public sealed class PlannedEditPage(ReadPlannedPayment read, ReadBookingChoices choices, ReadPlannedForm version, ChoosePlannedForm choose, UpdatePlannedPayment update, TimeProvider time) : PlannedFormPage(choices, version, choose, time)
{
    private PlannedView _payment = null!;

    public override async ValueTask Load(PageContext c)
    {
        var r = await c.Run(read, new ById(c.RouteGuid("id") ?? Guid.Empty));
        if (!r.Ok) { c.Fail(r.Error!); return; }
        _payment = r.Value.Payment;
        await Begin(c);
    }

    public override async ValueTask<PageResult> Post(PageContext c, FormData form)
    {
        if (await Switched(c, form) is { } again) return again;
        var id = c.RouteGuid("id") ?? Guid.Empty;
        var r = PlannedForm.Read(form, out var wrong);
        var done = await c.Run(update, new Finance.Planned.PlannedUpdate(id, r.Direction, r.Name, r.Amount, r.Currency, r.About, r.Day, r.Month, r.AccountId, r.CategoryId, r.ContractId, r.Note));
        if (done.Ok) return PageResult.Redirect(PlannedWords.Href(id), "planned.saved");
        return PageResult.From(wrong is { } field ? FormAmount.Wrong(done.Error!, field) : done.Error!);
    }

    public override void Define(PageBody page)
    {
        var here = PlannedWords.Href(_payment.Id);
        page.Title("planned.edit").AddDialog(Window("planned.edit", here + "/edit", here, PlannedStart.Of(_payment)));
    }
}

/// <summary>The question before a planned payment is deleted: the booking that met it stays.</summary>
[Page("/planned/{id:guid}/delete", FinanzenHost.Perm.Write, MaxBody = 4096)]
public sealed class PlannedDeletePage(ReadPlannedPayment read, DeletePlannedPayment delete) : Page
{
    private PlannedView _payment = null!;

    public override async ValueTask Load(PageContext c)
    {
        var r = await c.Run(read, new ById(c.RouteGuid("id") ?? Guid.Empty));
        if (!r.Ok) { c.Fail(r.Error!); return; }
        _payment = r.Value.Payment;
    }

    public override async ValueTask<PageResult> Post(PageContext c, FormData form)
    {
        var done = await c.Run(delete, new ById(c.RouteGuid("id") ?? Guid.Empty));
        return done.Ok ? PageResult.Redirect("/bookings", "planned.deleted") : PageResult.Fail(done.Error!);
    }

    public override void Define(PageBody page) =>
        page.Title("planned.delete_title").AddDialog(new Confirm("planned.delete_title", "planned.delete_text", "name", _payment.Name, "common.delete", PlannedWords.Href(_payment.Id) + "/delete", PlannedWords.Href(_payment.Id)) { IconName = Ic.Trash });
}
