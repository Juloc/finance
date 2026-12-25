using Base.Core;
using Base.Service;
using Base.Ui;
using Finance.Services;
using Finance.Start;

namespace Finance.Pages;

/// <summary>The window behind the pencil of a card: its own title (where it has a heading) and the choices of its kind. The width is set on the board. Another person's card does not exist: the page reads only the person's own board.</summary>
[Page("/start/widget/{id}", FinanzenHost.Perm.Write)]
public sealed class StartWidgetPage(EditStartLayout edit, ReadStartLayout read) : Page
{
    private BoardItem? _card;
    private string _device = "pc";

    private static BoardItem? Find(PageContext c, StartLayoutView board)
    {
        var (first, then) = c.Query("device") == "phone" ? (board.Phone, board.Pc) : (board.Pc, board.Phone);
        return first.FirstOrDefault(w => w.Id == c.Route("id")) ?? then.FirstOrDefault(w => w.Id == c.Route("id"));
    }

    private string Back => "/?edit=1&device=" + _device;

    public override async ValueTask Load(PageContext c)
    {
        _device = c.Query("device") == "phone" ? "phone" : "pc";
        var r = await c.Run(read, new None());
        if (!r.Ok) { c.Fail(r.Error!); return; }
        _card = Find(c, r.Value);
        if (_card is null) c.Fail(Error.NotFound());
    }

    public override async ValueTask<PageResult> Post(PageContext c, FormData form)
    {
        _device = c.Query("device") == "phone" ? "phone" : "pc";
        var r = await c.Run(read, new None());
        if (!r.Ok) return PageResult.Fail(r.Error!);
        if (Find(c, r.Value) is not { } w) return PageResult.Fail(Error.NotFound());
        var kind = BoardLayout.Find(w.Kind)!;
        var settings = kind.Settings.ToDictionary(s => s.Key, s => form.Get("s." + s.Key));
        // a card that stands on the other device only is changed there
        var device = (_device == "phone" ? r.Value.Phone : r.Value.Pc).Any(x => x.Id == w.Id) ? _device : _device == "phone" ? "pc" : "phone";
        var done = await c.Run(edit, new StartLayoutEdit("set", device, w.Id, Title: kind.Titled ? form.Get("title") : null, Settings: settings));
        return done.Ok ? PageResult.Redirect(Back, "start.saved") : PageResult.From(done.Error!);
    }

    public override void Define(PageBody page)
    {
        const string id = "dialog-form";
        var w = _card!;
        var kind = BoardLayout.Find(w.Kind)!;
        List<IComponent> fields = [];
        if (kind.Titled) fields.Add(new FormControl("title", "start.f.title", Form, maxLength: kind.Kind == OwnCard.Kind ? OwnCard.MaxName : BoardLayout.MaxTitle, start: w.Title ?? "").Hint(kind.Kind == OwnCard.Kind ? "start.own.title_hint" : "start.f.title_hint"));
        foreach (var s in kind.Settings)
            fields.Add(new FormSelect("s." + s.Key, "start.set." + s.Key, Form, [.. s.Values.Select(v => new Choice(v, "start.set." + s.Key + "." + v))], Form.Value("s." + s.Key, BoardLayout.Setting(w, s.Key))));
        page.Title("start.settings").AddDialog(new DialogCard("start.settings", Back, [new Form("/start/widget/" + w.Id + "?device=" + _device, [.. fields]) { Id = id }], [],
            [new LinkButton(Back, "common.cancel", ButtonKind.Quiet) { IconName = Ic.X }, new Button("common.save", ButtonKind.Primary) { FormId = id, IconName = Ic.Check }], 'm'));
    }
}
