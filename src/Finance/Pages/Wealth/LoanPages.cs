using System.Globalization;
using Base.Core;
using Base.Service;
using Base.Ui;
using Finance.Loans;
using Finance.Services;

namespace Finance.Pages;

/// <summary>What a contract gives the form of a new loan: its name, currency, payment, rhythm and first day, and the contract itself ("Ist ein Kredit").</summary>
internal sealed record LoanPrefill(string Name, string Currency, string Payment, string Cycle, int Interval, DateOnly FirstPaymentOn, Guid ContractId, DateOnly Today);

/// <summary>The form of a loan and its translation to the request of the service. The plan is optional but whole: rate, payment, cycle and the day of the first payment come together or not at all (the service says which is missing).</summary>
internal static class LoanForm
{
    public static IComponent[] Fields(FormState state, LoanRow? l, IReadOnlyList<ChoiceName> accounts, LoanPrefill? pre = null)
    {
        string Day(DateOnly? d) => d?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) ?? "";
        var currency = l?.Currency ?? pre?.Currency ?? "EUR";
        List<IComponent> fields =
        [
            (l is null ? new FormControl("name", "loan.name", state, maxLength: 100, start: pre?.Name ?? "").Required().Autofocus() : new FormControl("name", "loan.name", state, maxLength: 100, start: l.Name).Required()),
            new FormSelect("kind", "loan.kind", state, [.. LoanStore.Kinds.Select(k => new Choice(k, "loan.kind." + k))], l?.Kind ?? "installment") { Dropdown = true },
        ];
        if (pre is not null) { fields.Add(new HiddenField("contractId", pre.ContractId.ToString("D"))); fields.Add(new HiddenField("interval", pre.Interval.ToString(CultureInfo.InvariantCulture))); }
        else if (l is not null) fields.Add(new HiddenField("interval", l.Interval.ToString(CultureInfo.InvariantCulture)));
        if (l is not null) fields.Add(new HiddenField("currency", currency));
        // what few loans need folds away; it opens by itself when a save refused something in it
        List<IComponent> more = [Picks.Account("accountId", "loan.account", state, accounts, l?.AccountId, "place.no_account")];
        if (l is null)
        {
            // the plan needs a start: what is owed on a day, or the original amount and the day the loan started (without one of the two it cannot run)
            fields.Add(new AmountField("amount", "loan.debt", state, currency) { Currencies = AmountField.Offer(accounts.Select(a => a.Currency), currency) });
            fields.Add(new FormControl("asOf", "loan.debt_on", state, ControlKind.Date, start: pre is null ? "" : Day(pre.Today)));
            fields.Add(new Muted("loan.debt_either"));
            more.Add(new AmountField("originalAmount", "loan.original", state, currency));
            more.Add(new FormControl("startOn", "loan.start_on", state, ControlKind.Date, start: ""));
        }
        fields.Add(new FormControl("interestRate", "loan.rate", state, ControlKind.Text, 8, l?.Rate ?? "").Hints("off", "decimal").Hint("loan.plan_hint"));
        fields.Add(new AmountField("payment", "loan.payment", state, currency, l?.Payment is { } p ? FormAmount.Show(PlanText.Num(p), currency) : pre is not null ? FormAmount.Show(PlanText.Num(pre.Payment), currency) : ""));
        fields.Add(new FormSelect("cycle", "loan.cycle", state, [new Choice("", "loan.no_plan"), .. LoanStore.Cycles.Select(k => new Choice(k, "loan.cycle." + k))], l?.Cycle ?? pre?.Cycle ?? "") { Dropdown = true });
        fields.Add(new FormControl("firstPaymentOn", "loan.first_payment", state, ControlKind.Date, start: Day(l?.FirstPaymentOn ?? pre?.FirstPaymentOn)));
        if (l is not null)
        {
            // the day the loan counts from: asked for while nobody knows it, shown when it is worked out, and always the person's to write over
            var unknown = l.BeganOn is null && l.AccountId is null;
            var start = new FormControl("startOn", unknown ? "loan.began_ask" : "loan.start_on", state, ControlKind.Date, start: Day(l.StartedOn));
            if (unknown) start = start.Hint("loan.began_why");
            else if (l.StartedOn is null && l.BeganOn is { } began) start = start.Hint("loan.began_computed." + l.BeganFrom, ("day", PlanText.Day(began)));
            (unknown ? fields : more).Add(start);
            more.Add(new AmountField("originalAmount", "loan.original", state, currency, l.OriginalAmount is { } o ? FormAmount.Show(PlanText.Num(o), currency) : ""));
        }
        more.Add(new FormControl("endsOn", "loan.ends_on", state, ControlKind.Date, start: Day(l?.EndsOn)).Hint("loan.ends_hint"));
        more.Add(new FormSwitch("inNetWorth", "loan.in_net_worth", state, l?.InNetWorth ?? true));
        more.Add(new FormWide(new FormControl("note", "loan.note", state, ControlKind.Text, 2000, l?.Note ?? "")));
        string[] folded = ["accountId", "originalAmount", "startOn", "endsOn", "inNetWorth", "note"];
        fields.Add(new FoldCard("form.more", new FormGrid([.. more])) { SubKey = "loan.more_sub", Open = folded.Any(f => state.Error(f) is not null) });
        return [.. fields];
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
            f.Get("inNetWorth") is "on" or "true" or "1", rate, Money("payment", currency), cycle.Length == 0 ? null : cycle, int.TryParse(f.Get("interval"), out var interval) ? interval : 1,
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
        page.Title("loan.new").AddDialog(new DialogCard("loan.new", "/wealth", [new Form("/wealth/loans/new", new FormGrid(LoanForm.Fields(Form, null, _accounts, _pre))) { Id = id }], [],
            [new LinkButton("/wealth", "common.cancel", ButtonKind.Quiet) { IconName = Ic.X }, new Button("common.save", ButtonKind.Primary) { IconName = Ic.Check, FormId = id }], 'l'));
    }
}

