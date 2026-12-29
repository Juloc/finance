using System.Globalization;
using Base.Core;
using Base.Service;
using Base.Ui;
using Finance.Loans;
using Finance.Planned;
using Finance.Services;

namespace Finance.Pages;

/// <summary>What a contract gives the form of a new loan: its name, currency, payment, rhythm and first day, and the contract itself ("Ist ein Kredit").</summary>
internal sealed record LoanPrefill(string Name, string Currency, string Payment, string Cycle, int Interval, DateOnly FirstPaymentOn, Guid ContractId, DateOnly Today);

/// <summary>The form of a loan and its translation to the request of the service. The plan is optional but whole: rate, payment, cycle and the day of the first payment come together or not at all (the service says which is missing).</summary>
internal static class LoanForm
{
    /// <summary>The form in the window, in the look of the budget window: what the loan is at the left, its payments on their own ground at the right, what few loans need folded under them.</summary>
    public static Form Window(string action, string id, FormState state, LoanRow? l, IReadOnlyList<ChoiceName> accounts, LoanPrefill? pre = null)
    {
        string Day(DateOnly? d) => d?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) ?? "";
        var currency = l?.Currency ?? pre?.Currency ?? "EUR";
        List<IComponent> what =
        [
            (l is null ? new FormControl("name", "loan.name", state, maxLength: 100, start: pre?.Name ?? "").Required().Autofocus() : new FormControl("name", "loan.name", state, maxLength: 100, start: l.Name).Required()),
            new FormSelect("kind", "loan.kind", state, [.. LoanStore.Kinds.Select(k => new Choice(k, "loan.kind." + k))], l?.Kind ?? "installment") { Dropdown = true },
        ];
        if (pre is not null) { what.Add(new HiddenField("contractId", pre.ContractId.ToString("D"))); what.Add(new HiddenField("interval", pre.Interval.ToString(CultureInfo.InvariantCulture))); }
        else if (l is not null) what.Add(new HiddenField("interval", l.Interval.ToString(CultureInfo.InvariantCulture)));
        if (l is not null) what.Add(new HiddenField("currency", currency));
        // what few loans need folds away; it opens by itself when a save refused something in it
        List<IComponent> more = [Picks.Account("accountId", "loan.account", state, accounts, l?.AccountId, "place.no_account")];
        if (l is null)
        {
            // the plan needs a start: what is owed on a day, or the original amount and the day the loan started (without one of the two it cannot run)
            what.Add(new AmountField("amount", "loan.debt", state, currency) { Currencies = AmountField.Offer(accounts.Select(a => a.Currency), currency) });
            what.Add(new FormControl("asOf", "loan.debt_on", state, ControlKind.Date, start: pre is null ? "" : Day(pre.Today)));
            what.Add(new Muted("loan.debt_either"));
            more.Add(new AmountField("originalAmount", "loan.original", state, currency));
            more.Add(new FormControl("startOn", "loan.start_on", state, ControlKind.Date, start: ""));
        }
        List<IComponent> payments =
        [
            new FormControl("interestRate", "loan.rate", state, ControlKind.Text, 8, l?.Rate ?? "").Hints("off", "decimal").Hint("loan.plan_hint"),
            new AmountField("payment", "loan.payment", state, currency, l?.Payment is { } p ? FormAmount.Show(PlanText.Num(p), currency) : pre is not null ? FormAmount.Show(PlanText.Num(pre.Payment), currency) : ""),
            new FormSelect("cycle", "loan.cycle", state, [new Choice("", "loan.no_plan"), .. LoanStore.Cycles.Select(k => new Choice(k, "loan.cycle." + k))], l?.Cycle ?? pre?.Cycle ?? "") { Dropdown = true },
            new FormControl("firstPaymentOn", "loan.first_payment", state, ControlKind.Date, start: Day(l?.FirstPaymentOn ?? pre?.FirstPaymentOn)),
        ];
        if (l is not null)
        {
            // the day the loan counts from: asked for while nobody knows it, shown when it is worked out, and always the person's to write over
            var unknown = l.BeganOn is null && l.AccountId is null;
            var start = new FormControl("startOn", unknown ? "loan.began_ask" : "loan.start_on", state, ControlKind.Date, start: Day(l.StartedOn));
            if (unknown) start = start.Hint("loan.began_why");
            else if (l.StartedOn is null && l.BeganOn is { } began) start = start.Hint("loan.began_computed." + l.BeganFrom, ("day", PlanText.Day(began)));
            (unknown ? what : more).Add(start);
            more.Add(new AmountField("originalAmount", "loan.original", state, currency, l.OriginalAmount is { } o ? FormAmount.Show(PlanText.Num(o), currency) : ""));
        }
        more.Add(new FormControl("endsOn", "loan.ends_on", state, ControlKind.Date, start: Day(l?.EndsOn)).Hint("loan.ends_hint"));
        more.Add(new FormWide(new FormControl("note", "loan.note", state, ControlKind.Text, 2000, l?.Note ?? "")));
        string[] folded = ["accountId", "originalAmount", "startOn", "endsOn", "note"];
        var body = new Piece((ref Html h) =>
        {
            h.Use("p/BudgetForm.css");
            h.Open(Tag.Div); h.Class("bf"u8);
            h.Open(Tag.Div); h.Class("bf-cols"u8);
            new El(Tag.Div, [.. what]).Class("bf-col").Write(ref h);
            new BudgetGround("loan.ground_rate", [.. payments]).Write(ref h);
            h.Close(Tag.Div);
            h.Close(Tag.Div);
        });
        return new Form(action, body, new FoldCard("form.more", new FormGrid([.. more])) { SubKey = "loan.more_sub", Open = folded.Any(f => state.Error(f) is not null) }) { Id = id };
    }

    public static LoanRequest Read(FormData f, bool first, out string? wrongField)
    {
        var currency = f.Get("currency").Trim().ToUpperInvariant();
        string? bad = null;
        decimal? Money(string name, string cur)
        {
            var read = FormAmount.Read(f.Get(name), cur, out var wrong);
            if (wrong) bad ??= name;
            return read;
        }
        var rate = PlainNumber.Rate(f.Get("interestRate"), out var wrongRate);
        if (wrongRate) bad ??= "interestRate";
        var cycle = f.Get("cycle");
        var debt = first ? Money("amount", currency) : null;
        var original = Money("originalAmount", currency);
        var start = PlanText.ReadDay(f.Get("startOn"));
        var request = new LoanRequest(f.Get("name"), f.Get("kind"), currency, Guid.TryParse(f.Get("accountId"), out var account) ? account : null, first && Guid.TryParse(f.Get("contractId"), out var contract) ? contract : null,
            null, rate, Money("payment", currency), cycle.Length == 0 ? null : cycle, int.TryParse(f.Get("interval"), out var interval) ? interval : 1,
            PlanText.ReadDay(f.Get("firstPaymentOn")), PlanText.ReadDay(f.Get("endsOn")), null, true, f.Get("note"),
            debt, debt is null ? null : PlanText.ReadDay(f.Get("asOf")), original, start);
        wrongField = bad;
        return request;
    }
}

