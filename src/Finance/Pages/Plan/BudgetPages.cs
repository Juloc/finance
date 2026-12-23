using System.Globalization;
using Base.Core;
using Base.Service;
using Base.Ui;
using Finance.Bookings;
using Finance.Budgets;
using Finance.Services;
using Finance.Shares;

namespace Finance.Pages;

/// <summary>The text of a budget's status in a sentence and its meter: "noch 120,00 € · 12 Tage" or "überzogen um 20,00 €", the carry in and what was left out because a rate is missing.</summary>
internal static class BudgetLine
{
    public static void Meter(ref Html h, BudgetRow b)
    {
        var effective = (double)PlanText.Num(b.Effective);
        var spent = (double)PlanText.Num(b.Spent);
        new Meter(spent, effective > 0 ? effective : 1) { Tone = b.State switch { "over" => "danger", "near" => "warn", _ => "" }, LabelKey = "budget.meter", Bare = true }.Write(ref h);
    }

    public static void Say(ref Html h, BudgetRow b)
    {
        var left = PlanText.Num(b.Left);
        // overdrawn is a warning: the base's danger badge around the words, as red as the bar
        if (left < 0) { h.Open(Tag.Span); h.Class("badge"u8); h.Class("danger"u8); Icon.Write(ref h, Badge.IconOf("danger")!); h.T("budget.over", "over", PlanText.Money(h, -left, b.Currency)); h.Close(Tag.Span); }
        else h.T("budget.left", ("left", PlanText.Money(h, left, b.Currency)), ("days", b.DaysLeft.ToString(CultureInfo.InvariantCulture)));
        var carried = PlanText.Num(b.CarriedIn);
        if (carried != 0) { h.Text(" · "); h.T("budget.carry_in", "amount", PlanText.Money(h, carried, b.Currency)); }
        foreach (var o in b.OtherCurrencies) { h.Text(" · "); h.T(o.Bookings == 1 ? "budget.other.one" : "budget.other.other", ("n", o.Bookings.ToString(CultureInfo.InvariantCulture)), ("currency", o.Currency)); }
        if (b.State == "unknown") { h.Text(" · "); h.T("budget.unknown"); }
    }
}

/// <summary>
/// Planung › Budgets (PAGES.md): grouped by period (a budget of another period is never added to this one), a total tile in a group of one currency with several budgets, and a tile each: the round mark, the name, the period, the meter of what is spent against what
/// the period may spend (calm, warm from 80 %, strong from 100 %) and the words. A tile opens the budget on its own address.
/// </summary>
// the budgets (2 trips, the shared ones with them) and the proposals (1 trip, only for a person who may write)
[Page("/budgets", FinanzenHost.Perm.Read)]
[Budget(Calls = 3, Trips = 4)]
public sealed class BudgetsPage(ReadBudgets read, ReadBudgetProposals proposals, DismissBudgetProposal dismiss, CreateBudget create) : Page
{
    private BudgetsView _view = new([], []);
    private IReadOnlyList<BudgetOffer> _offers = [];
    private string? _q;
    private bool _write;

    public override async ValueTask Load(PageContext c)
    {
        _q = c.Query("q") is { Length: > 0 } q ? q.Trim() : null;
        _write = c.Allows(FinanzenHost.Perm.Write);
        var r = await c.Run(read, new BudgetsQuery());
        if (!r.Ok) { c.Fail(r.Error!); return; }
        _view = r.Value;
        // the proposals are for a person who can make the budget; a reader never asks
        if (_write && await c.Run(proposals, new None()) is { Ok: true } offered) _offers = offered.Value;
    }

