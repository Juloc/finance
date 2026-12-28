using Base.Core;
using Base.Service;
using Base.Ui;
using Finance.Accounts;
using Finance.Balances;
using Finance.Banks;
using Finance.Bookings;
using Finance.Services;

namespace Finance.Pages;

/// <summary>
/// One account (PAGES.md): its card, large, with the keys to fetch and to read a file under it, and three parts: the latest bookings, the details, the fetching. From 1700 px on the three stand beside each other; below that a capsule
/// says which one is shown (<c>?part=</c>, so it works without script and has an address). The list of all its bookings stays at <c>/accounts/{id}</c>, where every link to an account already leads.
/// </summary>
[Page("/accounts/{id:guid}/details", FinanzenHost.Perm.Read)]
[Budget(Trips = 14)]    // a depot's value is read by the depot service, as on Konten; only the page of a depot pays for it
public sealed class AccountPlacePage(ReadAccountPlace read, SetAccountInSum setInSum, SetAccountKeepsIban setKeeps, ChooseCardPlans choose, ReadDepots depots, TimeProvider clock, BankPictures pictures) : Page
{
    private static readonly string[] Parts = ["bookings", "rates", "details", "fetch"];
    private AccountPlace _view = null!;
    private string _part = "bookings";
    private bool _write, _admin;
    private char _look = Looks.First;
    private DateOnly _today;

    private AccountDto Account => _view.Account;
    private string Here => AccountLinks.Page(Account.Id);

    public override async ValueTask Load(PageContext c)
    {
        _write = c.Allows(FinanzenHost.Perm.Write);
        _admin = c.Allows(FinanzenHost.Perm.Admin);
        _part = c.Query("part") is { } p && Parts.Contains(p) ? p : "bookings";
        _today = DateOnly.FromDateTime(clock.GetLocalNow().DateTime);
        var result = await c.Run(read, new ById(c.RouteGuid("id") ?? Guid.Empty));
        if (!result.Ok) { c.Fail(result.Error!); return; }
        _view = result.Value;
        _look = _view.NumberLook;
        if (_view.Card is null && _part == "rates") _part = "bookings";
        if (Account.Kind == "depot" && await c.Run(depots, new DepotsQuery()) is { Ok: true } d) _view = _view with { Account = DepotValues.On(Account, d.Value) };
    }

