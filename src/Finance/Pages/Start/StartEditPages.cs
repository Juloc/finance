using System.Globalization;
using Base.Core;
using Base.Service;
using Base.Ui;
using Finance.Services;
using Finance.Start;

namespace Finance.Pages;

/// <summary>"Widget hinzufügen": the catalogue, one row per kind with a line about it and a button that adds it at the end (a kind may be added more than once, with other settings). A dialog over the edit mode of Start.</summary>
[Page("/start/add", FinanzenHost.Perm.Write)]
public sealed class StartAddPage(EditStartLayout edit, ReadStartLayout read) : Page
{
    private int _count;

    public override async ValueTask Load(PageContext c)
    {
        var r = await c.Run(read, new None());
        if (!r.Ok) { c.Fail(r.Error!); return; }
        _count = r.Value.Widgets.Count;
    }

    public override async ValueTask<PageResult> Post(PageContext c, FormData form)
    {
        var done = await c.Run(edit, new StartLayoutEdit("add", Kind: form.Get("kind")));
        return done.Ok ? PageResult.Redirect("/?edit=1", "start.added") : PageResult.Fail(done.Error!);
    }

    public override void Define(PageBody page)
    {
        var full = _count >= StartLayout.MaxWidgets;
        List<IComponent> body =
        [
            new Piece((ref Html h) => { new Muted(new Piece((ref Html mw) => { mw.T(full ? "start.full" : "start.add_text", ("max", StartLayout.MaxWidgets.ToString(CultureInfo.InvariantCulture))); })).Write(ref h); }),
            new RowList(StartLayout.Catalogue.Select(k => new ListRow(new Lead(k.Icon), new T("start.w." + k.Kind), new T("start.w." + k.Kind + ".d"),
                full ? [] : [new Form("/start/add", [new HiddenField("kind", k.Kind), new Button("start.add_one", ButtonKind.Quiet) { IconName = Ic.Plus, IconOnly = true }]) { Layout = "" }]))),
        ];
        page.Title("start.add").AddDialog(new DialogCard("start.add", "/?edit=1", [.. body], [], [new LinkButton("/?edit=1", "common.close", ButtonKind.Quiet) { IconName = Ic.X }], 'm'));
    }
}

/// <summary>The settings of one widget: its title (where its card has one), its width on a wide screen and the choices of its kind. Another person's widget does not exist: the page reads only the person's own layout.</summary>
[Page("/start/widget/{id}", FinanzenHost.Perm.Write)]
public sealed class StartWidgetPage(EditStartLayout edit, ReadStartLayout read) : Page
{
    private StartWidget? _widget;

    public override async ValueTask Load(PageContext c)
    {
        var r = await c.Run(read, new None());
        if (!r.Ok) { c.Fail(r.Error!); return; }
        _widget = r.Value.Widgets.FirstOrDefault(w => w.Id == c.Route("id"));
        if (_widget is null) c.Fail(Error.NotFound());
    }

    public override async ValueTask<PageResult> Post(PageContext c, FormData form)
    {
        var r = await c.Run(read, new None());
        if (!r.Ok) return PageResult.Fail(r.Error!);
        if (r.Value.Widgets.FirstOrDefault(w => w.Id == c.Route("id")) is not { } w) return PageResult.Fail(Error.NotFound());
        var settings = StartLayout.Find(w.Kind)!.Settings.ToDictionary(s => s.Key, s => form.Get("s." + s.Key));
        var width = int.TryParse(form.Get("width"), NumberStyles.None, CultureInfo.InvariantCulture, out var n) ? n : 0;
        var done = await c.Run(edit, new StartLayoutEdit("set", w.Id, Title: HasTitle(w) ? form.Get("title") : null, Width: width, Settings: settings));
        return done.Ok ? PageResult.Redirect("/?edit=1", "start.saved") : PageResult.From(done.Error!);
    }

    /// <summary>The cards that have a heading take a title of the person's own; the money card and the chips have none to replace.</summary>
    private static bool HasTitle(StartWidget w) => w.Kind is "important" or "flow" or "budgets" or "categories" or "wealth" or "month" or "upcoming" or "recent";

    public override void Define(PageBody page)
    {
        const string id = "dialog-form";
        var w = _widget!;
        var kind = StartLayout.Find(w.Kind)!;
        List<IComponent> fields = [];
        if (HasTitle(w)) fields.Add(new FormControl("title", "start.f.title", Form, maxLength: StartLayout.MaxTitle, start: w.Title ?? "").Hint("start.f.title_hint"));
        fields.Add(new FormSelect("width", "start.f.width", Form, [new("1", "start.width.1"), new("2", "start.width.2")], w.Width.ToString(CultureInfo.InvariantCulture)));
        foreach (var s in kind.Settings)
            fields.Add(new FormSelect("s." + s.Key, "start.set." + s.Key, Form, [.. s.Values.Select(v => new Choice(v, "start.set." + s.Key + "." + v))], Form.Value("s." + s.Key, StartLayout.Setting(w, s.Key))));
        page.Title("start.settings").AddDialog(new DialogCard("start.settings", "/?edit=1", [new Form("/start/widget/" + w.Id, [.. fields]) { Id = id }], [],
            [new LinkButton("/?edit=1", "common.cancel", ButtonKind.Quiet) { IconName = Ic.X }, new Button("common.save", ButtonKind.Primary) { FormId = id, IconName = Ic.Check }], 'm'));
    }
}

/// <summary>"Zurücksetzen": the question before the layout is deleted, so the page is as it was at the start. With <c>?new=1</c> it is asked as "Neue Startseite übernehmen", which is the same step for a person whose own page has none of the new cards.</summary>
[Page("/start/reset", FinanzenHost.Perm.Write)]
public sealed class StartResetPage(EditStartLayout edit) : Page
{
    private bool _adopt;

    public override ValueTask Load(PageContext c)
    {
        _adopt = c.Query("new") == "1";
        return ValueTask.CompletedTask;
    }

    public override async ValueTask<PageResult> Post(PageContext c, FormData form)
    {
        var done = await c.Run(edit, new StartLayoutEdit("reset"));
        return done.Ok ? PageResult.Redirect("/?edit=1", "start.reset_done") : PageResult.Fail(done.Error!);
    }

    public override void Define(PageBody page)
    {
        var (title, text, yes) = _adopt ? ("start.adopt_title", "start.adopt_text", "start.adopt") : ("start.reset_title", "start.reset_text", "start.reset");
        page.Title(title).AddDialog(new Confirm(title, text, null, null, yes, _adopt ? "/start/reset?new=1" : "/start/reset", "/?edit=1", danger: false));
    }
}
