using Base.Core;
using Base.Service;
using Base.Web;
using Base.Ui;
using Finance.Bookings;
using Finance.Services;
using Finance.Setup;
using Finance.Start;

namespace Finance.Pages;

/// <summary>
/// Start, draft A "Zahlen zuerst" (PAGES.md) as the cards the person arranged (ARCHITECTURE 16.11): by default the four figures of the month, "Wichtig" beside income and spending, the budgets and the categories beside the net worth of twelve months.
/// The cards of the page before it stay in the catalogue. Every figure is the answer of the function that owns it (<see cref="StartService"/>); the page only lays them out. One column on a phone; on a wide screen a card of width 1 stands beside the next one, a card of width 2 has the row.
/// "Anpassen" (<c>/?edit=1</c>) is the same page in its edit mode: the cards as rows with up, down, settings and remove, and the bar to add one or start again. It works without script (PAGE-01): every step is a form.
/// "Beträge verbergen" posts a form; a cookie of the device keeps it and the server then writes no amount (<see cref="Amounts"/>).
/// </summary>
[Page("/", FinanzenHost.Perm.Read)]
// one batch for what depends on nothing else, one for the rows the budgets count and the rates, then only what a person has (a depot, a loan that splits, the forecast). Measured with the rows of the walkthrough (a depot, a loan): 8 trips; 10 leaves room for the rates of another currency
[Budget(Calls = 2, Trips = 10, Kb = 100, Ms = 150)]
public sealed class StartPage(ReadStart start, ReadBookings bookings, EditStartLayout edit, TimeProvider time) : Page
{
    private StartAnswer _answer = null!;
    private IReadOnlyList<BookingDto> _last = [];
    private DateOnly _today;
    private bool _write, _editing, _hidden;

    /// <summary>"Beträge verbergen" is kept per device in this cookie; the server then writes no amount at all.</summary>
    internal const string HiddenCookie = "fin_hide";

    public override async ValueTask Load(PageContext c)
    {
        _write = c.Allows(FinanzenHost.Perm.Write);
        _editing = _write && c.Query("edit") == "1";
        _hidden = c.Request.Cookies[HiddenCookie] == "1";
        _today = DateOnly.FromDateTime(time.GetLocalNow().DateTime);
        var a = await c.Run(start, new None());
        if (!a.Ok) { c.Fail(a.Error!); return; }
        _answer = a.Value;
        if (!_answer.HasAccounts || _editing) return;
        // the newest booked rows. NoFuture only leaves the future apart (it is no filter), so the page asks for the days up to today, takes a few more rows than it shows (a pending card payment that already happened is a latest booking, DECISIONS); WholeDays false so that the cap holds
        var most = _answer.Layout.Where(w => w.Kind == "recent").Select(w => int.Parse(StartLayout.Setting(w, "rows"), System.Globalization.CultureInfo.InvariantCulture)).DefaultIfEmpty(0).Max();
        if (most == 0) return;
        var b = await c.Run(bookings, new BookingsQuery(To: _today, NoFuture: true, Limit: 25, WholeDays: false));
        if (!b.Ok) { c.Fail(b.Error!); return; }
        _last = [.. b.Value.Rows.Where(r => r.Day is { } d && d <= _today).Take(most)];
    }

    /// <summary>"Beträge verbergen" and "Beträge zeigen" set the cookie of this device; else one step of the edit mode: move a widget up or down, or take it away; every one is one call of <see cref="EditStartLayout"/> and the page shows itself again.</summary>
    public override async ValueTask<PageResult> Post(PageContext c, FormData form)
    {
        var what = form.Get("do");
        if (what is "hide" or "show")
        {
            // a choice of this device, not of the person's data: a reader may make it too
            c.Request.HttpContext.Response.Cookies.Append(HiddenCookie, what == "hide" ? "1" : "", Cookies.Options(c.Request, what == "hide" ? TimeSpan.FromDays(400) : TimeSpan.Zero));
            return PageResult.Redirect("/");
        }
        if (what is not ("up" or "down" or "remove")) return PageResult.Fail(Base.Core.Error.Invalid("invalid", "Unknown action."));
        var done = await c.Run(edit, new StartLayoutEdit(what, form.Get("id")));
        return done.Ok ? PageResult.Redirect("/?edit=1", what == "remove" ? "start.removed" : "start.moved") : PageResult.Fail(done.Error!);
    }