/// <summary>
/// A new loan: what is owed on a day (or the original amount and the day it started), and the plan when there is one. Made from a contract (<c>?contract=</c>, "Ist ein Kredit") the form comes prefilled with the contract's name, currency,
/// payment, rhythm and first day, and the loan is linked to the contract, whose payments stay the loan's payments (the forecast reads them there, once).
/// </summary>
[Page("/wealth/loans/new", FinanzenHost.Perm.Write)]
[Budget(Trips = 8)]    // the reads of an asset or a loan are stopgap wrappers over stores with their own connections
public sealed class LoanNewPage(ReadLoanAccounts accounts, CreateLoan create, ReadContract contract, ReadContractLoan contractLoan, TimeProvider time) : Page
{
    private IReadOnlyList<ChoiceName> _accounts = [];
    private LoanPrefill? _pre;

    public override async ValueTask Load(PageContext c)
    {
        var r = await c.Run(accounts, new None());
        if (!r.Ok) { c.Fail(r.Error!); return; }
        _accounts = r.Value;
        if (c.QueryGuid("contract") is not { } id) return;
        var d = await c.Run(contract, new ById(id));
        if (!d.Ok) { c.Fail(d.Error!); return; }
        var row = d.Value.Contract;
        if (row.Direction != "expense") { c.Fail(Error.Invalid("loan.contract_income", "Only a payment out can be a loan.")); return; }
        var existing = await c.Run(contractLoan, new ById(id));
        if (existing.Ok && existing.Value.Loan is not null) { c.Fail(Error.Conflict("loan.contract_used", "That contract is the payment of another loan.")); return; }
        _pre = new(row.Name, row.Currency, row.Amount, row.Cycle, row.Interval, row.AnchorOn, id, DateOnly.FromDateTime(time.GetLocalNow().DateTime));
    }

