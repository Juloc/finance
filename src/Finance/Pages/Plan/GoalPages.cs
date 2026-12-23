using System.Globalization;
using Base.Core;
using Base.Service;
using Base.Ui;
using Finance.Goals;
using Finance.Services;

namespace Finance.Pages;

/// <summary>A goal's figures in words: "1.240,00 € von 3.000,00 €" and, when it has a day, "bis 31.03.2027 · 147,00 € im Monat". The meter stops at the target; the percent in the row is exact.</summary>
internal static class GoalLine
{
    public static void Meter(ref Html h, GoalRow g)
    {
        var target = (double)PlanText.Num(g.Target);
        new Meter(Math.Min((double)PlanText.Num(g.Saved), target), target) { Tone = g.Percent >= 100 ? "ok" : "", LabelKey = "goal.meter", Bare = true }.Write(ref h);
    }

    public static void Say(ref Html h, GoalRow g)
    {
        h.T("goal.of", ("saved", PlanText.Money(h, PlanText.Num(g.Saved), g.Currency)), ("target", PlanText.Money(h, PlanText.Num(g.Target), g.Currency)));
        if (g.PerMonth is { } perMonth) { h.Text(" · "); h.T("goal.per_month", "amount", PlanText.Money(h, PlanText.Num(perMonth), g.Currency)); }
        else if (g.Percent >= 100) { h.Text(" · "); h.T("goal.reached"); }
    }
}

/// <summary>Planung › Sparziele: a row per goal with its mark, the meter of what is saved against the target and the words; a row opens the goal on its own address.</summary>
[Page("/goals", FinanzenHost.Perm.Read)]
public sealed class GoalsPage(ReadSavingsGoals read) : Page
{
    private GoalsView _view = new([]);
    private bool _write;

    public override async ValueTask Load(PageContext c)
    {
        _write = c.Allows(FinanzenHost.Perm.Write);
        var r = await c.Run(read, new None());
        if (!r.Ok) { c.Fail(r.Error!); return; }
        _view = r.Value;
    }

    private NumberStrip Totals(in Html h)
    {
        var currency = _view.Goals[0].Currency;
        return new NumberStrip("goals.list",
            new NumberBox("coins", PlanText.Money(h, _view.Goals.Sum(g => PlanText.Num(g.Saved)), currency), "goal.saved") { Sub = h.Plain("goal.target_sum").Replace("{target}", PlanText.Money(h, _view.Goals.Sum(g => PlanText.Num(g.Target)), currency), StringComparison.Ordinal) },
            new NumberBox("clock", PlanText.Money(h, _view.Goals.Sum(g => g.PerMonth is { } m ? PlanText.Num(m) : 0), currency), "goal.month_needed"));
    }

    public override void Define(PageBody page)
    {
        page.Title("plan.goals").WithoutHead().Add(new HiddenHeading("plan.goals"));
        page.Add(new PlanCapsule("goals"));
        if (_view.Goals.Count == 0) page.Add(new EmptyState(Ic.Clock, "goals.empty.title", "goals.empty.text", _write ? "/goals/new" : null, "goal.new_short"));
        else
        {
            // what is saved and what a month needs, per currency (never added across currencies); the goals as cards, three beside each other on a wide screen
            if (_view.Goals.Select(g => g.Currency).Distinct().Count() == 1) page.Add(new Piece((ref Html w) => Totals(w).Write(ref w)));
            foreach (var row in _view.Goals.Chunk(3))
                page.Add(new PanelRow([.. row.Select(g => (1, (IComponent)new GoalCard(g))), .. Enumerable.Repeat((1, (IComponent)new Text("")), 3 - row.Length)]));
        }
        if (_write) page.Add(new ActionBar(null, null, new LinkButton("/goals/new", "goal.new_short", ButtonKind.Primary) { IconName = Ic.Plus }));
    }
}

/// <summary>One goal as a card: the head (a link to the goal), what is saved, the meter and the words.</summary>
internal sealed class GoalCard(GoalRow g) : IComponent
{
    public void Write(ref Html h) => new Card(null,
        new RowList(new ListRow(
            new Piece((ref Html w) => PlanText.Mark(ref w, g.Name, g.Id, "coins")), new Text(g.Name),
            new Piece((ref Html w) => { if (g.Due is { } due) w.T("goal.due", "day", PlanText.Day(due)); }),
            g.Percent >= 100 ? [new Badge("goal.reached", "ok")] : [])
        { Href = "/goals/" + g.Id.ToString("D") }),
        new Piece((ref Html w) =>
        {
            GoalLine.Meter(ref w, g);
            w.Open(Tag.P); w.Class("muted"u8); GoalLine.Say(ref w, g); if (g.Percent < 100) { w.Text(" · "); w.T("goal.percent", "percent", g.Percent.ToString("0.#", CultureInfo.InvariantCulture)); } w.Close(Tag.P);
        })).Write(ref h);
}