    public override void Define(PageBody page)
    {
        var a = _answer;
        page.Title("nav.start").HeadUnseen();
        if (!a.HasAccounts)
        {
            // a person who can write is led into the guided setup first; the two ways without it (an account by hand, a file) stay beside it
            List<IComponent> parts = [_write ? new EmptyState(Ic.Inbox, "guide.start.empty_title", "guide.start.empty_text", "/setup/steps", "guide.start.empty_action", Ic.Right) : new EmptyState(Ic.Inbox, "start.none.title", "start.none.text")];
            if (_write) { parts.Add(new LinkButton("/accounts/new", "account.new", ButtonKind.Tonal) { IconName = Ic.Plus }); parts.Add(new LinkButton("/settings/import", "start.import", ButtonKind.Tonal) { IconName = Sym.Upload }); }
            page.Add(new Card(null, [.. parts]));
            return;
        }
        if (_editing)
        {
            DefineEdit(page);
            return;
        }
        if (a.Fill is { } fill) page.Add(new FillNoticePart(fill, _write, "/"));
        var amounts = new Amounts(_hidden);
        var bar = Bar(amounts);
        page.Add(new Piece((ref Html h) => { h.Open(Tag.Div); h.Class("sp-page"u8); if (!a.Custom) h.Class("sp-draft"u8); h.Class("stack"u8); Grid(amounts).Write(ref h); h.Close(Tag.Div); }));
        if (a.Failed.Count > 0) page.Add(new Muted("start.parts_incomplete"));
        page.Add(new Piece((ref Html h) =>
        {
            h.Open(Tag.Div); h.Class("sp-gone"u8);
            new Form("/", [new HiddenField("do", _hidden ? "show" : "hide")]) { Id = "sp-hide", Layout = "" }.Write(ref h);
            h.Close(Tag.Div);
        }));
        page.Add(bar);
        page.Add(bar.Here);
    }

    private ActionBar Bar(Amounts amounts)
    {
        var hide = new Button(amounts.Hidden ? "start.show" : "start.hide", ButtonKind.Quiet) { IconName = amounts.Hidden ? Sym.EyeOff : "eye", FormId = "sp-hide" };
        IComponent[] keys = _write
            ? [new LinkButton("/bookings/new", "start.booking", ButtonKind.Primary) { IconName = Ic.Plus }, new LinkButton("/?edit=1", "start.edit", ButtonKind.Quiet) { IconName = Ic.Sliders }, hide]
            : [hide];
        return new ActionBar(null, null, keys) { Place = ActionPlace.Under };
    }

    /// <summary>The cards in two columns on a wide screen; "Budgets" followed by "Ausgaben nach Kategorie" share one of them, side by side as in the draft.</summary>
    private IComponent Grid(Amounts amounts)
    {
        var layout = _answer.Layout;
        var items = new List<(int, IComponent)>();
        for (var i = 0; i < layout.Count; i++)
        {
            var w = layout[i];
            if (w is { Kind: "budgets", Width: 1 } && i + 1 < layout.Count && layout[i + 1] is { Kind: "categories", Width: 1 } next)
            {
                items.Add((1, new WidgetGrid((1, Widget(w, amounts)), (1, Widget(next, amounts)))));
                i++;
                continue;
            }
            items.Add((w.Width == 2 ? 2 : 1, Widget(w, amounts)));
        }
        return items.Count == 0 ? new Muted("start.edit_empty") : new WidgetGrid([.. items]);
    }

    /// <summary>The part of the page that a widget is, with the settings of the widget.</summary>
    private IComponent Widget(StartWidget w, Amounts amounts)
    {
        int Number(string key) => int.Parse(StartLayout.Setting(w, key), System.Globalization.CultureInfo.InvariantCulture);
        var board = _answer.Board!;
        return w.Kind switch
        {
            "tiles" => new StartTiles4(board, amounts),
            "important" => new StartImportant(_answer, board, amounts, Number("rows"), w.Title),
            "flow" => new Piece((ref Html h) => Marked(ref h, "sp-flow", new StartFlow(board, amounts, w.Title))),
            "budgets" => new StartBudgets(board, amounts, Number("rows"), w.Title),
            "categories" => new Piece((ref Html h) => Marked(ref h, "sp-cats", new StartCategories(board, amounts, Number("rows"), w.Title))),
            "wealth" => new StartWorthLine(board, amounts, w.Title),
            "available" => new StartHero(_answer, amounts),
            "hints" => new StartHintChips(_answer.Hints, amounts, Number("rows")),
            "month" => new StartMonth(_answer, _today, amounts, w.Title),
            "upcoming" => new StartNext(_answer, _today, amounts, Number("rows"), Number("days"), w.Title),
            "recent" => new StartLast([.. _last.Take(Number("rows"))], _today, amounts, w.Title),
            _ => new Piece(static (ref Html _) => { }),
        };
    }

