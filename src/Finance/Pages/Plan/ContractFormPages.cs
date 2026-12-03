using System.Globalization;
using Base.Core;
using Base.Service;
using Base.Ui;
using Finance.Contracts;
using Finance.Services;

namespace Finance.Pages;

/// <summary>The form of a contract (new or changed), in the three groups of PAGES.md: Allgemein, Laufzeit und Kündigung, and what the app found out about its payments (changed only).</summary>
internal static class ContractForm
{
    private static readonly string[] Cycles = ["weekly", "monthly", "quarterly", "yearly"];

    public static IComponent[] Fields(FormState state, ContractRow? c, BookingChoices choices, DateOnly today)
    {
        var accounts = new List<Choice> { new("", "contract.no_account") };
        accounts.AddRange(choices.Accounts.Where(a => !(a.Extra ?? "").EndsWith(":hidden", StringComparison.Ordinal)).Select(a => new Choice(a.Id.ToString(), "", Text: a.Name)));
        var byId = choices.Categories.ToDictionary(x => x.Id);
        var categories = new List<Choice> { new("", "picker.none") };
        categories.AddRange(choices.Categories.Where(x => !x.Archived).Select(x => new Choice(x.Id.ToString(), "", Text: (x.ParentId is { } p && byId.TryGetValue(p, out var parent) ? parent.Name + " › " : "") + x.Name)));
        string Day(DateOnly? d) => d?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) ?? "";
        var currency = c?.Currency ?? "EUR";
        List<IComponent> fields =
        [
            new FormControl("name", "contract.name", state, maxLength: 100, start: c?.Name ?? "").Required().Autofocus(),
            new FormControl("matchText", "contract.match_text", state, maxLength: 100, start: c?.MatchText ?? "").Hint("contract.match_text_hint"),
            new FormSelect("direction", "contract.direction", state, [new Choice("expense", "contract.expense"), new Choice("income", "contract.income")], c?.Direction ?? "expense"),
            new FormControl("amount", "contract.amount", state, ControlKind.Text, 30, c is null ? "" : FormAmount.Show(decimal.Parse(c.Amount, CultureInfo.InvariantCulture), currency)).Required().Hints("off", "decimal"),
            new FormControl("currency", "contract.currency", state, maxLength: 3, start: currency).Required().Raw("characters"),
            new FormSelect("cycle", "contract.cycle", state, [.. Cycles.Select(x => new Choice(x, "cycle.unit." + x))], c?.Cycle ?? "monthly"),
            new FormControl("interval", "contract.every", state, ControlKind.Number, 2, (c?.Interval ?? 1).ToString(CultureInfo.InvariantCulture)).Range("1", "52"),
            new FormControl("anchorOn", "contract.anchor", state, ControlKind.Date, start: Day(c?.AnchorOn ?? today)).Required().Hint("contract.anchor_hint"),
            new FormControl("endsOn", "contract.ends_on", state, ControlKind.Date, start: Day(c?.EndsOn)),
            new FormSelect("accountId", "contract.account", state, [.. accounts], c?.AccountId?.ToString() ?? "") { Search = accounts.Count > 10 },
            new FormSelect("categoryId", "contract.category", state, [.. categories], c?.CategoryId?.ToString() ?? "") { Search = true },
            new FormSwitch("countsAsFixedCost", "contract.fixed", state, c?.CountsAsFixedCost ?? true, "contract.fixed_hint"),
            new FormControl("minTermEndsOn", "contract.min_term", state, ControlKind.Date, start: Day(c?.MinTermEndsOn)),
            new FormControl("noticeValue", "contract.notice", state, ControlKind.Number, 4, c?.NoticeValue?.ToString(CultureInfo.InvariantCulture) ?? "").Range("0", "3650"),
            new FormSelect("noticeUnit", "contract.notice_unit", state, [new Choice("days", "contract.unit.days"), new Choice("weeks", "contract.unit.weeks"), new Choice("months", "contract.unit.months")], c?.NoticeUnit ?? "months"),
            new FormSwitch("autoRenews", "contract.auto_renews", state, c?.AutoRenews ?? false),
            new FormSelect("cancelState", "contract.cancel_state", state, [.. ContractStore.CancelStates.Select(x => new Choice(x, "contract.state." + x))], c?.CancelState ?? "none"),
            new FormControl("cancelSentOn", "contract.sent_on", state, ControlKind.Date, start: Day(c?.CancelSentOn)),
            new FormControl("cancelConfirmedOn", "contract.confirmed_on", state, ControlKind.Date, start: Day(c?.CancelConfirmedOn)),
            new FormControl("customerNumber", "contract.customer", state, maxLength: 100, start: c?.CustomerNumber ?? ""),
            new FormControl("contact", "contract.contact", state, ControlKind.Multiline, 300, c?.Contact ?? ""),
            new FormControl("note", "contract.note", state, ControlKind.Multiline, 2000, c?.Note ?? ""),
        ];
        return [.. fields];
    }

    /// <summary>What the form posted, as the request of the service. Text that is no number is a wrong field, never a missing one.</summary>
    public static ContractRequest Read(FormData f, bool isActive, out bool wrongAmount)
    {
        var currency = f.Get("currency").Trim().ToUpperInvariant();
        var amount = FormAmount.Read(f.Get("amount"), currency, out wrongAmount);
        var noticeText = f.Get("noticeValue").Trim();
        int? notice = int.TryParse(noticeText, NumberStyles.None, CultureInfo.InvariantCulture, out var n) ? n : null;
        bool On(string name) => f.Get(name) is "on" or "true" or "1";
        Guid? Id(string name) => Guid.TryParse(f.Get(name), out var g) ? g : null;
        return new ContractRequest(f.Get("direction"), f.Get("name"), amount, currency, f.Get("cycle"), int.TryParse(f.Get("interval"), NumberStyles.None, CultureInfo.InvariantCulture, out var i) ? i : 1, PlanText.ReadDay(f.Get("anchorOn")),
            PlanText.ReadDay(f.Get("endsOn")), Id("accountId"), Id("categoryId"), isActive, On("countsAsFixedCost"), PlanText.ReadDay(f.Get("minTermEndsOn")), notice, notice is null ? null : f.Get("noticeUnit"), On("autoRenews"),
            f.Get("cancelState"), PlanText.ReadDay(f.Get("cancelSentOn")), PlanText.ReadDay(f.Get("cancelConfirmedOn")), f.Get("customerNumber"), f.Get("contact"), f.Get("note"), f.Get("matchText"));
    }

    /// <summary>The request that says what a contract is now, to change one thing of it (end it, take it up again) without the person's form.</summary>
    public static ContractRequest Of(ContractRow c, bool isActive) => new(c.Direction, c.Name, decimal.Parse(c.Amount, CultureInfo.InvariantCulture), c.Currency, c.Cycle, c.Interval, c.AnchorOn, c.EndsOn, c.AccountId, c.CategoryId, isActive,
        c.CountsAsFixedCost, c.MinTermEndsOn, c.NoticeValue, c.NoticeUnit, c.AutoRenews, c.CancelState, c.CancelSentOn, c.CancelConfirmedOn, c.CustomerNumber, c.Contact, c.Note, null);
}

