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
// The window that puts a card together (?edit=1&own=…) reads the person's cards once more before, to know which card it opens
[Budget(Calls = 3, Trips = 10, Kb = 100, Ms = 150)]
public sealed class StartPage(ReadStart start, ReadStartLayout layout, ReadOwnCard preview, ReadBookings bookings, EditStartLayout edit, TimeProvider time) : Page
{
    private StartAnswer _answer = null!;
    private IReadOnlyList<BookingDto> _last = [];
    private DateOnly _today;
    private BoardDevice? _device;
    private bool _write, _editing, _hidden, _admin;

    // the window that puts a card together: which card ("new" or its id), what is chosen in it, what its source answers; _bare: only the window is written (the answer to a choice posted by script)
    private string _own = "";
    private OwnPick? _pick;
    private OwnLook? _look;
    private bool _bare;

    /// <summary>"Beträge verbergen" is kept per device in this cookie; the server then writes no amount at all.</summary>
    internal const string HiddenCookie = "fin_hide";

    public override async ValueTask Load(PageContext c)
    {
        _write = c.Allows(FinanzenHost.Perm.Write);
        _admin = c.Allows(FinanzenHost.Perm.Admin);
        _editing = _write && c.Query("edit") == "1";
        _device = c.Query("device") switch { "pc" => BoardDevice.Wide, "phone" => BoardDevice.Phone, _ => null };
        _hidden = c.Request.Cookies[HiddenCookie] == "1";
        _today = DateOnly.FromDateTime(time.GetLocalNow().DateTime);
        if (_editing && c.Query("own") is { Length: > 0 } own)
        {
            _own = own;
            if (own == "new") _pick = OwnPick.New;
            else
            {
                var cards = await c.Run(layout, new None());
                if (!cards.Ok) { c.Fail(cards.Error!); return; }
                _pick = Card(cards.Value, _device == BoardDevice.Phone, own) is { } card ? OwnPick.Of(card) : null;
                if (_pick is null) { c.Fail(Base.Core.Error.NotFound()); return; }
            }
        }
        var a = await c.Run(start, new StartAsk(_pick?.Look(_pick.Ids ?? [])));
        if (!a.Ok) { c.Fail(a.Error!); return; }
        _answer = a.Value;
        if (!_answer.HasAccounts) return;
        if (_pick is not null) _look = new(_answer.Board!.Currency, _today, _answer.Board.Own.GetValueOrDefault(_pick.What));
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
        if (what is "own" or "own-apply") return await Window(c, form, what == "own-apply");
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
        // a second card of a kind that is already there is offered as "kind.more"
        var kind = change.Card?.EndsWith(Again, StringComparison.Ordinal) == true ? change.Card[..^Again.Length] : change.Card;
        var done = await c.Run(edit, new StartLayoutEdit(change.Do.ToString().ToLowerInvariant(), device, change.Id, kind, Title: own ? form.Get("title") : null, Width: change.Width == 0 ? null : change.Width,
            Settings: own ? OwnCard.Fields.Where(k => form.Get("s." + k).Length > 0).ToDictionary(k => k, k => form.Get("s." + k)) : null, Order: [.. change.Ids]));
        // a card that is not there any more (two tabs): the board is shown as it is
        if (!done.Ok && done.Error!.Kind != ErrorKind.NotFound)
            return done.Error.Fields?.ContainsKey("cards") == true ? PageResult.Redirect(here, "start.board_full") : PageResult.Fail(done.Error);
        if (change.Do == BoardDo.Reset) return PageResult.Redirect(here, "start.reset_done", action: new HintAction(here + "&undo=1", "start.undo", Post: true));
        // the card that was added has the focus
        var added = change.Do == BoardDo.Add && done.Ok ? (device == "phone" ? done.Value.Phone : done.Value.Pc)[^1].Id : null;
        return PageResult.Redirect(added is null ? here : here + "&focus=" + Uri.EscapeDataString(added));
    }

