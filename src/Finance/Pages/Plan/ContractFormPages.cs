using System.Globalization;
using Base.Core;
using Base.Service;
using Base.Ui;
using Finance.Bookings;
using Finance.Contracts;
using Finance.Services;

namespace Finance.Pages;

/// <summary>The form of a contract (new or changed), in the three groups of PAGES.md: Allgemein, Laufzeit und Kündigung, and what the app found out about its payments (changed only).</summary>
internal static class ContractForm
{
    private static readonly string[] Cycles = ["monthly", "quarterly", "yearly", "weekly"];

    /// <summary>The fields in two columns on a computer and one below the other on a phone, as the draft "Neuer Vertrag" (<c>ContractsPage.css</c>).</summary>
    private sealed class Grid(params IComponent[] fields) : IComponent
    {
        public void Write(ref Html h)
        {
            h.Use(ContractWords.Css);
            h.Open(Tag.Div); h.Class("vtf"u8);
            foreach (var f in fields) f.Write(ref h);
            h.Close(Tag.Div);
        }
    }

    private sealed class Wide(IComponent field) : IComponent
    {
        public void Write(ref Html h) { h.Open(Tag.Div); h.Class("vtf-wide"u8); field.Write(ref h); h.Close(Tag.Div); }
    }

    private static bool Hidden(ChoiceName a) => (a.Extra ?? "").EndsWith(":hidden", StringComparison.Ordinal);

    /// <summary>The account a new contract starts with: the one that pays the most running contracts, else the first one.</summary>
    public static Guid? UsualAccount(BookingChoices choices, IReadOnlyList<ContractRow> contracts)
    {
        var shown = choices.Accounts.Where(a => !Hidden(a)).Select(a => a.Id).ToList();
        var busiest = contracts.Where(c => !c.Ended && c.AccountId is { } id && shown.Contains(id)).GroupBy(c => c.AccountId!.Value).OrderByDescending(g => g.Count()).FirstOrDefault();
        return busiest?.Key ?? (shown.Count > 0 ? shown[0] : null);
    }

