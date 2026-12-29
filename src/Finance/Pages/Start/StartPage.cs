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
/// Start, draft A "Zahlen zuerst" (PAGES.md) as the board the person arranged (ARCHITECTURE 16.11): cards in quarters on a computer and halves on a phone, each where it was put, both devices in one markup (<see cref="CardGrid"/>).
/// Every figure is the answer of the function that owns it (<see cref="StartService"/>); the page only lays them out.
/// "Anpassen" (<c>/?edit=1&amp;device=pc|phone</c>) is the same page with its real cards in <see cref="CardGridEdit"/>: drag, size, remove, reset, and the store of all cards to add. It works without script (PAGE-01): every step is a form.
/// "Beträge verbergen" posts a form; a cookie of the device keeps it and the server then writes no amount (<see cref="Amounts"/>).
/// </summary>
[Page("/", FinanzenHost.Perm.Read)]
// one batch for what depends on nothing else, one for the rows the budgets count and the rates, then only what a person has (a depot, a loan that splits, the forecast). Measured with the rows of the walkthrough (a depot, a loan): 8 trips; 10 leaves room for the rates of another currency
// The window that puts a card together (?edit=1&own=…) reads the person's cards once more before, to know which card it opens
[Budget(Calls = 4, Trips = 10, Kb = 100, Ms = 150)]
public sealed class StartPage(ReadStart start, ReadStartLayout layout, ReadOwnCard preview, ReadBookings bookings, EditStartLayout edit, TimeProvider time,
    Base.Accounts.PasskeySite site, Base.Web.BaseAppOptions options, Microsoft.AspNetCore.Hosting.IWebHostEnvironment env, Finance.Banks.BankPictures pictures) : Page
{
    private StartAnswer _answer = null!;
    private IReadOnlyList<BookingDto> _last = [];
    private DateOnly _today;
    private bool _phone, _write, _editing, _hidden;
    // null: no such line; else whether it stands there from the start
    private bool? _line;

    // the window that puts a card together: which card ("new" or its id), what is chosen in it, what its source answers; _bare: only the window is written (the answer to a choice posted by script)
    private string _own = "";
    // the window that puts a card together is offered in three looks until one is chosen; only the address says which
    private OwnPick? _pick;
    private OwnLook? _look;
    private bool _bare;
    // the card whose choices are open, for a kind that is not put together
    private BoardItem? _set;

    /// <summary>"Beträge verbergen" is kept per device in this cookie; the server then writes no amount at all.</summary>
    internal const string HiddenCookie = "fin_hide";

    public override async ValueTask Load(PageContext c)
    {
        _write = c.Allows(FinanzenHost.Perm.Write);
        _editing = _write && c.Query("edit") == "1";
        _phone = c.Query("device") == "phone";
        _hidden = c.Request.Cookies[HiddenCookie] == "1";
        _today = DateOnly.FromDateTime(time.GetLocalNow().DateTime);
        // the line "not as a notification on this device": where push can work, until it is put away
        _line = DevicePush.Possible(site, options, env) && c.Request.Cookies[DevicePush.LineCookie] != "0" ? c.Request.Cookies[DevicePush.StateCookie] == "off" : null;
        if (_editing && c.Query("own") is { Length: > 0 } own)
        {
            _own = own;
            if (own == "new") _pick = OwnPick.New;
            else
            {
                var cards = await c.Run(layout, new None());
                if (!cards.Ok) { c.Fail(cards.Error!); return; }
                var card = Card(cards.Value, _phone, own);
                _pick = card is null ? null : OwnPick.Of(card);
                if (_pick is null) _set = card is not null && Chooses(card.Kind) ? card : null;
                if (_pick is null && _set is null) { c.Fail(Base.Core.Error.NotFound()); return; }
            }
        }
        var a = await c.Run(start, new StartAsk(_pick?.Look(_pick.Ids ?? []), Every: _editing));
        if (!a.Ok) { c.Fail(a.Error!); return; }
        _answer = a.Value;
        if (!_answer.HasAccounts) return;
        if (_pick is not null) _look = new(_answer.Board!.Currency, _today, _answer.Board.Own.GetValueOrDefault(_pick.What));
        // the newest booked rows, only for a board with the card. NoFuture only leaves the future apart (it is no filter), so the page asks for the days up to today, takes a few more rows than it shows (a pending card payment that already happened is a latest booking, DECISIONS); WholeDays false so that the cap holds
        var most = _answer.Cards.Pc.Concat(_answer.Cards.Phone).Where(w => w.Kind == "recent").Select(Rows).DefaultIfEmpty(0).Max();
        // the store shows this card too
        if (_editing) most = Math.Max(most, _set?.Kind == "recent" ? 15 : 5);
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
        if (what == StartDeviceLine.Put)
        {
            c.Request.HttpContext.Response.Cookies.Append(DevicePush.LineCookie, "0", Cookies.Options(c.Request, TimeSpan.FromDays(400)));
            return PageResult.Redirect("/");
        }
        if (what is "own" or "own-apply") return await Window(c, form, what == "own-apply");
        if (c.Query("undo") == "1")
        {
            var back = await c.Run(edit, new StartLayoutEdit("undo"));
            return back.Ok ? PageResult.Redirect("/?edit=1&device=" + (c.Query("device") == "phone" ? "phone" : "pc")) : PageResult.Fail(back.Error!);
        }
        var device = form.Get("device") == "phone" ? "phone" : "pc";
        var here = "/?edit=1&device=" + device;
        int? Whole(string name) => int.TryParse(form.Get(name), System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var n) ? n : null;
        var (row, col) = (Whole("row"), Whole("col"));
        var id = form.Get("id") is { Length: > 0 } named ? named : null;
        if (what == "step")
        {
            // without script a card goes one place at a time
            var now = await c.Run(layout, new None());
            if (!now.Ok) return PageResult.Fail(now.Error!);
            if ((device == "phone" ? now.Value.Phone : now.Value.Pc).FirstOrDefault(x => x.Id == id) is not { } at) return PageResult.Redirect(here);
            (what, row, col) = ("place", Math.Max(0, at.Row!.Value + (form.Get("to") switch { "up" => -1, "down" => 1, _ => 0 })), Math.Max(0, at.Col!.Value + (form.Get("to") switch { "left" => -1, "right" => 1, _ => 0 })));
        }
        if (what is not ("place" or "width" or "remove" or "add" or "reset")) return PageResult.Fail(Base.Core.Error.Invalid("invalid", "Unknown action."));
        var done = await c.Run(edit, new StartLayoutEdit(what, device, id, form.Get("kind") is { Length: > 0 } kind ? kind : null, Width: Whole("width"), Row: row, Col: col, Insert: form.Get("insert") == "1", Height: Whole("height")));
        // a card that is not there any more (two tabs): the board is shown as it is
        if (!done.Ok && done.Error!.Kind != ErrorKind.NotFound)
            return done.Error.Fields?.ContainsKey("cards") == true ? PageResult.Redirect(here, "start.board_full") : PageResult.Fail(done.Error);
        if (done.Ok && what is ("reset" or "remove")) return PageResult.Redirect(here, what == "reset" ? "start.reset_done" : "start.removed", action: new HintAction(here + "&undo=1", "start.undo", Post: true));
        // the card that was added has the focus
        return PageResult.Redirect(done.Ok && done.Value.Card is { } added ? here + "&focus=" + Uri.EscapeDataString(added) : here);
    }

    private static BoardItem? Card(StartLayoutView board, bool phone, string id)
    {
        var (first, then) = phone ? (board.Phone, board.Pc) : (board.Pc, board.Phone);
        return first.FirstOrDefault(w => w.Id == id) ?? then.FirstOrDefault(w => w.Id == id);
    }

    /// <summary>
    /// A post of the window that puts a card together. A choice to look at is answered with the window as it then is (by script: the window alone, read with only what the choice needs; without script: the whole page).
    /// "Übernehmen" makes the choice hold, refuses a part that is not the person's and stores the card.
    /// </summary>
    private async Task<PageResult> Window(PageContext c, FormData form, bool apply)
    {
        if (!c.Allows(FinanzenHost.Perm.Write)) return PageResult.Fail(Base.Core.Error.Forbidden());
        var phone = c.Query("device") == "phone";
        var device = phone ? "phone" : "pc";
        var here = "/?edit=1&device=" + device;
        var id = c.Query("own") ?? "";
        if (id != "new")
        {
            var board = await c.Run(layout, new None());
            if (!board.Ok) return PageResult.Fail(board.Error!);
            if (Card(board.Value, phone, id) is { } simple && OwnPick.Of(simple) is null) return Chooses(simple.Kind) ? await Choices(c, form, apply, board.Value, simple, here) : PageResult.Fail(Base.Core.Error.NotFound());
        }
        var read = await OwnPosted.Read(c, form, preview);
        if (!read.Ok) return PageResult.Fail(read.Error!);
        var (pick, look, shape, _) = read.Value;
        if (apply && look.Data is not null)
        {
            var unknown = read.Value.Unknown;
            if (unknown.Count > 0)
            {
                var cards = await c.Run(layout, new None());
                if (!cards.Ok) return PageResult.Fail(cards.Error!);
                var before = Card(cards.Value, phone, id) is { Kind: OwnCard.Kind } card ? OwnCard.Parse(card.Settings)?.Ids ?? [] : [];
                if (unknown.Any(x => !before.Contains(x))) return PageResult.Fail(Base.Core.Error.Invalid("invalid", "A chosen part does not exist."));
            }
            if (read.Value.Holds)
            {
                var done = await c.Run(edit, new StartLayoutEdit("put", device, id == "new" ? null : id, Title: pick.Title, Settings: shape.Card.Settings()));
                if (!done.Ok) return done.Error!.Fields?.ContainsKey("cards") == true ? PageResult.Redirect(here, "start.board_full") : PageResult.From(done.Error);
                return PageResult.Redirect(here + "&focus=" + Uri.EscapeDataString(done.Value.Card!), id == "new" ? "start.own.added" : "start.saved", action: new HintAction(here + "&undo=1", "start.undo", Post: true));
            }
        }
        if (c.Request.Headers["X-Base"] != "1")
        {
            await Load(c);
            if (c.Error is not null) return PageResult.Fail(c.Error);
        }
        else
        {
            (_bare, _editing, _own) = (true, true, id);
            _phone = phone;
            _hidden = c.Request.Cookies[HiddenCookie] == "1";
        }
        (_pick, _look) = (pick, look);
        return PageResult.Render();
    }

    /// <summary>The same for a card whose kind has its own choices and is not put together.</summary>
    private async Task<PageResult> Choices(PageContext c, FormData form, bool apply, StartLayoutView board, BoardItem card, string here)
    {
        var kind = BoardLayout.Find(card.Kind)!;
        var settings = kind.Settings.ToDictionary(s => s.Key, s => form.Get(StartSetWindow.Setting + s.Key));
        if (apply)
        {
            // a card that stands on the other device only is changed there
            var phone = c.Query("device") == "phone";
            var device = (phone ? board.Phone : board.Pc).Any(x => x.Id == card.Id) == phone ? "phone" : "pc";
            var done = await c.Run(edit, new StartLayoutEdit("set", device, card.Id, Title: kind.Titled ? form.Get("title") : null, Settings: settings));
            return done.Ok ? PageResult.Redirect(here + "&focus=" + Uri.EscapeDataString(card.Id), "start.saved") : PageResult.From(done.Error!);
        }
        await Load(c);
        if (c.Error is not null) return PageResult.Fail(c.Error);
        var title = form.Get("title").Trim();
        // a value that is not offered falls back to the usual one
        _set = card with { Title = kind.Titled && title.Length > 0 ? title[..Math.Min(title.Length, BoardLayout.MaxTitle)] : null, Settings = kind.Settings.ToDictionary(s => s.Key, s => s.Values.Contains(settings[s.Key]) ? settings[s.Key] : s.Default) };
        _bare = c.Request.Headers["X-Base"] == "1";
        return PageResult.Render();
    }

    private static bool Chooses(string kind) => BoardLayout.Find(kind) is { } k && (k.Titled || k.Settings.Length > 0);

    public override void Define(PageBody page)
    {
        page.Title("nav.start").HeadUnseen();
        if (_bare) { page.Add(Own(new Amounts(_hidden))); return; }
        var a = _answer;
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
            var keys = new ActionBar(null, null,
            [
                new LinkButton("/", "start.done", ButtonKind.Primary) { IconName = Ic.Check }, new LinkButton("#ge-store", "start.store", ButtonKind.Quiet) { IconName = Ic.Plus },
                new Button("start.reset", ButtonKind.Quiet) { IconName = Ic.Refresh, FormId = "ge-reset" },
            ]) { Place = ActionPlace.Under };
            page.Add(new Piece((ref Html h) => { h.Open(Tag.Div); h.Class("sp-page"u8); h.Class("stack"u8); Arrange(ref h, amounts); h.Close(Tag.Div); }));
            page.Add(keys);
            page.Add(keys.Here);
            if (_pick is not null || _set is not null) page.Add(Own(amounts));
            return;
        }
        // this branch only: the way to the three looks of three pages
        page.Add(new Card(null, new LinkRow("looks.title", null, Looks.Choose, "looks.start")));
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

    private IComponent Own(Amounts amounts)
    {
        var here = "/?edit=1&device=" + (_phone ? "phone" : "pc");
        if (_set is { } set) return new StartSetWindow(set, Widget(set with { Width = _phone ? 2 : Math.Max(2, set.Width) }, "preview", amounts), here + "&own=" + Uri.EscapeDataString(_own), here);
        return new Piece((ref Html h) => new StartWindow(_pick!, _look!, amounts, here + "&own=" + Uri.EscapeDataString(_own), here).Write(ref h));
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
        var (pc, phone) = (_answer.Cards.Pc.Where(w => !Empty(w)).ToList(), _answer.Cards.Phone.Where(w => !Empty(w)).ToList());
        if (pc.Count == 0 && phone.Count == 0) { new Muted("start.edit_empty").Write(ref h); return; }
        static bool Same(BoardItem x, BoardItem y) => x.Id == y.Id && (!ByWidth(x.Kind) || (x.Width == 1) == (y.Width == 1)) && x.Title == y.Title && x.Settings.Count == y.Settings.Count && x.Settings.All(s => y.Settings.TryGetValue(s.Key, out var v) && v == s.Value);
        // what can have nothing to show leaves no row of its own empty
        (pc, phone) = ([.. BoardGrid.Tidy(pc)], [.. BoardGrid.Tidy(phone)]);
        var cards = new List<GridCard>();
        foreach (var w in pc)
        {
            // one markup for both devices: rows for the higher of the two, a picture that also fits the lower one
            var twin = phone.FirstOrDefault(x => Same(w, x));
            var both = w with { Height = Math.Max(w.Height ?? 0, twin?.Height ?? 0) is > 0 and var high ? high : null };
            cards.Add(new GridCard(w.Id, Name(h, w), Widget(both, w.Id, amounts, twin is null ? w.Height : Math.Min(w.Height ?? Usual, twin.Height ?? Usual)), w, twin));
        }
        foreach (var w in phone.Where(x => !pc.Any(y => Same(y, x)))) cards.Add(new GridCard(w.Id, Name(h, w), Widget(w, pc.Any(x => x.Id == w.Id) ? w.Id + "-phone" : w.Id, amounts), null, w));
        new CardGrid(cards).Write(ref h);
    }

    // a card in more than one look: the one that was chosen

    // these are written for their width: one figure when the card is narrow
    private static bool ByWidth(string kind) => kind is BoardLayout.FreeCard or BoardLayout.OwedCard;

    // "Frei" and what is owed can have nothing to show: no hole stays on the page then
    private bool Empty(BoardItem w) => w.Kind == BoardLayout.FreeCard && _answer.Free is null || w.Kind == BoardLayout.OwedCard && _answer.Owed is null;

    /// <summary>"Anpassen": the chosen device's cards as they are, with their keys, and the store of every card there is.</summary>
    private void Arrange(ref Html h, Amounts amounts)
    {
        var wire = _phone ? "phone" : "pc";
        var here = "/?edit=1&device=";
        h.Open(Tag.Div); h.Class("ge-bar"u8);
        new Capsule("start.arrange_for", new NavLink(here + "pc", "start.for_pc") { Current = !_phone, IconName = "monitor" }, new NavLink(here + "phone", "start.for_phone") { Current = _phone, IconName = "phone" }).Write(ref h);
        h.Open(Tag.Span); h.Class("ge-hint"u8); h.Class("ge-mouse"u8); h.T("start.arrange_mouse"); h.Close(Tag.Span);
        h.Open(Tag.Span); h.Class("ge-hint"u8); h.Class("ge-finger"u8); h.T("start.arrange_finger"); h.Close(Tag.Span);
        h.Close(Tag.Div);
        var on = _answer.Cards.Of(_phone);
        var cards = new List<GridCard>();
        foreach (var w in on)
        {
            cards.Add(new GridCard(w.Id, Name(h, w), Widget(w, w.Id, amounts), _phone ? null : w, _phone ? w : null)
            {
                EditHref = Chooses(w.Kind) ? here + wire + "&own=" + w.Id : null,
            });
        }
        var store = new List<StoreCard>();
        foreach (var k in BoardLayout.Kinds)
        {
            // an own card is put together in its own window; what has nothing to show is not offered
            var one = BoardLayout.Fresh(k.Kind, "store-" + k.Kind);
            if (k.Kind != OwnCard.Kind && !Empty(one)) store.Add(new StoreCard(k.Kind, h.Plain("start.w." + k.Kind), one.Width, Widget(one, one.Id, amounts), on.Any(w => w.Kind == k.Kind)));
        }
        new CardGridEdit(cards, store, _phone, here + wire + "&own=new").Write(ref h);
        h.Open(Tag.Div); h.Class("sp-gone"u8);
        new Form("/", [new HiddenField("do", "reset"), new HiddenField("device", wire)]) { Id = "ge-reset", Layout = "" }.Write(ref h);
        h.Close(Tag.Div);
    }

    private string Name(in Html h, BoardItem w) => w.Kind == OwnCard.Kind ? StartOwn.NameOf(h, w, _answer.Board) : w.Title ?? h.Plain("start.w." + w.Kind);

    private static int Number(BoardItem w, string key) => int.Parse(BoardLayout.Setting(w, key), System.Globalization.CultureInfo.InvariantCulture);

    /// <summary>The steps of 40 px that a picture card without a height of its own has at least.</summary>
    private const int Usual = 9;

    /// <summary>
    /// How many rows a list on a card has: as many as the person chose, and more where the card is so high that they leave room (a row is about 62 px, the title and the link under the list 88). With the two devices of one card
    /// the higher one counts; on the other the list scrolls.
    /// </summary>
    internal static int Rows(BoardItem w) => Math.Max(Number(w, "rows"), w.Height is { } cells ? (cells * 40 - 88) / 62 : 0);

    /// <summary>The part of the page that a card is, with the choices of the card; <paramref name="dom"/> keeps the ids of its charts apart.</summary>
    private IComponent Widget(BoardItem w, string dom, Amounts amounts, int? room = null)
    {
        room ??= w.Height;
        var board = _answer.Board!;
        return w.Kind switch
        {
            "worth" or "income" or "spending" or "left" or "balance" => new StartFigure(w.Kind, board, amounts, w.Title),
            BoardLayout.FreeCard => _answer.Free is { } free ? new StartFree(free, amounts, w.Width == 1, BoardLayout.Setting(w, "parts") == "open", dom) : new Card(null, new Muted("start.free_none")),
            BoardLayout.OwedCard => _answer.Owed is { } owed ? new StartOwed(owed, amounts, w.Width == 1) : new Card(null, new Muted("start.owed_none")),
            "important" => new StartImportant(_answer, board, amounts, Rows(w), w.Title) { DeviceLine = _editing ? null : _line },
            "flow" => new StartFlow(board, amounts, w.Title, "start-flow-" + dom, room),
            "budgets" => new StartBudgets(board, amounts, Rows(w), w.Title),
            "categories" => new StartCategories(board, amounts, Rows(w), w.Title),
            "wealth" => new StartWorthLine(board, amounts, w.Title, "start-worth-" + dom, room),
            "sofar" => new StartSoFar(board, amounts, w.Title, "start-sofar-" + dom, room),
            "accounts" => new StartAccounts(board, amounts, Rows(w), w.Title, pictures),
            "goals" => new StartGoals(board, amounts, Rows(w), w.Title),
            "available" => new StartHero(_answer, amounts),
            // the line stands under the first warnings only: under the chips where there is no "Wichtig"
            "hints" => new StartHintChips(_answer.Hints, amounts, Rows(w)) { DeviceLine = _editing || _answer.Cards.Pc.Concat(_answer.Cards.Phone).Any(x => x.Kind == "important") ? null : _line },
            OwnCard.Kind => new StartOwn(w, board, amounts, "start-own-" + dom) { Room = room },
            "month" => new StartMonth(_answer, _today, amounts, w.Title),
            "upcoming" => new StartNext(_answer, _today, amounts, Rows(w), Number(w, "days"), w.Title),
            "recent" => new StartLast([.. _last.Take(Rows(w))], _today, amounts, w.Title),
            _ => new Piece(static (ref Html _) => { }),
        };
    }
}
