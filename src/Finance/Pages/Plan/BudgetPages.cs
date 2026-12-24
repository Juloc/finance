using System.Globalization;
using Base.Core;
using Base.Service;
using Base.Ui;
using Finance.Budgets;
using Finance.Services;

namespace Finance.Pages;

/// <summary>
/// Planung › Budgets (PAGES.md, draft "Budgets A"): the figure of all budgets and their months on top, a raised row per budget with its last periods, the offers and what is shared (<see cref="BudgetsScreen"/>).
/// </summary>
// the budgets (2 trips, the shared ones with them) and the proposals (1 trip, only for a person who may write)
[Page("/budgets", FinanzenHost.Perm.Read)]
[Budget(Calls = 3, Trips = 4)]
public sealed class BudgetsPage(ReadBudgets read, ReadBudgetProposals proposals, DismissBudgetProposal dismiss, CreateBudget create) : Page
{
    private BudgetsView _view = new([], []);
    private IReadOnlyList<BudgetOffer> _offers = [];
    private bool _write;

    public override async ValueTask Load(PageContext c)
    {
        _write = c.Allows(FinanzenHost.Perm.Write);
        var r = await c.Run(read, new BudgetsQuery { ForPage = true });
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

    public override void Define(PageBody page)
    {
        page.Title("plan.budgets").HeadUnseen();
        page.Add(new PlanCapsule("budgets"));
        if (_view.Items.Count == 0 && _view.Shared.Count == 0) page.Add(new EmptyState(Ic.Clock, "budgets.empty.title", "budgets.empty.text", _write ? "/budgets/new" : null, "budget.new"));
        if (_view.Items.Count > 0 || _view.Shared.Count > 0 || (_write && _offers.Count > 0)) page.Add(new BudgetsScreen(_view, _offers, _write));
        if (_write) page.Add(new ActionBar(null, null, new LinkButton("/budgets/new", "budget.new_short", ButtonKind.Primary) { IconName = Ic.Plus, Dialog = true }));
    }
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
/// One budget (<c>/budgets/{id}</c>), to read (<see cref="BudgetScreen"/>). "Bearbeiten" opens the form (<see cref="BudgetEditPage"/>).
/// </summary>
// the figures with what the page draws (2 trips and the rates) and one for the bookings it counts
[Page("/budgets/{id:guid}", FinanzenHost.Perm.Read)]
[Budget(Calls = 3, Trips = 4)]
public sealed class BudgetPage(ReadBudgetDetail read) : Page
{
    private BudgetDetail _detail = null!;
    private bool _write;

    public override async ValueTask Load(PageContext c)
    {
        _write = c.Allows(FinanzenHost.Perm.Write);
        var r = await c.Run(read, new BudgetQuery(c.RouteGuid("id") ?? Guid.Empty) { ForPage = true });
        if (!r.Ok) { c.Fail(r.Error!); return; }
        _detail = r.Value;
    }

    public override void Define(PageBody page)
    {
        var b = _detail.Row;
        page.TitleOf(b.Name).Back("/budgets").HeadUnseen();
        page.Add(new BudgetScreen(_detail, _write));
        if (_write)
            page.Add(new ActionBar(null, null,
                new LinkButton($"/budgets/{b.Id}/edit", "common.edit", ButtonKind.Primary) { IconName = Ic.Edit, Dialog = true },
                new LinkButton($"/budgets/{b.Id}/suggest", "budget.suggest_limit", ButtonKind.Quiet) { IconName = "spark", Dialog = true },
                new LinkButton($"/budgets/{b.Id}/scope/collections", "budget.add_collections", ButtonKind.Quiet) { IconName = Ic.Folder, InMenu = true, Dialog = true },
                new LinkButton($"/budgets/{b.Id}/delete", "common.delete", ButtonKind.QuietDanger) { IconName = Ic.Trash, Dialog = true }) { Pill = true });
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