    public override async ValueTask<PageResult> Post(PageContext c, FormData form)
    {
        if (!Guid.TryParse(form.Get("categoryId"), out var category)) return PageResult.Fail(Error.Invalid("invalid", "The request is not valid."));
        switch (form.Get("do"))
        {
            case "accept":
            {
                // found again by its category: the list may have changed since the page drew it, and the amount is the server's, never the form's
                var offered = await c.Run(proposals, new None());
                if (!offered.Ok) return PageResult.Fail(offered.Error!);
                if (offered.Value.FirstOrDefault(o => o.CategoryId == category) is not { } o) return PageResult.Redirect("/budgets", "err.budget.proposal_gone");
                var made = await c.Run(create, new BudgetRequest(o.Name, o.Amount, o.Currency, "monthly", null, null, null, null, "off", "first", null, true, [new ScopeCategoryRequest(o.CategoryId, false)], [], [], []));
                return made.Ok ? PageResult.Redirect("/budgets", "budget.added") : PageResult.Fail(made.Error!);
            }
            case "dismiss":
            {
                var done = await c.Run(dismiss, new BudgetProposalAnswer(category));
                return done.Ok ? PageResult.Redirect("/budgets", "budget.proposal_dismissed") : PageResult.Fail(done.Error!);
            }
            default:
                return PageResult.Fail(Error.Invalid("invalid", "The request is not valid."));
        }
    }

    /// <summary>Parts one under the other with the page's spaces.</summary>
    private sealed class Column(params IComponent[] items) : IComponent
    {
        public void Write(ref Html h)
        {
            h.Open(Tag.Div); h.Class("stack"u8);
            foreach (var i in items) i.Write(ref h);
            h.Close(Tag.Div);
        }
    }

    public override void Define(PageBody page)
    {
        page.Title("plan.budgets").WithoutHead().Add(new HiddenHeading("plan.budgets"));
        page.Add(new PlanCapsule("budgets"));
        page.Add(new Toolbar("budgets.search", "/budgets") { SearchValue = _q ?? "", SearchPlaceholderKey = "budgets.search" });
        var items = _q is null ? _view.Items : [.. _view.Items.Where(b => b.Name.Contains(_q, StringComparison.CurrentCultureIgnoreCase))];
        List<IComponent> list = [];
        if (items.Count == 0 && _view.Shared.Count == 0)
            list.Add(_q is null ? new EmptyState(Ic.Clock, "budgets.empty.title", "budgets.empty.text", _write ? "/budgets/new" : null, "budget.new") : new EmptyState(Ic.Search, "budgets.none_here"));
        else foreach (var group in items.GroupBy(b => b.Period).OrderBy(g => Array.IndexOf(BudgetCycle.Periods, g.Key))) list.Add(new BudgetGroup(group.Key, [.. group]));
        if (_view.Shared.Count > 0) list.Add(new SharedBudgets(_view.Shared));
        if (_write && _offers.Count > 0 && _q is null) list.Add(new FoldCard("budget.proposals", new BudgetOfferList(_offers)) { Open = true, SubKey = null, Lead = null });
        // beside the list: how many budgets are tight or overdrawn (the sums stand in each group: periods are never added)
        var over = _view.Items.Count(b => b.State == "over");
        var near = _view.Items.Count(b => b.State == "near");
        if (_view.Items.Count > 0)
            page.Add(new PanelRow((2, new Column([.. list])), (1, new Card("budget.overview", new NumberStrip("budget.overview",
                new NumberBox("chart", over, "budget.count_over"), new NumberBox("chart", near, "budget.count_near"), new NumberBox("chart", _view.Items.Count - over - near, "budget.count_ok"))))));
        else foreach (var part in list) page.Add(part);
        if (_write) page.Add(new ActionBar(null, null, new LinkButton("/budgets/new", "budget.new_short", ButtonKind.Primary) { IconName = Ic.Plus }));
    }
}

/// <summary>What Budgets offers, as the contract proposals look: the round mark, the category, "etwa 420 € im Monat", and "Anlegen" or "Nein".</summary>
internal sealed class BudgetOfferList(IReadOnlyList<BudgetOffer> items) : IComponent
{
    public void Write(ref Html h) => new RowList(items.Select(o => new ListRow(
        new Piece((ref Html w) => PlanText.Mark(ref w, o.Name, o.CategoryId, "chart")), new Text(o.Name),
        new Piece((ref Html w) => w.T("budget.proposal_line", "amount", PlanText.Whole(w, o.Amount, o.Currency))),
        new Piece((ref Html w) =>
        {
            w.Open(Tag.Span); w.Class("row-end"u8);
            PostButton.Write(ref w, "/budgets", "budget.proposal_yes", ButtonKind.Tonal, null, false, [("do", "accept"), ("categoryId", o.CategoryId.ToString("D"))]);
            PostButton.Write(ref w, "/budgets", "budget.proposal_no", ButtonKind.Quiet, null, false, [("do", "dismiss"), ("categoryId", o.CategoryId.ToString("D"))]);
            w.Close(Tag.Span);
        })))).Write(ref h);
}