/// <summary>
/// One loan, to read: the head (what is still owed, when it is paid off, the payment), the line of the remaining debt to its end with what it costs, the next payments split into interest and principal (more on request),
/// a "Sondertilgung" what-if (computed only, never stored) and what was entered. "Bearbeiten" opens the form as a window (<see cref="LoanEditPage"/>).
/// </summary>
[Page("/wealth/loans/{id:guid}", FinanzenHost.Perm.Read)]
[Budget(Trips = 8)]    // the reads of an asset or a loan are stopgap wrappers over stores with their own connections
public sealed class LoanPage(ReadLoan read, ReadLoanAccounts accounts, TimeProvider time) : Page
{
    public const int RowsFirst = 6, RowsStep = 24;
    private LoanRow _loan = null!;
    private IReadOnlyList<ChoiceName> _accounts = [];
    private bool _write;
    private DateOnly _today;
    private LoanOverview? _overview;
    private int _rows = RowsFirst;
    private string _extraText = "", _extraOn = "";
    private ExtraEffect? _effect;
    private bool _extraWrong;

    public override async ValueTask Load(PageContext c)
    {
        _write = c.Allows(FinanzenHost.Perm.Write);
        _today = DateOnly.FromDateTime(time.GetLocalNow().DateTime);
        var r = await c.Run(read, new ById(c.RouteGuid("id") ?? Guid.Empty));
        var a = await c.Run(accounts, new None());
        if (!r.Ok || !a.Ok) { c.Fail((r.Error ?? a.Error)!); return; }
        (_loan, _accounts) = (r.Value, a.Value);
        var l = _loan;
        if (l.Figures is { Count: > 0 } figures)
        {
            var plan = l.Rate is { } rate && l.Payment is { } payment && l.Cycle is { } cycle && l.FirstPaymentOn is { } first ? new LoanPlan(PlanText.Num(rate), PlanText.Num(payment), cycle, l.Interval, first) : null;
            var start = l.AccountId is null ? new LoanStart(l.BeganOn, l.OriginalAmount is { } original ? PlanText.Num(original) : null) : null;
            _overview = new LoanOverview(figures.Select(f => new LoanFigure(f.AsOf, PlanText.Num(f.Amount))), plan, PlanText.Num(l.Fees), _today, Money.Digits(l.Currency), start);
        }
        _rows = int.TryParse(c.Query("rows"), out var n) ? Math.Clamp(n, RowsFirst, 10_000) : RowsFirst;
        _extraText = c.Query("extra") ?? "";
        _extraOn = c.Query("on") ?? "";
        if (_extraText.Length > 0 && _overview is not null)
        {
            var amount = FormAmount.Read(_extraText, l.Currency, out var wrong);
            var day = _extraOn.Length == 0 ? _today : PlanText.ReadDay(_extraOn);
            if (wrong || amount is not > 0 || day is null || day < _today) _extraWrong = true;
            else _effect = _overview.WithExtra(amount.Value, day.Value);
            if (!_extraWrong && _effect is null) _extraWrong = true;
        }
    }