/// <summary>A contract by hand: the form as a dialog page (DIALOG-01).</summary>
[Page("/contracts/new", FinanzenHost.Perm.Write)]
public sealed class ContractNewPage(ReadBookingChoices choices, CreateContract create, TimeProvider time) : Page
{
    private BookingChoices _choices = new([], [], [], []);

    public override async ValueTask Load(PageContext c)
    {
        var r = await c.Run(choices, new ChoiceQuery());
        if (!r.Ok) { c.Fail(r.Error!); return; }
        _choices = r.Value;
    }

    public override async ValueTask<PageResult> Post(PageContext c, FormData form)
    {
        var made = await c.Run(create, ContractForm.Read(form, true, out var wrong));
        if (made.Ok) return PageResult.Redirect("/contracts/" + made.Value, "contract.added");
        return PageResult.From(wrong ? FormAmount.Wrong(made.Error!, "amount") : made.Error!);
    }

    public override void Define(PageBody page)
    {
        const string id = "dialog-form";
        var today = DateOnly.FromDateTime(time.GetLocalNow().DateTime);
        page.Title("contract.new").AddDialog(new DialogCard("contract.new", "/contracts", [new Form("/contracts/new", ContractForm.Fields(Form, null, _choices, today)) { Id = id }], [],
            [new LinkButton("/contracts", "common.cancel", ButtonKind.Quiet), new Button("common.save", ButtonKind.Primary) { FormId = id }], 'l'));
    }
}

