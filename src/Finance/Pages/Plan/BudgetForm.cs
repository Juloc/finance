using System.Globalization;
using Base.Core;
using Base.Service;
using Base.Ui;
using Finance.Budgets;
using Finance.Services;

namespace Finance.Pages;

/// <summary>
/// The form of a budget (PAGES.md): the time over the whole width, because it decides what the form asks for; under it at the left what the budget is, at the right what happens at its end. What a budget counts is chosen on pages of its own;
/// only a new one asks for its first category here.
/// </summary>
internal sealed class BudgetForm(FormState state, BudgetRow? row, BudgetFormChoices choices, DateOnly today, bool looks, string action) : IComponent
{
    public const string FormId = "dialog-form";

    /// <summary>What the kind "other" stands for: the rhythms that have no tile.</summary>
    private static readonly string[] Tiles = ["monthly", "pay_cycle", "yearly", "project"], Rhythms = ["weekly", "biweekly", "quarterly", "custom"];
    private const string Other = "other", Nothing = "none", Collect = "collect", Goal = "goal";

    /// <summary>The names of the fields that differ from the ones of the service, for its errors.</summary>
    private static readonly (string Kind, string Service, string Field)[] Renamed = [("pay_cycle", "anchorOn", "payDay"), ("project", "startsOn", "firstDay"), ("project", "endsOn", "lastDay"), ("", "period", "kind"), ("", "carryCap", "cap"), ("", "restGoalId", "goal")];

    public FormState State => state;
    public bool IsNew => row is null;

    public void Write(ref Html h)
    {
        h.Use("p/BudgetForm.css");
        new Form(action, Body(), More()) { Id = FormId }.Write(ref h);
    }

    private IComponent Body()
    {
        // the conditions are registered as the page is built, before the choices that mark them are written (ShownWhen)
        IComponent[] time = [PayDay(), Span(), Rhythm()];
        var end = End();
        return new Piece((ref Html h) =>
        {
            h.Open(Tag.Div); h.Class("bf"u8);
            new El(Tag.Div, [new El(Tag.Div, Kinds()).Class("bf-kinds"), .. time]).Class("bf-col").Write(ref h);
            h.Open(Tag.Div); h.Class("bf-cols"u8);
            new El(Tag.Div, [Name(), Amount(), .. IsNew ? new IComponent[] { Category() } : []]).Class("bf-col").Write(ref h);
            new BudgetGround("budget.at_end", end).Write(ref h);
            h.Close(Tag.Div);
            h.Close(Tag.Div);
        });
    }