    public override void Define(PageBody page)
    {
        var l = _loan;
        var here = "/wealth/loans/" + l.Id;
        page.TitleOf(l.Name).Back("/wealth").HeadUnseen();
        if (_write && l.BeganOn is null && l.AccountId is null && l.Figures is { Count: > 0 }) page.Add(new Notice("", new T("loan.began_note")));
        if (l.Payment is not null && _overview is { PlanRuns: false }) page.Add(new Notice("warn", new T("loan.plan_not_running")));
        page.Add(new ResultScreen(Head(), [.. Course()], [.. l.Payment is not null && _overview is { } o ? new[] { Rows(here, o) } : []], [.. l.Payment is not null && _overview is { PaymentsLeft: > 0 } ? new[] { Extra(here) } : [], Facts()]));
        List<IComponent> actions = [];
        if (_write) actions.AddRange([new LinkButton(here + "/edit", "common.edit", ButtonKind.Primary) { IconName = Ic.Edit, Dialog = true }, new LinkButton(here + "/figure", "loan.new_figure_short", ButtonKind.Quiet) { IconName = Ic.Plus, Dialog = true }]);
        if (l.Payment is not null) actions.Add(new LinkButton(here + "/schedule", "loan.schedule", ButtonKind.Quiet) { IconName = Ic.List, Dialog = true });
        if (_write && l.Payment is not null && l.ContractId is null) actions.Add(new LinkButton(here + "/contract", "loan.make_contract", ButtonKind.Quiet) { IconName = Ic.Right, InMenu = true, Dialog = true });
        if (_write) actions.Add(new LinkButton(here + "/delete", "common.delete", ButtonKind.QuietDanger) { IconName = Ic.Trash, Dialog = true });
        if (actions.Count > 0) page.Add(new ActionBar(null, null, [.. actions]) { Pill = true });
    }

    private static string Month(DateOnly? day) => day is { } d ? d.ToString("MM.yyyy", CultureInfo.InvariantCulture) : "–";

    private IComponent Amount(decimal value) => new Piece((ref Html w) => w.Text(PlanText.Money(w, value, _loan.Currency)));

    private IComponent Whole(decimal? value) => new Piece((ref Html w) => w.Text(value is { } v ? PlanText.Whole(w, v, _loan.Currency) : "–"));

    private IComponent Cycle(string cycle) => new Piece((ref Html w) => PlanText.Cycle(ref w, cycle, _loan.Interval));

    private ResultHead Head()
    {
        var (l, o) = (_loan, _overview);
        List<ResultFigure> figures = [new("loan.remaining", Whole(o?.DebtToday ?? (l.Debt is { } d ? PlanText.Num(d.Amount) : null)))];
        if (o is { PlanRuns: true } && l.Payment is not null)
            figures.Add(new("loan.payoff", new Text(Month(o.PayoffOn)), new Say(o.PaymentsLeft == 1 ? "loan.payments_left_one" : "loan.payments_left_n", ("n", o.PaymentsLeft.ToString(CultureInfo.InvariantCulture)))));
        if (l.Payment is { } payment) figures.Add(new("loan.payment", Amount(PlanText.Num(payment)), l.Cycle is { } cycle ? Cycle(cycle) : null));
        else if (l.Kind == "overdraft" && l.Rate is { } rate && o?.DebtToday is { } debt)
        {
            // an overdraft (Dispo, Rahmenkredit) has no plan: the interest on the balance as it stands
            var digits = Money.Digits(l.Currency);
            var year = Math.Round(debt * PlanText.Num(rate) / 100m, digits, MidpointRounding.AwayFromZero);
            figures.Add(new("loan.interest_month", Amount(Math.Round(year / 12m, digits, MidpointRounding.AwayFromZero))));
            figures.Add(new("loan.interest_year", Amount(year)));
        }
        return new ResultHead(new Avatar(l.Name) { IconName = Sym.Debt, Cat = 0 }, l.Name, new T("loan.kind." + l.Kind), [.. figures]);
    }

