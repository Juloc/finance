using Base.Core;
using Base.Service;
using Base.Ui;
using Finance.Accounts;
using Finance.Balances;
using Finance.Banks;
using Finance.Bookings;
using Finance.Forecast;
using Finance.Services;

namespace Finance.Pages;

/// <summary>
/// One account (PAGES.md): its card, large, with the keys to fetch and to read a file under it, and three parts: the latest bookings, the details, the fetching. From 1700 px on the three stand beside each other; below that a capsule
/// says which one is shown (<c>?part=</c>, so it works without script and has an address). The list of all its bookings stays at <c>/accounts/{id}</c>, where every link to an account already leads.
/// </summary>
[Page("/accounts/{id:guid}/details", FinanzenHost.Perm.Read)]
[Budget(Trips = 14, Kb = 110, Ms = 200)]    // the list of Buchungen as on its own page, and the line until the salary; a depot's value is read by the depot service, as on Konten; only the page of a depot pays for it
public sealed class AccountPlacePage(ReadAccountPlace read, ReadBookings bookings, ReadAccountReach reach, ReadBookingHead readHead, SetAccountInSum setInSum, SetAccountKeepsIban setKeeps, ReadDepots depots, TimeProvider clock, BankPictures pictures) : Page
{
    private static readonly string[] Parts = ["bookings", "rates", "details", "fetch"];
    private AccountPlace _view = null!;
    private BookingsQuery _query = new();
    private BookingsView? _list;
    private AccountReach? _reach;
    private string? _look;
    private BookingHeadView? _head;
    private string _part = "bookings";
    private bool _write;
    private DateOnly _today;

    private AccountDto Account => _view.Account;
    private string Here => AccountLinks.Page(Account.Id);

    public override async ValueTask Load(PageContext c)
    {
        _write = c.Allows(FinanzenHost.Perm.Write);
        _part = c.Query("part") is { } p && Parts.Contains(p) ? p : "bookings";
        _today = DateOnly.FromDateTime(clock.GetLocalNow().DateTime);
        var result = await c.Run(read, new ById(c.RouteGuid("id") ?? Guid.Empty));
        if (!result.Ok) { c.Fail(result.Error!); return; }
        _view = result.Value;
        if (_view.Card is null && _part == "rates") _part = "bookings";
        if (Account.Kind == "depot" && await c.Run(depots, new DepotsQuery()) is { Ok: true } d) _view = _view with { Account = DepotValues.On(Account, d.Value) };
        if (Account.Kind == "depot") return;
        _look = Looks.Of(c);
        _query = _look is null ? new BookingsQuery(Account.Id, After: c.Query("after"), Before: c.Query("before")) : BookingsAddress.Read(c, Account.Id);
        if (_look is not null)
        {
            var head = await c.Run(readHead, new BookingHeadQuery([Account.Id], BookingsHead.Month(_query, _today)));
            if (!head.Ok) { c.Fail(head.Error!); return; }
            _head = head.Value;
        }
        var list = await c.Run(bookings, _query);
        if (!list.Ok) { c.Fail(list.Error!); return; }
        _list = list.Value;
        if (await c.Run(reach, new ById(Account.Id)) is { Ok: true } r) _reach = r.Value.Reach;
    }

    /// <summary>The switch "Zählt in der Summe mit" (the same field as the check mark of its card on Konten).</summary>
    public override async ValueTask<PageResult> Post(PageContext c, FormData form)
    {
        var id = c.RouteGuid("id") ?? Guid.Empty;
        if (form.Get("what") == "iban")
        {
            var kept = await c.Run(setKeeps, new AccountKeepsIban(id, form.Get("keepIban") == "1"));
            return kept.Ok ? PageResult.Redirect(AccountLinks.Page(id) + "?part=details") : PageResult.Fail(kept.Error!);
        }
        var done = await c.Run(setInSum, new AccountInSum(id, form.Get("inSum") == "1"));
        return done.Ok ? PageResult.Redirect(AccountLinks.Page(id) + "?part=details") : PageResult.Fail(done.Error!);
    }

    public override void Define(PageBody page)
    {
        page.TitleOf(Account.Name).Back("/accounts").Layout("stack account-place").Add(new Body(this));
        if (_write) page.HeadMenu(Actions());
    }

    /// <summary>What is rare on this page (the draft has no bar): a phone has it in the "⋮" of its head, a computer in the dots beside the way back.</summary>
    private MenuItem[] Actions()
    {
        var id = Account.Id.ToString();
        return
        [
            .. AccountStore.IsByHand(Account.Source, Account.Kind) ? new[] { MenuItem.Link("booking.new", "/bookings/new?account=" + id, Ic.Plus) } : [],
            MenuItem.Link("account.edit", EditHref, Ic.Edit, dialog: true),
            MenuItem.Link("accounts.enter_balance", "/accounts/" + id + "/balance", Ic.Plus, dialog: true),
            MenuItem.Link("menu.share", "/accounts/" + id + "/share", Ic.User),
        ];
    }