    public static IComponent[] Fields(FormState state, ContractRow? c, BookingChoices choices, DateOnly today, Guid? usual = null)
    {
        var accounts = new List<Choice>();
        accounts.AddRange(choices.Accounts.Where(a => !Hidden(a)).Select(a => new Choice(a.Id.ToString(), "", Text: a.Name)));
        accounts.Add(new("", "contract.no_account"));
        var byId = choices.Categories.ToDictionary(x => x.Id);
        var categories = new List<Choice> { new("", "contract.no_category") };
        categories.AddRange(choices.Categories.Where(x => !x.Archived).Select(x => new Choice(x.Id.ToString(), "", Text: (x.ParentId is { } p && byId.TryGetValue(p, out var parent) ? parent.Name + " › " : "") + x.Name)));
        string Day(DateOnly? d) => d?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) ?? "";
        var currency = c?.Currency ?? "EUR";
        // the few fields a contract needs stand open; the rest is folded, and open when one of them was wrong
        string[] folded = ["direction", "matchText", "currency", "interval", "endsOn", "countsAsFixedCost", "minTermEndsOn", "noticeValue", "noticeUnit", "autoRenews", "renewMonths", "cancelState", "cancelSentOn", "cancelConfirmedOn", "customerNumber", "contact", "note"];
        var more = new Grid(
            new FormSelect("direction", "contract.direction", state, [new Choice("expense", "contract.expense"), new Choice("income", "contract.income")], c?.Direction ?? "expense"),
            new FormControl("interval", "contract.every", state, ControlKind.Number, 2, (c?.Interval ?? 1).ToString(CultureInfo.InvariantCulture)).Range("1", "52"),
            new FormControl("matchText", "contract.match_text", state, maxLength: 100, start: c?.MatchText ?? "").Placeholder("contract.match_text_as_name"),
            new FormControl("currency", "contract.currency", state, maxLength: 3, start: currency).Required().Raw("characters"),
            new FormControl("endsOn", "contract.ends_on", state, ControlKind.Date, start: Day(c?.EndsOn)),
            new FormControl("minTermEndsOn", "contract.min_term", state, ControlKind.Date, start: Day(c?.MinTermEndsOn)),
            new FormControl("noticeValue", "contract.notice", state, ControlKind.Number, 4, c?.NoticeValue?.ToString(CultureInfo.InvariantCulture) ?? "").Range("0", "3650"),
            new FormSelect("noticeUnit", "contract.notice_unit", state, [new Choice("days", "contract.unit.days"), new Choice("weeks", "contract.unit.weeks"), new Choice("months", "contract.unit.months")], c?.NoticeUnit ?? "months"),
            new FormSwitch("autoRenews", "contract.auto_renews", state, c?.AutoRenews ?? false),
            new ShownWhen(state, "autoRenews", ["1"], new FormControl("renewMonths", "contract.renew_months", state, ControlKind.Number, 3, c?.RenewMonths?.ToString(CultureInfo.InvariantCulture) ?? "").Range("1", "120").Hint("contract.renew_months_hint")),
            new FormSelect("cancelState", "contract.cancel_state", state, [.. ContractStore.CancelStates.Select(x => new Choice(x, "contract.state." + x))], c?.CancelState ?? "none"),
            new FormControl("cancelSentOn", "contract.sent_on", state, ControlKind.Date, start: Day(c?.CancelSentOn)),
            new FormControl("cancelConfirmedOn", "contract.confirmed_on", state, ControlKind.Date, start: Day(c?.CancelConfirmedOn)),
            new FormControl("customerNumber", "contract.customer", state, maxLength: 100, start: c?.CustomerNumber ?? ""),
            new FormControl("contact", "contract.contact", state, ControlKind.Multiline, 300, c?.Contact ?? ""),
            new FormSwitch("countsAsFixedCost", "contract.fixed", state, c?.CountsAsFixedCost ?? true),
            new Wide(new FormControl("note", "contract.note", state, ControlKind.Multiline, 2000, c?.Note ?? "")));
        var name = new FormControl("name", "contract.name", state, maxLength: 100, start: c?.Name ?? "").Required().Placeholder("contract.name_example");
        if (c is null) name.Autofocus();
        return
        [
            new Grid(
                new Wide(name),
                new FormControl("amount", "contract.amount", state, ControlKind.Text, 30, c is null ? "" : FormAmount.Show(PlanText.Num(c.Amount), currency)).Required().Hints("off", "decimal").Placeholder("contract.amount_example", ("sign", MoneyText.Sign(currency))),
                new FormSelect("cycle", "contract.cycle", state, [.. Cycles.Select(x => new Choice(x, "contract.rhythm." + x))], c?.Cycle ?? "monthly") { Dropdown = true },
                new FormControl("anchorOn", "contract.next_payment", state, ControlKind.Date, start: Day(c?.AnchorOn ?? today)).Required(),
                new FormSelect("accountId", "contract.account", state, [.. accounts], (c is null ? usual : c.AccountId)?.ToString() ?? "") { Dropdown = true, Search = accounts.Count > 10 },
                new Wide(new FormSelect("categoryId", "contract.category", state, [.. categories], c?.CategoryId?.ToString() ?? "") { Search = true })),
            new FoldCard("form.more", more) { SubKey = "contract.more_sub", Open = folded.Any(f => state.Error(f) is not null) },
        ];
    }

    /// <summary>What the form posted, as the request of the service. Text that is no number is a wrong field, never a missing one: <paramref name="wrongField"/> names the first one (a notice period or an interval that is no whole number, PW-11), and the page refuses before the service sees a default.</summary>
    public static ContractRequest Read(FormData f, bool isActive, out string? wrongField)
    {
        var currency = f.Get("currency").Trim().ToUpperInvariant();
        var amount = FormAmount.Read(f.Get("amount"), currency, out var wrongAmount);
        wrongField = wrongAmount ? "amount" : null;
        var noticeText = f.Get("noticeValue").Trim();
        int? notice = null;
        if (noticeText.Length > 0) { if (int.TryParse(noticeText, NumberStyles.None, CultureInfo.InvariantCulture, out var n)) notice = n; else wrongField ??= "noticeValue"; }
        var intervalText = f.Get("interval").Trim();
        var interval = 1;
        if (intervalText.Length > 0) { if (int.TryParse(intervalText, NumberStyles.None, CultureInfo.InvariantCulture, out var i)) interval = i; else wrongField ??= "interval"; }
        bool On(string name) => f.Get(name) is "on" or "true" or "1";
        // only a contract that renews has a term to renew for: the field is hidden otherwise, and what it still holds is not taken
        var renewText = On("autoRenews") ? f.Get("renewMonths").Trim() : "";
        int? renew = null;
        if (renewText.Length > 0) { if (int.TryParse(renewText, NumberStyles.None, CultureInfo.InvariantCulture, out var months)) renew = months; else wrongField ??= "renewMonths"; }
        Guid? Id(string name) => Guid.TryParse(f.Get(name), out var g) ? g : null;
        return new ContractRequest(f.Get("direction"), f.Get("name"), amount, currency, f.Get("cycle"), interval, PlanText.ReadDay(f.Get("anchorOn")),
            PlanText.ReadDay(f.Get("endsOn")), Id("accountId"), Id("categoryId"), isActive, On("countsAsFixedCost"), PlanText.ReadDay(f.Get("minTermEndsOn")), notice, notice is null ? null : f.Get("noticeUnit"), On("autoRenews"),
            f.Get("cancelState"), PlanText.ReadDay(f.Get("cancelSentOn")), PlanText.ReadDay(f.Get("cancelConfirmedOn")), f.Get("customerNumber"), f.Get("contact"), f.Get("note"), f.Get("matchText"), renew);
    }

    /// <summary>The answer for a field whose text is no number: that field is marked, nothing is saved.</summary>
    public static Error NotValid(string field) => FormAmount.Wrong(Error.Invalid("invalid", "Some fields are not valid."), field);

    /// <summary>The request that says what a contract is now, to change one thing of it (end it, take it up again) without the person's form.</summary>
    public static ContractRequest Of(ContractRow c, bool isActive) => new(c.Direction, c.Name, PlanText.Num(c.Amount), c.Currency, c.Cycle, c.Interval, c.AnchorOn, c.EndsOn, c.AccountId, c.CategoryId, isActive,
        c.CountsAsFixedCost, c.MinTermEndsOn, c.NoticeValue, c.NoticeUnit, c.AutoRenews, c.CancelState, c.CancelSentOn, c.CancelConfirmedOn, c.CustomerNumber, c.Contact, c.Note, null, c.RenewMonths);
}