/// <summary>One period's budgets: its name, the total line when there is more than one budget in one currency, and the rows.</summary>
internal sealed class BudgetGroup(string period, IReadOnlyList<BudgetRow> items) : IComponent
{
    public void Write(ref Html h)
    {
        List<IComponent> body = [];
        if (items.Count > 1 && items.Select(b => b.Currency).Distinct().Count() == 1)
            body.Add(new Piece((ref Html w) =>
            {
                var currency = items[0].Currency;
                decimal Sum(Func<BudgetRow, string> f) => items.Sum(b => PlanText.Num(f(b)));
                w.Open(Tag.P); w.Class("budget-total"u8);
                w.T("budget.total", ("budgeted", PlanText.Money(w, Sum(b => b.Effective), currency)), ("spent", PlanText.Money(w, Sum(b => b.Spent), currency)), ("left", PlanText.Money(w, Sum(b => b.Left), currency)));
                // a budget whose rate is missing, or that counted spending in another currency, makes the sum incomplete: said as the row says it
                if (items.Any(b => b.State == "unknown" || b.OtherCurrencies.Count > 0)) { w.Text(" · "); w.T("budget.unknown"); }
                w.Close(Tag.P);
            }));
        body.Add(new RowList(items.Select(b => new ListRow(
            new Piece((ref Html w) => PlanText.Mark(ref w, b.Name, b.Id, "chart")), new Text(b.Name), new Text(PlanText.Period(b.PeriodStart, b.PeriodEnd)),
            b.State switch { "over" => [new Badge("budget.state_over", "danger")], "near" => [new Badge("budget.state_near", "warn")], _ => [] })
        {
            Href = "/budgets/" + b.Id.ToString("D"),
            Extra = [new Piece((ref Html w) => BudgetLine.Meter(ref w, b)), new Piece((ref Html w) => { w.Open(Tag.Span); w.Class("rm"u8); BudgetLine.Say(ref w, b); w.Close(Tag.Span); })],
        })));
        new FoldCard("budget.group." + period, [.. body]) { SubText = items.Count.ToString(CultureInfo.InvariantCulture), Open = true }.Write(ref h);
    }
}

/// <summary>"Geteilt mit mir": a full budget of somebody else with its figures (read only), a partial one with its name and period only.</summary>
internal sealed class SharedBudgets(IReadOnlyList<SharedBudgetDto> items) : IComponent
{
    public void Write(ref Html h) => new FoldCard("accounts.shared", new RowList(items.Select(b => new ListRow(
        new Piece((ref Html w) => PlanText.Mark(ref w, b.Name, b.Id, "chart")), new Text(b.Name),
        new Piece((ref Html w) =>
        {
            w.T("accounts.shared_by", "name", b.Owner); w.Text(" · "); w.T("budget.period." + b.Period);
            if (b.Visibility != "full") { w.Text(" · "); w.T("share.partial_plan"); }
        }),
        b.Visibility == "full" && b.Left is { } left && b.Currency is { } currency ? [new Piece((ref Html w) => w.Text(PlanText.Money(w, PlanText.Num(left), currency)))] : [])))) { SubText = items.Count.ToString(CultureInfo.InvariantCulture), Open = true }.Write(ref h);
}