    private string EditHref => "/accounts/" + Account.Id.ToString() + "/edit?back=" + Uri.EscapeDataString(Here + "?part=details");

    private sealed class Body(AccountPlacePage p) : IComponent
    {
        public void Write(ref Html h)
        {
            h.Use(AccountCards.Css);
            PlaceBack.Write(ref h, p._write ? new Menu("shell.head_more", p.Actions()) : null);
            h.Open(Tag.Div); h.Class("ak-place"u8); h.Class("show-" + p._part); if (p._view.Card is not null) h.Class("has-rates"u8);
            h.Open(Tag.Div); h.Class("ak-side"u8);
            p.Head(ref h);
            if (p._look is null && p._reach is { } enough) new ReachLine(p.Account.Id, enough).Write(ref h);
            if (p._write) p.Keys(ref h);
            h.Close(Tag.Div);
            h.Open(Tag.Div); h.Class("ak-choice"u8);
            new Capsule("place.parts", [.. Parts.Where(x => x != "rates" || p._view.Card is not null).Select(x => new NavLink(Looks.With(p.Here + (x == "bookings" ? "" : "?part=" + x), p._look), "place.part." + x, p._part == x))]).Write(ref h);
            h.Close(Tag.Div);
            h.Open(Tag.Div); h.Class("ak-col"u8); h.Class("part-bookings"u8);
            if (p.Account.Kind == "depot") new PlacePart("place.part.bookings", null, new RowList(new ListRow(new Lead("chart"), new T("place.depot"), null, []) { Href = DepotPage.Address(p.Account.Id) }) { Variant = ListVariant.Tray }).Write(ref h);
            else p.Bookings(ref h);
            h.Close(Tag.Div);
            if (p._view.Card is { } card) new PlacePart("cards.plans", null, new CardRates(card, p._today)) { Name = "rates" }.Write(ref h);
            p.Details().Write(ref h);
            p.Fetch().Write(ref h);
            if (p._write) p.End(ref h);
            h.Close(Tag.Div);
        }
    }

    /// <summary>The list of Buchungen of this account: what is to come, noted and booked, with its balance at the head of each day. Searching and choosing are on the list's own page.</summary>
    private void Bookings(ref Html h)
    {
        var count = _view.Bookings.Count;
        var all = new LinkButton(Looks.With("/accounts/" + Account.Id.ToString() + "#today", _look), "place.search_all", ButtonKind.Quiet) { IconName = Ic.Search };
        if (_look is not null) new LookBar(Here, _look).Write(ref h);
        new PlacePart("place.part.bookings", all, new Piece((ref Html w) =>
        {
            if (_look is not null) new BookingsHead(_look, Here, _query, _head!, _list!, _reach, _today, pictures).Write(ref w);
            BookingTimeline.Unassigned(ref w, _list!, _query);
            BookingTimeline.List(_list!, _query, _today, pictures, Here, new Card(null, new Muted(new T("place.none"))), null, false, slim: true, look: _look).Write(ref w);
        })) { Name = "bookings" }.Write(ref h);
        h.Use(BookingRows.Css);
        if (count > 0 && _query.After is null && _query.Before is null)
        {
            // opens at today, with the key back to it (the same lines as Buchungen)
            h.Use("p/AccountBookingsPage.js");
            BookingTimeline.TodayKey(ref h);
        }
    }

