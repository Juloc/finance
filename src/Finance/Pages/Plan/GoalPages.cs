using System.Globalization;
using Base.Core;
using Base.Service;
using Base.Ui;
using Finance.Goals;
using Finance.Services;

namespace Finance.Pages;

/// <summary>Planung › Sparziele (draft "Sparziele A"): what is saved and what a month needs on top, a card per goal, under each card what was put aside lately (<see cref="GoalsScreen"/>).</summary>
[Page("/goals", FinanzenHost.Perm.Read)]
[Budget(Calls = 2, Trips = 16)]
public sealed class GoalsPage(ReadSavingsGoals read, ReadReserve reserve, TimeProvider time) : Page
{
    private GoalsView _view = new([]);
    private Reserve? _reserve;
    private bool _write;

    public override async ValueTask Load(PageContext c)
    {
        _write = c.Allows(FinanzenHost.Perm.Write);
        var r = await c.Run(read, new None());
        if (!r.Ok) { c.Fail(r.Error!); return; }
        _view = r.Value;
        // the row is an extra: the goals are shown without it
        if ((await c.Run(reserve, new None())) is { Ok: true } held) _reserve = held.Value.Reserve;
    }

    public override void Define(PageBody page)
    {
        page.Title("plan.goals").HeadUnseen();
        page.Add(new PlanCapsule("goals"));
        if (_reserve is { } r)
            page.Add(PartRow.Rows([new PartRow(PartRow.Tile("piggy", 1), new T("reserve.title"), new Piece((ref Html h) => h.Text(r.Accounts.Count == 0 ? h.Plain("reserve.no_account") : ReserveWords.Lasts(h, r)))) { Href = ReserveWords.Href }]));
        if (_view.Goals.Count == 0) page.Add(new EmptyState(Ic.Clock, "goals.empty.title", "goals.empty.text", _write ? "/goals/new" : null, "goal.new_short"));
        else page.Add(new GoalsScreen(_view, DateOnly.FromDateTime(time.GetLocalNow().DateTime)));
        if (_write) page.Add(new ActionBar(null, null, new LinkButton("/goals/new", "goal.new_short", ButtonKind.Primary) { IconName = Ic.Plus, Dialog = true }));
    }
}

/// <summary>The form of a goal and its reading. The currency is chosen once: a goal keeps the one it was made in.</summary>
internal static class GoalForm
{
    // the piggy bank is what "none" shows, so it is not offered a second time
    public static readonly string[] Symbols = [.. Finance.Categories.CategoryDefaults.Symbols.Where(s => s != "piggy").Order(StringComparer.Ordinal)];

    public static IComponent[] Fields(FormState state, GoalRow? g)
    {
        var currency = g?.Currency ?? "EUR";
        List<IComponent> fields =
        [
            (g is null ? new FormControl("name", "goal.name", state, maxLength: SavingsGoals.MaxName, start: g?.Name ?? "").Required().Autofocus() : new FormControl("name", "goal.name", state, maxLength: SavingsGoals.MaxName, start: g?.Name ?? "").Required()),
            new AmountField("target", "goal.target", state, currency, g is null ? "" : FormAmount.Show(PlanText.Num(g.Target), currency)) { Required = true, Currencies = g is null ? AmountField.Offer([], currency) : [] },
        ];
        fields.Add(new AmountField("saved", "goal.saved", state, currency, g is null ? "" : FormAmount.Show(PlanText.Num(g.Saved), currency)) { HintKey = "goal.saved_hint" });
        fields.Add(new FormControl("due", "goal.due_field", state, ControlKind.Date, start: g?.Due?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) ?? ""));
        fields.Add(new MarkChoice(state, Symbols, icon: g?.Icon ?? "").SymbolsOnly("icon", "goal.symbol").NoneShows("piggy"));
        return [.. fields];
    }

    /// <summary>What the form says: null where a field was left empty; a field that is no number sets <paramref name="wrong"/> to its name.</summary>
    public static (string? Name, decimal? Target, string Currency, decimal? Saved, DateOnly? Due) Read(FormData f, string currency, out string? wrong)
    {
        wrong = null;
        var target = FormAmount.Read(f.Get("target"), currency, out var badTarget);
        var saved = FormAmount.Read(f.Get("saved"), currency, out var badSaved);
        if (badTarget) wrong = "target"; else if (badSaved) wrong = "saved";
        return (f.Get("name"), target, currency, saved, PlanText.ReadDay(f.Get("due")));
    }
}