    /// <summary>The switch "Zählt in der Summe mit" (the same field as the check mark of its card on Konten), and the version of "Ratenkäufe" an administrator looks at.</summary>
    public override async ValueTask<PageResult> Post(PageContext c, FormData form)
    {
        var id = c.RouteGuid("id") ?? Guid.Empty;
        if (form.Get(CardRates.VersionField) is { Length: > 0 } version)
        {
            var chosen = await c.Run(choose, new CardPlansChoice(version == "2" ? 2 : 1));
            return chosen.Ok ? PageResult.Redirect(CardWords.Href(id)) : PageResult.Fail(chosen.Error!);
        }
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
            if (p._write) p.Keys(ref h);
            p.Number(ref h);
            h.Close(Tag.Div);
            h.Open(Tag.Div); h.Class("ak-choice"u8);
            new Capsule("place.parts", [.. Parts.Where(x => x != "rates" || p._view.Card is not null).Select(x => new NavLink(p.Here + (x == "bookings" ? "" : "?part=" + x), "place.part." + x, p._part == x))]).Write(ref h);
            h.Close(Tag.Div);
            h.Open(Tag.Div); h.Class("ak-col"u8); h.Class("part-bookings"u8);
            if (p.Account.Kind == "depot") new PlacePart("place.part.bookings", null, new Card(null, new RowList(new ListRow(new Lead("chart"), new T("place.depot"), null, []) { Href = "/wealth" })) { Flush = true }).Write(ref h);
            else new PlaceBookings(p._view.Bookings, "/accounts/" + p.Account.Id.ToString() + "#today", false).Write(ref h);
            h.Close(Tag.Div);
            if (p._view.Card is { } card) new PlacePart("cards.plans", null, new CardRates(card, p._today, p._admin, p.Here)) { Name = "rates" }.Write(ref h);
            p.Details().Write(ref h);
            p.Fetch().Write(ref h);
            if (p._write) p.End(ref h);
            h.Close(Tag.Div);
        }
    }

    /// <summary>The card of the account: what is available (a card's debt, a depot's value) large, the balance and what is noted under it, when the bank was read, the last digits.</summary>
    private void Head(ref Html h)
    {
        var a = Account;
        var stand = a.Standings.Count > 0 ? a.Standings[0] : null;
        h.Open(Tag.Section); h.Class("ak-card"u8); h.Class("ak-big"u8); h.Class(BankLook.Class(a.Institution, a.Kind));
        h.Open(Tag.Div); h.Class("ak-top"u8);
        new BankPlate(a.Institution.Length > 0 ? a.Institution : h.Plain("kind." + a.Kind), false, pictures.AddressOf(a.Institution)).Write(ref h);
        Sign(ref h);
        h.Close(Tag.Div);
        h.Open(Tag.H2); h.Class("ak-name"u8); h.Open(Tag.Span); h.Text(a.Name); h.Close(Tag.Span);
        if (_write) new LinkButton(EditHref, "place.rename", ButtonKind.Quiet) { IconName = Ic.Edit, IconOnly = true, Dialog = true }.Write(ref h);
        h.Close(Tag.H2);
        h.Open(Tag.Span); h.Class("ak-over-sum"u8); h.T(a.Kind switch { "depot" => "place.value", "credit_card" => "accounts.card.debt", _ => "place.free" }); h.Close(Tag.Span);
        h.Open(Tag.B); h.Class("ak-sum"u8);
        if (a.Depot is { } depot) h.Text(AccountCards.Sum(ref h, depot.Amount, depot.Currency));
        else if (stand is null) h.T(a.Kind == "depot" ? "accounts.depot_none" : "accounts.no_balance");
        else h.Text(AccountCards.Sum(ref h, stand.Free, stand.Currency));
        h.Close(Tag.B);
        h.Open(Tag.Span); h.Class("ak-line"u8);
        if (a.Depot is { } value) { if (value.Day is { } day && day != _today) h.T("accounts.depot_day", "day", PlanText.Day(day)); else h.T("accounts.depot_today"); }
        else if (stand is { NotedCount: > 0 }) h.T("place.balance_noted", ("stand", AccountCards.Sum(ref h, stand.Booked, stand.Currency)), ("sum", AccountCards.Noted(ref h, stand)));
        else if (stand is not null) h.T("place.nothing_noted");
        foreach (var more in a.Standings.Skip(1)) { h.Text(" · "); h.Text(AccountCards.Sum(ref h, more.Free, more.Currency)); }
        h.Close(Tag.Span);
        var printed = _look == 'b' && _view.Number.Iban is not null;
        if (printed) { h.Open(Tag.Span); h.Class("ak-number"u8); h.Text(AccountNumber.Grouped(_view.Number.Iban!)); if (_view.Number.Bic is { } bic) { h.Open(Tag.Span); h.Text("BIC " + bic); h.Close(Tag.Span); } h.Close(Tag.Span); }
        h.Open(Tag.Div); h.Class("ak-foot"u8);
        h.Open(Tag.Span); Read(ref h, a.Bank); h.Close(Tag.Span);
        if (!printed && a.IbanLast4 is { } last) { h.Open(Tag.Span); h.Class("ak-digits"u8); h.Text("…" + last); h.Close(Tag.Span); }
        h.Close(Tag.Div);
        h.Close(Tag.Section);
    }

    /// <summary>The sign of the account on a white tile; a person who may change it gets the pencil on it and the form behind it.</summary>
    private void Sign(ref Html h)
    {
        h.Open(_write ? Tag.A : Tag.Span); h.Class("ak-sign"u8);
        if (_write) { h.Set(Attr.Href, EditHref); h.AttrT(Attr.AriaLabel, "account.edit"); h.AttrT(Attr.Title, "account.edit"); h.Use("c/DialogHost.js"); h.Flag(Attr.DataDialog); }
        new Avatar(Account.Name) { IconName = AccountRows.KindIcon(Account.Kind), Cat = 0, Square = true }.Write(ref h);
        if (_write) { h.Open(Tag.Span); h.Class("ak-pen"u8); Icon.WriteSmall(ref h, Ic.Edit); h.Close(Tag.Span); }
        h.Close(_write ? Tag.A : Tag.Span);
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

    /// <summary>The number of the account beside its card: look B copies all of it, look C opens the window. An administrator switches between the looks here.</summary>
    private void Number(ref Html h)
    {
        if (!AccountNumberPart.Known(_view)) return;
        if (_look == 'b' && _view.Number.Iban is not null) AccountNumberPart.Whole(_view, PartForm.B).Write(ref h);
        if (_look == 'c') { h.Open(Tag.Div); h.Class("ak-tools"u8); new LinkButton(AccountNumberPart.Address(Account.Id), "place.number", ButtonKind.Neutral) { IconName = Ic.Copy, Dialog = true }.Write(ref h); h.Close(Tag.Div); }
        if (_admin) new LookSwitch(Looks.AccountNumber, _look, Here + "?part=details").Write(ref h);
    }

    private PlacePart Details()
    {
        var a = Account;
        IComponent? Change(string key) => _write ? new LinkButton(EditHref, key, ButtonKind.Quiet) { IconName = Ic.Edit, IconOnly = true, Dialog = true } : null;
        var (number, known) = (_view.Number, AccountNumberPart.Known(_view));
        List<PlaceFact> facts = [new PlaceFact("account.name", new Text(a.Name), Change("place.rename"))];
        if (!known || number.Iban is null || _look != 'a')
            facts.Add(new PlaceFact("place.iban", number is { Keep: true, Iban: null } && a.Bank is not null ? new T("place.iban_next") : number.Iban is { } whole ? new Text(AccountNumber.Grouped(whole)) : a.IbanLast4 is { } last ? new Text("… " + last) : new T("place.missing"), Change("place.iban_change")));
        if (known && _look == 'a') facts.AddRange(AccountNumberPart.Rows(_view));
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
            body.Add(new Card(null, new RowList(new ListRow(new Lead(Ic.Link), new Say("place.connection", ("bank", Account.Institution)), new T("place.connection_sub"), []) { Href = BankLinks.Page(bank.ConnectionId) })) { Flush = true });
        else if (_write && Account.Kind is not ("cash" or "wallet"))
            body.Add(new Card(null, new RowList(new ListRow(new Lead(Ic.Link), new T("banks.connect"), null, []) { Href = "/accounts/add" })) { Flush = true });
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
