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
/// Start, draft A "Zahlen zuerst" (PAGES.md) as the board the person arranged (ARCHITECTURE 16.11): cards in quarters on a computer and halves on a phone, both devices in one markup (the base's <see cref="WidgetBoard"/>).
/// Every figure is the answer of the function that owns it (<see cref="StartService"/>); the page only lays them out.
/// "Anpassen" (<c>/?edit=1&amp;device=pc|phone</c>) is the same page with its real cards in the base's <see cref="WidgetBoardEdit"/>: drag, width, remove, add, reset. It works without script (PAGE-01): every step is a form.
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
    private BoardDevice? _device;
    private bool _write, _editing, _hidden;

    /// <summary>"Beträge verbergen" is kept per device in this cookie; the server then writes no amount at all.</summary>
    internal const string HiddenCookie = "fin_hide";

    public override async ValueTask Load(PageContext c)
    {
        _write = c.Allows(FinanzenHost.Perm.Write);
        _editing = _write && c.Query("edit") == "1";
        _device = c.Query("device") switch { "pc" => BoardDevice.Wide, "phone" => BoardDevice.Phone, _ => null };
        _hidden = c.Request.Cookies[HiddenCookie] == "1";
        _today = DateOnly.FromDateTime(time.GetLocalNow().DateTime);
        var a = await c.Run(start, new None());
        if (!a.Ok) { c.Fail(a.Error!); return; }
        _answer = a.Value;
        if (!_answer.HasAccounts) return;
        // the newest booked rows, only for a board with the card. NoFuture only leaves the future apart (it is no filter), so the page asks for the days up to today, takes a few more rows than it shows (a pending card payment that already happened is a latest booking, DECISIONS); WholeDays false so that the cap holds
        var most = _answer.Cards.Pc.Concat(_answer.Cards.Phone).Where(w => w.Kind == "recent").Select(w => Number(w, "rows")).DefaultIfEmpty(0).Max();
        if (most == 0) return;
        var b = await c.Run(bookings, new BookingsQuery(To: _today, NoFuture: true, Limit: 25, WholeDays: false));
        if (!b.Ok) { c.Fail(b.Error!); return; }
        _last = [.. b.Value.Rows.Where(r => r.Day is { } d && d <= _today).Take(most)];
    }

    /// <summary>"Beträge verbergen" and "Beträge zeigen" set the cookie of this device; else a press on the board (or "Zurück" after a reset): one call of <see cref="EditStartLayout"/> and the arranging view shows itself again.</summary>
    public override async ValueTask<PageResult> Post(PageContext c, FormData form)
    {
        var what = form.Get("do");
        if (what is "hide" or "show")
        {
            // a choice of this device, not of the person's data: a reader may make it too
            c.Request.HttpContext.Response.Cookies.Append(HiddenCookie, what == "hide" ? "1" : "", Cookies.Options(c.Request, what == "hide" ? TimeSpan.FromDays(400) : TimeSpan.Zero));
            return PageResult.Redirect("/");
        }
        if (c.Query("undo") == "1")
        {
            var back = await c.Run(edit, new StartLayoutEdit("undo"));
            return back.Ok ? PageResult.Redirect("/?edit=1&device=" + (c.Query("device") == "phone" ? "phone" : "pc")) : PageResult.Fail(back.Error!);
        }
        if (BoardChange.Read(form) is not { } change) return PageResult.Fail(Base.Core.Error.Invalid("invalid", "Unknown action."));
        var device = change.Device == BoardDevice.Phone ? "phone" : "pc";
        var here = "/?edit=1&device=" + device;
        if (change.Do == BoardDo.Device) return PageResult.Redirect(here);
        // adding an own card says its choice with it (the fields "title" and "s.…", as the window that puts one together sends them)
        var own = change.Do == BoardDo.Add && change.Card == OwnCard.Kind;
        var done = await c.Run(edit, new StartLayoutEdit(change.Do.ToString().ToLowerInvariant(), device, change.Id, change.Card, Title: own ? form.Get("title") : null, Width: change.Width == 0 ? null : change.Width,
            Settings: own ? OwnCard.Fields.Where(k => form.Get("s." + k).Length > 0).ToDictionary(k => k, k => form.Get("s." + k)) : null, Order: [.. change.Ids]));
        // a card that is not there any more (two tabs): the board is shown as it is
        if (!done.Ok && done.Error!.Kind != ErrorKind.NotFound)
            return done.Error.Fields?.ContainsKey("cards") == true ? PageResult.Redirect(here, "start.board_full") : PageResult.Fail(done.Error);
        return change.Do == BoardDo.Reset ? PageResult.Redirect(here, "start.reset_done", action: new HintAction(here + "&undo=1", "start.undo", Post: true)) : PageResult.Redirect(here);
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
        var amounts = new Amounts(_hidden);
        if (_editing)
        {
            page.Add(new Piece((ref Html h) => { h.Open(Tag.Div); h.Class("sp-page"u8); Arrange(ref h, amounts); h.Close(Tag.Div); }));
            return;
        }
        if (a.Fill is { } fill) page.Add(new FillNoticePart(fill, _write, "/"));
        var bar = Bar(amounts);
        page.Add(new Piece((ref Html h) => { h.Open(Tag.Div); h.Class("sp-page"u8); h.Class("stack"u8); Board(ref h, amounts); h.Close(Tag.Div); }));
        var figures = a.Cards.Pc.Concat(a.Cards.Phone).Any(x => x.Kind is "income" or "spending" or "left");
        if (a.Failed.Count > 0 || (figures && !a.Board!.MonthsComplete)) page.Add(new Muted("start.parts_incomplete"));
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

    /// <summary>Both devices in one markup: a card that is the same on both is written once; one whose title or choices differ is written once for each.</summary>
    private void Board(ref Html h, Amounts amounts)
    {
        var (pc, phone) = (_answer.Cards.Pc, _answer.Cards.Phone);
        if (pc.Count == 0 && phone.Count == 0) { new Muted("start.edit_empty").Write(ref h); return; }
        static bool Same(BoardItem x, BoardItem y) => x.Id == y.Id && x.Title == y.Title && x.Settings.Count == y.Settings.Count && x.Settings.All(s => y.Settings.TryGetValue(s.Key, out var v) && v == s.Value);
        var cards = new List<BoardCard>();
        var taken = new HashSet<int>();
        for (var i = 0; i < pc.Count; i++)
        {
            var j = -1;
            for (var k = 0; k < phone.Count && j < 0; k++) if (Same(pc[i], phone[k])) j = k;
            if (j >= 0) taken.Add(j);
            cards.Add(new BoardCard(pc[i].Id, Name(h, pc[i]), Widget(pc[i], pc[i].Id, amounts)) { Wide = new(i, pc[i].Width), Phone = j < 0 ? null : new(j, phone[j].Width) });
        }
        for (var j = 0; j < phone.Count; j++)
        {
            if (taken.Contains(j)) continue;
            var id = pc.Any(x => x.Id == phone[j].Id) ? phone[j].Id + "-phone" : phone[j].Id;
            cards.Add(new BoardCard(id, Name(h, phone[j]), Widget(phone[j], id, amounts)) { Phone = new(j, phone[j].Width) });
        }
        new WidgetBoard([.. cards]).Write(ref h);
    }

    /// <summary>"Anpassen": the chosen device's cards as they are, with the base's keys on each, and below what can be added.</summary>
    private void Arrange(ref Html h, Amounts amounts)
    {
        var phone = _device == BoardDevice.Phone;
        var wire = phone ? "phone" : "pc";
        var on = _answer.Cards.Of(phone);
        var cards = new BoardCard[on.Count];
        for (var i = 0; i < on.Count; i++)
        {
            var w = on[i];
            var kind = BoardLayout.Find(w.Kind)!;
            BoardPlace place = new(i, w.Width);
            cards[i] = new BoardCard(w.Id, Name(h, w), Widget(w, w.Id, amounts))
            {
                Wide = phone ? null : place, Phone = phone ? place : null,
                EditHref = kind.Titled || kind.Settings.Length > 0 ? "/start/widget/" + w.Id + "?device=" + wire : null,
            };
        }
        var pool = new List<BoardOffer>();
        // an own card is put together in its own window, which offers it
        foreach (var k in BoardLayout.Kinds) if (k.Kind != OwnCard.Kind && on.All(c => c.Kind != k.Kind)) pool.Add(new BoardOffer(k.Kind, h.Plain("start.w." + k.Kind)));
        new WidgetBoardEdit("/", "/", cards) { Device = _device, Pool = pool }.Write(ref h);
    }

    private string Name(in Html h, BoardItem w) => w.Kind == OwnCard.Kind ? StartOwn.NameOf(h, w, _answer.Board) : w.Title ?? h.Plain("start.w." + w.Kind);

    private static int Number(BoardItem w, string key) => int.Parse(BoardLayout.Setting(w, key), System.Globalization.CultureInfo.InvariantCulture);

    /// <summary>The part of the page that a card is, with the choices of the card; <paramref name="dom"/> keeps the ids of its charts apart.</summary>
    private IComponent Widget(BoardItem w, string dom, Amounts amounts)
    {
        var board = _answer.Board!;
        return w.Kind switch
        {
            "worth" or "income" or "spending" or "left" or "balance" => new StartFigure(w.Kind, board, amounts, w.Title),
            "important" => new StartImportant(_answer, board, amounts, Number(w, "rows"), w.Title),
            "flow" => new StartFlow(board, amounts, w.Title, "start-flow-" + dom),
            "budgets" => new StartBudgets(board, amounts, Number(w, "rows"), w.Title),
            "categories" => new StartCategories(board, amounts, Number(w, "rows"), w.Title),
            "wealth" => new StartWorthLine(board, amounts, w.Title, "start-worth-" + dom),
            "sofar" => new StartSoFar(board, amounts, w.Title, "start-sofar-" + dom),
            "accounts" => new StartAccounts(board, amounts, Number(w, "rows"), w.Title),
            "goals" => new StartGoals(board, amounts, Number(w, "rows"), w.Title),
            "available" => new StartHero(_answer, amounts),
            "hints" => new StartHintChips(_answer.Hints, amounts, Number(w, "rows")),
            OwnCard.Kind => new StartOwn(w, board, amounts, "start-own-" + dom),
            "month" => new StartMonth(_answer, _today, amounts, w.Title),
            "upcoming" => new StartNext(_answer, _today, amounts, Number(w, "rows"), Number(w, "days"), w.Title),
            "recent" => new StartLast([.. _last.Take(Number(w, "rows"))], _today, amounts, w.Title),
            _ => new Piece(static (ref Html _) => { }),
        };
    }
}