/// <summary>The form of a budget and its translation to and from the request of the service: the scope is not in it (each kind has a page of its own, so a form never carries hundreds of check boxes).</summary>
internal static class BudgetForm
{
    public static IComponent[] Fields(FormState state, BudgetRow? b)
    {
        string Day(DateOnly? d) => d?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) ?? "";
        var currency = b?.Currency ?? "EUR";
        List<IComponent> fields =
        [
            (b is null ? new FormControl("name", "budget.name", state, maxLength: 100, start: b?.Name ?? "").Required().Autofocus() : new FormControl("name", "budget.name", state, maxLength: 100, start: b?.Name ?? "").Required()),
            new FormControl("amount", "budget.amount", state, ControlKind.Text, 30, b is null ? "" : FormAmount.Show(PlanText.Num(b.Amount), currency)).Required().Hints("off", "decimal"),
            new FormControl("currency", "budget.currency", state, maxLength: 3, start: currency).Required().Raw("characters"),
            new FormSelect("period", "budget.period", state, [.. BudgetCycle.Periods.Select(p => new Choice(p, "budget.period." + p))], b?.Period ?? "monthly"),
            new FormControl("anchorOn", "budget.first_day", state, ControlKind.Date, start: Day(b?.AnchorOn)).Hint("budget.anchor_hint"),
            new FormControl("lengthDays", "budget.length", state, ControlKind.Number, 4, b?.LengthDays?.ToString(CultureInfo.InvariantCulture) ?? "").Range("1", "3660"),
            new FormControl("startsOn", "budget.starts_on", state, ControlKind.Date, start: Day(b?.StartsOn)),
            new FormControl("endsOn", "budget.ends_on", state, ControlKind.Date, start: Day(b?.EndsOn)),
            new FormSelect("carry", "budget.carry", state, [.. BudgetCarryOver.Modes.Select(m => new Choice(m, "budget.carry." + m))], b?.Carry ?? "off"),
            new FormSelect("carryStart", "budget.carry_start", state, [.. BudgetCarryOver.Starts.Select(m => new Choice(m, "budget.carry_start." + m))], b?.CarryStart ?? "first"),
            new FormControl("carryFrom", "budget.carry_from", state, ControlKind.Date, start: Day(b?.CarryFrom)),
            new FormSwitch("isActive", "budget.active", state, b?.IsActive ?? true),
        ];
        return [.. fields];
    }

    public static BudgetRequest Read(FormData f, BudgetScope scope, out bool wrongAmount)
    {
        var currency = f.Get("currency").Trim().ToUpperInvariant();
        var amount = FormAmount.Read(f.Get("amount"), currency, out wrongAmount);
        var period = f.Get("period");
        return new BudgetRequest(f.Get("name"), amount, currency, period, PlanText.ReadDay(f.Get("anchorOn")), period == "custom" && int.TryParse(f.Get("lengthDays"), NumberStyles.None, CultureInfo.InvariantCulture, out var n) ? n : null,
            PlanText.ReadDay(f.Get("startsOn")), PlanText.ReadDay(f.Get("endsOn")), f.Get("carry"), f.Get("carryStart"), PlanText.ReadDay(f.Get("carryFrom")), f.Get("isActive") is "on" or "true" or "1", Scope(scope).Categories, scope.Accounts.ToArray(), scope.Merchants.ToArray(), scope.Collections.ToArray());
    }

    public static (ScopeCategoryRequest[] Categories, Guid[] Accounts, Guid[] Merchants, Guid[] Collections) Scope(BudgetScope s) =>
        ([.. s.Categories.Select(c => new ScopeCategoryRequest(c.Id, c.IncludeChildren))], [.. s.Accounts], [.. s.Merchants], [.. s.Collections]);

    /// <summary>What a budget is now as the request of the service, with another scope or amount (a change of one thing without the person's form).</summary>
    public static BudgetRequest Of(BudgetRow b, BudgetScope? scope = null, decimal? amount = null)
    {
        var s = Scope(scope ?? b.Scope);
        return new(b.Name, amount ?? PlanText.Num(b.Amount), b.Currency, b.Period, b.AnchorOn, b.LengthDays, b.StartsOn, b.EndsOn, b.Carry, b.CarryStart, b.CarryFrom, b.IsActive, s.Categories, s.Accounts, s.Merchants, s.Collections);
    }
}

/// <summary>A budget by hand: the form as a dialog page. What it counts is chosen on the budget's page after it is made (nothing chosen counts everything that is spent).</summary>
[Page("/budgets/new", FinanzenHost.Perm.Write)]
public sealed class BudgetNewPage(CreateBudget create) : Page
{
    public override ValueTask Load(PageContext c) => ValueTask.CompletedTask;

