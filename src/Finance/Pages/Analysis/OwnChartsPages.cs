using Base.Core;
using Base.Service;
using Base.Ui;
using Base.Web;
using Finance.Analysis;
using Finance.Services;
using Finance.Start;

namespace Finance.Pages;

/// <summary>
/// Analyse › Eigene (PAGES.md): the charts a person put together and kept, each large and drawn by the component of an own card of Start (<see cref="StartOwn"/>). The window that puts one together is the one of Start
/// (<see cref="StartWindow"/>); as there it stands over the page it was opened from. With the amounts hidden (the cookie of Start) no amount is written here either.
/// </summary>
public abstract class OwnChartsScreen : Page
{
    public const string Address = "/analysis/own";

    /// <summary>The three ready suggestions of the empty page, by the name in the address (<c>?like=</c>).</summary>
    private protected static readonly (string Name, string Icon, int Colour, OwnPick Pick)[] Suggestions =
    [
        ("spending", "cart", 1, OwnPick.New with { What = OwnCard.Spending, How = OwnCard.Bars, Months = 6, Compare = "month" }),
        ("worth", "coins", 5, OwnPick.New with { What = OwnCard.Worth, How = OwnCard.Line }),
        ("categories", "tag", 3, OwnPick.New with { What = OwnCard.Spending, How = OwnCard.Meters }),
    ];

    private protected OwnChartsView View = null!;
    private protected bool CanWrite, Hidden;

    private protected async ValueTask<bool> ReadCharts(PageContext c, ReadOwnCharts read, OwnCard? look = null)
    {
        CanWrite = c.Allows(FinanzenHost.Perm.Write);
        Hidden = c.Request.Cookies[StartPage.HiddenCookie] == "1";
        var a = await c.Run(read, new OwnChartsAsk(look));
        if (!a.Ok) { c.Fail(a.Error!); return false; }
        View = a.Value;
        return true;
    }

    private protected static BoardItem Item(OwnChart chart) => new(chart.Id, OwnCard.Kind, 2, chart.Title, chart.Settings);

    /// <summary>The capsule, the charts and the key that adds one.</summary>
    private protected void List(PageBody page)
    {
        page.Title("analysis.title").HeadUnseen().Layout("stack");
        page.Add(new AnalysisCapsule("own"));
        if (CanWrite) page.Add(new ActionBar(null, null, new LinkButton(Address + "/new", "analysis.own.add", ButtonKind.Primary) { IconName = Ic.Plus }));
        if (View.Charts.Count == 0)
        {
            page.Add(new Card(null, CanWrite
                ? new EmptyState(Ic.Search, "analysis.own.empty.title", "analysis.own.empty.text", Address + "/new", "analysis.own.add")
                : new EmptyState(Ic.Search, "analysis.own.empty.title")));
            if (CanWrite) page.Add(PartRow.Rows(Suggestions.Select(s => new PartRow(PartRow.Tile(s.Icon, s.Colour), new T("analysis.own.like." + s.Name), null) { Href = Address + "/new?like=" + s.Name })));
            return;
        }
        page.Add(new Piece(Charts));
    }

    private void Charts(ref Html h)
    {
        h.Use("p/StartPage.css"); h.Use("p/OwnChartsPage.css");
        var board = View.Sources!.Board();
        var amounts = new Amounts(Hidden);
        h.Open(Tag.Div); h.Class("oc"u8); h.Class("sp-page"u8);
        h.Open(Tag.Div); h.Class("oc-grid"u8);
        for (var i = 0; i < View.Charts.Count; i++)
        {
            var item = Item(View.Charts[i]);
            h.Open(Tag.Div); h.Class("oc-item"u8);
            new StartOwn(item, board, amounts, "own-chart-" + item.Id) { Height = 260, Keys = CanWrite ? Keys(h, item, board, i) : null }.Write(ref h);
            h.Close(Tag.Div);
        }
        h.Close(Tag.Div);
        h.Close(Tag.Div);
    }

