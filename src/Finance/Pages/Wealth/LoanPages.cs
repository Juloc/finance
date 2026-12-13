using System.Globalization;
using Base.Core;
using Base.Service;
using Base.Ui;
using Finance.Loans;
using Finance.Services;

namespace Finance.Pages;

/// <summary>The form of a loan and its translation to the request of the service. The plan is optional but whole: rate, payment, cycle and the day of the first payment come together or not at all (the service says which is missing).</summary>
internal static class LoanForm
{
    public static IComponent[] Fields(FormState state, LoanRow? l, IReadOnlyList<ChoiceName> accounts)
    {
        string Day(DateOnly? d) => d?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) ?? "";
        var currency = l?.Currency ?? "EUR";
        List<IComponent> fields =
        [
            new FormControl("name", "loan.name", state, maxLength: 100, start: l?.Name ?? "").Required().Autofocus(),
            new FormSelect("kind", "loan.kind", state, [.. LoanStore.Kinds.Select(k => new Choice(k, "loan.kind." + k))], l?.Kind ?? "installment"),
        ];
        if (l is null) fields.Add(new FormControl("currency", "loan.currency", state, maxLength: 3, start: currency).Required().Raw("characters"));
        else fields.Add(new HiddenField("currency", currency));
        fields.Add(new FormSelect("accountId", "loan.account", state, [new Choice("", "loan.no_account"), .. accounts.Select(a => new Choice(a.Id.ToString(), "", Text: a.Name))], l?.AccountId?.ToString() ?? ""));
        if (l is null)
        {
            fields.Add(new FormControl("amount", "loan.debt", state, ControlKind.Text, 30, "").Hints("off", "decimal").Hint("loan.debt_hint"));
            fields.Add(new FormControl("asOf", "loan.debt_on", state, ControlKind.Date, start: ""));
        }
        fields.Add(new FormControl("interestRate", "loan.rate", state, ControlKind.Text, 8, l?.Rate ?? "").Hints("off", "decimal").Hint("loan.plan_hint"));
        fields.Add(new FormControl("payment", "loan.payment", state, ControlKind.Text, 30, l?.Payment is { } p ? FormAmount.Show(PlanText.Num(p), currency) : "").Hints("off", "decimal"));
        fields.Add(new FormSelect("cycle", "loan.cycle", state, [new Choice("", "loan.no_plan"), .. LoanStore.Cycles.Select(k => new Choice(k, "loan.cycle." + k))], l?.Cycle ?? ""));
        fields.Add(new FormControl("firstPaymentOn", "loan.first_payment", state, ControlKind.Date, start: Day(l?.FirstPaymentOn)));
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
        var request = new LoanRequest(f.Get("name"), f.Get("kind"), currency, Guid.TryParse(f.Get("accountId"), out var account) ? account : null, null, f.Get("inNetWorth") is "on" or "true" or "1",
            rate, Money("payment", currency), cycle.Length == 0 ? null : cycle, 1, PlanText.ReadDay(f.Get("firstPaymentOn")), PlanText.ReadDay(f.Get("endsOn")), null, true, f.Get("note"),
            first ? Money("amount", currency) : null, first ? PlanText.ReadDay(f.Get("asOf")) : null);
        wrongField = bad;
        return request;
    }
}

/// <summary>A new loan: what is owed on a day, and the plan when there is one.</summary>
[Page("/wealth/loans/new", FinanzenHost.Perm.Write)]
[Budget(Trips = 8)]    // the reads of an asset or a loan are stopgap wrappers over stores with their own connections
public sealed class LoanNewPage(ReadLoanAccounts accounts, CreateLoan create) : Page
{
    private IReadOnlyList<ChoiceName> _accounts = [];

    public override async ValueTask Load(PageContext c)
    {
        var r = await c.Run(accounts, new None());
        if (!r.Ok) { c.Fail(r.Error!); return; }
        _accounts = r.Value;
    }

    public override async ValueTask<PageResult> Post(PageContext c, FormData form)
    {
        var request = LoanForm.Read(form, true, out var wrongField);
        if (wrongField is { } refused) return PageResult.From(FormAmount.Refused(refused));
        var made = await c.Run(create, request);
        if (made.Ok) return PageResult.Redirect("/wealth", "loan.added");
        return PageResult.From(made.Error!);
    }

    public override void Define(PageBody page)
    {
        const string id = "dialog-form";
        page.Title("loan.new").AddDialog(new DialogCard("loan.new", "/wealth", [new Form("/wealth/loans/new", LoanForm.Fields(Form, null, _accounts)) { Id = id }], [],
            [new LinkButton("/wealth", "common.cancel", ButtonKind.Quiet) { IconName = Ic.X }, new Button("common.save", ButtonKind.Primary) { IconName = Ic.Check, FormId = id }], 'm'));
    }
}

/// <summary>One loan as a dialog page: its form and the links to a new remaining debt, the plan, the contract and the delete.</summary>
[Page("/wealth/loans/{id:guid}", FinanzenHost.Perm.Read)]
[Budget(Trips = 8)]    // the reads of an asset or a loan are stopgap wrappers over stores with their own connections
public sealed class LoanPage(ReadLoan read, ReadLoanAccounts accounts, UpdateLoan update) : Page
{
    private LoanRow _loan = null!;
    private IReadOnlyList<ChoiceName> _accounts = [];
    private bool _write;

    public override async ValueTask Load(PageContext c)
    {
        _write = c.Allows(FinanzenHost.Perm.Write);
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
        var l = _loan;
        var back = "/wealth/loans/" + l.Id;
        List<IComponent> body = [new Form(back, LoanForm.Fields(Form, l, _accounts)) { Id = id }];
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
        page.Title("loan.new_figure").AddDialog(new DialogCard("loan.new_figure", back, [new Notice("", new T("loan.figure_hint")), new Form(back + "/figure", [
                new FormControl("amount", "loan.debt", Form, ControlKind.Text, 30, "").Required().Autofocus().Hints("off", "decimal"),
                new FormControl("asOf", "loan.debt_on", Form, ControlKind.Date, start: "").Required(),
                new FormControl("note", "loan.figure_note", Form, ControlKind.Text, 500, ""),
            ]) { Id = id }], [],
            [new LinkButton(back, "common.cancel", ButtonKind.Quiet) { IconName = Ic.X }, new Button("common.save", ButtonKind.Primary) { IconName = Ic.Check, FormId = id }], 'm'));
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
        page.Title("loan.delete_title").AddDialog(new Confirm("loan.delete_title", "loan.delete_text", "name", _loan.Name, "common.delete", $"/wealth/loans/{_loan.Id}/delete", $"/wealth/loans/{_loan.Id}"));
}