/// <summary>A contract by hand: the form as a dialog page (DIALOG-01).</summary>
[Page("/contracts/new", FinanzenHost.Perm.Write)]
public sealed class ContractNewPage(ReadBookingChoices choices, ReadContracts contracts, CreateContract create, TimeProvider time) : Page
{
    private BookingChoices _choices = new([], [], [], []);
    private Guid? _usual;

    public override async ValueTask Load(PageContext c)
    {
        var r = await c.Run(choices, new ChoiceQuery());
        if (!r.Ok) { c.Fail(r.Error!); return; }
        _choices = r.Value;
        var all = await c.Run(contracts, new ContractsQuery());
        _usual = ContractForm.UsualAccount(_choices, all.Ok ? all.Value.Page.All : []);
    }

    public override async ValueTask<PageResult> Post(PageContext c, FormData form)
    {
        var request = ContractForm.Read(form, true, out var wrong);
        if (wrong is not (null or "amount")) return PageResult.From(ContractForm.NotValid(wrong));
        var made = await c.Run(create, request);
        if (made.Ok) return PageResult.Redirect("/contracts/" + made.Value, "contract.added");
        return PageResult.From(wrong is { } field ? FormAmount.Wrong(made.Error!, field) : made.Error!);
    }

    public override void Define(PageBody page)
    {
        const string id = "dialog-form";
        var today = DateOnly.FromDateTime(time.GetLocalNow().DateTime);
        page.Title("contract.new").AddDialog(new DialogCard("contract.new", "/contracts", [new Form("/contracts/new", ContractForm.Fields(Form, null, _choices, today, _usual)) { Id = id }], [],
            [new LinkButton("/contracts", "common.cancel", ButtonKind.Quiet) { IconName = Ic.X }, new Button("contract.create", ButtonKind.Primary) { IconName = Ic.Check, FormId = id }], 'm'));
    }
}