/// <summary>A goal by hand: the form as a dialog page.</summary>
[Page("/goals/new", FinanzenHost.Perm.Write)]
public sealed class GoalNewPage(AddSavingsGoal add) : Page
{
    public override ValueTask Load(PageContext c) => ValueTask.CompletedTask;

    public override async ValueTask<PageResult> Post(PageContext c, FormData form)
    {
        var currency = form.Get("currency").Trim().ToUpperInvariant();
        var (name, target, _, saved, due) = GoalForm.Read(form, currency, out var wrong);
        // a text that is no number is refused as it is: it is neither "no amount" (0) nor "not given" (the old figure stays), AI-5
        if (wrong is not null) return PageResult.From(FormAmount.Refused(wrong));
        var made = await c.Run(add, new GoalAdd(name, target, currency, saved ?? 0m, due, form.Get("icon")));
        if (made.Ok) return PageResult.Redirect("/goals", "goal.added");
        return PageResult.From(made.Error!);
    }

    public override void Define(PageBody page)
    {
        const string id = "dialog-form";
        page.Title("goal.new").AddDialog(new DialogCard("goal.new", "/goals", [new Form("/goals/new", new FormGrid(GoalForm.Fields(Form, null))) { Id = id }], [],
            [new LinkButton("/goals", "common.cancel", ButtonKind.Quiet) { IconName = Ic.X }, new Button("common.save", ButtonKind.Primary) { FormId = id, IconName = Ic.Check }], 'l'));
    }
}

/// <summary>One goal, to read: what is saved, what is missing and what a month needs, the course of six months and what was put aside. "Bearbeiten" opens the form as a window (<see cref="GoalEditPage"/>). Another person's goal is "not found".</summary>
[Page("/goals/{id:guid}", FinanzenHost.Perm.Read)]
public sealed class GoalPage(ReadSavingsGoals read, TimeProvider time) : Page
{
    private const int MovesShown = 12;
    private GoalsView _view = new([]);
    private GoalRow _goal = null!;
    private bool _write;

    public override async ValueTask Load(PageContext c)
    {
        _write = c.Allows(FinanzenHost.Perm.Write);
        var r = await c.Run(read, new None());
        if (!r.Ok) { c.Fail(r.Error!); return; }
        _view = r.Value;
        if (_view.Goals.FirstOrDefault(g => g.Id == c.RouteGuid("id")) is { } goal) _goal = goal; else c.Fail(Error.NotFound());
    }

    public override void Define(PageBody page)
    {
        var g = _goal;
        var here = "/goals/" + g.Id;
        page.TitleOf(g.Name).Back("/goals").HeadUnseen();
        var screen = new GoalsScreen(_view, DateOnly.FromDateTime(time.GetLocalNow().DateTime));
        page.Add(new ResultScreen(Head(screen), [new ResultPart("goal.course", new Piece((ref Html h) => screen.CourseOf(ref h, g)))], [Moves(screen)]));
        if (_write)
            page.Add(new ActionBar(null, null, new LinkButton(here + "/edit", "common.edit", ButtonKind.Primary) { IconName = Ic.Edit, Dialog = true },
                new LinkButton(here + "/delete", "common.delete", ButtonKind.QuietDanger) { IconName = Ic.Trash, Dialog = true }) { Pill = true });
    }

    private IComponent Amount(decimal value) => new Piece((ref Html h) => h.Text(PlanText.Money(h, value, _goal.Currency)));

    private ResultHead Head(GoalsScreen screen)
    {
        var g = _goal;
        var (saved, target) = (PlanText.Num(g.Saved), PlanText.Num(g.Target));
        List<ResultFigure> figures = [new("goal.saved_sum", Amount(saved), new Piece((ref Html h) => h.T("goal.of_target", "target", PlanText.Money(h, target, g.Currency))))];
        if (saved < target) figures.Add(new("goal.missing_head", Amount(target - saved)));
        if (g.PerMonth is { } month) figures.Add(new("goal.month_needed", Amount(PlanText.Num(month)), _view.Courses.GetValueOrDefault(g.Id)?.PerMonth is { } put
            ? new Piece((ref Html h) => h.T("goal.put_now", "amount", PlanText.Money(h, put, g.Currency))) : null));
        IComponent sub = saved >= target ? new T("goal.reached_word") : g.Due is { } due ? new Say("goal.due", ("day", PlanText.Day(due))) : new T("goal.no_day");
        return new ResultHead(screen.Sign(g, size: AvatarSize.PageHead), g.Name, sub, [.. figures]);
    }