    /// <summary>The card of the account: what is available (a card's debt, a depot's value) large, the balance and what is noted under it, when the bank was read, the last digits.</summary>
    private void Head(ref Html h)
    {
        var a = Account;
        var stand = a.Standings.Count > 0 ? a.Standings[0] : null;
        new ColorCard(a.Name)
        {
            Class = "ak-card", Size = ColorCardSize.Large, Color = BankLook.Class(a.Institution, a.Kind),
            Plate = new BankPlate(a.Institution.Length > 0 ? a.Institution : h.Plain("kind." + a.Kind), false, pictures.AddressOf(a.Institution)),
            // the sign of the account; a person who may change it gets the pencil on it and the form behind it
            Sign = new ColorSign(new Avatar(a.Name) { IconName = AccountRows.KindIcon(a.Kind), Cat = 0, Square = true }) { Href = _write ? EditHref : null, LabelKey = "account.edit", Dialog = true },
            NameKey = _write ? new LinkButton(EditHref, "place.rename", ButtonKind.Quiet) { IconName = Ic.Edit, IconOnly = true, Dialog = true } : null,
            Label = new T(a.Kind switch { "depot" => "place.value", "credit_card" => "accounts.card.debt", _ => "place.free" }),
            Figure = new Piece((ref Html w) =>
            {
                if (a.Depot is { } depot) w.Text(AccountCards.Sum(ref w, depot.Amount, depot.Currency));
                else if (stand is null) w.T(a.Kind == "depot" ? "accounts.depot_none" : "accounts.no_balance");
                else w.Text(AccountCards.Sum(ref w, stand.Free, stand.Currency));
            }),
            Line = new Piece((ref Html w) =>
            {
                if (a.Depot is { } value) { if (value.Day is { } day && day != _today) w.T("accounts.depot_day", "day", PlanText.Day(day)); else w.T("accounts.depot_today"); }
                else if (stand is { NotedCount: > 0 }) w.Text(PlanText.Together(w.Plain("place.balance_noted").Replace("{stand}", AccountCards.Sum(ref w, stand.Booked, stand.Currency), StringComparison.Ordinal).Replace("{sum}", AccountCards.Noted(ref w, stand), StringComparison.Ordinal)));
                else if (stand is not null) w.T("place.nothing_noted");
                foreach (var more in a.Standings.Skip(1)) { w.Text(" · "); w.Text(AccountCards.Sum(ref w, more.Free, more.Currency)); }
            }),
            Foot = new Piece((ref Html w) => Read(ref w, a.Bank)),
            Tail = _view.Number.Iban is null && a.IbanLast4 is { } last ? new Text("…" + last) : null,
            Extra = [new Piece((ref Html w) => AccountNumberPart.OnCard(ref w, _view, Here, _write ? EditHref : null))],
        }.Write(ref h);
    }

    /// <summary>When the bank was read last, or that there is none.</summary>
    private static void Read(ref Html h, BankNote? bank)
    {
        if (bank is null || bank.State == "consent_ended") h.T("accounts.state.apart");
        else if (bank.LastOkAt is not { } ok) h.T("banks.never_read");
        else { h.T("place.read"); h.Text(" "); Moments.Write(ref h, ok); }
    }

    /// <summary>The two keys of the account: fetch (or what the bank needs first; a balance by hand where no bank is), and read a file.</summary>
    private void Keys(ref Html h)
    {
        h.Open(Tag.Div); h.Class("ak-tools"u8);
        var id = Account.Id.ToString();
        if (Account.Bank is not { } bank) new LinkButton("/accounts/" + id + "/balance", "accounts.enter_balance", ButtonKind.Neutral) { IconName = Ic.Plus, Dialog = true }.Write(ref h);
        else PlaceKeys.Fetch(bank, "/accounts/" + id + "/refresh", Here).Write(ref h);
        if (Account.Kind != "depot") new LinkButton("/settings/import", "menu.import", ButtonKind.Neutral) { IconName = Sym.Upload }.Write(ref h);
        else new LinkButton("/wealth/depots/" + id + "/import", "menu.import", ButtonKind.Neutral) { IconName = Sym.Upload }.Write(ref h);
        h.Close(Tag.Div);
    }

    private PlacePart Details()
    {
        var a = Account;
        IComponent? Change(string key) => _write ? new LinkButton(EditHref, key, ButtonKind.Quiet) { IconName = Ic.Edit, IconOnly = true, Dialog = true } : null;
        var (number, known) = (_view.Number, AccountNumberPart.Known(_view));
        List<PlaceFact> facts = [new PlaceFact("account.name", new Text(a.Name), Change("place.rename"))];
        if (!known || number.Iban is null)
            facts.Add(new PlaceFact("place.iban", number is { Keep: true, Iban: null } && a.Bank is not null ? new T("place.iban_next") : number.Iban is { } whole ? new Text(AccountNumber.Grouped(whole)) : a.IbanLast4 is { } last ? new Text("… " + last) : new T("place.missing"), Change("place.iban_change")));
        if (known) facts.AddRange(AccountNumberPart.Rows(_view));
        if (_write && AccountNumberPart.Fits(a.Kind))
            facts.Add(new PlaceFact(new Form(Here, new HiddenField("what", "iban"), new FormSwitch("keepIban", "account.keep_iban", Form, number.Keep, "account.keep_iban_hint")) { Id = "keep-iban", Autosave = true }));
        facts.AddRange(
        [
            new PlaceFact("place.kind_bank", new Piece((ref Html h) => { h.T("kind." + a.Kind); if (a.Institution.Length > 0) { h.Text(" · "); h.Text(a.Institution); } })),
        ]);
        if (_view.Group is { } group) facts.Add(new PlaceFact("account.group", new Text(group), Change("place.group_change")));
        if (_write) facts.Add(new PlaceFact(new Form(Here, new FormSwitch("inSum", "place.in_sum", Form, a.InSum, "place.in_sum_hint")) { Id = "in-sum", Autosave = true }));
        return new PlacePart("place.part.details", null, new Card(null, new FactRows(facts)) { Flush = true }) { Name = "details" };
    }