/// <summary>
/// One contract as a dialog page (DIALOG-01, <c>/contracts/{id}</c>): the line that says when it must be cancelled by, the form in its groups, the price change that waits, the last payments with a small line of their amounts, and at the foot "Beenden" or "Wieder aufnehmen" and "Löschen".
/// </summary>
[Page("/contracts/{id:guid}", FinanzenHost.Perm.Read)]
public sealed class ContractPage(ReadContract read, ReadBookingChoices choices, UpdateContract update, ResolvePriceChange resolve, TimeProvider time) : Page
{
    private ContractDetail _detail = null!;
    private BookingChoices _choices = new([], [], [], []);
    private bool _write;

    public override async ValueTask Load(PageContext c)
    {
        _write = c.Allows(FinanzenHost.Perm.Write);
        var r = await c.Run(read, new ById(c.RouteGuid("id") ?? Guid.Empty));
        if (!r.Ok) { c.Fail(r.Error!); return; }
        _detail = r.Value;
        var all = await c.Run(choices, new ChoiceQuery());
        if (all.Ok) _choices = all.Value;
    }

    public override async ValueTask<PageResult> Post(PageContext c, FormData form)
    {
        var id = c.RouteGuid("id") ?? Guid.Empty;
        var here = "/contracts/" + id;
        var current = await c.Run(read, new ById(id));
        if (!current.Ok) return PageResult.Fail(current.Error!);
        var row = current.Value.Contract;
        switch (form.Get("do"))
        {
            case "end" or "reactivate":
            {
                var done = await c.Run(update, new ContractChange(id, ContractForm.Of(row, form.Get("do") == "reactivate")));
                return done.Ok ? PageResult.Redirect(here, form.Get("do") == "end" ? "contract.ended_hint" : "contract.reactivated") : PageResult.From(done.Error!);
            }
            case "price_confirm" or "price_ignore" when Guid.TryParse(form.Get("change"), out var change):
            {
                var done = await c.Run(resolve, new PriceChangeAnswer(change, form.Get("do") == "price_confirm"));
                return done.Ok ? PageResult.Redirect(here, form.Get("do") == "price_confirm" ? "contract.price_confirmed" : "contract.price_ignored") : PageResult.Fail(done.Error!);
            }
            default:
            {
                var done = await c.Run(update, new ContractChange(id, ContractForm.Read(form, row.IsActive, out var wrong)));
                if (done.Ok) return PageResult.Redirect(here, "contract.saved");
                return PageResult.From(wrong ? FormAmount.Wrong(done.Error!, "amount") : done.Error!);
            }
        }
    }