    private static string Iso(DateOnly? d) => d?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) ?? "";
    private string Currency => row?.Currency ?? "EUR";
    public string Sign => MoneyText.Sign(Currency);
    private string Period => row?.Period ?? "monthly";
    private string KindNow => Tiles.Contains(Period) ? Period : Other;
    private string RestNow => row is null ? Nothing : row.RestGoalId is not null ? Goal : row.Carry is "positive" or "full" ? Collect : Nothing;

    // ---- the fields, each once, for either version

    private FormControl Name()
    {
        var field = new FormControl("name", "budget.name", state, maxLength: 100, start: row?.Name ?? "").Required().Hints("off");
        return IsNew ? field.Placeholder("budget.name_example").Autofocus() : field;
    }

    private AmountField Amount() => new("amount", "budget.amount_most", state, Currency, row is null ? "" : FormAmount.Easy(PlanText.Num(row.Amount), Currency)) { Required = true, Currencies = AmountField.Offer(choices.Currencies, Currency) };

    private PickField Category() => Picks.Category("category", "budget.category", state, choices.Categories, null, "budget.category_all", looks: looks);

    private ChoiceTiles Kinds() => new("kind", "budget.kind", state,
    [
        new("monthly", "budget.kind.monthly") { Icon = Ic.Calendar, Cat = 5 }, new("pay_cycle", "budget.kind.pay_cycle") { Icon = Ic.Coin, Cat = 2 }, new("yearly", "budget.kind.yearly") { Icon = Ic.Repeat, Cat = 6 },
        new("project", "budget.kind.project") { Icon = Ic.Flag, Cat = 1 }, new(Other, "budget.kind.other") { Icon = Ic.Sliders, Cat = 9 },
    ], KindNow);

    public IComponent PayDay()
    {
        // the last pay day the person's salary contract says; without one the person writes it
        DateOnly? known = choices.PayDay is { } day ? BudgetCycle.Resolve("pay_cycle", new DateOnly(2000, 1, Math.Clamp(day, 1, 31)), null).Current(today).Start : null;
        var start = row is { Period: "pay_cycle" } ? row.AnchorOn : known;
        return new ShownWhen(state, "kind", ["pay_cycle"], new FormControl("payDay", "budget.pay_day_last", state, ControlKind.Date, start: Iso(start)).Hint(known is null ? "budget.pay_day_hint" : "budget.pay_day_known"));
    }

    public IComponent Span()
    {
        var project = row is { Period: "project" };
        return new ShownWhen(state, "kind", ["project"], new FormGrid(
            new FormControl("firstDay", "budget.project_first", state, ControlKind.Date, start: Iso(project ? row!.StartsOn : today)),
            new FormControl("lastDay", "budget.project_last", state, ControlKind.Date, start: Iso(project ? row!.EndsOn : null))));
    }

    public IComponent Rhythm()
    {
        var other = KindNow == Other;
        var length = new ShownWhen(state, "rhythm", ["custom"], new FormControl("lengthDays", "budget.length", state, ControlKind.Number, 4, row?.LengthDays is { } days && other ? days.ToString(CultureInfo.InvariantCulture) : "").Range("1", "3660"));
        return new ShownWhen(state, "kind", [Other],
            new FormSelect("rhythm", "budget.period", state, [.. Rhythms.Select(p => new Choice(p, "budget.period." + p))], other ? Period : "weekly") { Dropdown = true },
            new FormControl("anchorOn", "budget.first_day", state, ControlKind.Date, start: Iso(other ? row!.AnchorOn : null)).Hint("budget.anchor_hint"), length);
    }

    public IComponent RestKeys() => new FormSegmented("rest", "budget.rest", state, RestChoices, RestNow);

    private static Choice[] RestChoices => [new(Nothing, "budget.rest.none", Ic.X), new(Collect, "budget.rest.collect", Sym.Arrows), new(Goal, "budget.rest.goal", Sym.Piggy)];

    private AmountField Cap() => new("cap", "budget.cap", state, Currency, row?.CarryCap is { } cap ? FormAmount.Easy(PlanText.Num(cap), Currency) : "") { HintKey = "budget.cap_hint" };

    /// <summary>The goal the rest goes to, or, without one, the way to make one.</summary>
    public IComponent GoalList() => choices.Goals.Count == 0
        ? new EmptyState(Sym.Piggy, "budget.goal_none", null, "/goals/new", "goal.new") { Compact = true }
        : new FormSelect("goal", "budget.goal", state, [.. choices.Goals.Select(g => new Choice(g.Id.ToString("D"), "", Text: g.Currency == Currency ? g.Name : g.Name + " · " + g.Currency))], row?.RestGoalId?.ToString("D") ?? "") { Dropdown = true }.Hint("budget.goal_hint");

    public FormSwitch Over() => new("over", "budget.over_off", state, row?.Carry is "negative" or "full");

    /// <summary>What happens at the end: the rest with its choice, and what was spent too much. A project ends once and has none of it.</summary>
    private El End() => new El(Tag.Div,
        new ShownWhen(state, "kind", ["project"], RestKeys(), new ShownWhen(state, "rest", [Collect], Cap()), new ShownWhen(state, "rest", [Goal], GoalList()), Over()) { Not = true },
        new ShownWhen(state, "kind", ["project"], new Muted(new T("budget.project_hint")))).Class("bf-col");

    private FoldCard More()
    {
        string[] folded = ["startsOn", "endsOn", "carryStart", "carryFrom"];
        var project = row is { Period: "project" };
        var from = new ShownWhen(state, "carryStart", ["from_date"], new FormControl("carryFrom", "budget.carry_from", state, ControlKind.Date, start: Iso(row?.CarryFrom)));
        List<IComponent> fields =
        [
            new ShownWhen(state, "kind", ["project"], new FormControl("startsOn", "budget.starts_on", state, ControlKind.Date, start: Iso(project ? null : row?.StartsOn))) { Not = true },
            new ShownWhen(state, "kind", ["project"], new FormControl("endsOn", "budget.ends_on", state, ControlKind.Date, start: Iso(project ? null : row?.EndsOn))) { Not = true },
            new ShownWhen(state, "kind", ["project"], new FormSelect("carryStart", "budget.carry_start", state, [.. BudgetCarryOver.Starts.Select(m => new Choice(m, "budget.carry_start." + m))], row?.CarryStart ?? "first") { Dropdown = true }, from) { Not = true },
        ];
        if (row is not null) fields.Add(new FormSwitch("isActive", "budget.active", state, row.IsActive));
        return new FoldCard("form.more", new FormGrid([.. fields])) { SubKey = "budget.more_sub", Open = folded.Any(f => state.Error(f) is not null) };
    }

    // ---- what was posted

    /// <summary>The request of the service from what was posted. <paramref name="wrong"/>: the fields whose text is no value, or that the choice beside them asks for.</summary>
    public static BudgetRequest Read(FormData f, BudgetRow? row, out List<(string Field, string Code)> wrong)
    {
        wrong = [];
        var currency = f.Get("currency").Trim().ToUpperInvariant();
        var amount = FormAmount.Read(f.Get("amount"), currency, out var bad);
        if (bad) wrong.Add(("amount", Validator.NotValid));
        var kind = f.Get("kind");
        var period = kind == Other ? f.Get("rhythm") : kind;
        var project = period == "project";
        var rest = project ? Nothing : f.Get("rest");
        decimal? cap = null;
        if (rest == Collect && (cap = FormAmount.Read(f.Get("cap"), currency, out bad)) is null && bad) wrong.Add(("cap", Validator.NotValid));
        Guid? goal = rest == Goal && Guid.TryParse(f.Get("goal"), out var g) ? g : null;
        if (rest == Goal && goal is null) wrong.Add(("goal", Validator.Required));
        var over = !project && On(f, "over");
        var carry = (rest == Collect, over) switch { (true, true) => "full", (true, false) => "positive", (false, true) => "negative", _ => "off" };
        // only the fields that are shown count: the others are sent too, hidden
        var anchor = PlanText.ReadDay(f.Get(period == "pay_cycle" ? "payDay" : "anchorOn"));
        var scope = Scope(row?.Scope ?? (Guid.TryParse(f.Get("category"), out var category) ? BudgetScope.Everything with { Categories = [new ScopeCategory(category, true)] } : BudgetScope.Everything));
        return new BudgetRequest(f.Get("name"), amount, currency, period, period is "monthly" or "yearly" or "project" ? null : anchor, period == "custom" && int.TryParse(f.Get("lengthDays"), NumberStyles.None, CultureInfo.InvariantCulture, out var n) ? n : null,
            PlanText.ReadDay(f.Get(project ? "firstDay" : "startsOn")), PlanText.ReadDay(f.Get(project ? "lastDay" : "endsOn")), carry, project ? "first" : f.Get("carryStart"), project ? null : PlanText.ReadDay(f.Get("carryFrom")), row is null || On(f, "isActive"),
            scope.Categories, scope.Accounts, scope.Merchants, scope.Collections, cap, goal);
    }

    private static bool On(FormData f, string name) => f.Get(name) is "on" or "true" or "1";

    /// <summary>The errors under the names the form gives its fields, with what <see cref="Read"/> found itself.</summary>
    public static Error Named(Error? error, string? period, List<(string Field, string Code)> wrong)
    {
        var fields = new Dictionary<string, string>();
        foreach (var (name, code) in error?.Fields ?? new Dictionary<string, string>())
            fields[Renamed.FirstOrDefault(r => r.Service == name && (r.Kind == "" || r.Kind == period)).Field ?? name] = code;
        foreach (var (field, code) in wrong) fields[field] = code;
        return (error ?? FormAmount.Refused("amount")) with { Fields = fields };
    }

    public static (ScopeCategoryRequest[] Categories, Guid[] Accounts, Guid[] Merchants, Guid[] Collections) Scope(BudgetScope s) =>
        ([.. s.Categories.Select(c => new ScopeCategoryRequest(c.Id, c.IncludeChildren))], [.. s.Accounts], [.. s.Merchants], [.. s.Collections]);

    /// <summary>What a budget is now as the request of the service, with another scope or amount (a change of one thing without the person's form).</summary>
    public static BudgetRequest Of(BudgetRow b, BudgetScope? scope = null, decimal? amount = null)
    {
        var s = Scope(scope ?? b.Scope);
        return new(b.Name, amount ?? PlanText.Num(b.Amount), b.Currency, b.Period, b.AnchorOn, b.LengthDays, b.StartsOn, b.EndsOn, b.Carry, b.CarryStart, b.CarryFrom, b.IsActive, s.Categories, s.Accounts, s.Merchants, s.Collections,
            b.CarryCap is { } cap ? PlanText.Num(cap) : null, b.RestGoalId);
    }
}

