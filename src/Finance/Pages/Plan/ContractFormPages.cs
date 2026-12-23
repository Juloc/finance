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
        // the few fields a contract needs stand open; the rest is folded, and open when one of them was wrong
        string[] folded = ["direction", "matchText", "currency", "interval", "endsOn", "countsAsFixedCost", "minTermEndsOn", "noticeValue", "noticeUnit", "autoRenews", "cancelState", "cancelSentOn", "cancelConfirmedOn", "customerNumber", "contact", "note"];
        List<IComponent> more =
        [
            new FormControl("matchText", "contract.match_text", state, maxLength: 100, start: c?.MatchText ?? "").Hint("contract.match_text_hint"),
            new FormSelect("direction", "contract.direction", state, [new Choice("expense", "contract.expense"), new Choice("income", "contract.income")], c?.Direction ?? "expense"),
            new FormControl("currency", "contract.currency", state, maxLength: 3, start: currency).Required().Raw("characters"),
            new FormControl("interval", "contract.every", state, ControlKind.Number, 2, (c?.Interval ?? 1).ToString(CultureInfo.InvariantCulture)).Range("1", "52"),
            new FormControl("endsOn", "contract.ends_on", state, ControlKind.Date, start: Day(c?.EndsOn)),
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
        List<IComponent> fields =
        [
            (c is null ? new FormControl("name", "contract.name", state, maxLength: 100, start: c?.Name ?? "").Required().Autofocus() : new FormControl("name", "contract.name", state, maxLength: 100, start: c?.Name ?? "").Required()),
            new FieldPair(new FormControl("amount", "contract.amount", state, ControlKind.Text, 30, c is null ? "" : FormAmount.Show(PlanText.Num(c.Amount), currency)).Required().Hints("off", "decimal"), new FormSelect("cycle", "contract.cycle", state, [.. Cycles.Select(x => new Choice(x, "cycle.unit." + x))], c?.Cycle ?? "monthly")),
            new FieldPair(new FormControl("anchorOn", "contract.anchor", state, ControlKind.Date, start: Day(c?.AnchorOn ?? today)).Required().Hint("contract.anchor_hint"), new FormSelect("accountId", "contract.account", state, [.. accounts], c?.AccountId?.ToString() ?? "") { Search = accounts.Count > 10 }),
            new FormSelect("categoryId", "contract.category", state, [.. categories], c?.CategoryId?.ToString() ?? "") { Search = true },
            new FoldCard("form.more", [.. more]) { SubKey = "contract.more_sub", Open = folded.Any(f => state.Error(f) is not null) },
        ];
        return [.. fields];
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
        Guid? Id(string name) => Guid.TryParse(f.Get(name), out var g) ? g : null;
        return new ContractRequest(f.Get("direction"), f.Get("name"), amount, currency, f.Get("cycle"), interval, PlanText.ReadDay(f.Get("anchorOn")),
            PlanText.ReadDay(f.Get("endsOn")), Id("accountId"), Id("categoryId"), isActive, On("countsAsFixedCost"), PlanText.ReadDay(f.Get("minTermEndsOn")), notice, notice is null ? null : f.Get("noticeUnit"), On("autoRenews"),
            f.Get("cancelState"), PlanText.ReadDay(f.Get("cancelSentOn")), PlanText.ReadDay(f.Get("cancelConfirmedOn")), f.Get("customerNumber"), f.Get("contact"), f.Get("note"), f.Get("matchText"));
    }

    /// <summary>The answer for a field whose text is no number: that field is marked, nothing is saved.</summary>
    public static Error NotValid(string field) => FormAmount.Wrong(Error.Invalid("invalid", "Some fields are not valid."), field);

    /// <summary>The request that says what a contract is now, to change one thing of it (end it, take it up again) without the person's form.</summary>
    public static ContractRequest Of(ContractRow c, bool isActive) => new(c.Direction, c.Name, PlanText.Num(c.Amount), c.Currency, c.Cycle, c.Interval, c.AnchorOn, c.EndsOn, c.AccountId, c.CategoryId, isActive,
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
        page.Title("contract.new").AddDialog(new DialogCard("contract.new", "/contracts", [new Form("/contracts/new", ContractForm.Fields(Form, null, _choices, today)) { Id = id }], [],
            [new LinkButton("/contracts", "common.cancel", ButtonKind.Quiet) { IconName = Ic.X }, new Button("common.save", ButtonKind.Primary) { IconName = Ic.Check, FormId = id }], 'l'));
    }
}