    public override void Define(PageBody page)
    {
        const string id = "dialog-form";
        var row = _detail.Contract;
        var today = DateOnly.FromDateTime(time.GetLocalNow().DateTime);
        List<IComponent> body = [];
        if (row.CancelBy is { } by) body.Add(new Notice("", new Say("contract.cancel_by_line", ("day", PlanText.Day(by)))));
        if (row.MissingSince is not null) body.Add(new Notice("warn", new T("contract.missing")));
        if (_detail.PriceChange is { } change)
        {
            body.Add(new Notice("", new Say("contract.price_change", ("from", change.OldAmount + " " + MoneyText.Sign(change.Currency)), ("to", change.NewAmount + " " + MoneyText.Sign(change.Currency)), ("percent", (change.Percent > 0 ? "+" : "") + change.Percent.ToString("0.#", CultureInfo.InvariantCulture)))));
            if (_write)
                body.Add(new Row(new PostButton("/contracts/" + row.Id, "contract.price_yes") { Kind = ButtonKind.Tonal, Fields = [("do", "price_confirm"), ("change", change.Id.ToString())] },
                    new PostButton("/contracts/" + row.Id, "contract.price_no") { Fields = [("do", "price_ignore"), ("change", change.Id.ToString())] }));
        }
        body.Add(new Form("/contracts/" + row.Id, ContractForm.Fields(Form, row, _choices, today)) { Id = id });
        body.Add(new Payments(_detail.Payments));
        if (_write && _detail.MergeWith.Count > 0) body.Add(new LinkRow("contract.merge", null, "/contracts/merge?survivor=" + row.Id, "contract.merge_with_hint"));
        List<IComponent> start = [];
        if (_write)
        {
            start.Add(new LinkButton("/contracts/" + row.Id + "/delete", "common.delete", ButtonKind.QuietDanger) { IconName = Ic.Trash });
            start.Add(new PostButton("/contracts/" + row.Id, row.IsActive ? "contract.end" : "contract.reactivate") { Mini = false, Fields = [("do", row.IsActive ? "end" : "reactivate")] });
        }
        page.Title("plan.contracts").AddDialog(new DialogCard("plan.contracts", "/contracts", [.. body], [.. start],
            [new LinkButton("/contracts", "common.close", ButtonKind.Quiet), .. _write ? [new Button("common.save", ButtonKind.Primary) { FormId = id }] : Array.Empty<IComponent>()], 'l'));
    }

    /// <summary>Two buttons side by side.</summary>
    private sealed class Row(params IComponent[] items) : IComponent
    {
        public void Write(ref Html h)
        {
            h.Open(Tag.Div); h.Class("row-actions"u8);
            foreach (var i in items) i.Write(ref h);
            h.Close(Tag.Div);
        }
    }

    /// <summary>The last payments of the contract (the linked bookings), each a link to its booking, with a small line of their amounts above.</summary>
    private sealed class Payments(IReadOnlyList<ContractPayment> items) : IComponent
    {
        public void Write(ref Html h)
        {
            h.Open(Tag.Section); h.Class("card"u8); h.Class("stack"u8);
            h.Open(Tag.H2); h.Class("card-title"u8); h.T("contract.payments"); h.Close(Tag.H2);
            if (items.Count == 0) { h.Open(Tag.P); h.Class("muted"u8); h.T("contract.no_payments"); h.Close(Tag.P); h.Close(Tag.Section); return; }
            if (items.Count > 1) new Spark([.. items.Reverse().Select(p => (double)Math.Abs(p.Amount))]) { LabelKey = "contract.spark_label" }.Write(ref h);
            h.Open(Tag.Ul); h.Class("acc-rows"u8);
            foreach (var p in items)
            {
                h.Open(Tag.Li); h.Class("acc-row"u8);
                h.Open(Tag.A); h.Class("acc-main"u8); h.SetUrl(Attr.Href, "/bookings/", p.Id);
                h.Open(Tag.Span); h.Class("acc-text"u8);
                h.Open(Tag.Span); h.Class("acc-name"u8); if (p.Day is { } d) h.Text(PlanText.Day(d)); else h.T("bookings.no_day"); h.Close(Tag.Span);
                if (p.Status == "pending") { h.Open(Tag.Span); h.Class("acc-sub"u8); h.T("booking.pending"); h.Close(Tag.Span); }
                h.Close(Tag.Span);
                h.Open(Tag.Span); h.Class("acc-balance"u8); MoneyText.Write(ref h, p.Amount, p.Currency, plusSign: true); h.Close(Tag.Span);
                h.Close(Tag.A);
                h.Close(Tag.Li);
            }
            h.Close(Tag.Ul);
            h.Close(Tag.Section);
        }
    }
}