    public override async ValueTask<PageResult> Post(PageContext c, FormData form)
    {
        var request = LoanForm.Read(form, true, out var wrongField);
        if (wrongField is { } refused) return PageResult.From(FormAmount.Refused(refused));
        var made = await c.Run(create, request);
        if (made.Ok) return PageResult.Redirect("/wealth/loans/" + made.Value, "loan.added");
        return PageResult.From(made.Error!);
    }

    public override void Define(PageBody page)
    {
        const string id = "dialog-form";
        page.Title("loan.new").AddDialog(new DialogCard("loan.new", "/wealth", [LoanForm.Window("/wealth/loans/new", id, Form, null, _accounts, _pre)], [],
            [new LinkButton("/wealth", "common.cancel", ButtonKind.Quiet) { IconName = Ic.X }, new Button("common.save", ButtonKind.Primary) { IconName = Ic.Check, FormId = id }], 'l'));
    }
}

/// <summary>
/// One loan, to read (PAGES.md): the head (what is open, when it is over, how much is paid off, the payment), interest and repayment per year with what it costs, "Mehr zahlen" (computed, and planned as a payment with one press), the plan by years
/// with its months, the switch "Zählt zum Vermögen", and what was entered, folded. "Bearbeiten" opens the form as a window (<see cref="LoanEditPage"/>).
/// </summary>
[Page("/wealth/loans/{id:guid}", FinanzenHost.Perm.Read)]
[Budget(Trips = 8)]    // the reads of an asset or a loan are stopgap wrappers over stores with their own connections
public sealed class LoanPage(ReadLoan read, ReadLoanAccounts accounts, SetThingCounts counts, PlanPayment plan, TimeProvider time, Finance.Banks.BankPictures pictures) : Page
{
    private LoanView _view = null!;

    public override async ValueTask Load(PageContext c)
    {
        var today = DateOnly.FromDateTime(time.GetLocalNow().DateTime);
        var r = await c.Run(read, new ById(c.RouteGuid("id") ?? Guid.Empty));
        var a = await c.Run(accounts, new None());
        if (!r.Ok || !a.Ok) { c.Fail((r.Error ?? a.Error)!); return; }
        var l = r.Value;
        LoanOverview? overview = null;
        if (l.Figures is { Count: > 0 } figures)
        {
            var terms = l.Rate is { } rate && l.Payment is { } payment && l.Cycle is { } cycle && l.FirstPaymentOn is { } first ? new LoanPlan(PlanText.Num(rate), PlanText.Num(payment), cycle, l.Interval, first) : null;
            var start = l.AccountId is null ? new LoanStart(l.BeganOn, l.OriginalAmount is { } original ? PlanText.Num(original) : null) : null;
            overview = new LoanOverview(figures.Select(f => new LoanFigure(f.AsOf, PlanText.Num(f.Amount))), terms, PlanText.Num(l.Fees), today, Money.Digits(l.Currency), start);
        }
        ExtraEffect? effect = null;
        var (extraText, extraOn, wrong) = (c.Query("extra") ?? "", c.Query("on") ?? "", false);
        var (look, every) = (Looks.Of(c), c.Query("how") == "every");
        if (extraText.Length > 0 && overview is not null)
        {
            var amount = FormAmount.Read(extraText, l.Currency, out var unread);
            var day = extraOn.Length == 0 ? today : PlanText.ReadDay(extraOn);
            if (unread || amount is not > 0 || day is null || day < today) wrong = true;
            else effect = overview.WithExtra(amount.Value, day.Value, every);
            if (!wrong && effect is null) wrong = true;
        }
        _view = new LoanView(l, a.Value, overview, today, c.Allows(FinanzenHost.Perm.Write))
        {
            Pictures = pictures, ExtraText = extraText, ExtraOn = extraOn, ExtraWrong = wrong, Effect = effect, Year = int.TryParse(c.Query("year"), out var year) ? year : null, Look = look, Every = every && look == "c",
        };
    }

