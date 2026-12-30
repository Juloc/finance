using Base.Core;
using Base.Service;
using Base.Ui;
using Finance.Bookings;
using Finance.Services;

namespace Finance.Pages;

/// <summary>
/// Buchungen: one endless timeline of day cards (PAGES.md). The first page opens scrolled to today, with the future days as ordinary day cards above it (scroll up to see them, the owner's order of 2026-12-14 after Finanzguru; <c>AccountBookingsPage.js</c>); "Earlier" and "Later" are real links with a cursor in the address, so the page is paged
/// without script, and with script the days are added in place (<see cref="BookingsDaysPart"/>). The bar on top is as wide as the list: a big search, Filter and the menu, and the active filters as chips below. Choosing
/// several rows starts with "Auswählen"; the floating bar holds the actions. Two trips: the rows with their names, then the balance at the end of each day.
/// </summary>
// the future above today holds what contracts and budgets expect: the counted rows of the budgets (60 000 of 100 000 bookings, from the first day a carry reaches) are read and judged in the same request, so the page declares 200 ms (measured: the list alone 55 ms)
[Page("/bookings", FinanzenHost.Perm.Read)]
[Budget(Ms = 200)]
public sealed class BookingsPage(ReadBookings read, ReadAccountReach reach, ReadBookingHead head, TimeProvider time, Finance.Banks.BankPictures pictures) : BookingsListPage(read, reach, head, time, pictures)
{
    protected override Guid? Account(PageContext c) => null;
    protected override string Path(PageContext c) => "/bookings";
}

/// <summary>The page of one account is Buchungen of that account (the owner's decision, PAGES.md): the same list with the account in the address and its name as the heading.</summary>
[Page("/accounts/{id:guid}", FinanzenHost.Perm.Read)]
[Budget(Kb = 110, Ms = 200)]
public sealed class AccountBookingsPage(ReadBookings read, ReadAccountReach reach, ReadBookingHead head, TimeProvider time, Finance.Banks.BankPictures pictures) : BookingsListPage(read, reach, head, time, pictures)
{
    protected override Guid? Account(PageContext c) => c.RouteGuid("id");
    protected override string Path(PageContext c) => "/accounts/" + c.RouteGuid("id");
}

/// <summary>What a link of the analysis opens: the rows of a figure (<c>/bookings/f/direction=out&amp;from=…</c>, the filter is a query written as a path segment, as in 0.x). Only the rows the analysis counts.</summary>
[Page("/bookings/f/{filter}", FinanzenHost.Perm.Read)]
public sealed class BookingsFilterPage : Page
{
    public override ValueTask Load(PageContext c)
    {
        var filter = Uri.UnescapeDataString(c.Route("filter") ?? "").Replace("&amp;", "&");
        c.Redirect("/bookings?" + (filter.Length == 0 ? "" : filter + "&") + "counted=1");
        return ValueTask.CompletedTask;
    }

    public override void Define(PageBody page) { }
}

/// <summary>The list of Buchungen with its bar, its chips, the selection and the floating bar of actions; the page of an account only names the account.</summary>
public abstract class BookingsListPage(ReadBookings read, ReadAccountReach reach, ReadBookingHead readHead, TimeProvider time, Finance.Banks.BankPictures pictures) : Page
{
    private BookingsQuery _query = new();
    private BookingsView _view = null!;
    private string _path = "/bookings";
    private string _here = "/bookings";
    private DateOnly _today;
    private bool _write, _guest, _account;
    private (Guid Account, Finance.Forecast.AccountReach? Reach)? _reach;
    private string? _look;
    private BookingHeadView? _head;

    protected abstract Guid? Account(PageContext c);
    protected abstract string Path(PageContext c);