/// <summary>The question before a contract is deleted: its payments stay, only their link to the contract goes.</summary>
[Page("/contracts/{id:guid}/delete", FinanzenHost.Perm.Write, MaxBody = 4096)]
public sealed class ContractDeletePage(ReadContract read, DeleteContract delete) : Page
{
    private ContractRow? _contract;

    public override async ValueTask Load(PageContext c)
    {
        var r = await c.Run(read, new ById(c.RouteGuid("id") ?? Guid.Empty));
        if (!r.Ok) { c.Fail(r.Error!); return; }
        _contract = r.Value.Contract;
    }

    public override async ValueTask<PageResult> Post(PageContext c, FormData form)
    {
        var done = await c.Run(delete, new ById(c.RouteGuid("id") ?? Guid.Empty));
        return done.Ok ? PageResult.Redirect("/contracts", "contract.deleted") : PageResult.Fail(done.Error!);
    }

    public override void Define(PageBody page) =>
        page.Title("contract.delete_title").AddDialog(new Confirm("contract.delete_title", "contract.delete_text", "name", _contract!.Name, "common.delete", $"/contracts/{_contract.Id}/delete", $"/contracts/{_contract.Id}"));
}

/// <summary>
/// Two rows for one provider become one: choose the contract that stays and those that are the same; the page says how many payments move and asks (a preview writes nothing), then merges. Contracts of another currency or direction are refused by the service.
/// </summary>
[Page("/contracts/merge", FinanzenHost.Perm.Write)]
public sealed class ContractMergePage(ReadContracts read, MergeContracts merge) : Page
{
    private ContractsView _view = new([], [], [], [], []);
    private MergePreview? _preview;
    private Guid _survivor;
    private Guid[] _absorbed = [];

    public override async ValueTask Load(PageContext c)
    {
        var r = await c.Run(read, new ContractsQuery());
        if (!r.Ok) { c.Fail(r.Error!); return; }
        _view = r.Value;
        _survivor = c.QueryGuid("survivor") ?? Guid.Empty;
    }

    public override async ValueTask<PageResult> Post(PageContext c, FormData form)
    {
        var all = await c.Run(read, new ContractsQuery());
        if (!all.Ok) return PageResult.Fail(all.Error!);
        _view = all.Value;
        var allowed = _view.Items.Select(x => new CheckRow(x.Id.ToString(), null, false, x.Name)).ToArray();
        _survivor = Guid.TryParse(form.Get("survivorId"), out var s) ? s : Guid.Empty;
        _absorbed = [.. CheckList.Read(form, "absorbedIds", allowed).Select(Guid.Parse).Where(x => x != _survivor)];
        var final = form.Get("do") == "merge";
        var done = await c.Run(merge, new MergeRequest(_survivor == Guid.Empty ? null : _survivor, _absorbed, !final));
        if (!done.Ok) return PageResult.From(done.Error!);
        if (final) return PageResult.Redirect("/contracts/" + _survivor, "contract.merged");
        _preview = done.Value;
        return PageResult.Render();
    }