/// <summary>
/// One contract (<c>/contracts/{id}</c>), to read: the head (what it costs, the next payment, by when to cancel), what needs a look, the price and the payments, and its facts. "Bearbeiten" opens the form as a dialog
/// (<see cref="ContractEditPage"/>); the other actions of the contract stand in the action bar.
/// </summary>
[Page("/contracts/{id:guid}", FinanzenHost.Perm.Read)]
[Budget(Trips = 4)]    // one more than before: the loan the contract pays ("Kredit: Restschuld ...") is read by the loan store on its own connection (a stopgap like the loan pages)
public sealed class ContractPage(ReadContract read, ReadBookingChoices choices, UpdateContract update, ResolvePriceChange resolve, UndoContractChange undo, ReadContractLoan contractLoan, ReadContracts list, AnswerHint answer, UndoHint unanswer,
    CancelContract cancel, UndoPriceAnswer unprice, TimeProvider time) : Page
{
    private ContractDetail _detail = null!;
    private Finance.Loans.LoanRow? _loan;
    private BookingChoices _choices = new([], [], [], []);
    private bool _write;

    public override async ValueTask Load(PageContext c)
    {
        _write = c.Allows(FinanzenHost.Perm.Write);
        var r = await c.Run(read, new ById(c.RouteGuid("id") ?? Guid.Empty));
        if (!r.Ok) { c.Fail(r.Error!); return; }
        _detail = r.Value;
        if (await c.Run(contractLoan, new ById(_detail.Contract.Id)) is { Ok: true } l) _loan = l.Value.Loan;
        var all = await c.Run(choices, new ChoiceQuery());
        if (all.Ok) _choices = all.Value;
    }

    public override async ValueTask<PageResult> Post(PageContext c, FormData form)
    {
        var id = c.RouteGuid("id") ?? Guid.Empty;
        var here = "/contracts/" + id;
        if (c.Query("undo") is { } what) return await ContractUndo.Run(c, what, here, list, read, unanswer, update, unprice, undo);
        var current = await c.Run(read, new ById(id));
        if (!current.Ok) return PageResult.Fail(current.Error!);
        var row = current.Value.Contract;
        switch (form.Get("do"))
        {
            // the answers of the hints at the top stay on the contract
            case "answer":
            {
                var key = form.Get("key");
                var done = await c.Run(answer, new HintAnswer(key, "ignored"));
                return done.Ok ? PageResult.Redirect(here, "contracts.answered", action: ContractUndo.Action(here, "undo=answer&h=" + ContractsScreen.Token(key))) : PageResult.Fail(done.Error!);
            }
            case "cancel":
            {
                var done = await c.Run(cancel, new ContractCancel(id));
                return done.Ok ? PageResult.Redirect(here, "contracts.cancel_noted", action: ContractUndo.Action(here, ContractUndo.Cancel(row))) : PageResult.Fail(done.Error!);
            }
            case "stop":
            {
                var done = await c.Run(update, new ContractChange(id, ContractForm.Of(row, false) with { EndsOn = row.LastPaid ?? row.EndsOn }));
                return done.Ok ? PageResult.Redirect(here, "contract.ended_hint", action: ContractUndo.Action(here, ContractUndo.Stop(row))) : PageResult.From(done.Error!);
            }
            case "end" or "reactivate":
            {
                var end = form.Get("do") == "end";
                var done = await c.Run(update, new ContractChange(id, ContractForm.Of(row, !end)));
                return done.Ok ? PageResult.Redirect(here, end ? "contract.ended_hint" : "contract.reactivated", action: end ? ContractUndo.Action(here, "undo=end&id=" + id.ToString("D")) : null) : PageResult.From(done.Error!);
            }
            case "undo" when Guid.TryParse(form.Get("change"), out var undoId):
            {
                var done = await c.Run(undo, new ById(undoId));
                return done.Ok ? PageResult.Redirect(here, "contract.change_undone") : PageResult.From(done.Error!);
            }
            case "price_confirm" or "price_ignore" when Guid.TryParse(form.Get("change") is { Length: > 0 } named ? named : form.Get("id"), out var change):
            {
                var done = await c.Run(resolve, new PriceChangeAnswer(change, form.Get("do") == "price_confirm"));
                return done.Ok ? PageResult.Redirect(here, form.Get("do") == "price_confirm" ? "contract.price_confirmed" : "contract.price_ignored", action: ContractUndo.Action(here, "undo=price&id=" + change.ToString("D"))) : PageResult.Fail(done.Error!);
            }
            default:
                return PageResult.Fail(Error.Invalid("invalid", "The request is not valid."));
        }
    }

    public override void Define(PageBody page)
    {
        var row = _detail.Contract;
        var here = "/contracts/" + row.Id;
        var today = DateOnly.FromDateTime(time.GetLocalNow().DateTime);
        page.TitleOf(row.Name).Back("/contracts").HeadUnseen();
        page.Add(new ContractScreen(_detail, _choices, _loan, _write, today));
        if (!_write) return;
        List<IComponent> actions = [new LinkButton(here + "/edit", "common.edit", ButtonKind.Primary) { IconName = Ic.Edit, Dialog = true },
            new LinkButton(here + "/change", "contracts.change_short", ButtonKind.Quiet) { IconName = Ic.Calendar, Dialog = true },
            new Button(row.IsActive ? "contract.end" : "contract.reactivate", ButtonKind.Quiet) { IconName = row.IsActive ? Ic.XCircle : Ic.Repeat, Name = "do", Value = row.IsActive ? "end" : "reactivate", FormId = "contract-state", NoValidate = true }];
        if (row.IsActive) actions.Insert(2, new LinkButton(PlannedWords.ForContract(row.Id), "planned.plan", ButtonKind.Quiet) { IconName = Ic.Plus, Dialog = true });
        // also what was newly found can be the same: the dialog says so when there is nothing
        actions.Add(new LinkButton("/contracts/merge?survivor=" + row.Id, "contract.merge", ButtonKind.Quiet) { IconName = Ic.List, InMenu = true });
        if (_loan is null && row.Direction == "expense") actions.Add(new LinkButton("/wealth/loans/new?contract=" + row.Id.ToString("D"), "contract.is_loan", ButtonKind.Quiet) { IconName = Ic.Right, InMenu = true });
        actions.Add(new LinkButton(here + "/delete", "common.delete", ButtonKind.QuietDanger) { IconName = Ic.Trash, Dialog = true });
        page.Add(new Form(here) { Id = "contract-state", Layout = "" });
        page.Add(new ActionBar(null, null, [.. actions]) { Pill = true });
    }
}