/// <summary>
/// One contract (<c>/contracts/{id}</c>), to read: the head (what it costs, the next payment, by when to cancel), what needs a look, the price and the payments, and its facts. "Bearbeiten" opens the form as a dialog
/// (<see cref="ContractEditPage"/>); the other actions of the contract stand in the action bar.
/// </summary>
[Page("/contracts/{id:guid}", FinanzenHost.Perm.Read)]
[Budget(Trips = 4)]    // one more than before: the loan the contract pays ("Kredit: Restschuld ...") is read by the loan store on its own connection (a stopgap like the loan pages)
public sealed class ContractPage(ReadContract read, ReadBookingChoices choices, UpdateContract update, ResolvePriceChange resolve, UndoContractChange undo, ReadContractLoan contractLoan) : Page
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
            case "undo" when Guid.TryParse(form.Get("change"), out var undoId):
            {
                var done = await c.Run(undo, new ById(undoId));
                return done.Ok ? PageResult.Redirect(here, "contract.change_undone") : PageResult.From(done.Error!);
            }
            case "price_confirm" or "price_ignore" when Guid.TryParse(form.Get("change"), out var change):
            {
                var done = await c.Run(resolve, new PriceChangeAnswer(change, form.Get("do") == "price_confirm"));
                return done.Ok ? PageResult.Redirect(here, form.Get("do") == "price_confirm" ? "contract.price_confirmed" : "contract.price_ignored") : PageResult.Fail(done.Error!);
            }
            default:
                return PageResult.Fail(Error.Invalid("invalid", "The request is not valid."));
        }
    }

    public override void Define(PageBody page)
    {
        var row = _detail.Contract;
        var here = "/contracts/" + row.Id;
        List<IComponent> first = [];
        if (row.MissingSince is not null) first.Add(new Notice("warn", new T("contract.missing")));
        if (_detail.PriceChange is { } change)
        {
            first.Add(new Notice("", new Piece((ref Html w) => new Say("contract.price_change", ("from", PlanText.Money(w, PlanText.Num(change.OldAmount), change.Currency)), ("to", PlanText.Money(w, PlanText.Num(change.NewAmount), change.Currency)), ("change", PlanText.PriceChange(w, change.Percent))).Write(ref w))));
            if (_write)
                first.Add(new Row(new PostButton(here, "contract.price_yes") { Kind = ButtonKind.Tonal, Fields = [("do", "price_confirm"), ("change", change.Id.ToString())] },
                    new PostButton(here, "contract.price_no") { Fields = [("do", "price_ignore"), ("change", change.Id.ToString())] }));
        }
        if (row.CancelBy is { } by) first.Add(new Card("contract.term", new Say("contract.cancel_by_line", ("day", PlanText.Day(by)))));
        // the loan this contract pays: "Kredit: Restschuld X, abbezahlt am D", a link to it; a payment out that is no loan yet offers "Ist ein Kredit"
        if (_loan is { } loan)
            first.Add(new Notice("", new Piece((ref Html w) =>
            {
                var cur = loan.Currency;
                var text = loan.Debt is { } debt
                    ? loan.PayoffOn is { } end ? new Say("contract.loan_line_end", ("amount", PlanText.Money(w, PlanText.Num(debt.Amount), cur)), ("day", PlanText.Day(end))) : new Say("contract.loan_line", ("amount", PlanText.Money(w, PlanText.Num(debt.Amount), cur)))
                    : new Say("contract.loan_line_none");
                new Link("/wealth/loans/" + loan.Id.ToString("D"), text).Write(ref w);
            })));
        else if (_write && row.Direction == "expense") first.Add(new Card(null, new LinkRow("contract.is_loan", null, "/wealth/loans/new?contract=" + row.Id.ToString("D"), "contract.is_loan_hint")));
        if (_detail.History.Count > 0 || _detail.Changes.Count > 0) first.Add(new History(_detail.History, _detail.Changes, _write, row.Id));
        page.TitleOf(row.Name).Back("/contracts").HeadUnseen();
        page.Add(new Head(row, _choices));
        page.Add(new PanelRow(
            (1, new Stacked([.. first])),
            (1, new Payments(_detail.Payments, row.Id)),
            (1, new Facts(row, _choices))));
        if (!_write) return;
        List<IComponent> actions = [new LinkButton(here + "/edit", "common.edit", ButtonKind.Primary) { IconName = Ic.Edit, Dialog = true },
            new LinkButton(here + "/change", "contract.change_from", ButtonKind.Outline) { IconName = Ic.Calendar, Dialog = true },
            new Button(row.IsActive ? "contract.end" : "contract.reactivate", ButtonKind.Outline) { IconName = Ic.Pause, Name = "do", Value = row.IsActive ? "end" : "reactivate", FormId = "contract-state", NoValidate = true }];
        if (_detail.MergeWith.Count > 0) actions.Add(new LinkButton("/contracts/merge?survivor=" + row.Id, "contract.merge", ButtonKind.Outline) { IconName = Ic.List, InMenu = true });
        actions.Add(new LinkButton(here + "/delete", "common.delete", ButtonKind.QuietDanger) { IconName = Ic.Trash, Dialog = true });
        page.Add(new Form(here) { Id = "contract-state", Layout = "" });
        page.Add(new ActionBar(null, null, [.. actions]) { Pill = true });
    }

    /// <summary>Parts one under the other with the page's spaces.</summary>
    private sealed class Stacked(params IComponent[] items) : IComponent
    {
        public void Write(ref Html h)
        {
            h.Open(Tag.Div); h.Class("stack"u8);
            foreach (var i in items) i.Write(ref h);
            h.Close(Tag.Div);
        }
    }

    /// <summary>The head: the mark, the name, the category, rhythm and account, and the three figures.</summary>
    private sealed class Head(ContractRow row, BookingChoices choices) : IComponent
    {
        public void Write(ref Html h)
        {
            var category = choices.Categories.FirstOrDefault(x => x.Id == row.CategoryId)?.Name;
            var account = choices.Accounts.FirstOrDefault(x => x.Id == row.AccountId)?.Name;
            var boxes = new List<NumberBox> { new("clock", PlanText.Money(h, PlanText.Signed(row.Direction, row.Amount), row.Currency), "contract.amount") { Sub = h.Plain("contract.per_year") + ": " + PlanText.Money(h, PlanText.Num(row.PerYear), row.Currency) } };
            if (row.NextDay is { } next) boxes.Add(new NumberBox("clock", PlanText.Day(next), "contract.next_payment"));
            if (row.CancelBy is { } by) boxes.Add(new NumberBox("clock", PlanText.Day(by), "contract.cancel_until"));
            new Card(null,
                new RowList(new ListRow(new Piece((ref Html w) => PlanText.Mark(ref w, row.Name, row.Id, "clock")), new Text(row.Name), new Piece((ref Html w) =>
                {
                    var first = true;
                    if (category is not null) { PlanText.Dot(ref w, ref first); w.Text(category); }
                    PlanText.Dot(ref w, ref first); PlanText.Cycle(ref w, row.Cycle, row.Interval);
                    if (account is not null) { PlanText.Dot(ref w, ref first); w.Text(account); }
                    if (row.Ended) { PlanText.Dot(ref w, ref first); w.T("contract.ended"); }
                }))),
                new NumberStrip("contract.numbers", [.. boxes])).Write(ref h);
        }
    }

    /// <summary>What was entered about the contract, to read.</summary>
    private sealed class Facts(ContractRow row, BookingChoices choices) : IComponent
    {
        public void Write(ref Html h)
        {
            List<ValueLine> lines = [];
            void Add(string key, IComponent value) => lines.Add(new ValueLine(new T(key), value));
            void Words(string key, string? value) { if (!string.IsNullOrEmpty(value)) Add(key, new Text(value)); }
            Words("contract.anchor", PlanText.Day(row.AnchorOn));
            if (row.EndsOn is { } ends) Words("contract.ends_on", PlanText.Day(ends));
            if (row.MinTermEndsOn is { } term) Words("contract.min_term", PlanText.Day(term));
            if (row.NoticeValue is { } n) Words("contract.notice", n.ToString(CultureInfo.InvariantCulture) + " " + h.Plain("contract.unit." + (row.NoticeUnit ?? "months")));
            if (row.AutoRenews) Add("contract.auto_renews", new T("contract.yes"));
            Add("contract.cancel_state", new T("contract.state." + row.CancelState));
            Words("contract.account", choices.Accounts.FirstOrDefault(x => x.Id == row.AccountId)?.Name);
            Words("contract.customer", row.CustomerNumber);
            Words("contract.contact", row.Contact);
            Words("contract.match_text", row.MatchText);
            Add("contract.fixed", new T(row.CountsAsFixedCost ? "contract.yes" : "contract.no_word"));
            Words("contract.note", row.Note);
            new Card("contract.details", new ValuesBox([.. lines])).Write(ref h);
        }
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

    /// <summary>
    /// The contract's changes: what "Gehört zu" and "Geändert ab" did (the newest one that is not undone has "Rückgängig"), then the changes of price that were confirmed otherwise (the day, the old and the new amount).
    /// </summary>
    private sealed class History(IReadOnlyList<PriceChangeRow> items, IReadOnlyList<ContractChangeRow> changes, bool write, Guid contract) : IComponent
    {
        public void Write(ref Html h)
        {
            new Card("contract.history", new Piece((ref Html cw) =>
            {
            if (changes.Count > 0)
                new RowList(changes.Select(c => new ListRow(null,
                    new Piece((ref Html w) =>
                    {
                        w.Text(PlanText.Day(c.Day)); w.Text(" · ");
                        if (c.Kind == "attach") { if (c.AliasKey is { Length: > 0 } key) w.T("contract.change_attach", ("key", CounterpartyName.Display(key)), ("n", c.Payments.ToString(CultureInfo.InvariantCulture))); else w.T("contract.change_attach_same", "n", c.Payments.ToString(CultureInfo.InvariantCulture)); }
                        else w.T("contract.change_change", "day", PlanText.Day(c.Day));
                    }),
                    c.Undone ? new T("contract.undone") : null,
                    new Piece((ref Html w) =>
                    {
                        w.Text(PlanText.Money(w, PlanText.Num(c.OldAmount), c.Currency)); w.Text(" → "); w.Text(PlanText.Money(w, PlanText.Num(c.NewAmount), c.Currency));
                        if (write && c.CanUndo) PostButton.Write(ref w, "/contracts/" + contract.ToString("D"), "contract.undo", ButtonKind.Quiet, null, false, [("do", "undo"), ("change", c.Id.ToString("D"))]);
                    })) { })).Write(ref cw);
            if (items.Count > 0)
                new RowList(items.Select(p => new ListRow(null, new Piece((ref Html w) => w.Text(PlanText.Day(p.DetectedOn))), null,
                    new Piece((ref Html w) => w.T("contract.price_change", ("from", PlanText.Money(w, PlanText.Num(p.OldAmount), p.Currency)), ("to", PlanText.Money(w, PlanText.Num(p.NewAmount), p.Currency)), ("change", PlanText.PriceChange(w, p.Percent))))))).Write(ref cw);
            })).Write(ref h);
        }
    }

    /// <summary>The last payments of the contract (the linked bookings), each a link to its booking, with a small line of their amounts above.</summary>
    private sealed class Payments(IReadOnlyList<ContractPayment> items, Guid contract) : IComponent
    {
        public void Write(ref Html h)
        {
            new Card("contract.payments", new Piece((ref Html cw) =>
            {
            if (items.Count == 0) { new Muted("contract.no_payments").Write(ref cw); return; }
            // the overview of every payment of the contract (this list shows the last ones only)
            new LinkButton("/overview?contractId=" + contract.ToString("D"), "contract.all_payments", ButtonKind.Quiet) { IconName = Ic.Right }.Write(ref cw);
            if (items.Count > 1) new Spark([.. items.Reverse().Select(p => (double)Math.Abs(p.Amount))]) { LabelKey = "contract.spark_label" }.Write(ref cw);
            new RowList(items.Select(p => new ListRow(null,
                new Piece((ref Html w) => { if (p.Day is { } d) w.Text(PlanText.Day(d)); else w.T("bookings.no_day"); }),
                p.Status == "pending" ? new T("booking.pending") : null,
                new Piece((ref Html w) => MoneyText.Write(ref w, p.Amount, p.Currency, plusSign: true))) { Href = "/bookings/" + p.Id.ToString("D") })).Write(ref cw);
            })).Write(ref h);
        }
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
        page.Title("plan.contracts").AddDialog(new DialogCard("plan.contracts", back, [new Form(back + "/edit", ContractForm.Fields(Form, _row, _choices, today)) { Id = id }], [],
            [new LinkButton(back, "common.cancel", ButtonKind.Quiet) { IconName = Ic.X }, new Button("common.save", ButtonKind.Primary) { IconName = Ic.Check, FormId = id }], 'l'));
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
                new Form("/contracts/merge", [.. fields]) { Id = id }], [], [new LinkButton("/contracts/merge", "common.cancel", ButtonKind.Quiet) { IconName = Ic.X }, new Button("contract.merge_do", ButtonKind.Primary) { IconName = Ic.Check, FormId = id }], 's'));
            return;
        }
        var names = _view.Items.Select(x => new Choice(x.Id.ToString(), "", Text: x.Name + " · " + MoneyText.Sign(x.Currency))).ToArray();
        var rows = _view.Items.Select(x => new CheckRow(x.Id.ToString(), null, _absorbed.Contains(x.Id), x.Name + " · " + MoneyText.Sign(x.Currency))).ToArray();
        page.Title("contract.merge").AddDialog(new DialogCard("contract.merge", "/contracts",
            [new Notice("", new T("contract.merge_text")), new Form("/contracts/merge", new HiddenField("do", "preview"), new FormSelect("survivorId", "contract.keep", Form, names, _survivor.ToString()) { Search = names.Length > 10 }, new CheckList("absorbedIds", "contract.absorb", Form, rows)) { Id = id }], [],
            [new LinkButton("/contracts", "common.cancel", ButtonKind.Quiet) { IconName = Ic.X }, new Button("contract.merge_preview", ButtonKind.Primary) { IconName = Ic.Right, FormId = id }], 'm'));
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