    /// <summary>Two keys of the page: the switch "Zählt zum Vermögen" (saves at once) and "Als Zahlung einplanen" under "Mehr zahlen".</summary>
    public override async ValueTask<PageResult> Post(PageContext c, FormData form)
    {
        var id = c.RouteGuid("id") ?? Guid.Empty;
        var here = Looks.With("/wealth/loans/" + id, Looks.Of(c));
        if (form.Get("do") != "plan")
        {
            var done = await c.Run(counts, new ThingCount(SetThingCounts.Loan, id, form.Get("active") == "1"));
            return done.Ok ? PageResult.Redirect(here, "common.saved") : PageResult.Fail(done.Error!);
        }
        var loan = await c.Run(read, new ById(id));
        if (!loan.Ok) return PageResult.Fail(loan.Error!);
        var amount = FormAmount.Read(form.Get("amount"), loan.Value.Currency, out var wrong);
        var made = await c.Run(plan, new PlannedRequest("expense", form.Get("name"), amount, loan.Value.Currency, false, PlanText.ReadDay(form.Get("day"))));
        if (!made.Ok) return PageResult.From(wrong ? FormAmount.Wrong(made.Error!, "amount") : made.Error!);
        return PageResult.Redirect(here, "planned.added", action: new HintAction(PlannedWords.Href(made.Value), "planned.show"));
    }

    public override void Define(PageBody page)
    {
        var l = _view.Loan;
        var here = _view.Here;
        page.TitleOf(l.Name).Back("/wealth").HeadUnseen();
        if (_view.Look is { } look) page.Add(new LookBar(here, look));
        if (_view.Write && l.BeganOn is null && l.AccountId is null && l.Figures is { Count: > 0 }) page.Add(new Notice("", new T("loan.began_note")));
        if (l.Payment is not null && _view.Overview is { PlanRuns: false }) page.Add(new Notice("warn", new T("loan.plan_not_running")));
        page.Add(_view.Look switch { "b" => LoanLooks.Way(_view, Form), "c" => LoanLooks.WhatIf(_view, Form), _ => LoanParts.Screen(_view, Form) });
        List<IComponent> actions = [];
        if (_view.Write) actions.AddRange([new LinkButton(_view.Kept(here + "/edit"), "common.edit", ButtonKind.Primary) { IconName = Ic.Edit, Dialog = true }, new LinkButton(_view.Kept(here + "/figure"), "loan.new_figure_short", ButtonKind.Quiet) { IconName = Ic.Plus, Dialog = true }]);
        if (_view.Write && l.Payment is not null && l.ContractId is null) actions.Add(new LinkButton(_view.Kept(here + "/contract"), "loan.make_contract", ButtonKind.Quiet) { IconName = Ic.Right, InMenu = true, Dialog = true });
        if (_view.Write) actions.Add(new LinkButton(_view.Kept(here + "/delete"), "common.delete", ButtonKind.QuietDanger) { IconName = Ic.Trash, Dialog = true });
        if (actions.Count > 0) page.Add(new ActionBar(null, null, [.. actions]) { Pill = true });
    }
}