/// <summary>The form of one contract as a dialog page (<c>/contracts/{id}/edit</c>); <c>/contracts/{id}</c> is what is read and "Bearbeiten" leads here.</summary>
[Page("/contracts/{id:guid}/edit", FinanzenHost.Perm.Write)]
public sealed class ContractEditPage(ReadContract read, ReadBookingChoices choices, UpdateContract update, TimeProvider time) : Page
{
    private ContractRow _row = null!;
    private BookingChoices _choices = new([], [], [], []);

    public override async ValueTask Load(PageContext c)
    {
        var r = await c.Run(read, new ById(c.RouteGuid("id") ?? Guid.Empty));
        if (!r.Ok) { c.Fail(r.Error!); return; }
        _row = r.Value.Contract;
        var all = await c.Run(choices, new ChoiceQuery());
        if (all.Ok) _choices = all.Value;
    }

    public override async ValueTask<PageResult> Post(PageContext c, FormData form)
    {
        var id = c.RouteGuid("id") ?? Guid.Empty;
        var current = await c.Run(read, new ById(id));
        if (!current.Ok) return PageResult.Fail(current.Error!);
        var request = ContractForm.Read(form, current.Value.Contract.IsActive, out var wrong);
        if (wrong is not (null or "amount")) return PageResult.From(ContractForm.NotValid(wrong));
        var done = await c.Run(update, new ContractChange(id, request));
        if (done.Ok) return PageResult.Redirect("/contracts/" + id, "contract.saved");
        return PageResult.From(wrong is { } field ? FormAmount.Wrong(done.Error!, field) : done.Error!);
    }