    private Menu Keys(in Html h, BoardItem item, StartBoard board, int at)
    {
        MenuItem Post(string key, string what, string icon, bool danger = false) => MenuItem.Post(key, Address, icon, danger, ("do", what), ("id", item.Id));
        var up = Post("analysis.own.up", "up", "arrow-up");
        var down = Post("analysis.own.down", "down", "arrow-down");
        return new Menu("common.more_choices",
            MenuItem.Link("common.edit", Address + "/" + item.Id + "/edit", Ic.Edit),
            Post("analysis.own.start", "start", Ic.Plus),
            at == 0 ? up.Off() : up,
            at == View.Charts.Count - 1 ? down.Off() : down,
            MenuItem.Separator(),
            Post("common.delete", "remove", Ic.Trash, true)) { RowName = StartOwn.NameOf(h, item, board) };
    }
}

/// <summary>The list, and what the menu of a chart does: on Start, up, down, delete, and "Rückgängig" after that.</summary>
// the person's settings, then the sources of all charts in the trips of one card
[Page(Address, FinanzenHost.Perm.Read)]
[Budget(Calls = 1, Trips = 10, Kb = 150, Ms = 150)]
public sealed class OwnChartsPage(ReadOwnCharts read, EditOwnCharts edit, EditStartLayout start) : OwnChartsScreen
{
    public override async ValueTask Load(PageContext c) => await ReadCharts(c, read);

    public override void Define(PageBody page) => List(page);

    public override async ValueTask<PageResult> Post(PageContext c, FormData form)
    {
        if (!c.Allows(FinanzenHost.Perm.Write)) return PageResult.Fail(Error.Forbidden());
        if (c.Query("undo") == "1")
        {
            var back = await c.Run(edit, new OwnChartsEdit("restore"));
            return back.Ok ? PageResult.Redirect(Address) : PageResult.Fail(back.Error!);
        }
        var what = form.Get("do");
        var id = form.Get("id");
        if (what == "start") return await ToStart(c, id);
        if (what is not ("remove" or "up" or "down")) return PageResult.Fail(Error.Invalid("invalid", "Unknown action."));
        var done = await c.Run(edit, new OwnChartsEdit(what, id));
        // a chart that is not there any more (two tabs): the list is shown as it is
        if (!done.Ok) return done.Error!.Kind == ErrorKind.NotFound ? PageResult.Redirect(Address) : PageResult.Fail(done.Error);
        return what == "remove" ? PageResult.Redirect(Address, "analysis.own.removed", action: new HintAction(Address + "?undo=1", "common.undo", Post: true)) : PageResult.Redirect(Address);
    }

    /// <summary>The same choice as an own card at the end of the board, on the computer and on the phone.</summary>
    private async Task<PageResult> ToStart(PageContext c, string id)
    {
        if (!await ReadCharts(c, read)) return PageResult.Fail(c.Error!);
        if (View.Charts.FirstOrDefault(x => x.Id == id) is not { } chart) return PageResult.Redirect(Address);
        var card = OwnCard.Parse(chart.Settings)!;
        // a part that is gone since the chart was kept is left out, as it is when the chart is drawn
        if (card.Ids.Count > 0 && View.Sources!.Own.GetValueOrDefault(card.What) is { } data)
        {
            card = card with { Ids = [.. card.Ids.Where(x => data.Parts.Any(p => p.Id == x))] };
            if (card.Ids.Count == 0) return PageResult.Redirect(Address, "start.own.gone");
        }
        var done = await c.Run(start, new StartLayoutEdit("put", "both", Title: chart.Title, Settings: card.Settings()));
        if (!done.Ok) return done.Error!.Fields?.ContainsKey("cards") == true ? PageResult.Redirect(Address, "start.board_full") : PageResult.Fail(done.Error);
        return PageResult.Redirect(Address, "analysis.own.on_start", action: new HintAction("/", "analysis.own.to_start"));
    }
}

/// <summary>The window over the list, for a new chart or one that is changed. A choice to look at and "Übernehmen" are read as on Start (<see cref="OwnPosted"/>).</summary>
public abstract class OwnChartWindowScreen(ReadOwnCharts read, ReadOwnCard preview, EditOwnCharts edit) : OwnChartsScreen
{
    private OwnPick _pick = OwnPick.New;
    private OwnLook? _look;
    private OwnChart? _chart;
    // the suggestion a new chart is named after: the words are there when the page is written
    private string? _like;
    // only the window is written: the answer to a choice posted by script
    private bool _bare;

    /// <summary>The id of the chart that is changed; null for a new one.</summary>
    private protected abstract string? Id(PageContext c);