    public override async ValueTask Load(PageContext c)
    {
        _path = Path(c);
        _here = c.Here;
        _account = Account(c) is not null;
        _write = c.Allows(FinanzenHost.Perm.Write);
        _query = BookingsAddress.Read(c, Account(c));
        _today = DateOnly.FromDateTime(time.GetLocalNow().DateTime);
        var result = await c.Run(read, _query);
        if (!result.Ok) { c.Fail(result.Error!); return; }
        _view = result.Value;
        // a depot has no bookings: an empty list would read as an empty depot, so its address leads to its positions
        if (_view.Account is { Depot: true }) { c.Redirect(DepotPage.Address(Account(c))); return; }
        _guest = _view.SharedMode is not null;
        // the looks are of the person's own lists
        _look = _guest ? null : Looks.Of(c);
        if (_look is not null)
        {
            var head = await c.Run(readHead, new BookingHeadQuery(HeadData.Chosen(_query), HeadData.MonthOf(_query, _today)));
            if (!head.Ok) { c.Fail(head.Error!); return; }
            _head = head.Value;
        }
        // exactly one account of the person's own is looked at: whether it is enough until the next salary
        var one = _query.AccountId ?? (_query.AccountIds is { Length: 1 } single ? single[0] : null);
        _reach = one is { } id && !_guest && _query.After is null && _query.Before is null && await c.Run(reach, new ById(id)) is { Ok: true } r ? (id, r.Value.Reach) : null;
    }

    /// <summary>The list, then the keys of the action pill that the pattern does not know: "Datei einlesen" and "Auswählen" (no loose button in the page).</summary>
    public override void Define(PageBody page)
    {
        if (_look is null)
        {
            page.SearchInPage();    // the search stands on the page on a phone too, as a line of its own
            page.Add(Bar());      // a part of the page itself, not of the list's spec: only there the frame finds its filter and shows it in the top bar of a phone
            if (_reach is { Reach: { } enough } shown) page.Add(new ReachLine(shown.Account, enough));
        }
        else
        {
            var data = new HeadData(_look, _path, _query, _head!, _view, _reach?.Reach, _today, pictures);
            page.SearchInPage();    // each look's head stays by the base's rule for a list's bar (decision 1155)
            page.Add(new LookBar(BookingsAddress.Href(_path, _query, account: !_account), _look));
            page.Add(new BookingsHead(data));
            if (_look != "a") { page.TopBarSlot(new HeadTop(data)); foreach (var sheet in HeadSheets.Of(data)) page.Add(sheet); }
            // B says in its head whether the account is enough
            if (_look != "b" && _reach is { Reach: { } enough } shown) page.Add(new ReachLine(shown.Account, enough));
            page.Add(new Piece((ref Html h) => h.Use("c/DialogHost.js")));
        }
        Spec().Apply(page);
        if (_look is not null)
        {
            page.Layout("stack fin-page-" + _look);
            // C: the chosen account is the page's name
            if (_look == "c" && (_query.AccountId ?? (_query.AccountIds is { Length: 1 } only ? only[0] : null)) is { } id && _head!.Accounts.FirstOrDefault(a => a.Id == id) is { } chosen) page.TitleOf(chosen.Face.Name);
        }
        page.Add(new Piece((ref Html h) => { h.Use("c/DialogHost.js"); h.Use("p/BookingsFilterDialog.js"); }));      // the filter opens over this page, and a dialog brings no script of its own
        List<IComponent> actions = [];
        if (_write && !_guest) actions.AddRange([new LinkButton("/settings/import", "menu.import", ButtonKind.Quiet) { IconName = Sym.Upload }, new DaySelectButton("bk") { IconName = "check-all" }]);
        actions.AddRange(RareActions());
        if (actions.Count > 0) page.Add(new ActionBar(null, null, [.. actions]));
        page.Add(new Piece((ref Html h) => h.Use(BookingRows.Css)));
        // the key back to today, which the page's script shows while today is out of sight
        if (_query.After is null && _query.Before is null) page.Add(new Piece(BookingTimeline.TodayKey));
    }