    public override void Define(PageBody page)
    {
        const string id = "dialog-form";
        var back = "/contracts/" + _row.Id;
        var today = DateOnly.FromDateTime(time.GetLocalNow().DateTime);
        page.Title("contract.edit_title").AddDialog(new DialogCard("contract.edit_title", back, [new Form(back + "/edit", ContractForm.Fields(Form, _row, _choices, today)) { Id = id }], [],
            [new LinkButton(back, "common.cancel", ButtonKind.Quiet) { IconName = Ic.X }, new Button("common.save", ButtonKind.Primary) { IconName = Ic.Check, FormId = id }], 'm'));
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
        page.Title("contract.delete_title").AddDialog(new Confirm("contract.delete_title", "contract.delete_text", "name", _contract!.Name, "common.delete", $"/contracts/{_contract.Id}/delete", $"/contracts/{_contract.Id}") { IconName = Ic.Trash });
}

/// <summary>
/// Contracts that are one become one. First the contract that stays (when the address names none), then what is the same: other contracts of its currency and direction, ended ones too, and what was newly found. Then the name and the
/// category, with what happens in a sentence (a preview writes nothing), then the merge, which the message takes back.
/// </summary>
[Page("/contracts/merge", FinanzenHost.Perm.Write)]
public sealed class ContractMergePage(ReadContracts read, ReadBookingChoices choices, MergeContracts merge, TimeProvider time) : Page
{
    private const string Action = "/contracts/merge";
    private ContractsView _view = new([], [], [], [], []);
    private BookingChoices _choices = new([], [], [], []);
    private MergePreview? _preview;
    private ContractRow? _survivor;
    private string[] _picked = [];

    public override async ValueTask Load(PageContext c)
    {
        var r = await c.Run(read, new ContractsQuery());
        if (!r.Ok) { c.Fail(r.Error!); return; }
        _view = r.Value;
        _survivor = _view.Items.FirstOrDefault(x => x.Id == c.QueryGuid("survivor"));
        if (c.QueryGuid("absorbed") is { } other) _picked = [other.ToString()];
    }

    public override async ValueTask<PageResult> Post(PageContext c, FormData form)
    {
        var all = await c.Run(read, new ContractsQuery());
        if (!all.Ok) return PageResult.Fail(all.Error!);
        _view = all.Value;
        var survivor = Guid.TryParse(form.Get("survivorId"), out var s) ? s : Guid.Empty;
        if (form.Get("do") == "choose") return PageResult.Redirect(Action + "?survivor=" + survivor.ToString("D"));
        _survivor = _view.Items.FirstOrDefault(x => x.Id == survivor);
        _picked = [.. form.GetAll("absorbedIds").Distinct()];
        var ids = _picked.Select(x => Guid.TryParse(x, out var id) ? id : Guid.Empty).Where(x => x != Guid.Empty && x != survivor).ToArray();
        var found = _picked.Select(ContractHints.Proposal).OfType<ProposalRequest>().ToArray();
        var name = form.Get("name") is { Length: > 0 } typed && typed.Trim().Length > 0 ? typed : form.Get("namePick");
        var final = form.Get("do") == "merge";
        var done = await c.Run(merge, new MergeRequest(survivor == Guid.Empty ? null : survivor, ids, !final, found.Length > 0 ? found : null,
            final ? name : null, final && Guid.TryParse(form.Get("categoryId"), out var category) ? category : null));
        if (!done.Ok) return PageResult.From(done.Error!);
        var here = "/contracts/" + survivor.ToString("D");
        if (final) return PageResult.Redirect(here, "contract.merged", action: ContractUndo.Action(here, "undo=merge&id=" + done.Value.MergeId?.ToString("D")));
        _preview = done.Value;
        var categories = await c.Run(choices, new ChoiceQuery());
        if (categories.Ok) _choices = categories.Value;
        return PageResult.Render();
    }