/// <summary>The form of one loan as a window (<c>/wealth/loans/{id}/edit</c>); <c>/wealth/loans/{id}</c> is what is read and "Bearbeiten" leads here.</summary>
[Page("/wealth/loans/{id:guid}/edit", FinanzenHost.Perm.Write)]
[Budget(Trips = 8)]    // the reads of an asset or a loan are stopgap wrappers over stores with their own connections
public sealed class LoanEditPage(ReadLoan read, ReadLoanAccounts accounts, UpdateLoan update) : Page
{
    private LoanRow _loan = null!;
    private IReadOnlyList<ChoiceName> _accounts = [];
    private string? _look;

    public override async ValueTask Load(PageContext c)
    {
        _look = Looks.Of(c);
        var r = await c.Run(read, new ById(c.RouteGuid("id") ?? Guid.Empty));
        var a = await c.Run(accounts, new None());
        if (!r.Ok || !a.Ok) { c.Fail((r.Error ?? a.Error)!); return; }
        (_loan, _accounts) = (r.Value, a.Value);
    }

    public override async ValueTask<PageResult> Post(PageContext c, FormData form)
    {
        var id = c.RouteGuid("id") ?? Guid.Empty;
        var change = LoanForm.Read(form, false, out var wrongField);
        if (wrongField is { } refused) return PageResult.From(FormAmount.Refused(refused));
        var done = await c.Run(update, new LoanChange(id, change));
        if (done.Ok) return PageResult.Redirect(Looks.With("/wealth/loans/" + id, Looks.Of(c)), "loan.saved");
        return PageResult.From(done.Error!);
    }

    public override void Define(PageBody page)
    {
        const string id = "dialog-form";
        var back = Looks.With("/wealth/loans/" + _loan.Id, _look);
        page.Title("loan.edit").AddDialog(new DialogCard("loan.edit", back, [LoanForm.Window(Looks.With("/wealth/loans/" + _loan.Id + "/edit", _look), id, Form, _loan, _accounts)], [],
            [new LinkButton(back, "common.cancel", ButtonKind.Quiet) { IconName = Ic.X }, new Button("common.save", ButtonKind.Primary) { IconName = Ic.Check, FormId = id }], 'l'));
    }
}

/// <summary>A new remaining debt after a special repayment or a change of the rate: the plan rolls on from here.</summary>
[Page("/wealth/loans/{id:guid}/figure", FinanzenHost.Perm.Write)]
[Budget(Trips = 8)]    // the reads of an asset or a loan are stopgap wrappers over stores with their own connections
public sealed class LoanFigurePage(ReadLoan read, AddLoanFigure add) : Page
{
    private LoanRow _loan = null!;
    private string? _look;

    public override async ValueTask Load(PageContext c)
    {
        _look = Looks.Of(c);
        var r = await c.Run(read, new ById(c.RouteGuid("id") ?? Guid.Empty));
        if (!r.Ok) { c.Fail(r.Error!); return; }
        _loan = r.Value;
    }

    public override async ValueTask<PageResult> Post(PageContext c, FormData form)
    {
        var id = c.RouteGuid("id") ?? Guid.Empty;
        var current = await c.Run(read, new ById(id));
        if (!current.Ok) return PageResult.Fail(current.Error!);
        var amount = FormAmount.Read(form.Get("amount"), current.Value.Currency, out var wrong);
        var done = await c.Run(add, new FigureChange(id, new(amount, PlanText.ReadDay(form.Get("asOf")), form.Get("note"))));
        if (done.Ok) return PageResult.Redirect(Looks.With("/wealth/loans/" + id, Looks.Of(c)), "loan.figure_saved");
        return PageResult.From(wrong ? FormAmount.Wrong(done.Error!, "amount") : done.Error!);
    }