    /// <summary>The line of the remaining debt and, under it, what the loan costs.</summary>
    private List<IComponent> Course()
    {
        var (l, o) = (_loan, _overview);
        if (o is null) return [];
        if (l.Payment is null) return l.Kind == "overdraft" ? [new Notice("", new T("loan.overdraft_hint"))] : [];
        List<IComponent> parts = [];
        var points = o.ChartPoints().Select(p => new ChartPoint(p.Day, (double)p.Amount, null, !p.Stated)).ToArray();
        if (points.Length > 1)
        {
            List<IComponent> course = [new PlanChart(points, int.MaxValue, points[0].Day, _today, l.Currency, "loan.chart", true, new("loan.chart_summary", ("pc-sw-line", "loan.chart_stated"), ("pc-sw-faint", "loan.chart_plan")))];
            if (o.ComputedBefore is { } before) course.Add(new Muted(new Say("wealth.computed_before", ("day", PlanText.Day(before)))));
            parts.Add(new ResultPart("loan.course", [.. course]));
        }
        List<IComponent> cost = [new ResultFacts([("loan.interest_paid", Whole(o.InterestPaid)), ("loan.interest_left_label", Whole(o.InterestLeft)), ("loan.total_cost", Whole(o.TotalCost))])];
        if (o.SinceOn is { } since) cost.Add(new Muted(new Piece((ref Html w) => w.T("loan.since_line", ("day", PlanText.Day(since)), ("fees", PlanText.Money(w, o.Fees, l.Currency))))));
        parts.Add(new ResultPart("loan.costs", [.. cost]));
        return parts;
    }

    /// <summary>What was entered: a fact without a value is left out.</summary>
    private ResultPart Facts()
    {
        var l = _loan;
        static IComponent? Day(DateOnly? day) => day is { } d ? new Text(PlanText.Day(d)) : null;
        return new ResultPart("contract.details", new ResultFacts(
        [
            ("loan.interest", l.Rate is { } rate ? new Piece((ref Html w) => { w.Num((double)PlanText.Num(rate), 2); w.Text(" %"); }) : null),
            ("loan.first_payment", Day(l.FirstPaymentOn)),
            ("loan.start_on", Day(l.StartedOn ?? l.BeganOn)),
            ("loan.original", l.OriginalAmount is { } original ? Amount(PlanText.Num(original)) : null),
            ("loan.ends_on", Day(l.EndsOn)),
            ("loan.account", l.AccountId is { } account && _accounts.FirstOrDefault(a => a.Id == account) is { } named ? new Link("/accounts/" + account.ToString("D"), new Text(named.Name)) : null),
            ("loan.contract", l.ContractId is { } contract ? new Link("/contracts/" + contract.ToString("D"), new T("loan.open_contract")) : null),
            ("loan.in_net_worth", new T(l.InNetWorth ? "contract.yes" : "contract.no_word")),
            ("loan.note", l.Note.Length > 0 ? new Text(l.Note) : null),
        ]));
    }

    private ResultPart Extra(string back)
    {
        var cur = _loan.Currency;
        List<IComponent> inner =
        [
            new Form(back, [
                new AmountField("extra", "loan.extra_amount", Form, _loan.Currency, _extraText),
                new FormControl("on", "loan.extra_on", Form, ControlKind.Date, start: _extraOn.Length > 0 ? _extraOn : _today.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)),
                new Button("loan.extra_show", ButtonKind.Tonal) { IconName = Ic.Refresh },
            ]) { Get = true },
        ];
        if (_extraWrong) inner.Add(new Notice("warn", new T("loan.extra_wrong")));
        else if (_effect is { } e && FormAmount.Read(_extraText, cur, out _) is { } amount)
        {
            var day = PlanText.ReadDay(_extraOn) ?? _today;
            inner.Add(new Notice("", new Piece((ref Html w) => w.T(e.DebtAfter == 0 ? "loan.extra_paid_off" : "loan.extra_result",
                ("amount", PlanText.Money(w, amount, cur)), ("day", PlanText.Day(day)), ("old", e.OldPayoffOn is { } od ? od.ToString("MM.yyyy", CultureInfo.InvariantCulture) : "–"),
                ("new", e.NewPayoffOn is { } nd ? nd.ToString("MM.yyyy", CultureInfo.InvariantCulture) : "–"), ("saved", PlanText.Money(w, e.InterestSaved, cur)),
                ("payments", e.PaymentsSaved.ToString(CultureInfo.InvariantCulture))))));
            inner.Add(new Muted("loan.extra_not_saved"));
        }
        return new ResultPart("loan.extra", [.. inner]);
    }

    /// <summary>The next payments, each split into interest and principal; "more" shows the next 24 (a mortgage has hundreds).</summary>
    private ResultPart Rows(string back, LoanOverview o)
    {
        var cur = _loan.Currency;
        var ahead = o.Payments.Where(p => !p.Paid).Select(p => p.Row).ToList();
        var shown = ahead.Take(_rows).ToList();
        if (shown.Count == 0) return new ResultPart("loan.payments_title", new Muted("loan.no_rows"));
        List<IComponent> body = [new ResultRows(shown.Select(r => new ResultRow(null, new Text(PlanText.Day(r.Day)),
            new Piece((ref Html w) => w.T("loan.year_line", ("interest", PlanText.Money(w, r.Interest, cur)), ("principal", PlanText.Money(w, r.Principal, cur)))), Amount(r.Payment))))];
        if (ahead.Count > shown.Count)
        {
            var extra = _extraText.Length > 0 ? "&extra=" + Uri.EscapeDataString(_extraText) + "&on=" + Uri.EscapeDataString(_extraOn) : "";
            body.Add(new KeyRow(new LinkButton(back + "?rows=" + (_rows + RowsStep) + extra, "loan.more_rows", ButtonKind.Neutral) { IconName = Ic.List }));
        }
        return new ResultPart("loan.payments_title", [.. body]) { Bare = true };
    }
}