    public override async ValueTask<PageResult> Post(PageContext c, FormData form)
    {
        var made = await c.Run(create, BudgetForm.Read(form, BudgetScope.Everything, out var wrong));
        if (made.Ok) return PageResult.Redirect("/budgets/" + made.Value, "budget.added");
        return PageResult.From(wrong ? FormAmount.Wrong(made.Error!, "amount") : made.Error!);
    }

    public override void Define(PageBody page)
    {
        const string id = "dialog-form";
        page.Title("budget.new").AddDialog(new DialogCard("budget.new", "/budgets", [new Form("/budgets/new", BudgetForm.Fields(Form, null)) { Id = id }], [],
            [new LinkButton("/budgets", "common.cancel", ButtonKind.Quiet) { IconName = Ic.X }, new Button("common.save", ButtonKind.Primary) { IconName = Ic.Check, FormId = id }], 'm'));
    }
}

/// <summary>
/// One budget (<c>/budgets/{id}</c>), to read: what is left of its period, the small line of the last six, the bookings it counts (a part that arrives after the page, in a skeleton of its own size), and what it counts.
/// "Bearbeiten" opens the form (<see cref="BudgetEditPage"/>). Its status takes two trips (the budgets, then the rows they count) and its scope's names none of their own.
/// </summary>
[Page("/budgets/{id:guid}", FinanzenHost.Perm.Read)]
public sealed class BudgetPage(ReadBudgetDetail read) : Page
{
    private BudgetDetail _detail = null!;
    private bool _write;

    public override async ValueTask Load(PageContext c)
    {
        _write = c.Allows(FinanzenHost.Perm.Write);
        var r = await c.Run(read, new BudgetQuery(c.RouteGuid("id") ?? Guid.Empty));
        if (!r.Ok) { c.Fail(r.Error!); return; }
        _detail = r.Value;
    }

    public override void Define(PageBody page)
    {
        var b = _detail.Row;
        var n = _detail.Names;
        var history = b.History is { } h6 ? h6.Select(p => (double)PlanText.Num(p.Spent)).ToArray() : [];
        page.TitleOf(b.Name).Back("/budgets").HeadUnseen();
        List<IComponent> head = [new Card(null, new Figures(b))];
        if (history.Length > 1) head.Add(new Card("budget.spark_label", new Boxed("budget-spark", new Spark(history) { LabelKey = "budget.spark_label" })));
        var kinds = new[] { ("categories", n.Categories), ("accounts", n.Accounts), ("merchants", n.Merchants), ("collections", n.Collections) };
        var scope = new List<IComponent>();
        foreach (var (kind, names) in kinds)
            scope.Add(new LinkRow("budget.scope." + kind, names.Count == 0 ? null : string.Join(", ", names), _write ? $"/budgets/{b.Id}/scope/{kind}" : null, "budget.scope.all"));
        page.Add(new PanelRow(
            (1, new Stacked([.. head])),
            (1, new Card("budget.counted", new Deferred("/budgets/" + b.Id + "/rows", 240, 240))),
            (1, new Card("budget.scope", [.. scope]))));
        if (_write)
            page.Add(new ActionBar(null, null,
                new LinkButton($"/budgets/{b.Id}/edit", "common.edit", ButtonKind.Primary) { IconName = Ic.Edit, Dialog = true },
                new LinkButton($"/budgets/{b.Id}/suggest", "budget.suggest", ButtonKind.Outline) { IconName = Ic.Bot, Dialog = true },
                new LinkButton($"/budgets/{b.Id}/delete", "common.delete", ButtonKind.QuietDanger) { IconName = Ic.Trash, Dialog = true }) { Pill = true });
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

    /// <summary>A part in a box of a class of the app's stylesheet (a small line needs a height of its own).</summary>
    private sealed class Boxed(string cls, IComponent inner) : IComponent
    {
        public void Write(ref Html h) { h.Open(Tag.Div); h.Class(cls); inner.Write(ref h); h.Close(Tag.Div); }
    }

    /// <summary>The figures of the period in words: what is spent of what may be spent, the meter, what is left.</summary>
    private sealed class Figures(BudgetRow b) : IComponent
    {
        public void Write(ref Html h)
        {
            h.Open(Tag.Div); h.Class("budget-figures"u8);
            new RowList(new ListRow(new Piece((ref Html w) => PlanText.Mark(ref w, b.Name, b.Id, "chart")), new Text(b.Name), null)).Write(ref h);
            h.Open(Tag.Span); h.Class("muted"u8); h.Text(PlanText.Period(b.PeriodStart, b.PeriodEnd)); h.Close(Tag.Span);
            // a tap on what is spent opens the overview of the bookings it is made of
            h.Open(Tag.Strong); h.Class("budget-spent"u8);
            h.Open(Tag.A); h.Set(Attr.Href, "/overview?budget=" + b.Id.ToString("D"));
            h.T("budget.of", ("spent", PlanText.Money(h, PlanText.Num(b.Spent), b.Currency)), ("effective", PlanText.Money(h, PlanText.Num(b.Effective), b.Currency)));
            h.Close(Tag.A);
            h.Close(Tag.Strong);
            BudgetLine.Meter(ref h, b);
            h.Open(Tag.Span); h.Class("muted"u8); BudgetLine.Say(ref h, b); h.Close(Tag.Span);
            if (b.PerDay is { } perDay) { h.Open(Tag.Span); h.Class("muted"u8); h.T("budget.per_day", "amount", PlanText.Money(h, PlanText.Num(perDay), b.Currency)); h.Close(Tag.Span); }
            h.Close(Tag.Div);
        }
    }
}

/// <summary>The form of a budget as a dialog page (<c>/budgets/{id}/edit</c>).</summary>
[Page("/budgets/{id:guid}/edit", FinanzenHost.Perm.Write)]
public sealed class BudgetEditPage(ReadBudget read, UpdateBudget update) : Page
{
    private BudgetRow _row = null!;

