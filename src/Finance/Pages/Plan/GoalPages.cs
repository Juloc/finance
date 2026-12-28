using System.Globalization;
using Base.Core;
using Base.Service;
using Base.Ui;
using Finance.Goals;
using Finance.Services;

namespace Finance.Pages;

/// <summary>A goal's figures in words on its own page: "1.240,00 € von 3.000,00 €" and, when it has a day, "147,00 € im Monat". The meter stops at the target; the percent is exact.</summary>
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

    /// <summary>"41,3 %" with the comma of the language.</summary>
    public static string Percent(in Html h, decimal percent) => PlanText.Number(h.Texts.Language == "de", percent, "0.#");
}

/// <summary>Planung › Sparziele (draft "Sparziele A"): what is saved and what a month needs on top, a card per goal, under each card what was put aside lately (<see cref="GoalsScreen"/>).</summary>
[Page("/goals", FinanzenHost.Perm.Read)]
public sealed class GoalsPage(ReadSavingsGoals read, TimeProvider time) : Page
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

    public override void Define(PageBody page)
    {
        page.Title("plan.goals").HeadUnseen();
        page.Add(new PlanCapsule("goals"));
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
            new FormControl("target", "goal.target", state, ControlKind.Text, 30, g is null ? "" : FormAmount.Show(PlanText.Num(g.Target), currency)).Required().Amount(MoneyText.Sign(currency)),
        ];
        if (g is null) fields.Add(new FormControl("currency", "goal.currency", state, maxLength: 3, start: currency).Required().Raw("characters"));
        fields.Add(new FormControl("saved", "goal.saved", state, ControlKind.Text, 30, g is null ? "" : FormAmount.Show(PlanText.Num(g.Saved), currency)).Hint("goal.saved_hint").Amount(MoneyText.Sign(currency)));
        fields.Add(new FormControl("due", "goal.due_field", state, ControlKind.Date, start: g?.Due?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) ?? ""));
        fields.Add(new Base.Ui.MarkChoice(state, Symbols, icon: g?.Icon ?? "").SymbolsOnly("icon", "goal.symbol").NoneShows("piggy"));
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
        var done = await c.Run(update, new GoalChange(id, name, target, saved ?? 0m, due, due is null, form.Get("icon")));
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
                h.Open(Tag.Span); h.Class("muted"u8); h.T("goal.percent", "percent", GoalLine.Percent(h, g.Percent)); h.Close(Tag.Span);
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