/// <summary>The form of one loan as a window (<c>/wealth/loans/{id}/edit</c>); <c>/wealth/loans/{id}</c> is what is read and "Bearbeiten" leads here.</summary>
[Page("/wealth/loans/{id:guid}/edit", FinanzenHost.Perm.Write)]
[Budget(Trips = 8)]    // the reads of an asset or a loan are stopgap wrappers over stores with their own connections
public sealed class LoanEditPage(ReadLoan read, ReadLoanAccounts accounts, UpdateLoan update) : Page
{
    private LoanRow _loan = null!;
    private IReadOnlyList<ChoiceName> _accounts = [];

    public override async ValueTask Load(PageContext c)
    {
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
        if (done.Ok) return PageResult.Redirect("/wealth/loans/" + id, "loan.saved");
        return PageResult.From(done.Error!);
    }

    public override void Define(PageBody page)
    {
        const string id = "dialog-form";
        var back = "/wealth/loans/" + _loan.Id;
        page.Title("loan.edit").AddDialog(new DialogCard("loan.edit", back, [new Form(back + "/edit", new FormGrid(LoanForm.Fields(Form, _loan, _accounts))) { Id = id }], [],
            [new LinkButton(back, "common.cancel", ButtonKind.Quiet) { IconName = Ic.X }, new Button("common.save", ButtonKind.Primary) { IconName = Ic.Check, FormId = id }], 'l'));
    }
}

/// <summary>A new remaining debt after a special repayment or a change of the rate: the plan rolls on from here.</summary>
[Page("/wealth/loans/{id:guid}/figure", FinanzenHost.Perm.Write)]
[Budget(Trips = 8)]    // the reads of an asset or a loan are stopgap wrappers over stores with their own connections
public sealed class LoanFigurePage(ReadLoan read, AddLoanFigure add) : Page
{
    private LoanRow _loan = null!;

    public override async ValueTask Load(PageContext c)
    {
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
        if (done.Ok) return PageResult.Redirect("/wealth/loans/" + id, "loan.figure_saved");
        return PageResult.From(wrong ? FormAmount.Wrong(done.Error!, "amount") : done.Error!);
    }

    public override void Define(PageBody page)
    {
        const string id = "dialog-form";
        var back = "/wealth/loans/" + _loan.Id;
        page.Title("loan.new_figure").AddDialog(new DialogCard("loan.new_figure", back, [new Form(back + "/figure", new FormGrid(new Muted("loan.figure_hint"),
                new AmountField("amount", "loan.debt", Form, _loan.Currency) { Required = true, Autofocus = true },
                new FormControl("asOf", "loan.debt_on", Form, ControlKind.Date, start: "").Required(),
                new FormWide(new FormControl("note", "loan.figure_note", Form, ControlKind.Text, 500, "")))) { Id = id }], [],
            [new LinkButton(back, "common.cancel", ButtonKind.Quiet) { IconName = Ic.X }, new Button("common.save", ButtonKind.Primary) { IconName = Ic.Check, FormId = id }], 'l'));
    }
}

/// <summary>The repayment plan of a loan: the line of the remaining debt, the totals and a table per year.</summary>
[Page("/wealth/loans/{id:guid}/schedule", FinanzenHost.Perm.Read)]
[Budget(Calls = 2, Trips = 8, Kb = 80, Ms = 100)]
public sealed class LoanSchedulePage(ReadLoan read, ReadLoanSchedule schedule) : Page
{
    private LoanRow _loan = null!;
    private ScheduleAnswer _plan = null!;