    public override async ValueTask Load(PageContext c)
    {
        var r = await c.Run(read, new BudgetQuery(c.RouteGuid("id") ?? Guid.Empty));
        if (!r.Ok) { c.Fail(r.Error!); return; }
        _row = r.Value;
    }

    public override async ValueTask<PageResult> Post(PageContext c, FormData form)
    {
        var id = c.RouteGuid("id") ?? Guid.Empty;
        var current = await c.Run(read, new BudgetQuery(id));
        if (!current.Ok) return PageResult.Fail(current.Error!);
        var done = await c.Run(update, new BudgetChange(id, BudgetForm.Read(form, current.Value.Scope, out var wrong)));
        if (done.Ok) return PageResult.Redirect("/budgets/" + id, "budget.saved");
        return PageResult.From(wrong ? FormAmount.Wrong(done.Error!, "amount") : done.Error!);
    }

    public override void Define(PageBody page)
    {
        const string id = "dialog-form";
        var back = "/budgets/" + _row.Id;
        page.Title("plan.budgets").AddDialog(new DialogCard("plan.budgets", back, [new Form(back + "/edit", BudgetForm.Fields(Form, _row)) { Id = id }], [],
            [new LinkButton(back, "common.cancel", ButtonKind.Quiet) { IconName = Ic.X }, new Button("common.save", ButtonKind.Primary) { IconName = Ic.Check, FormId = id }], 'l'));
    }
}

/// <summary>The bookings a budget counts in its current period, as the same small day list as Buchungen: a part of the budget's page.</summary>
[Part("/budgets/{id:guid}/rows", FinanzenHost.Perm.Read)]
public sealed class BudgetRowsPart(ReadBudgetBookings read, TimeProvider time) : Part
{
    private Page<BookingDto> _page = new([], null);
    private Guid _id;

    public override async ValueTask Load(PageContext c)
    {
        _id = c.RouteGuid("id") ?? Guid.Empty;
        var r = await c.Run(read, new BudgetRowsQuery(_id, null, 30, null));
        if (!r.Ok) { c.Fail(r.Error!); return; }
        _page = r.Value;
    }

