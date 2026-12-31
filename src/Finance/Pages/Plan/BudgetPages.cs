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
public sealed class BudgetsPage(ReadBudgets read, ReadBudgetProposals proposals, DismissBudgetProposal dismiss, CreateBudget create, Finance.Banks.BankPictures pictures) : Page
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
        if (_write && await c.Run(proposals, new BudgetOffersQuery()) is { Ok: true } offered) _offers = offered.Value;
    }

    public override async ValueTask<PageResult> Post(PageContext c, FormData form)
    {
        if (!Guid.TryParse(form.Get("categoryId"), out var category)) return PageResult.Fail(Error.Invalid("invalid", "The request is not valid."));
        switch (form.Get("do"))
        {
            case "accept":
            {
                // found again by its category: the list may have changed since the page drew it, and the amount is the server's, never the form's
                var offered = await c.Run(proposals, new BudgetOffersQuery());
                if (!offered.Ok) return PageResult.Fail(offered.Error!);
                if (offered.Value.FirstOrDefault(o => o.CategoryId == category) is not { } o) return PageResult.Redirect("/budgets", "err.budget.proposal_gone");
                var made = await c.Run(create, BudgetOffersPage.Request(o, o.Amount));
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
        if (_view.Items.Count == 0 && _view.Shared.Count == 0) page.Add(new EmptyState(Ic.Clock, "budgets.empty.title", "budgets.empty.text", !_write ? null : _offers.Count > 0 ? BudgetOffersPage.Address : "/budgets/new", _offers.Count > 0 ? "budget.offers_see" : "budget.new"));
        if (_view.Items.Count > 0 || _view.Shared.Count > 0 || (_write && _offers.Any(o => o.Regular))) page.Add(new BudgetsScreen(_view, BudgetProposals.First(_offers), _write, pictures));
        if (_write)
            page.Add(new ActionBar(null, null,
                [new LinkButton("/budgets/new", "budget.new_short", ButtonKind.Primary) { IconName = Ic.Plus, Dialog = true },
                .. _offers.Count > 0 ? [new LinkButton(BudgetOffersPage.Address, "budget.proposals", ButtonKind.Quiet) { IconName = Ic.Spark }] : Array.Empty<IComponent>(),
                .. _view.Items.Any(b => b.IsActive) ? [new LinkButton(BudgetAccountsPage.Address, "budget.many_accounts", ButtonKind.Quiet) { IconName = "bank", InMenu = true, Dialog = true }] : Array.Empty<IComponent>()]) { Pill = true });
    }
}

/// <summary>
/// One budget (<c>/budgets/{id}</c>), to read (<see cref="BudgetScreen"/>). "Bearbeiten" opens the form (<see cref="BudgetEditPage"/>).
/// </summary>
// the figures with what the page draws (2 trips and the rates) and one for the bookings it counts
[Page("/budgets/{id:guid}", FinanzenHost.Perm.Read)]
[Budget(Calls = 3, Trips = 4)]
public sealed class BudgetPage(ReadBudgetDetail read, UndoBudgetRest undo, Finance.Banks.BankPictures pictures) : Page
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

    /// <summary>The rest of a period is taken back out of its savings goal.</summary>
    public override async ValueTask<PageResult> Post(PageContext c, FormData form)
    {
        var id = c.RouteGuid("id") ?? Guid.Empty;
        if (PlanText.ReadDay(form.Get("rest")) is not { } start) return PageResult.Fail(Error.Invalid("invalid", "The request is not valid."));
        var done = await c.Run(undo, new BudgetRestQuery(id, start));
        return done.Ok ? PageResult.Redirect("/budgets/" + id, "budget.rest_taken") : PageResult.Fail(done.Error!);
    }

    public override void Define(PageBody page)
    {
        var b = _detail.Row;
        page.TitleOf(b.Name).Back("/budgets").HeadUnseen();
        page.Add(new BudgetScreen(_detail, _write, pictures));
        if (_write)
            page.Add(new ActionBar(null, null,
                [new LinkButton($"/budgets/{b.Id}/edit", "common.edit", ButtonKind.Primary) { IconName = Ic.Edit, Dialog = true },
                .. b.Period == "project" ? Array.Empty<IComponent>() : [new LinkButton($"/budgets/{b.Id}/suggest", "budget.suggest_limit", ButtonKind.Quiet) { IconName = "spark", Dialog = true }],
                new LinkButton($"/budgets/{b.Id}/scope/collections", "budget.add_collections", ButtonKind.Quiet) { IconName = Ic.Folder, InMenu = true, Dialog = true },
                new LinkButton($"/budgets/{b.Id}/delete", "common.delete", ButtonKind.QuietDanger) { IconName = Ic.Trash, Dialog = true }]) { Pill = true });
    }
}