    /// <summary>What the bar over the list has no place for stands behind the "⋮" of the head: the keys of one account's list, and the import for a person who may only read.</summary>
    private List<IComponent> RareActions()
    {
        List<IComponent> rare = [];
        if (_guest) return rare;
        if (!_write) rare.Add(new LinkButton("/settings/import", "menu.import", ButtonKind.Quiet) { IconName = Sym.Upload, InMenu = true });
        if (!_account && _write) rare.Add(new LinkButton("/bookings/transfers", "offers.title", ButtonKind.Quiet) { IconName = Sym.Arrows, InMenu = true });
        if (!_account || _query.AccountId is not { } id) return rare;
        var here = "/accounts/" + id;
        var active = _view.Account?.Active ?? true;
        rare.Add(new LinkButton("/accounts", "nav.accounts", ButtonKind.Quiet) { IconName = Ic.List, InMenu = true });
        rare.Add(new LinkButton(here + "/edit", "account.edit", ButtonKind.Quiet) { IconName = Ic.Edit, InMenu = true });
        rare.Add(new LinkButton(here + "/share", "menu.share", ButtonKind.Quiet) { IconName = Ic.User, InMenu = true });
        rare.Add(new LinkButton(here + "/balance", "accounts.enter_balance", ButtonKind.Quiet) { IconName = Ic.Plus, InMenu = true });
        if (_view.Account?.Bank == true) rare.Add(new PostButton(here + "/refresh", "accounts.refresh") { IconName = Ic.Refresh });
        rare.Add(new PostButton("/accounts", active ? "account.hide" : "account.show") { IconName = active ? Sym.EyeOff : Ic.Eye, Fields = [("do", active ? "hide" : "show"), ("id", id.ToString())] });
        if (_view.Account?.Manual == true) rare.Add(new LinkButton(here + "/delete", "common.delete", ButtonKind.QuietDanger) { IconName = Ic.Trash });
        return rare;
    }

    private ListSpec<BRow> Spec()
    {
        var selection = _guest ? null : BookingRows.Selection(_here);
        var empty = _query.Q is null && Filters(_query).Count == 0
            ? new EmptyState(Ic.List, "bookings.empty.title", "bookings.empty.text", _write && !_guest && (!_account || _view.Account?.ByHand == true) ? "/bookings/new" + (_account ? "?account=" + _query.AccountId : "") : null, "booking.new")
            : new EmptyState(Ic.Search, "bookings.nothing.title", "bookings.nothing.text");
        return new ListSpec<BRow>
        {
            TitleKey = "bookings.label",
            HeadHidden = true,
            Action = _write && !_guest && (!_account || _view.Account?.ByHand == true) ? new ListAction("/bookings/new" + (_account ? "?account=" + _query.AccountId : ""), "bookings.new") : null,
            // the days are the app's own body (a card for every day, its own Earlier and Later and its own empty state), the line of what has no account above them
            Body = new Piece((ref Html h) =>
            {
                BookingTimeline.Unassigned(ref h, _view, _query);
                BookingTimeline.List(_view, _query, _today, pictures, _path, empty, selection, _write && !_guest, look: _look).Write(ref h);
            }),
            Selection = selection,
        };
    }

    /// <summary>The filters that narrow the list besides the account and the search (each one is a chip).</summary>
    private static List<(string Name, string Value)> Filters(BookingsQuery q) => [.. BookingsAddress.Pairs(q).Where(p => p.Name is not ("accountId" or "q"))];