/// <summary>The form of a goal and its reading. The currency is chosen once: a goal keeps the one it was made in.</summary>
internal static class GoalForm
{
    public static IComponent[] Fields(FormState state, GoalRow? g)
    {
        var currency = g?.Currency ?? "EUR";
        List<IComponent> fields =
        [
            (g is null ? new FormControl("name", "goal.name", state, maxLength: SavingsGoals.MaxName, start: g?.Name ?? "").Required().Autofocus() : new FormControl("name", "goal.name", state, maxLength: SavingsGoals.MaxName, start: g?.Name ?? "").Required()),
            new FormControl("target", "goal.target", state, ControlKind.Text, 30, g is null ? "" : FormAmount.Show(PlanText.Num(g.Target), currency)).Required().Hints("off", "decimal"),
        ];
        if (g is null) fields.Add(new FormControl("currency", "goal.currency", state, maxLength: 3, start: currency).Required().Raw("characters"));
        fields.Add(new FormControl("saved", "goal.saved", state, ControlKind.Text, 30, g is null ? "" : FormAmount.Show(PlanText.Num(g.Saved), currency)).Hint("goal.saved_hint").Hints("off", "decimal"));
        fields.Add(new FormControl("due", "goal.due_field", state, ControlKind.Date, start: g?.Due?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) ?? ""));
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
        var made = await c.Run(add, new GoalAdd(name, target, currency, saved ?? 0m, due));
        if (made.Ok) return PageResult.Redirect("/goals", "goal.added");
        return PageResult.From(made.Error!);
    }

    public override void Define(PageBody page)
    {
        const string id = "dialog-form";
        page.Title("goal.new").AddDialog(new DialogCard("goal.new", "/goals", [new Form("/goals/new", GoalForm.Fields(Form, null)) { Id = id }], [],
            [new LinkButton("/goals", "common.cancel", ButtonKind.Quiet) { IconName = Ic.X }, new Button("common.save", ButtonKind.Primary) { FormId = id, IconName = Ic.Check }], 'm'));
    }
}

/// <summary>One goal as a dialog page: its figures and the form. Another person's goal is "not found".</summary>
[Page("/goals/{id:guid}", FinanzenHost.Perm.Read)]
public sealed class GoalPage(ReadSavingsGoal read, UpdateSavingsGoal update) : Page
{
    private GoalRow _goal = null!;
    private bool _write;

    public override async ValueTask Load(PageContext c)
    {
        _write = c.Allows(FinanzenHost.Perm.Write);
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
        var done = await c.Run(update, new GoalChange(id, name, target, saved ?? 0m, due, due is null));
        if (done.Ok) return PageResult.Redirect("/goals/" + id, "goal.changed");
        return PageResult.From(done.Error!);
    }

    public override void Define(PageBody page)
    {
        const string id = "dialog-form";
        var g = _goal;
        List<IComponent> body =
        [
            new Piece((ref Html h) =>
            {
                h.Open(Tag.Div); h.Class("budget-figures"u8);
                h.Open(Tag.Strong); h.Class("budget-spent"u8); GoalLine.Say(ref h, g); h.Close(Tag.Strong);
                GoalLine.Meter(ref h, g);
                h.Open(Tag.Span); h.Class("muted"u8); h.T("goal.percent", "percent", g.Percent.ToString("0.#", CultureInfo.InvariantCulture)); h.Close(Tag.Span);
                h.Close(Tag.Div);
            }),
            new Form("/goals/" + g.Id, GoalForm.Fields(Form, g)) { Id = id },
        ];
        page.Title("plan.goals").AddDialog(new DialogCard("plan.goals", "/goals", [.. body],
            _write ? [new LinkButton($"/goals/{g.Id}/delete", "common.delete", ButtonKind.QuietDanger) { IconName = Ic.Trash }] : [],
            [new LinkButton("/goals", "common.close", ButtonKind.Quiet) { IconName = Ic.X }, .. _write ? [new Button("common.save", ButtonKind.Primary) { FormId = id, IconName = Ic.Check }] : Array.Empty<IComponent>()], 'm'));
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