/// <summary>
/// What a budget counts, one kind at a time. Categories and accounts have the field of the budget's window (<see cref="BudgetScopeFields"/>); merchants and collections check boxes of what the person made (up to 500 of one kind).
/// </summary>
[Page("/budgets/{id:guid}/scope/{kind}", FinanzenHost.Perm.Write)]
public sealed class BudgetScopePage(ReadBudgetScope read, ReadBudget budget, ReadBudgetForm offer, UpdateBudget update, Finance.Banks.BankPictures pictures) : Page
{
    private BudgetScopeChoices _choices = new(BudgetScope.Everything, []);
    private BudgetFormChoices _offer = new([], [], null, []);
    private string _kind = "categories";
    private Guid _id;

    private bool Field => _kind is BudgetScopeFields.Categories or BudgetScopeFields.Accounts;

    public override async ValueTask Load(PageContext c)
    {
        _kind = c.Route("kind") ?? "";
        _id = c.RouteGuid("id") ?? Guid.Empty;
        var r = await c.Run(read, new BudgetScopeQuery(_id, _kind));
        if (!r.Ok) { c.Fail(r.Error!); return; }
        _choices = r.Value;
        if (!Field) return;
        var o = await c.Run(offer, new None());
        if (!o.Ok) { c.Fail(o.Error!); return; }
        _offer = o.Value;
    }

    public override async ValueTask<PageResult> Post(PageContext c, FormData form)
    {
        var id = c.RouteGuid("id") ?? Guid.Empty;
        _kind = c.Route("kind") ?? "";
        var shown = await c.Run(read, new BudgetScopeQuery(id, _kind));
        var row = await c.Run(budget, new BudgetQuery(id));
        if (!shown.Ok || !row.Ok) return PageResult.Fail((shown.Error ?? row.Error)!);
        var s = row.Value.Scope;
        List<(string Field, string Code)> wrong = [];
        if (Field)
        {
            var o = await c.Run(offer, new None());
            if (!o.Ok) return PageResult.Fail(o.Error!);
            s = _kind == BudgetScopeFields.Categories ? s with { Categories = BudgetScopeFields.ReadCategories(form, o.Value.Categories, s.Categories, wrong) }
                : s with { Accounts = BudgetScopeFields.ReadAccounts(form, o.Value.Accounts, s.Accounts, wrong) };
        }
        else
        {
            var allowed = shown.Value.Choices.Select(x => new CheckRow(x.Id.ToString(), null, false, x.Name)).ToArray();
            var ticked = CheckList.Read(form, "ids", allowed).Select(Guid.Parse).ToArray();
            s = _kind == "merchants" ? s with { Merchants = ticked } : s with { Collections = ticked };
        }
        if (wrong.Count > 0) return PageResult.From(BudgetForm.Named(null, row.Value.Period, wrong));
        var done = await c.Run(update, new BudgetChange(id, BudgetForm.Of(row.Value, s)));
        return done.Ok ? PageResult.Redirect("/budgets/" + id, "budget.saved") : PageResult.From(done.Error!);
    }

    public override void Define(PageBody page)
    {
        const string id = "dialog-form";
        var s = _choices.Scope;
        var back = "/budgets/" + _id;
        IComponent field;
        if (_kind == BudgetScopeFields.Categories) field = BudgetScopeFields.CategoryField(Form, _offer.Categories, s.Categories);
        else if (_kind == BudgetScopeFields.Accounts) field = BudgetScopeFields.AccountField(Form, _offer.Accounts, s.Accounts, s.Accounts, pictures);
        else
        {
            var on = (_kind == "merchants" ? s.Merchants : s.Collections).ToHashSet();
            field = new CheckList("ids", "budget.scope." + _kind, Form, [.. _choices.Choices.Select(x => new CheckRow(x.Id.ToString(), null, on.Contains(x.Id), x.Name))]);
        }
        page.Title("budget.scope").AddDialog(new DialogCard("budget.scope." + _kind, back, [new Notice("", new T("budget.scope_hint")),
            new Form(back + "/scope/" + _kind, field) { Id = id }], [],
            [new LinkButton(back, "common.cancel", ButtonKind.Quiet) { IconName = Ic.X }, new Button("common.save", ButtonKind.Primary) { IconName = Ic.Check, FormId = id }], 'm'));
    }
}