    public override void Define(PageBody page)
    {
        page.Title("contract.merge");
        if (_survivor is null) Choose(page);
        else if (_preview is { } preview) Confirm(page, preview);
        else Pick(page, _survivor);
    }

    private void Dialog(PageBody page, IComponent[] content, string back, string go, string icon, char size)
    {
        const string id = "dialog-form";
        page.AddDialog(new DialogCard("contract.merge", back, content, [], [new LinkButton(back, "common.cancel", ButtonKind.Quiet) { IconName = Ic.X }, new Button(go, ButtonKind.Primary) { IconName = icon, FormId = id }], size));
    }

    private void Choose(PageBody page)
    {
        var names = _view.Items.Select(x => new Choice(x.Id.ToString(), "", Text: x.Name + " · " + MoneyText.Sign(x.Currency))).ToArray();
        Dialog(page, [new Form(Action, new HiddenField("do", "choose"), new FormSelect("survivorId", "contract.keep", Form, names, "") { Search = true }) { Id = "dialog-form" }], "/contracts", "contract.merge_preview", Ic.Right, 'm');
    }

    private void Pick(PageBody page, ContractRow keep)
    {
        var back = "/contracts/" + keep.Id.ToString("D");
        var others = _view.Items.Where(x => x.Id != keep.Id).ToList();
        var rows = others.Where(x => x.Currency == keep.Currency && x.Direction == keep.Direction).ToList();
        var found = _view.Proposals.Where(x => x.Currency == keep.Currency && x.Direction == keep.Direction).ToList();
        var left = others.Count - rows.Count + _view.Proposals.Count - found.Count;
        if (rows.Count + found.Count == 0)
        {
            page.AddDialog(new DialogCard("contract.merge", back, [new Notice("", new Say("contract.merge_none", ("name", keep.Name)))], [], [new LinkButton(back, "common.cancel", ButtonKind.Quiet) { IconName = Ic.X }], 's'));
            return;
        }
        var content = new List<IComponent>
        {
            new Notice("", new Say("contract.merge_text", ("name", keep.Name))),
            new Form(Action, new HiddenField("do", "preview"), new HiddenField("survivorId", keep.Id.ToString()), new Piece((ref Html h) => Options(ref h, rows, found))) { Id = "dialog-form" },
        };
        if (left > 0) content.Add(new Piece((ref Html h) => { h.Open(Tag.P); h.T("contract.merge_other"); h.Close(Tag.P); }));
        Dialog(page, [.. content], back, "contract.merge_preview", Ic.Right, 'm');
    }

    // one line per row: name, amount, rhythm, last payment
    private void Options(ref Html h, List<ContractRow> rows, List<ProposalDto> found)
    {
        // one at a time, with nothing chosen at first: the list of the base says "all" for several with none ticked
        var options = new List<Choice>(rows.Count + found.Count + 1) { new("", "contract.merge_pick") };
        foreach (var x in rows)
        {
            var text = Line(h, x.Name, x.Amount, x.Currency, x.Cycle, x.Interval, x.LastPaid);
            options.Add(new(x.Id.ToString(), "", Text: text));
        }
        foreach (var p in found)
            options.Add(new(ContractHints.Of(p).Key, "", Text: Line(h, p.Name, p.Amount, p.Currency, p.Cycle, p.Interval, p.LastDay) + " · " + h.Plain("contract.merge_found")));
        new FormSelect("absorbedIds", "contract.absorb", Form, [.. options], _picked.FirstOrDefault() ?? "") { Search = true }.Write(ref h);
    }