    public override void Define(PageBody page)
    {
        const string id = "dialog-form";
        var back = Looks.With("/wealth/loans/" + _loan.Id, _look);
        page.Title("loan.new_figure").AddDialog(new DialogCard("loan.new_figure", back, [new Form(Looks.With("/wealth/loans/" + _loan.Id + "/figure", _look), new FormGrid(new Muted("loan.figure_hint"),
                new AmountField("amount", "loan.debt", Form, _loan.Currency) { Required = true, Autofocus = true },
                new FormControl("asOf", "loan.debt_on", Form, ControlKind.Date, start: "").Required(),
                new FormWide(new FormControl("note", "loan.figure_note", Form, ControlKind.Text, 500, "")))) { Id = id }], [],
            [new LinkButton(back, "common.cancel", ButtonKind.Quiet) { IconName = Ic.X }, new Button("common.save", ButtonKind.Primary) { IconName = Ic.Check, FormId = id }], 'l'));
    }
}

/// <summary>The old address of the repayment plan: the plan is a part of the loan's page.</summary>
[Page("/wealth/loans/{id:guid}/schedule", FinanzenHost.Perm.Read)]
public sealed class LoanSchedulePage : Page
{
    public override ValueTask Load(PageContext c)
    {
        c.Redirect("/wealth/loans/" + (c.RouteGuid("id") ?? Guid.Empty) + "#" + LoanParts.PlanId);
        return ValueTask.CompletedTask;
    }

    public override void Define(PageBody page) { }
}

/// <summary>Make a contract out of the payment of a loan, so it appears in the plan (asks first: it adds something).</summary>
[Page("/wealth/loans/{id:guid}/contract", FinanzenHost.Perm.Write)]
[Budget(Trips = 8)]    // the reads of an asset or a loan are stopgap wrappers over stores with their own connections
public sealed class LoanContractPage(ReadLoan read, MakeLoanContract make) : Page
{
    private LoanRow _loan = null!;
    private string? _look;

    public override async ValueTask Load(PageContext c)
    {
        _look = Looks.Of(c);
        var r = await c.Run(read, new ById(c.RouteGuid("id") ?? Guid.Empty));
        if (!r.Ok) { c.Fail(r.Error!); return; }
        _loan = r.Value;
    }

    public override async ValueTask<PageResult> Post(PageContext c, FormData form)
    {
        var made = await c.Run(make, new ById(c.RouteGuid("id") ?? Guid.Empty));
        return made.Ok ? PageResult.Redirect("/contracts/" + made.Value, "loan.contract_made") : PageResult.Fail(made.Error!);
    }

    public override void Define(PageBody page) =>
        page.Title("loan.make_contract").AddDialog(new Confirm("loan.make_contract", "loan.make_contract_text", "name", _loan.Name, "loan.make_contract_do", Looks.With($"/wealth/loans/{_loan.Id}/contract", _look), Looks.With($"/wealth/loans/{_loan.Id}", _look), danger: false));
}

/// <summary>Delete a loan with its remaining debts (asks first).</summary>
[Page("/wealth/loans/{id:guid}/delete", FinanzenHost.Perm.Write)]
[Budget(Trips = 8)]    // the reads of an asset or a loan are stopgap wrappers over stores with their own connections
public sealed class LoanDeletePage(ReadLoan read, DeleteLoan delete) : Page
{
    private LoanRow _loan = null!;
    private string? _look;

    public override async ValueTask Load(PageContext c)
    {
        _look = Looks.Of(c);
        var r = await c.Run(read, new ById(c.RouteGuid("id") ?? Guid.Empty));
        if (!r.Ok) { c.Fail(r.Error!); return; }
        _loan = r.Value;
    }

    public override async ValueTask<PageResult> Post(PageContext c, FormData form)
    {
        var done = await c.Run(delete, new ById(c.RouteGuid("id") ?? Guid.Empty));
        return done.Ok ? PageResult.Redirect("/wealth", "loan.deleted") : PageResult.Fail(done.Error!);
    }

    public override void Define(PageBody page) =>
        page.Title("loan.delete_title").AddDialog(new Confirm("loan.delete_title", "loan.delete_text", "name", _loan.Name, "common.delete", Looks.With($"/wealth/loans/{_loan.Id}/delete", _look), Looks.With($"/wealth/loans/{_loan.Id}", _look)) { IconName = Ic.Trash });
}