    private const string Again = ".more";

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
        var what = OwnCard.Goes.Any(g => g.What == form.Get("what")) ? form.Get("what") : OwnCard.Worth;
        // the list of the parts belongs to what it was made for: after another "Was" everything is chosen
        IReadOnlyList<string>? ids = form.Get("for") == what ? form.GetAll("ids") : null;
        var months = int.TryParse(form.Get("months"), System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var m) && OwnCard.Spans.Contains(m) ? m : 12;
        var colour = form.Get("colour") is [var digit] && char.IsAsciiDigit(digit) ? digit - '0' : (int?)null;
        var title = form.Get("title").Trim();
        var pick = new OwnPick(what, form.Get("how"), form.Get("split") == "apart", ids, months, OwnCard.Comparisons.Contains(form.Get("compare")) ? form.Get("compare") : "none", form.Get("target").Trim(), colour,
            title.Length > OwnCard.MaxName ? title[..OwnCard.MaxName] : title);
        var found = await c.Run(preview, pick.Look(ids ?? []));
        if (!found.Ok) return PageResult.Fail(found.Error!);
        var shape = pick.Shape(found.Value.Data ?? OwnData.None(what));
        if (apply && found.Value.Data is { } data)
        {
            // a chosen part that is not there is gone (it was on the card) and left out, or was never the person's and is refused
            var unknown = (ids ?? []).Where(x => data.Parts.All(p => p.Id != x)).ToList();
            if (unknown.Count > 0)
            {
                var cards = await c.Run(layout, new None());
                if (!cards.Ok) return PageResult.Fail(cards.Error!);
                var before = Card(cards.Value, phone, id) is { Kind: OwnCard.Kind } card ? OwnCard.Parse(card.Settings)?.Ids ?? [] : [];
                if (unknown.Any(x => !before.Contains(x))) return PageResult.Fail(Base.Core.Error.Invalid("invalid", "A chosen part does not exist."));
            }
            if (!shape.Nothing && !shape.TooMany)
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
            _device = phone ? BoardDevice.Phone : BoardDevice.Wide;
            _hidden = c.Request.Cookies[HiddenCookie] == "1";
        }
        (_pick, _look) = (pick, found.Value);
        return PageResult.Render();
    }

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
            page.Add(new Piece((ref Html h) => { h.Open(Tag.Div); h.Class("sp-page"u8); Arrange(ref h, amounts); h.Close(Tag.Div); }));
            if (_pick is not null) page.Add(Own(amounts));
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

    private IComponent Own(Amounts amounts)
    {
        var here = "/?edit=1&device=" + (_device == BoardDevice.Phone ? "phone" : "pc");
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

    // a card in more than one look: which one, and for an administrator the switch under it
    private char LookOf(string what) => _admin ? Looks.Of(_answer.Looks, what) : Looks.First;
    private LookSwitch? Choose(string what) => _admin && !_editing ? new LookSwitch(what, LookOf(what), "/") : null;

    // these are written for their width: one figure when the card is narrow
    private static bool ByWidth(string kind) => kind is BoardLayout.FreeCard or BoardLayout.OwedCard;

    // "Frei" and what is owed can have nothing to show: no hole stays on the page then
    private bool Empty(BoardItem w) => w.Kind == BoardLayout.FreeCard && _answer.Free is null || w.Kind == BoardLayout.OwedCard && _answer.Owed is null;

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
                // what the window can put together opens in it; "Wichtig" and the old kinds keep their small window
                EditHref = w.Kind == OwnCard.Kind || OwnPick.Ready(w.Kind) is not null ? "/?edit=1&device=" + wire + "&own=" + w.Id
                    : kind.Titled || kind.Settings.Length > 0 ? "/start/widget/" + w.Id + "?device=" + wire : null,
            };
        }
        var pool = new List<BoardOffer>();
        // an own card is put together in its own window, which offers it
        foreach (var k in BoardLayout.Kinds) if (k.Kind != OwnCard.Kind && on.All(c => c.Kind != k.Kind)) pool.Add(new BoardOffer(k.Kind, h.Plain("start.w." + k.Kind)));
        // then a second one of those that are there
        foreach (var k in BoardLayout.Kinds) if (k.Kind != OwnCard.Kind && on.Any(c => c.Kind == k.Kind)) pool.Add(new BoardOffer(k.Kind + Again, h.Plain("start.pool_again").Replace("{name}", h.Plain("start.w." + k.Kind), StringComparison.Ordinal)));
        new WidgetBoardEdit("/", "/", cards) { Device = _device, Pool = pool, OwnHref = "/?edit=1&device=" + wire + "&own=new" }.Write(ref h);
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
            BoardLayout.FreeCard => _answer.Free is { } free ? new StartFree(free, amounts, LookOf(Looks.FreeCard), w.Width == 1, BoardLayout.Setting(w, "parts") == "open", dom, Choose(Looks.FreeCard)) : new Card(null, new Muted("start.free_none")),
            BoardLayout.OwedCard => _answer.Owed is { } owed ? new StartOwed(owed, amounts, LookOf(Looks.OwedCard), w.Width == 1, Choose(Looks.OwedCard)) : new Card(null, new Muted("start.owed_none")),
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