    private PlacePart Fetch()
    {
        var bank = Account.Bank;
        List<PlaceFact> facts = [new PlaceFact("place.last_read", new Piece((ref Html h) =>
        {
            if (bank is null) h.T("accounts.state.apart"); else if (bank.LastOkAt is { } ok) Moments.Write(ref h, ok); else h.T("banks.never_read");
        }))];
        if (bank is not null)
        {
            facts.Add(new PlaceFact("place.by_itself", new T(bank.State is "tan_needed" ? "place.auto.tan" : bank.State == "consent_ended" ? "place.auto.apart" : _view.AutoSync ? "place.auto.on" : "place.auto.off")));
            if (bank.ValidUntil is { } end) facts.Add(new PlaceFact("place.valid_until", new Piece((ref Html h) => h.Text(Days.Long(h, DateOnly.FromDateTime(end.UtcDateTime))))));
        }
        facts.Add(new PlaceFact("place.last_file", new Piece((ref Html h) => { if (_view.File is { } f) { h.Text(f.Name); h.Text(" · "); Moments.Write(ref h, f.At); } else h.T("place.no_file"); })));
        List<IComponent> body = [new Card(null, new FactRows(facts)) { Flush = true }];
        if (bank is not null)
            body.Add(new RowList(new ListRow(new Lead(Ic.Link), new Say("place.connection", ("bank", Account.Institution)), new T("place.connection_sub"), []) { Href = BankLinks.Page(bank.ConnectionId) }) { Variant = ListVariant.Tray });
        else if (_write && Account.Kind is not ("cash" or "wallet"))
            body.Add(new RowList(new ListRow(new Lead(Ic.Link), new T("banks.connect"), null, []) { Href = "/accounts/add" }) { Variant = ListVariant.Tray });
        return new PlacePart("place.part.fetch", null, [.. body]) { Name = "fetch" };
    }

    /// <summary>The end of the page: "Konto löschen", red and apart, where the app can delete (made by hand and without bookings); any other account can be hidden there, which keeps everything.</summary>
    private void End(ref Html h)
    {
        h.Open(Tag.Div); h.Class("ak-end"u8);
        var id = Account.Id.ToString();
        if (Account.Source == "manual" && _view.Bookings.Count == 0) new LinkButton("/accounts/" + id + "/delete", "place.delete", ButtonKind.Confirm) { IconName = Ic.Trash, Dialog = true }.Write(ref h);
        else new PostButton("/accounts", Account.IsActive ? "place.hide" : "place.show") { Kind = Account.IsActive ? ButtonKind.Confirm : ButtonKind.Neutral, Mini = false, IconName = Account.IsActive ? Sym.EyeOff : Ic.Eye, Fields = [("do", Account.IsActive ? "hide" : "show"), ("id", id)] }.Write(ref h);
        h.Close(Tag.Div);
    }
}

/// <summary>The key that fetches a bank, or that does first what keeps it from being fetched.</summary>
internal static class PlaceKeys
{
    public static IComponent Fetch(BankNote bank, string post, string back) => Way(bank.ConnectionId, bank.State, bank.ErrorCode) ?? Post(bank.ConnectionId, post, back, "accounts.fetch");

    /// <summary>The same for a whole connection, whose accounts may still wait to be chosen.</summary>
    public static IComponent Fetch(BankConnection bank, DateTimeOffset now, string back, string key) =>
        BankConcern.Of(bank, now)?.Action == "choose" ? new LinkButton(BankLinks.Choose(bank.Id), "banks.action.choose", ButtonKind.Primary) { IconName = Ic.List }
            : Way(bank.Id, bank.State, bank.ErrorCode) ?? Post(bank.Id, "/settings/banks/refresh", back, key);

    private static IComponent? Way(Guid id, string state, string? error) => state switch
    {
        "tan_needed" => new LinkButton(BankLinks.Tan(id), "accounts.sign_in", ButtonKind.Primary) { IconName = Ic.Key },
        "consent_ended" => new LinkButton(BankLinks.Renew(id), "place.reconnect", ButtonKind.Primary) { IconName = Ic.Link },
        "failing" when error is "bank.fints_renew_at_bank" or "bank.fints_pin_wrong" or "bank.fints_access_locked" => new LinkButton(BankLinks.Relogin(id), "accounts.sign_in", ButtonKind.Primary) { IconName = Ic.Key },
        _ => null,
    };

    private static PostButton Post(Guid id, string post, string back, string key) => new(post, key) { Kind = ButtonKind.Neutral, Mini = false, IconName = Ic.Refresh, Fields = [("back", back), ("id", id.ToString())] };
}