/// <summary>What belongs together in the form, on a card of its own with its heading.</summary>
internal sealed class BudgetGround(string? key, params IComponent[] parts) : IComponent
{
    public void Write(ref Html h)
    {
        h.Open(Tag.Section); h.Class("card"u8); h.Class("pad"u8); h.Class("bf-ground"u8);
        if (key is not null) { h.Open(Tag.H3); h.T(key); h.Close(Tag.H3); }
        foreach (var p in parts) p.Write(ref h);
        h.Close(Tag.Section);
    }
}

/// <summary>The window of the form, new or changed: what both pages share.</summary>
public abstract class BudgetFormPage(ReadBudgetForm offer, TimeProvider time) : Page
{
    private BudgetFormChoices _choices = new([], [], null, []);
    private bool _admin;

    protected async ValueTask Begin(PageContext c)
    {
        _admin = c.Allows(FinanzenHost.Perm.Admin);
        var r = await c.Run(offer, new None());
        if (!r.Ok) { c.Fail(r.Error!); return; }
        _choices = r.Value;
    }

    private protected DialogCard Window(string titleKey, string action, string back, BudgetRow? row) => new(titleKey, back,
        [new BudgetForm(Form, row, _choices, DateOnly.FromDateTime(time.GetLocalNow().DateTime), _admin, action)], [],
        [new LinkButton(back, "common.cancel", ButtonKind.Quiet) { IconName = Ic.X }, new Button("common.save", ButtonKind.Primary) { IconName = Ic.Check, FormId = BudgetForm.FormId }], 'l');
}