    public override IComponent Define()
    {
        if (_page.Items.Count == 0) return new EmptyState(Ic.List, "budget.counted_none");
        var rows = _page.Items.Select(b => new BRow(b, null, b.Currency, true)).ToList();
        return BookingRows.List(rows, DateOnly.FromDateTime(time.GetLocalNow().DateTime), "bb", null, null, false, null, null, dense: false);      // a narrow column: the dense row would squeeze the name away
    }
}

/// <summary>What a budget counts, one kind at a time: check boxes of what the person made (up to 500 of one kind). A category that is ticked counts with its subcategories; what was ticked before keeps its way of counting.</summary>
[Page("/budgets/{id:guid}/scope/{kind}", FinanzenHost.Perm.Write)]
public sealed class BudgetScopePage(ReadBudgetScope read, ReadBudget budget, UpdateBudget update) : Page
{
    private BudgetScopeChoices _choices = new(BudgetScope.Everything, []);
    private string _kind = "categories";
    private Guid _id;

    public override async ValueTask Load(PageContext c)
    {
        _kind = c.Route("kind") ?? "";
        _id = c.RouteGuid("id") ?? Guid.Empty;
        var r = await c.Run(read, new BudgetScopeQuery(_id, _kind));
        if (!r.Ok) { c.Fail(r.Error!); return; }
        _choices = r.Value;
    }

    public override async ValueTask<PageResult> Post(PageContext c, FormData form)
    {
        var id = c.RouteGuid("id") ?? Guid.Empty;
        _kind = c.Route("kind") ?? "";
        var shown = await c.Run(read, new BudgetScopeQuery(id, _kind));
        var row = await c.Run(budget, new BudgetQuery(id));
        if (!shown.Ok || !row.Ok) return PageResult.Fail((shown.Error ?? row.Error)!);
        var allowed = shown.Value.Choices.Select(x => new CheckRow(x.Id.ToString(), null, false, x.Name)).ToArray();
        var ticked = CheckList.Read(form, "ids", allowed).Select(Guid.Parse).ToArray();
        var s = row.Value.Scope;
        var scope = _kind switch
        {
            "categories" => s with { Categories = [.. ticked.Select(t => new ScopeCategory(t, s.Categories.FirstOrDefault(x => x.Id == t)?.IncludeChildren ?? true))] },
            "accounts" => s with { Accounts = ticked },
            "merchants" => s with { Merchants = ticked },
            _ => s with { Collections = ticked },
        };
        var done = await c.Run(update, new BudgetChange(id, BudgetForm.Of(row.Value, scope)));
        return done.Ok ? PageResult.Redirect("/budgets/" + id, "budget.saved") : PageResult.From(done.Error!);
    }

    public override void Define(PageBody page)
    {
        const string id = "dialog-form";
        var s = _choices.Scope;
        var on = _kind switch { "categories" => s.Categories.Select(x => x.Id).ToHashSet(), "accounts" => s.Accounts.ToHashSet(), "merchants" => s.Merchants.ToHashSet(), _ => s.Collections.ToHashSet() };
        var back = "/budgets/" + _id;
        var rows = _choices.Choices.Select(x => new CheckRow(x.Id.ToString(), null, on.Contains(x.Id), x.Name)).ToArray();
        page.Title("budget.scope").AddDialog(new DialogCard("budget.scope." + _kind, back, [new Notice("", new T("budget.scope_hint")),
            new Form(back + "/scope/" + _kind, new CheckList("ids", "budget.scope." + _kind, Form, rows)) { Id = id }], [],
            [new LinkButton(back, "common.cancel", ButtonKind.Quiet) { IconName = Ic.X }, new Button("common.save", ButtonKind.Primary) { IconName = Ic.Check, FormId = id }], 'm'));
    }
}

/// <summary>"Vorschlag aus meinen Ausgaben": what the budget could have been, from the closed periods before today, and a button that takes it. The periods it used are listed, so the figure can be judged.</summary>
// the budget (2 trips: it and the rows it counts) and the suggestion over the closed periods (4: the scope is checked, then the first booking and the tree, then the rows, then the rates) with the shell: a page the person opens to ask for exactly this
[Page("/budgets/{id:guid}/suggest", FinanzenHost.Perm.Write)]
[Budget(Calls = 2, Trips = 7)]
public sealed class BudgetSuggestPage(ReadBudget budget, SuggestBudget suggest, UpdateBudget update) : Page
{
    private BudgetRow _row = null!;
    private SuggestionRow? _suggestion;