    private static string Line(in Html h, string name, string amount, string currency, string cycle, int interval, DateOnly? last) =>
        name + " · " + PlanText.Money(h, PlanText.Num(amount), currency) + " · " + ContractWords.Rhythm(h, cycle, interval) + (last is { } day ? " · " + PlanText.Day(day) : "");

    private void Confirm(PageBody page, MergePreview preview)
    {
        var keep = _survivor!;
        var fields = new List<IComponent> { new HiddenField("do", "merge"), new HiddenField("survivorId", keep.Id.ToString()) };
        fields.AddRange(_picked.Select(a => new HiddenField("absorbedIds", a)));
        if (preview.Names.Count > 1)
        {
            fields.Add(new CheckList("namePick", "contract.merge_name", Form, [.. preview.Names.Select((n, i) => new CheckRow(n, null, i == 0, n))]) { Single = true });
            fields.Add(new FormControl("name", "contract.merge_name_other", Form, ControlKind.Text, 100));
        }
        else fields.Add(new FormControl("name", "contract.merge_name", Form, ControlKind.Text, 100, keep.Name));
        var categories = _choices.Categories.Select(x => new Choice(x.Id.ToString(), "", Text: x.Name)).ToList();
        if (preview.CategoryId is null) categories.Insert(0, new("", "contract.no_category"));
        fields.Add(new FormSelect("categoryId", "booking.category", Form, [.. categories], preview.CategoryId?.ToString() ?? "") { Search = true });
        var today = DateOnly.FromDateTime(time.GetLocalNow().DateTime);
        var sentence = new Piece((ref Html h) =>
        {
            var amount = PlanText.Money(h, PlanText.Num(preview.Amount), preview.Currency);
            h.Open(Tag.P);
            if (preview.OldAmount is { } old && preview.OldUntil is { } until && preview.NewFrom is { } from)
                h.T("contract.merge_course", ("until", ContractWords.Month(h, until, today)), ("old", PlanText.Money(h, PlanText.Num(old), preview.Currency)), ("from", ContractWords.Month(h, from, today)), ("new", amount), ("provider", preview.Provider));
            else h.T("contract.merge_from_now", ("new", amount), ("provider", preview.Provider));
            h.Text(" "); h.Plural("contract.merge_total", (int)preview.Total);
            h.Close(Tag.P);
        });
        Dialog(page, [sentence, new Form(Action, [.. fields]) { Id = "dialog-form" }], "/contracts/" + keep.Id.ToString("D"), "contract.merge_do", Ic.Check, 'm');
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
        return done.Ok ? PageResult.Redirect("/bookings/" + id + "/edit", "booking.contract_saved") : done.Error!.Code == "contract.mismatch" ? PageResult.Redirect("/bookings/" + id + "/contract", "err.contract.mismatch") : PageResult.Fail(done.Error!);
    }

    public override void Define(PageBody page)
    {
        const string id = "dialog-form";
        var b = _view.Booking;
        var start = b.ContractSource switch { "none" => "none", "manual" => b.ContractId?.ToString() ?? "auto", _ => "auto" };
        var options = new List<Choice> { new("auto", "booking.contract_auto_option"), new("none", "booking.contract_none") };
        options.AddRange(_choices.Contracts.Select(x => new Choice(x.Id.ToString(), "", Text: x.Name)));
        var back = "/bookings/" + b.Id + "/edit";
        page.Title("booking.contract_label").AddDialog(new DialogCard("booking.contract_label", back,
            [new Form("/bookings/" + b.Id + "/contract", new FormSelect("contract", "booking.contract_label", Form, [.. options], start) { Search = options.Count > 10 }) { Id = id }], [],
            [new LinkButton(back, "common.cancel", ButtonKind.Quiet) { IconName = Ic.X }, new Button("common.save", ButtonKind.Primary) { IconName = Ic.Check, FormId = id }], 's'));
    }
}