/// <summary>A budget by hand. Its first category is chosen here, everything else it may count on its own page.</summary>
[Page("/budgets/new", FinanzenHost.Perm.Write)]
public sealed class BudgetNewPage(CreateBudget create, ReadBudgetForm offer, TimeProvider time) : BudgetFormPage(offer, time)
{
    public override ValueTask Load(PageContext c) => Begin(c);

    public override async ValueTask<PageResult> Post(PageContext c, FormData form)
    {
        var request = BudgetForm.Read(form, null, out var wrong);
        if (wrong.Count > 0) return PageResult.From(BudgetForm.Named(null, request.Period, wrong));
        var made = await c.Run(create, request);
        return made.Ok ? PageResult.Redirect("/budgets/" + made.Value, "budget.added") : PageResult.From(BudgetForm.Named(made.Error!, request.Period, wrong));
    }

    public override void Define(PageBody page) => page.Title("budget.new").AddDialog(Window("budget.new", "/budgets/new", "/budgets", null));
}

/// <summary>The form of a budget as a dialog page (<c>/budgets/{id}/edit</c>).</summary>
// the budget (2 trips) and what the form offers
[Page("/budgets/{id:guid}/edit", FinanzenHost.Perm.Write)]
[Budget(Calls = 3, Trips = 5)]
public sealed class BudgetEditPage(ReadBudget read, UpdateBudget update, ReadBudgetForm offer, TimeProvider time) : BudgetFormPage(offer, time)
{
    private BudgetRow _row = null!;

    public override async ValueTask Load(PageContext c)
    {
        var r = await c.Run(read, new BudgetQuery(c.RouteGuid("id") ?? Guid.Empty));
        if (!r.Ok) { c.Fail(r.Error!); return; }
        _row = r.Value;
        await Begin(c);
    }

    public override async ValueTask<PageResult> Post(PageContext c, FormData form)
    {
        var id = c.RouteGuid("id") ?? Guid.Empty;
        var current = await c.Run(read, new BudgetQuery(id));
        if (!current.Ok) return PageResult.Fail(current.Error!);
        var request = BudgetForm.Read(form, current.Value, out var wrong);
        if (wrong.Count > 0) return PageResult.From(BudgetForm.Named(null, request.Period, wrong));
        var done = await c.Run(update, new BudgetChange(id, request));
        return done.Ok ? PageResult.Redirect("/budgets/" + id, "budget.saved") : PageResult.From(BudgetForm.Named(done.Error!, request.Period, wrong));
    }

    public override void Define(PageBody page) => page.Title("budget.edit").AddDialog(Window("budget.edit", "/budgets/" + _row.Id + "/edit", "/budgets/" + _row.Id, _row));
}