    private Toolbar Bar()
    {
        var chips = new List<ToolbarChip>();
        string Without(string name) => BookingsAddress.Href(_path, _query, except: name);
        void Chip(string key, string name) => chips.Add(new ToolbarChip("", Without(name), key));
        void Named(string? text, string name) => chips.Add(new ToolbarChip(text ?? "?", Without(name)));
        if (_query.AccountId is not null) chips.Add(new ToolbarChip(_view.Account?.Name ?? "?", BookingsAddress.Href("/bookings", _query, except: "accountId")));
        if (_query.Direction is { } d) Chip("filter." + d, "direction");
        if (_query.Min is not null || _query.Max is not null)
        {
            string Shown(decimal? amount) => amount is { } n ? (n == decimal.Truncate(n) ? n.ToString("0", System.Globalization.CultureInfo.InvariantCulture) : FormAmount.Show(n, "EUR")) + " " + MoneyText.Sign(_view.Currency) : "";
            chips.Add(new ToolbarChip("", BookingsAddress.Href(_path, _query with { Min = null, Max = null }), _query.Max is null ? "filter.at_least" : _query.Min is null ? "filter.at_most" : "filter.between",
                [("amount", Shown(_query.Min ?? _query.Max)), ("min", Shown(_query.Min)), ("max", Shown(_query.Max))]));
        }
        if (_query.From is not null || _query.To is not null) chips.Add(new ToolbarChip((_query.From?.ToString("dd.MM.yyyy") ?? "…") + " – " + (_query.To?.ToString("dd.MM.yyyy") ?? "…"), BookingsAddress.Href(_path, _query with { From = null, To = null })));
        foreach (var category in _query.CategoryIds ?? []) chips.Add(new ToolbarChip(_view.Named?.Categories.GetValueOrDefault(category) ?? "?", BookingsAddress.Href(_path, _query with { CategoryIds = _query.CategoryIds!.Where(x => x != category).ToArray() is { Length: > 0 } rest ? rest : null })));
        if (_query.CollectionId is { } col) Named(_view.Named?.Collection, "collectionId");
        if (_query.ContractId is { } con) Named(_view.Named?.Contract, "contractId");
        if (_query.MerchantId is not null) Chip("filter.merchant", "merchantId");
        if (_query.Counted) Chip("filter.counted", "counted");
        if (_query.Uncategorised) Chip("filter.uncategorised", "uncategorised");
        if (_query.NotSavings) Chip("filter.not_savings", "notSavings");
        if (_query.AccountIds is { Length: 1 }) Named(_view.Named?.Account, "accountIds");
        else if (_query.AccountIds is not null) Chip("filter.accounts", "accountIds");
        if (_query.NoFuture && !_query.Counted) Chip("filter.no_future", "noFuture");
        if (_query.Unconfirmed) Chip("filter.review", "unconfirmed");
        if (_query.Transfers) Chip("filter.transfers", "transfers");
        if (_query.WithContract) Chip("filter.contracts", "withContract");
        if (_query.NoTransfers) Chip("filter.no_transfers", "noTransfers");
        var keep = BookingsAddress.Pairs(_query).Where(p => p.Name != "q" && !(_account && p.Name == "accountId")).ToList();
        // the key that opens the filter is the page's own, not a filter of the base's bar: the frame would move that into the top bar of a phone, and the draft has it beside the search
        var filter = BookingsAddress.Href("/bookings/filter", _query, account: true, also: ("at", _path));
        var on = chips.Count - (_account ? 1 : 0);
        return new Toolbar("bookings.label", _path)
        {
            Search = true, Chips = [.. chips], SearchValue = _query.Q ?? "", SearchPlaceholderKey = "bookings.search", Keep = keep,
            Menu = _guest ? null : new Piece((ref Html h) => FilterKey(ref h, filter, on)),
        };
    }

    private static void FilterKey(ref Html h, string href, int count)
    {
        h.Open(Tag.A); h.Class("btn"u8); h.Class("fin-filter-key"u8); h.Set(Attr.Href, href); h.AttrT(Attr.AriaLabel, "filter.title");
        Icon.WriteSmall(ref h, Sym.Filter);
        h.Open(Tag.Span); h.T("filter.title"); h.Close(Tag.Span);
        if (count > 0) { h.Open(Tag.Span); h.Class("list-bar-count"u8); h.Number(count); h.Close(Tag.Span); }
        h.Close(Tag.A);
    }
}