    private static void Marked(ref Html h, string cls, IComponent inner)
    {
        h.Open(Tag.Div); h.Class(cls);
        inner.Write(ref h);
        h.Close(Tag.Div);
    }

    /// <summary>"Anpassen": the widgets as rows in their order, each with up, down, settings and remove, a line that says how many of how many there are, and the bar with "Fertig", "Widget hinzufügen" and "Zurücksetzen".</summary>
    private void DefineEdit(PageBody page)
    {
        var layout = _answer.Layout;
        page.Add(new Piece((ref Html h) =>
        {
            h.Open(Tag.Section); h.Class("card"u8); h.Class("pad"u8); h.Class("stack"u8);
            new BlockTitle(new T("start.edit")).Write(ref h);
            new Muted(new Say("start.edit_count", ("n", layout.Count.ToString(System.Globalization.CultureInfo.InvariantCulture)), ("max", StartLayout.MaxWidgets.ToString(System.Globalization.CultureInfo.InvariantCulture)))).Write(ref h);
            if (layout.Count == 0) { h.Open(Tag.P); h.T("start.edit_empty"); h.Close(Tag.P); }
            else new RowList(layout.Select((w, i) => Row(w, i, layout.Count))).Write(ref h);
            new Muted("start.edit_phone").Write(ref h);
            h.Close(Tag.Section);
        }));
        // a page of the person's own that has none of the draft's cards is offered the new one by name; it is the same step as "Zurücksetzen"
        var old = _answer.Custom && !layout.Any(w => StartLayout.Board.Contains(w.Kind));
        page.Add(new ActionBar(null, null,
            old ? new LinkButton("/start/reset?new=1", "start.adopt", ButtonKind.Tonal) { IconName = Ic.Refresh } : new LinkButton("/start/reset", "start.reset", ButtonKind.Quiet) { IconName = Ic.Refresh },
            new LinkButton("/start/add", "start.add", ButtonKind.Tonal) { IconName = Ic.Plus },
            new LinkButton("/", "start.done", ButtonKind.Primary) { IconName = Ic.Check }) { Pill = true });
    }

    private static IComponent Row(StartWidget w, int index, int count)
    {
        var kind = StartLayout.Find(w.Kind)!;
        var sub = new Piece((ref Html h) =>
        {
            h.T("start.w." + w.Kind + ".d");
            foreach (var s in kind.Settings) { h.Text(" · "); h.T("start.set." + s.Key + "." + StartLayout.Setting(w, s.Key)); }
        });
        IComponent Step(string what, string icon, string label, bool on) =>
            new Form("/", [new HiddenField("do", what), new HiddenField("id", w.Id), new Button(label, ButtonKind.Quiet) { IconName = icon, IconOnly = true }]) { Layout = "" }.When(on);
        IComponent[] end =
        [
            Step("up", Sym.Up, "start.up", index > 0),
            Step("down", Ic.Down, "start.down", index < count - 1),
            new LinkButton("/start/widget/" + w.Id, "start.settings", ButtonKind.Quiet) { IconName = Ic.Edit, IconOnly = true },
            Step("remove", Ic.Trash, "start.remove", true),
        ];
        var name = new Piece((ref Html h) => { if (w.Title is { } t) h.Text(t); else h.T("start.w." + w.Kind); });
        return new ListRow(new Lead(kind.Icon), name, sub, end);
    }
}

internal static class FormWhen
{
    /// <summary>The form, or nothing where the step is not possible (the first widget has no "up"); the row keeps its width.</summary>
    public static IComponent When(this Form form, bool on) => on ? form : new Piece(static (ref Html _) => { });
}