    public override void Define(PageBody page)
    {
        const string id = "dialog-form";
        if (_preview is { } preview)
        {
            var fields = new List<IComponent> { new HiddenField("do", "merge"), new HiddenField("survivorId", _survivor.ToString()) };
            fields.AddRange(_absorbed.Select(a => new HiddenField("absorbedIds", a.ToString())));
            page.Title("contract.merge").AddDialog(new DialogCard("contract.merge", "/contracts", [new Notice("", new Say("contract.merge_keep", ("name", preview.Survivor))), new Notice("", new Say("contract.merge_count", ("n", preview.Bookings.ToString(CultureInfo.InvariantCulture)))),
                new Form("/contracts/merge", [.. fields]) { Id = id }], [], [new LinkButton("/contracts/merge", "common.cancel", ButtonKind.Quiet), new Button("contract.merge_do", ButtonKind.Primary) { FormId = id }], 's'));
            return;
        }
        var names = _view.Items.Select(x => new Choice(x.Id.ToString(), "", Text: x.Name + " · " + MoneyText.Sign(x.Currency))).ToArray();
        var rows = _view.Items.Select(x => new CheckRow(x.Id.ToString(), null, _absorbed.Contains(x.Id), x.Name + " · " + MoneyText.Sign(x.Currency))).ToArray();
        page.Title("contract.merge").AddDialog(new DialogCard("contract.merge", "/contracts",
            [new Notice("", new T("contract.merge_text")), new Form("/contracts/merge", new HiddenField("do", "preview"), new FormSelect("survivorId", "contract.keep", Form, names, _survivor.ToString()) { Search = names.Length > 10 }, new CheckList("absorbedIds", "contract.absorb", Form, rows)) { Id = id }], [],
            [new LinkButton("/contracts", "common.cancel", ButtonKind.Quiet), new Button("contract.merge_preview", ButtonKind.Primary) { FormId = id }], 'm'));
    }
}

/// <summary>
/// The contract a booking is a payment of, chosen by the person (<c>manual</c>): "Automatisch" (what the app judges from the provider and the amount), a contract, or "Kein Vertrag" (it is no payment of any contract; the app never links it again). A contract of another
/// currency or direction is refused by the service.
/// </summary>
[Page("/bookings/{id:guid}/contract", FinanzenHost.Perm.Write)]
public sealed class BookingContractPage(ReadBooking read, ReadBookingChoices choices, SetBookingContract set) : Page
{
    private BookingView _view = null!;
    private BookingChoices _choices = new([], [], [], []);

    public override async ValueTask Load(PageContext c)
    {
        var id = c.RouteGuid("id") ?? Guid.Empty;
        var r = await c.Run(read, new ById(id));
        if (!r.Ok) { c.Fail(r.Error!); return; }
        if (r.Value.Shared is not null) { c.Fail(Error.NotFound()); return; }
        _view = r.Value;
        var all = await c.Run(choices, new ChoiceQuery(id));
        if (all.Ok) _choices = all.Value;
    }

    public override async ValueTask<PageResult> Post(PageContext c, FormData form)
    {
        var id = c.RouteGuid("id") ?? Guid.Empty;
        var chosen = form.Get("contract");
        var request = chosen switch { "none" => new BookingContractRequest(null, true), "auto" or "" => new BookingContractRequest(null, null), _ => Guid.TryParse(chosen, out var contract) ? new BookingContractRequest(contract, null) : new BookingContractRequest(Guid.Empty, null) };
        var done = await c.Run(set, new BookingContractChange(id, request));
        return done.Ok ? PageResult.Redirect("/bookings/" + id, "booking.contract_saved") : done.Error!.Code == "contract.mismatch" ? PageResult.Redirect("/bookings/" + id + "/contract", "err.contract.mismatch") : PageResult.Fail(done.Error!);
    }

    public override void Define(PageBody page)
    {
        const string id = "dialog-form";
        var b = _view.Booking;
        var start = b.ContractSource switch { "none" => "none", "manual" => b.ContractId?.ToString() ?? "auto", _ => "auto" };
        var options = new List<Choice> { new("auto", "booking.contract_auto_option"), new("none", "booking.contract_none") };
        options.AddRange(_choices.Contracts.Select(x => new Choice(x.Id.ToString(), "", Text: x.Name)));
        var back = "/bookings/" + b.Id;
        page.Title("booking.contract_label").AddDialog(new DialogCard("booking.contract_label", back,
            [new Form("/bookings/" + b.Id + "/contract", new FormSelect("contract", "booking.contract_label", Form, [.. options], start) { Search = options.Count > 10 }) { Id = id }], [],
            [new LinkButton(back, "common.cancel", ButtonKind.Quiet), new Button("common.save", ButtonKind.Primary) { FormId = id }], 's'));
    }
}