/// <summary>"Konten für mehrere Budgets": the active budgets to tick (none at first), each with the accounts it has now, and one choice of accounts for all the ticked ones; the message takes it back.</summary>
[Page(Address, FinanzenHost.Perm.Write)]
[Budget(Trips = 4)]    // the budgets (their counted rows need the budgets read first) and the choices of the form
public sealed class BudgetAccountsPage(ReadBudgets read, ReadBudgetForm offer, SetBudgetAccounts set, UndoBudgetAccounts undo, Finance.Banks.BankPictures pictures) : Page
{
    public const string Address = "/budgets/accounts";
    private const string Ticks = "budgets", FormId = "dialog-form";

    private IReadOnlyList<BudgetRow> _budgets = [];
    private BudgetsLook? _look;
    private BudgetFormChoices _offer = new([], [], null, []);

    public override async ValueTask Load(PageContext c)
    {
        var r = await c.Run(read, new BudgetsQuery { ForPage = true });
        var o = await c.Run(offer, new None());
        if (!r.Ok || !o.Ok) { c.Fail((r.Error ?? o.Error)!); return; }
        (_budgets, _look, _offer) = ([.. r.Value.Items.Where(b => b.IsActive)], r.Value.Look, o.Value);
    }

    public override async ValueTask<PageResult> Post(PageContext c, FormData form)
    {
        if (c.Query("undo") is { } made)
        {
            var back = await c.Run(undo, new BudgetsMade(long.TryParse(made, NumberStyles.None, CultureInfo.InvariantCulture, out var at) ? at : 0));
            return back.Ok || back.Error!.Kind == ErrorKind.NotFound ? PageResult.Redirect("/budgets", back.Ok ? "budget.accounts_undone" : "budget.accounts_undone_gone") : PageResult.Fail(back.Error);
        }
        var o = await c.Run(offer, new None());
        if (!o.Ok) return PageResult.Fail(o.Error!);
        List<(string Field, string Code)> wrong = [];
        var accounts = BudgetScopeFields.ReadAccounts(form, o.Value.Accounts, [], wrong);
        var sent = form.GetAll(Ticks);
        var budgets = sent.Select(x => Guid.TryParse(x, out var g) ? g : Guid.Empty).Distinct().ToArray();
        if (sent.Count == 0) wrong.Add((Ticks, "budget.none_ticked"));
        if (wrong.Count > 0) return PageResult.From(Error.Invalid("invalid", "The request is not valid.") with { Fields = wrong.ToDictionary(x => x.Field, x => x.Code) });
        var done = await c.Run(set, new BudgetAccountsRequest(budgets, accounts));
        return done.Ok
            ? PageResult.Redirect("/budgets", budgets.Length == 1 ? "budget.saved" : "budget.accounts_saved", [("n", budgets.Length)], new HintAction(Address + "?undo=" + done.Value.ToString(CultureInfo.InvariantCulture), "common.undo", Post: true))
            : PageResult.From(done.Error!);
    }

    public override void Define(PageBody page)
    {
        var names = _offer.Accounts.ToDictionary(a => a.Id, a => a.Name);
        var budgets = new Piece((ref Html h) =>
        {
            List<PickRow> rows = [];
            foreach (var b in _budgets)
            {
                var sign = _look?.Signs.GetValueOrDefault(b.Id) ?? new BudgetSign(null, null);
                rows.Add(new PickRow(b.Id.ToString(), b.Name)
                {
                    Icon = sign.Icon is { } icon && IconSprite.Has(icon) ? icon : "chart", Colour = BudgetPieces.Colour(b.Id, sign),
                    Sub = b.Scope.Accounts.Count == 0 ? h.Plain("accounts.all_chosen") : string.Join(", ", b.Scope.Accounts.Select(a => names.GetValueOrDefault(a)).Where(n => n is not null)),
                });
            }
            new CheckTree(Ticks, "plan.budgets", rows) { State = Form }.Write(ref h);
        });
        page.Title("budget.many_accounts").AddDialog(new DialogCard("budget.many_accounts", "/budgets",
            [new Form(Address, BudgetScopeFields.AccountField(Form, _offer.Accounts, _offer.UsualAccounts, [], pictures), budgets) { Id = FormId }], [],
            [new LinkButton("/budgets", "common.cancel", ButtonKind.Quiet) { IconName = Ic.X }, new Button("common.save", ButtonKind.Primary) { IconName = Ic.Check, FormId = FormId }], 'm'));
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