    private string Here => _chart is { } chart ? Address + "/" + chart.Id + "/edit" : Address + "/new";

    public override async ValueTask Load(PageContext c)
    {
        var id = Id(c);
        var like = id is null ? Suggestions.FirstOrDefault(s => s.Name == c.Query("like")) : default;
        var pick = like.Name is null ? OwnPick.New : like.Pick;
        _like = like.Name;
        if (!await ReadCharts(c, read, id is null ? pick.Look([]) : null)) return;
        if (id is not null)
        {
            _chart = View.Charts.FirstOrDefault(x => x.Id == id);
            if (_chart is null) { c.Fail(Error.NotFound()); return; }
            pick = OwnPick.Of(Item(_chart))!;
        }
        _pick = pick;
        _look = new(View.Sources!.Currency, View.Sources.Today, View.Sources.Own.GetValueOrDefault(pick.What));
    }

    public override async ValueTask<PageResult> Post(PageContext c, FormData form)
    {
        if (form.Get("do") is not ("own" or "own-apply")) return PageResult.Fail(Error.Invalid("invalid", "Unknown action."));
        if (!c.Allows(FinanzenHost.Perm.Write)) return PageResult.Fail(Error.Forbidden());
        var id = Id(c);
        var posted = await OwnPosted.Read(c, form, preview);
        if (!posted.Ok) return PageResult.Fail(posted.Error!);
        var (pick, look, shape, _) = posted.Value;
        if (form.Get("do") == "own-apply" && posted.Value.Holds)
        {
            var unknown = posted.Value.Unknown;
            if (unknown.Count > 0)
            {
                // a part that was on the chart and is gone is left out; any other is refused
                if (!await ReadCharts(c, read)) return PageResult.Fail(c.Error!);
                var before = View.Charts.FirstOrDefault(x => x.Id == id) is { } old ? OwnCard.Parse(old.Settings)!.Ids : [];
                if (unknown.Any(x => !before.Contains(x))) return PageResult.Fail(Error.Invalid("invalid", "A chosen part does not exist."));
            }
            var done = await c.Run(edit, new OwnChartsEdit("put", id, pick.Title, shape.Card.Settings()));
            if (done.Ok) return PageResult.Redirect(Address, "start.saved");
            return done.Error!.Fields?.ContainsKey("charts") == true ? PageResult.Redirect(Address, "analysis.own.full") : PageResult.From(done.Error);
        }
        if (c.Request.Headers["X-Base"] != "1")
        {
            await Load(c);
            if (c.Error is not null) return PageResult.Fail(c.Error);
        }
        else
        {
            _bare = true;
            Hidden = c.Request.Cookies[StartPage.HiddenCookie] == "1";
            if (id is not null) _chart = new OwnChart(id, null, new Dictionary<string, string>());
        }
        (_pick, _look, _like) = (pick, look, null);
        return PageResult.Render();
    }

    public override void Define(PageBody page)
    {
        if (_bare) page.Title("analysis.title").HeadUnseen();
        else List(page);
        page.Add(new Piece((ref Html h) =>
        {
            h.Use("p/StartPage.css");
            // a suggestion comes with its name filled in, until a choice is posted
            var pick = _like is null ? _pick : _pick with { Title = h.Plain("analysis.own.like." + _like) };
            new StartWindow(pick, _look!, new Amounts(Hidden), Here, Address) { Title = _chart is null ? "analysis.own.new_title" : "analysis.own.edit_title" }.Write(ref h);
        }));
    }
}

[Page(Address + "/new", FinanzenHost.Perm.Write)]
[Budget(Calls = 1, Trips = 10, Kb = 150, Ms = 150)]
public sealed class NewOwnChartPage(ReadOwnCharts read, ReadOwnCard preview, EditOwnCharts edit) : OwnChartWindowScreen(read, preview, edit)
{
    private protected override string? Id(PageContext c) => null;
}

[Page(Address + "/{id}/edit", FinanzenHost.Perm.Write)]
[Budget(Calls = 1, Trips = 10, Kb = 150, Ms = 150)]
public sealed class EditOwnChartPage(ReadOwnCharts read, ReadOwnCard preview, EditOwnCharts edit) : OwnChartWindowScreen(read, preview, edit)
{
    private protected override string? Id(PageContext c) => c.Route("id");
}
