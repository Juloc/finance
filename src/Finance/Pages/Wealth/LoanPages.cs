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
            new FormSelect("kind", "loan.kind", state, [.. LoanStore.Kinds.Select(k => new Choice(k, "loan.kind." + k))], l?.Kind ?? "installment"),
        ];
        if (pre is not null) { fields.Add(new HiddenField("contractId", pre.ContractId.ToString("D"))); fields.Add(new HiddenField("interval", pre.Interval.ToString(CultureInfo.InvariantCulture))); }
        else if (l is not null) fields.Add(new HiddenField("interval", l.Interval.ToString(CultureInfo.InvariantCulture)));
        if (l is null) fields.Add(new FormControl("currency", "loan.currency", state, maxLength: 3, start: currency).Required().Raw("characters"));
        else fields.Add(new HiddenField("currency", currency));
        fields.Add(new FormSelect("accountId", "loan.account", state, [new Choice("", "loan.no_account"), .. accounts.Select(a => new Choice(a.Id.ToString(), "", Text: a.Name))], l?.AccountId?.ToString() ?? ""));
        if (l is null)
        {
            // the plan needs a start: what is owed on a day, or the original amount and the day the loan started (without one of the two it cannot run)
            fields.Add(new Muted("loan.debt_either"));
            fields.Add(new FormControl("amount", "loan.debt", state, ControlKind.Text, 30, "").Amount(MoneyText.Sign(currency)).Hint("loan.debt_hint"));
            fields.Add(new FormControl("asOf", "loan.debt_on", state, ControlKind.Date, start: pre is null ? "" : Day(pre.Today)));
            fields.Add(new FormControl("originalAmount", "loan.original", state, ControlKind.Text, 30, "").Amount(MoneyText.Sign(currency)));
            fields.Add(new FormControl("startOn", "loan.start_on", state, ControlKind.Date, start: ""));
        }
        fields.Add(new FormControl("interestRate", "loan.rate", state, ControlKind.Text, 8, l?.Rate ?? "").Hints("off", "decimal").Hint("loan.plan_hint"));
        fields.Add(new FormControl("payment", "loan.payment", state, ControlKind.Text, 30, l?.Payment is { } p ? FormAmount.Show(PlanText.Num(p), currency) : pre is not null ? FormAmount.Show(PlanText.Num(pre.Payment), currency) : "").Amount(MoneyText.Sign(currency)));
        fields.Add(new FormSelect("cycle", "loan.cycle", state, [new Choice("", "loan.no_plan"), .. LoanStore.Cycles.Select(k => new Choice(k, "loan.cycle." + k))], l?.Cycle ?? pre?.Cycle ?? ""));
        fields.Add(new FormControl("firstPaymentOn", "loan.first_payment", state, ControlKind.Date, start: Day(l?.FirstPaymentOn ?? pre?.FirstPaymentOn)));
        if (l is not null)
        {
            // the day the loan counts from: asked for while nobody knows it, shown when it is worked out, and always the person's to write over
            var unknown = l.BeganOn is null && l.AccountId is null;
            var start = new FormControl("startOn", unknown ? "loan.began_ask" : "loan.start_on", state, ControlKind.Date, start: Day(l.StartedOn));
            if (unknown) start = start.Hint("loan.began_why");
            else if (l.StartedOn is null && l.BeganOn is { } began) start = start.Hint("loan.began_computed." + l.BeganFrom, ("day", PlanText.Day(began)));
            fields.Add(start);
            fields.Add(new FormControl("originalAmount", "loan.original", state, ControlKind.Text, 30, l.OriginalAmount is { } o ? FormAmount.Show(PlanText.Num(o), currency) : "").Amount(MoneyText.Sign(currency)));
        }
        fields.Add(new FormControl("endsOn", "loan.ends_on", state, ControlKind.Date, start: Day(l?.EndsOn)).Hint("loan.ends_hint"));
        fields.Add(new FormSwitch("inNetWorth", "loan.in_net_worth", state, l?.InNetWorth ?? true));
        fields.Add(new FormControl("note", "loan.note", state, ControlKind.Text, 2000, l?.Note ?? ""));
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
/// One loan as a dialog page: the line of the remaining debt to its end (the figures as stated, the plan as computed), what it costs (paid so far, still to pay, in all), a "Sondertilgung" what-if (computed only, never stored),
/// the next payments split into interest and principal (more on request), then its form and the links to a new remaining debt, the contract and the delete.
/// </summary>
[Page("/wealth/loans/{id:guid}", FinanzenHost.Perm.Read)]
[Budget(Trips = 8)]    // the reads of an asset or a loan are stopgap wrappers over stores with their own connections
public sealed class LoanPage(ReadLoan read, ReadLoanAccounts accounts, UpdateLoan update, TimeProvider time) : Page
{
    public const int RowsStep = 24;
    private LoanRow _loan = null!;
    private IReadOnlyList<ChoiceName> _accounts = [];
    private bool _write;
    private DateOnly _today;
    private LoanOverview? _overview;
    private int _rows = 12;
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
        _rows = int.TryParse(c.Query("rows"), out var n) ? Math.Clamp(n, 12, 10_000) : 12;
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
        var l = _loan;
        var back = "/wealth/loans/" + l.Id;
        var overview = Overview(back);
        List<IComponent> body = overview.Count == 0 ? [] : [new Piece((ref Html w) => { w.Open(Tag.Div); w.Class("stack"u8); foreach (var part in overview) part.Write(ref w); w.Close(Tag.Div); })];
        if (l.BeganOn is null && l.AccountId is null && l.Figures is { Count: > 0 }) body.Add(new Notice("", new T("loan.began_note")));
        var form = new Form(back, LoanForm.Fields(Form, l, _accounts)) { Id = id };
        body.Add(body.Count > 0 ? new Card("loan.edit", form) : form);
        if (_write)
        {
            body.Add(new LinkRow("loan.new_figure", null, back + "/figure"));
            if (l.Payment is not null && l.ContractId is null) body.Add(new LinkRow("loan.make_contract", null, back + "/contract"));
        }
        if (l.Payment is not null) body.Add(new LinkRow("loan.schedule", null, back + "/schedule"));
        if (l.ContractId is { } contract) body.Add(new LinkRow("loan.open_contract", null, "/contracts/" + contract.ToString("D")));
        page.Title("nav.wealth").AddDialog(new DialogCard("nav.wealth", "/wealth", [.. body],
            _write ? [new LinkButton(back + "/delete", "common.delete", ButtonKind.QuietDanger) { IconName = Ic.Trash }] : [],
            [new LinkButton("/wealth", "common.close", ButtonKind.Quiet) { IconName = Ic.X }, .. _write ? [new Button("common.save", ButtonKind.Primary) { IconName = Ic.Check, FormId = id }] : Array.Empty<IComponent>()], 'l'));
    }

    private List<IComponent> Overview(string back)
    {
        var (l, o) = (_loan, _overview);
        var cur = l.Currency;
        List<IComponent> parts = [];
        if (o is null)
        {
            if (l.Debt is { } d) parts.Add(new NumberTrio(new TrioItem(new Piece((ref Html w) => w.Text(PlanText.Whole(w, PlanText.Num(d.Amount), cur))), new T("loan.remaining"))));
            return parts;
        }
        // an overdraft (Dispo, Rahmenkredit) has no plan: the interest on the balance as it stands
        if (l.Kind == "overdraft")
        {
            if (l.Rate is { } rate && o.DebtToday is { } debt)
            {
                var year = Math.Round(debt * PlanText.Num(rate) / 100m, Money.Digits(cur), MidpointRounding.AwayFromZero);
                parts.Add(new NumberTrio(
                    new TrioItem(new Piece((ref Html w) => w.Text(PlanText.Whole(w, debt, cur))), new T("loan.remaining")),
                    new TrioItem(new Piece((ref Html w) => w.Text(PlanText.Money(w, Math.Round(year / 12m, Money.Digits(cur), MidpointRounding.AwayFromZero), cur))), new T("loan.interest_month")),
                    new TrioItem(new Piece((ref Html w) => w.Text(PlanText.Money(w, year, cur))), new T("loan.interest_year"))));
                parts.Add(new Notice("", new T("loan.overdraft_hint")));
            }
            return parts;
        }
        if (l.Payment is null)
        {
            if (o.DebtToday is { } d) parts.Add(new NumberTrio(new TrioItem(new Piece((ref Html w) => w.Text(PlanText.Whole(w, d, cur))), new T("loan.remaining"))));
            return parts;
        }
        if (!o.PlanRuns) parts.Add(new Notice("warn", new T("loan.plan_not_running")));
        var points = o.ChartPoints().Select(p => new ChartPoint(p.Day, (double)p.Amount, null, !p.Stated)).ToArray();
        if (points.Length > 1)
            parts.Add(new PlanChart(points, int.MaxValue, points[0].Day, _today, cur, "loan.chart", true, new("loan.chart_summary", ("pc-sw-line", "loan.chart_stated"), ("pc-sw-faint", "loan.chart_plan"))));
        if (o.ComputedBefore is { } before) parts.Add(new Muted(new Say("wealth.computed_before", ("day", PlanText.Day(before)))));
        parts.Add(new NumberTrio(
            new TrioItem(new Piece((ref Html w) => w.Text(o.DebtToday is { } d ? PlanText.Whole(w, d, cur) : "–")), new T("loan.remaining")),
            new TrioItem(new Text(o.PayoffOn is { } end ? end.ToString("MM.yyyy", CultureInfo.InvariantCulture) : "–"), new T("loan.payoff")),
            new TrioItem(new Text(o.PaymentsLeft.ToString(CultureInfo.InvariantCulture)), new T("loan.payments_left"))));
        parts.Add(new NumberTrio(
            new TrioItem(new Piece((ref Html w) => w.Text(PlanText.Whole(w, o.InterestPaid, cur))), new T("loan.interest_paid")),
            new TrioItem(new Piece((ref Html w) => w.Text(PlanText.Whole(w, o.InterestLeft, cur))), new T("loan.interest_left_label")),
            new TrioItem(new Piece((ref Html w) => w.Text(PlanText.Whole(w, o.TotalCost, cur))), new T("loan.total_cost"))));
        if (o.SinceOn is { } since) parts.Add(new Piece((ref Html w) => { new Muted(new Piece((ref Html mw) => { mw.T("loan.since_line", ("day", PlanText.Day(since)), ("fees", PlanText.Money(mw, o.Fees, cur))); })).Write(ref w); }));
        if (o.PaymentsLeft > 0) parts.Add(Extra(back, o));
        parts.Add(Rows(back, o));
        return parts;
    }

    private IComponent Extra(string back, LoanOverview o)
    {
        var cur = _loan.Currency;
        List<IComponent> inner =
        [
            new Form(back, [
                new FormControl("extra", "loan.extra_amount", Form, ControlKind.Text, 30, _extraText).Amount(MoneyText.Sign(_loan.Currency)),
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
        return new Card("loan.extra", [.. inner]);
    }

    /// <summary>The next payments, each split into interest and principal; "more" shows the next 24 (a mortgage has hundreds).</summary>
    private IComponent Rows(string back, LoanOverview o)
    {
        var cur = _loan.Currency;
        var ahead = o.Payments.Where(p => !p.Paid).Select(p => p.Row).ToList();
        var shown = ahead.Take(_rows).ToList();
        List<IComponent> inner = [];
        if (shown.Count == 0) { inner.Add(new Muted("loan.no_rows")); return new Card("loan.payments_title", [.. inner]); }
        inner.Add(new RowList(shown.Select(r => new ListRow(null, new Text(PlanText.Day(r.Day)),
            new Piece((ref Html w) => w.T("loan.year_line", ("interest", PlanText.Money(w, r.Interest, cur)), ("principal", PlanText.Money(w, r.Principal, cur)))),
            [new Piece((ref Html w) => w.Text(PlanText.Money(w, r.Payment, cur)))]))));
        if (ahead.Count > shown.Count)
        {
            var extra = _extraText.Length > 0 ? "&extra=" + Uri.EscapeDataString(_extraText) + "&on=" + Uri.EscapeDataString(_extraOn) : "";
            inner.Add(new LinkRow("loan.more_rows", shown.Count + " / " + ahead.Count, back + "?rows=" + (_rows + RowsStep) + extra));
        }
        return new Card("loan.payments_title", [.. inner]);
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
        if (done.Ok) return PageResult.Redirect("/wealth", "loan.figure_saved");
        return PageResult.From(wrong ? FormAmount.Wrong(done.Error!, "amount") : done.Error!);
    }

    public override void Define(PageBody page)
    {
        const string id = "dialog-form";
        var back = "/wealth/loans/" + _loan.Id;
        page.Title("loan.new_figure").AddDialog(new DialogCard("loan.new_figure", back, [new Form(back + "/figure", new FormGrid(new Muted("loan.figure_hint"),
                new FormControl("amount", "loan.debt", Form, ControlKind.Text, 30, "").Required().Autofocus().Amount(MoneyText.Sign(_loan.Currency)),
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
        body.Add(new RowList(_plan.Years.Select(y => new ListRow(new Lead(Sym.Debt), new Text(y.Year.ToString(CultureInfo.InvariantCulture)),
            new Piece((ref Html w) => w.T("loan.year_line", ("interest", PlanText.Money(w, PlanText.Num(y.Interest), l.Currency)), ("principal", PlanText.Money(w, PlanText.Num(y.Principal), l.Currency)))), []))));
        page.Title("loan.schedule").AddDialog(new DialogCard("loan.schedule", "/wealth", [.. body], [], [new LinkButton("/wealth", "common.close", ButtonKind.Quiet) { IconName = Ic.X }], 'l'));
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
