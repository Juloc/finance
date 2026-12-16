using System.Globalization;
using Base.Accounts;
using Base.Core;
using Base.Service;
using Base.Ui;

namespace Base.Web.Pages;

/// <summary>
/// The guided setup of the app (decisions 796 and 797, modelled on the first setup of the family's finance app): a step bar, the step at hand as one card (title, text, "Öffnen", "Erledigt, weiter", and "Überspringen" when the step allows it) and, when every step is done or put off,
/// an end card that lists the steps that were put off. Everyone sees their own list: whoever holds the permission of a Person step gets it, an administrator (<c>base.settings</c>) sees the App steps first and then their own Person steps; a person with no step gets "Forbidden".
/// The page exists only for an app that declares <see cref="BaseAppOptions.Setup"/>. Every press is a form post with the token (SEC-04) that the server checks again for the same viewer. The address is <c>/setup/steps</c>: <c>/setup</c> belongs to the first account.
/// </summary>
[Page(SetupFrame.Address, Permissions.Session, MaxBody = 4096)]
internal sealed class GuidedSetupPage(SetupService frame) : Page
{
    private SetupView _view = new([], new HashSet<string>(), []);
    private SetupStep? _current;
    private bool _end;

    private IReadOnlyList<SetupStep> Steps => _view.Steps;

    public override async ValueTask Load(PageContext c)
    {
        if (c.Query("after") is not null) frame.Forget(c.Caller!.UserId);       // SetupFrame.AfterStep: the checks are asked again
        _view = await frame.ViewAsync(c.Allows, c.Caller!, c.Ct);
        if (_view.Steps.Count == 0) { c.Fail(Error.Forbidden()); return; }
        if (c.Query("step") is { Length: > 0 } key)
        {
            _current = Steps.FirstOrDefault(s => s.Key == key);
            if (_current is null) { c.Fail(Error.NotFound()); return; }
            return;
        }
        _current = SetupPlan.Next(Steps, _view.Done, _view.Merged);
        _end = _current is null;
        // opening the page is beginning the setup: the banner and "Weiter" work from here on
        await frame.StartAsync(_view, c.Caller!, c.Ct);
    }

    public override async ValueTask<PageResult> Post(PageContext c, FormData form)
    {
        var caller = c.Caller!;
        var key = form.Get("key");
        if (form.Get("do") == "dismiss")
        {
            var all = await frame.ViewAsync(c.Allows, caller, c.Ct);
            if (all.Steps.Count == 0) return PageResult.Fail(Error.Forbidden());
            await frame.HideAsync(all, caller, c.Ct);
            return PageResult.Redirect(RequestChecks.LocalOrNull(form.Get("back")) ?? "/", "guided.hidden");
        }
        var view = await frame.ViewAsync(c.Allows, caller, c.Ct, only: key ?? "");
        if (view.Steps.Count == 0) return PageResult.Fail(Error.Forbidden());
        switch (form.Get("do"))
        {
            case "done":
            {
                var step = view.Steps.FirstOrDefault(s => s.Key == key);
                if (step is null) return PageResult.Fail(Error.NotFound());
                if (step.Done is null) await frame.ConfirmAsync(step, caller, c.Ct);        // the press is the work
                else
                {
                    // the check is asked again here: a press that came before the work was done (a stale page) moves nothing
                    if (!view.Done.Contains(key!)) return PageResult.Redirect($"{SetupFrame.Address}?step={Uri.EscapeDataString(key!)}", "guided.not_done");
                    await frame.UpdateAsync(step.Scope, caller, st => st with { Started = true }, c.Ct);
                }
                return PageResult.Redirect(SetupFrame.Address);
            }
            case "skip":
            {
                var next = await frame.SkipAsync(view, caller, key, c.Ct);
                if (next is null) return PageResult.Fail(view.Steps.All(s => s.Key != key) ? Error.NotFound() : Error.Invalid("guided.no_skip", "This step cannot be skipped."));
                return PageResult.Redirect(SetupFrame.Address);
            }
            default:
                return PageResult.Redirect(SetupFrame.Address);
        }
    }

    private static IComponent Of(Localized text) => new SetupWords(text);

    public override void Define(PageBody page)
    {
        page.Title("guided.title").Layout("narrow stack");
        var total = Steps.Count;
        var at = _end ? total : Math.Max(1, Steps.ToList().IndexOf(_current!) + 1);
        page.Add(new El(Tag.P, new Say("guided.step_of", ("n", at.ToString(CultureInfo.InvariantCulture)), ("m", total.ToString(CultureInfo.InvariantCulture)))).Class("rn"));
        page.Add(new Steps(at, total));
        page.Add(_end ? EndCard() : StepCard(_current!));
    }

    private IComponent StepCard(SetupStep step)
    {
        var isDone = _view.Done.Contains(step.Key);
        var skipped = !isDone && _view.Merged.Skipped.Contains(step.Key);
        List<IComponent> body = [new El(Tag.H2, Of(step.Title)).Class("ct")];
        List<IComponent> marks = [];
        if (_view.HasBothScopes) marks.Add(new Badge("guided.scope." + (step.Scope == SetupScope.App ? "app" : "person"), "info"));
        if (isDone) marks.Add(new Badge("guided.state.done", "ok"));
        else if (skipped) marks.Add(new Badge("guided.state.skipped", "accent"));
        if (marks.Count > 0) body.Add(new El(Tag.Div, [.. marks]).Class("cluster"));
        if (step.Text is { } text) body.Add(new El(Tag.P, Of(text)));
        List<IComponent> actions = [new HiddenField("key", step.Key), new LinkButton(SetupFrame.OpenLink(step), "guided.open", ButtonKind.Primary) { IconName = Ic.Right }];
        // a step with its own form is finished by that form's save; the frame's own press is only for a step without one
        if (!step.HasForm) actions.Add(new Button("guided.done_next", ButtonKind.Tonal) { Name = "do", Value = "done", IconName = Ic.Check });
        if (step.MaySkip) actions.Add(new Button("guided.skip", ButtonKind.Quiet) { Name = "do", Value = "skip", IconName = Ic.Clock });
        body.Add(new Form(SetupFrame.Address, [.. actions]) { Layout = "cluster" });
        return new Card(null, new El(Tag.Div, [.. body]).Class("stack"));
    }

    private IComponent EndCard()
    {
        var open = SetupPlan.SkippedOpen(Steps, _view.Done, _view.Merged);
        List<IComponent> body = [new El(Tag.H2, new T("guided.end.title")).Class("ct")];
        if (open.Count == 0) { body.Add(new El(Tag.P, new T("guided.end.all"))); body.Add(new LinkButton("/", "guided.end.home", ButtonKind.Primary) { IconName = Ic.Right }); return new Card(null, new El(Tag.Div, [.. body]).Class("stack")); }
        body.Add(new El(Tag.P, new T("guided.end.skipped")));
        var rows = open.Select(s => (IComponent)new ListRow(new Lead(Ic.Clock), Of(s.Title), s.Text is { } t ? Of(t) : null,
            new QuietLink($"{SetupFrame.Address}?step={s.Key}", "guided.review"), new QuietLink(SetupFrame.OpenLink(s), "guided.open")));
        body.Add(new RowList(rows));
        body.Add(new LinkButton("/", "guided.end.home", ButtonKind.Quiet) { IconName = Ic.Right });
        return new Card(null, new El(Tag.Div, [.. body]).Class("stack"));
    }
}