    public override async ValueTask Load(PageContext c)
    {
        var id = c.RouteGuid("id") ?? Guid.Empty;
        var r = await c.Run(read, new ById(id));
        if (!r.Ok) { c.Fail(r.Error!); return; }
        var s = await c.Run(schedule, new ById(id));
        if (!s.Ok) { c.Fail(s.Error!); return; }
        (_loan, _plan) = (r.Value, s.Value);
    }

    public override void Define(PageBody page)
    {
        var l = _loan;
        var points = _plan.Rows.Select(r => new ChartPoint(r.Day, (double)PlanText.Num(r.Remaining))).ToArray();
        List<IComponent> body = [];
        if (points.Length > 1) body.Add(new PlanChart(points, int.MaxValue, points[0].Day, null, l.Currency, "loan.schedule", true, new("loan.chart_summary")));
        body.Add(new NumberTrio(
            new TrioItem(new Piece((ref Html w) => w.Text(PlanText.Whole(w, PlanText.Num(_plan.TotalInterest), l.Currency))), new T("loan.interest_total")),
            new TrioItem(new Text(_plan.PayoffOn is { } end ? end.ToString("MM.yyyy", CultureInfo.InvariantCulture) : "–"), new T("loan.end"))));
        static string Whole(string amount) => amount.Replace(' ', '\u00a0');   // an amount and its sign stay in one line
        // a year: how much of what is paid pays the debt back (the bar), and what is left of it at the end of the year
        var left = _plan.Rows.GroupBy(r => r.Day.Year).ToDictionary(g => g.Key, g => PlanText.Num(g.Last().Remaining));
        body.Add(PartRow.Rows(_plan.Years.Select(y =>
        {
            var (interest, principal) = (PlanText.Num(y.Interest), PlanText.Num(y.Principal));
            return new PartRow(null, new Text(y.Year.ToString(CultureInfo.InvariantCulture)),
                new Piece((ref Html w) => w.T("loan.year_line", ("interest", Whole(PlanText.Money(w, interest, l.Currency))), ("principal", Whole(PlanText.Money(w, principal, l.Currency))))),
                new Piece((ref Html w) => w.T("booking.split_rest", ("amount", PlanText.Whole(w, left.GetValueOrDefault(y.Year), l.Currency)))))
            { Bar = interest + principal > 0 ? (0, (double)(principal / (interest + principal) * 100), 2) : null, Edge = true };
        }), two: true));
        page.Title("loan.schedule").AddDialog(new DialogCard("loan.schedule", "/wealth/loans/" + l.Id, [.. body], [], [new LinkButton("/wealth/loans/" + l.Id, "common.close", ButtonKind.Quiet) { IconName = Ic.X }], 'l'));
    }
}

/// <summary>Make a contract out of the payment of a loan, so it appears in the plan (asks first: it adds something).</summary>
[Page("/wealth/loans/{id:guid}/contract", FinanzenHost.Perm.Write)]
[Budget(Trips = 8)]    // the reads of an asset or a loan are stopgap wrappers over stores with their own connections
public sealed class LoanContractPage(ReadLoan read, MakeLoanContract make) : Page
{
    private LoanRow _loan = null!;

    public override async ValueTask Load(PageContext c)
    {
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
        page.Title("loan.make_contract").AddDialog(new Confirm("loan.make_contract", "loan.make_contract_text", "name", _loan.Name, "loan.make_contract_do", $"/wealth/loans/{_loan.Id}/contract", $"/wealth/loans/{_loan.Id}", danger: false));
}

/// <summary>Delete a loan with its remaining debts (asks first).</summary>
[Page("/wealth/loans/{id:guid}/delete", FinanzenHost.Perm.Write)]
[Budget(Trips = 8)]    // the reads of an asset or a loan are stopgap wrappers over stores with their own connections
public sealed class LoanDeletePage(ReadLoan read, DeleteLoan delete) : Page
{
    private LoanRow _loan = null!;

    public override async ValueTask Load(PageContext c)
    {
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
        page.Title("loan.delete_title").AddDialog(new Confirm("loan.delete_title", "loan.delete_text", "name", _loan.Name, "common.delete", $"/wealth/loans/{_loan.Id}/delete", $"/wealth/loans/{_loan.Id}") { IconName = Ic.Trash });
}