    public override async ValueTask Load(PageContext c)
    {
        var r = await c.Run(budget, new BudgetQuery(c.RouteGuid("id") ?? Guid.Empty));
        if (!r.Ok) { c.Fail(r.Error!); return; }
        _row = r.Value;
        var s = await c.Run(suggest, Ask(_row));
        if (s.Ok) _suggestion = s.Value;
    }

    private static SuggestRequest Ask(BudgetRow b)
    {
        var scope = BudgetForm.Scope(b.Scope);
        return new(b.Currency, b.Period, b.AnchorOn, b.LengthDays, scope.Categories, scope.Accounts, scope.Merchants, scope.Collections);
    }

    public override async ValueTask<PageResult> Post(PageContext c, FormData form)
    {
        var id = c.RouteGuid("id") ?? Guid.Empty;
        var r = await c.Run(budget, new BudgetQuery(id));
        if (!r.Ok) return PageResult.Fail(r.Error!);
        var s = await c.Run(suggest, Ask(r.Value));
        if (!s.Ok) return PageResult.Fail(s.Error!);
        var done = await c.Run(update, new BudgetChange(id, BudgetForm.Of(r.Value, null, PlanText.Num(s.Value.Suggested))));
        return done.Ok ? PageResult.Redirect("/budgets/" + id, "budget.suggest_taken") : PageResult.Fail(done.Error!);
    }

    public override void Define(PageBody page)
    {
        const string id = "dialog-form";
        var back = "/budgets/" + _row.Id;
        List<IComponent> body = [];
        if (_suggestion is null or { PeriodsUsed: 0 }) body.Add(new Notice("", new T("budget.suggest_none")));
        else
        {
            body.Add(new SuggestionFigures(_suggestion, _row.Currency));
            body.Add(new Form("/budgets/" + _row.Id + "/suggest") { Id = id, Layout = "" });
        }
        page.Title("budget.suggest").AddDialog(new DialogCard("budget.suggest", back, [.. body], [], [new LinkButton(back, "common.cancel", ButtonKind.Quiet) { IconName = Ic.X }, .. _suggestion is { PeriodsUsed: > 0 } ? [new Button("budget.suggest_take", ButtonKind.Primary) { IconName = Ic.Check, FormId = id }] : Array.Empty<IComponent>()], 's'));
    }

    private sealed class SuggestionFigures(SuggestionRow s, string currency) : IComponent
    {
        public void Write(ref Html h)
        {
            h.Open(Tag.Strong); h.Class("budget-spent"u8); h.Text(PlanText.Money(h, PlanText.Num(s.Suggested), currency)); h.Close(Tag.Strong);
            new Muted(new Piece((ref Html mw) => { mw.T("budget.suggest_used", "n", s.PeriodsUsed.ToString(CultureInfo.InvariantCulture)); })).Write(ref h);
            new Spark([.. s.Periods.Select(p => (double)PlanText.Num(p.Spent))]) { LabelKey = "budget.spark_label" }.Write(ref h);
        }
    }
}

/// <summary>The question before a budget is deleted: the bookings it counted are not touched.</summary>
[Page("/budgets/{id:guid}/delete", FinanzenHost.Perm.Write, MaxBody = 4096)]
public sealed class BudgetDeletePage(ReadBudget read, DeleteBudget delete) : Page
{
    private BudgetRow? _budget;

    public override async ValueTask Load(PageContext c)
    {
        var r = await c.Run(read, new BudgetQuery(c.RouteGuid("id") ?? Guid.Empty));
        if (!r.Ok) { c.Fail(r.Error!); return; }
        _budget = r.Value;
    }

    public override async ValueTask<PageResult> Post(PageContext c, FormData form)
    {
        var done = await c.Run(delete, new ById(c.RouteGuid("id") ?? Guid.Empty));
        return done.Ok ? PageResult.Redirect("/budgets", "budget.deleted") : PageResult.Fail(done.Error!);
    }

    public override void Define(PageBody page) =>
        page.Title("budget.delete_title").AddDialog(new Confirm("budget.delete_title", "budget.delete_text", "name", _budget!.Name, "common.delete", $"/budgets/{_budget.Id}/delete", $"/budgets/{_budget.Id}") { IconName = Ic.Trash });
}