    private ResultPart Moves(GoalsScreen screen)
    {
        var moves = _view.Courses.GetValueOrDefault(_goal.Id)?.Moves ?? [];
        if (moves.Count == 0) return new ResultPart("goal.latest", new Muted("goal.no_moves"));
        return new ResultPart("goal.latest", new ResultRows(moves.Take(MovesShown).Select(m => new ResultRow(screen.Sign(_goal, m.Amount > 0 ? Ic.Plus : Ic.Minus), new Piece((ref Html h) => h.Text(screen.Day(h, m.Day))), new T("goal.by_you"),
            new Piece((ref Html h) => MoneyText.Write(ref h, m.Amount, _goal.Currency, plusSign: true)))))) { Bare = true };
    }
}

/// <summary>The form of one goal as a window (<c>/goals/{id}/edit</c>). Another person's goal is "not found".</summary>
[Page("/goals/{id:guid}/edit", FinanzenHost.Perm.Write)]
public sealed class GoalEditPage(ReadSavingsGoal read, UpdateSavingsGoal update) : Page
{
    private GoalRow _goal = null!;

    public override async ValueTask Load(PageContext c)
    {
        var r = await c.Run(read, new ById(c.RouteGuid("id") ?? Guid.Empty));
        if (!r.Ok) { c.Fail(r.Error!); return; }
        _goal = r.Value;
    }

    public override async ValueTask<PageResult> Post(PageContext c, FormData form)
    {
        var id = c.RouteGuid("id") ?? Guid.Empty;
        var current = await c.Run(read, new ById(id));
        if (!current.Ok) return PageResult.Fail(current.Error!);
        var (name, target, _, saved, due) = GoalForm.Read(form, current.Value.Currency, out var wrong);
        if (wrong is not null) return PageResult.From(FormAmount.Refused(wrong));         // AI-5: nothing is saved from a form with a wrong number
        var done = await c.Run(update, new GoalChange(id, name, target, saved ?? 0m, due, due is null, form.Get("icon")));
        if (done.Ok) return PageResult.Redirect("/goals/" + id, "goal.changed");
        return PageResult.From(done.Error!);
    }

    public override void Define(PageBody page)
    {
        const string id = "dialog-form";
        var back = "/goals/" + _goal.Id;
        page.Title("goal.edit").AddDialog(new DialogCard("goal.edit", back, [new Form(back + "/edit", new FormGrid(GoalForm.Fields(Form, _goal))) { Id = id }], [],
            [new LinkButton(back, "common.cancel", ButtonKind.Quiet) { IconName = Ic.X }, new Button("common.save", ButtonKind.Primary) { FormId = id, IconName = Ic.Check }], 'l'));
    }
}

/// <summary>The question before a goal is deleted. It only removes the goal: no money is touched.</summary>
[Page("/goals/{id:guid}/delete", FinanzenHost.Perm.Write, MaxBody = 4096)]
public sealed class GoalDeletePage(ReadSavingsGoal read, DeleteSavingsGoal delete) : Page
{
    private GoalRow? _goal;

    public override async ValueTask Load(PageContext c)
    {
        var r = await c.Run(read, new ById(c.RouteGuid("id") ?? Guid.Empty));
        if (!r.Ok) { c.Fail(r.Error!); return; }
        _goal = r.Value;
    }

    public override async ValueTask<PageResult> Post(PageContext c, FormData form)
    {
        var done = await c.Run(delete, new ById(c.RouteGuid("id") ?? Guid.Empty));
        return done.Ok ? PageResult.Redirect("/goals", "goal.deleted") : PageResult.Fail(done.Error!);
    }

    public override void Define(PageBody page) =>
        page.Title("goal.delete_title").AddDialog(new Confirm("goal.delete_title", "goal.delete_text", "name", _goal!.Name, "common.delete", $"/goals/{_goal.Id}/delete", $"/goals/{_goal.Id}") { IconName = Ic.Trash });
}
