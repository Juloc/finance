using Base.Core;
using Base.Service;
using Base.Ui;
using Finance.Bookings;
using Finance.Services;

namespace Finance.Pages;

/// <summary>
/// Buchungen: one endless timeline of day cards (PAGES.md). The first page opens at the newest past day with the future above it; "Earlier" and "Later" are real links with a cursor in the address, so the page is paged
/// without script, and with script the days are added in place (<see cref="BookingsDaysPart"/>). The bar on top is as wide as the list: a big search, Filter and the menu, and the active filters as chips below. Choosing
/// several rows starts with "Auswählen"; the floating bar holds the actions. Two trips: the rows with their names, then the balance at the end of each day.
/// </summary>
[Page("/bookings", FinanzenHost.Perm.Read)]
public sealed class BookingsPage(ReadBookings read, ReadBookingChoices choices, TimeProvider time) : BookingsListPage(read, choices, time)
{
    protected override Guid? Account(PageContext c) => null;
    protected override string Path(PageContext c) => "/bookings";
}

/// <summary>The page of one account is Buchungen of that account (the owner's decision, PAGES.md): the same list with the account in the address and its name as the heading.</summary>
[Page("/accounts/{id:guid}", FinanzenHost.Perm.Read)]
public sealed class AccountBookingsPage(ReadBookings read, ReadBookingChoices choices, TimeProvider time) : BookingsListPage(read, choices, time)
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
public abstract class BookingsListPage(ReadBookings read, ReadBookingChoices choices, TimeProvider time) : Page
{
    private BookingsQuery _query = new();
    private BookingsView _view = null!;
    private BookingChoices? _names;
    private string _path = "/bookings";
    private string _here = "/bookings";
    private DateOnly _today;
    private bool _write, _guest, _account;
    private string? _accountName;
    private bool _accountActive = true, _accountManual;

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
        _guest = _view.SharedMode is not null;
        // the names of what the filters name (a chip shows the category, not its id) and of the account: one call, only when the address has such a filter or is an account's
        if (_query.AccountId is not null || _query.CategoryIds is not null || _query.CollectionId is not null || _query.ContractId is not null || _query.AccountIds is not null)
        {
            var named = await c.Run(choices, new None());
            if (named.Ok) _names = named.Value;
            var account = _names?.Accounts.FirstOrDefault(a => a.Id == _query.AccountId);
            _accountName = account?.Name;
            _accountActive = account?.Extra?.EndsWith(":hidden") != true;
            _accountManual = account?.Extra?.StartsWith("manual") == true;
        }
    }

    private IReadOnlyList<BRow> Rows()
    {
        var ends = _view.DayEnds.ToDictionary(e => e.Day);
        var all = new List<BRow>(_view.Ahead.Count + _view.Rows.Count);
        foreach (var b in _view.Ahead.Concat(_view.Rows)) all.Add(new BRow(b, b.Day is { } d && ends.TryGetValue(d, out var e) ? e : null, _view.Currency, !_account));
        return all;
    }

    public override void Define(PageBody page)
    {
        if (_account) { page.TitleOf(_accountName ?? "").Back("/accounts"); }
        else page.Title("bookings.label").WithoutHead().Add(new HiddenHeading("bookings.label"));
        var older = _view.Older is { } o ? new DayMore(BookingsAddress.Href(_path, _query, after: o, account: false), BookingsAddress.Href("/bookings/days", _query, after: o, account: true)) : (DayMore?)null;
        var newer = _view.Newer is { } n ? new DayMore(BookingsAddress.Href(_path, _query, before: n), BookingsAddress.Href("/bookings/days", _query, before: n, account: true))
            : _query.Before is not null || _query.After is not null ? new DayMore(BookingsAddress.Href(_path, _query)) : (DayMore?)null;
        var selection = _guest ? null : new TableSelection<BRow>("/bookings/bulk?back=" + Uri.EscapeDataString(_here), "ids", static (ref Html h, BRow r) => h.SetValue(Attr.Value, r.B.Id),
            new BulkAction("bulk.category", "category", Ic.Bookmark), new BulkAction("bulk.confirm", "confirm_category", Ic.Check), new BulkAction("bulk.collection", "collection", Ic.Bookmark),
            new BulkAction("bulk.note", "note", Ic.Edit), new BulkAction("bulk.ignore", "ignore", Sym.EyeOff), new BulkAction("bulk.unignore", "unignore", Ic.Eye), new BulkAction("bulk.delete", "delete", Ic.Trash, ButtonKind.QuietDanger));
        var bar = Bar();
        page.Add(bar.Toolbar);
        page.Add(new FilterChips(bar.Chips));
        var empty = _query.Q is null && Filters(_query).Count == 0
            ? new EmptyState(Ic.List, "bookings.empty.title", "bookings.empty.text", _write && !_guest ? "/bookings/new" : null, "booking.new")
            : new EmptyState(Ic.Search, "bookings.nothing.title", "bookings.nothing.text");
        page.Add(BookingRows.List(Rows(), _today, "bk", older, newer, false, selection, empty));
        if (_write && !_guest) page.Add(new ActionBar(null, null, new LinkButton("/bookings/new" + (_account ? "?account=" + _query.AccountId : ""), "booking.new", ButtonKind.Primary) { IconName = Ic.Plus }));
    }

    /// <summary>The filters that narrow the list besides the account and the search (each one is a chip).</summary>
    private static List<(string Name, string Value)> Filters(BookingsQuery q) => [.. BookingsAddress.Pairs(q).Where(p => p.Name is not ("accountId" or "q"))];

    private (Toolbar Toolbar, List<FilterChip> Chips) Bar()
    {
        var chips = new List<FilterChip>();
        string Without(string name) => BookingsAddress.Href(_path, _query, except: name);
        void Chip(string key, string name) => chips.Add(new FilterChip(key, null, Without(name)));
        void Named(string? text, string name) => chips.Add(new FilterChip(null, text ?? "?", Without(name)));
        if (!_account && _query.AccountId is not null) Named(_accountName, "accountId");
        if (_query.Direction is { } d) Chip("filter." + d, "direction");
        if (_query.From is not null || _query.To is not null) chips.Add(new FilterChip(null, (_query.From?.ToString("dd.MM.yyyy") ?? "…") + " – " + (_query.To?.ToString("dd.MM.yyyy") ?? "…"), BookingsAddress.Href(_path, _query with { From = null, To = null })));
        foreach (var category in _query.CategoryIds ?? []) chips.Add(new FilterChip(null, _names?.Categories.FirstOrDefault(x => x.Id == category)?.Name ?? "?", BookingsAddress.Href(_path, _query with { CategoryIds = _query.CategoryIds!.Where(x => x != category).ToArray() is { Length: > 0 } rest ? rest : null })));
        if (_query.CollectionId is { } col) Named(_names?.Collections.FirstOrDefault(x => x.Id == col)?.Name, "collectionId");
        if (_query.ContractId is { } con) Named(_names?.Contracts.FirstOrDefault(x => x.Id == con)?.Name, "contractId");
        if (_query.MerchantId is not null) Chip("filter.merchant", "merchantId");
        if (_query.Counted) Chip("filter.counted", "counted");
        if (_query.Uncategorised) Chip("filter.uncategorised", "uncategorised");
        if (_query.NotSavings) Chip("filter.not_savings", "notSavings");
        if (_query.AccountIds is not null) Chip("filter.accounts", "accountIds");
        if (_query.NoFuture && !_query.Counted) Chip("filter.no_future", "noFuture");
        if (_query.Unconfirmed) Chip("filter.review", "unconfirmed");
        if (_query.Transfers) Chip("filter.transfers", "transfers");
        var keep = BookingsAddress.Pairs(_query).Where(p => p.Name != "q" && !(_account && p.Name == "accountId")).ToList();
        List<MenuItem> menu = [MenuItem.Link("menu.import", "/imports", Ic.Plus), MenuItem.Link("nav.accounts", "/accounts", Ic.List)];
        if (_account && !_guest && _query.AccountId is { } id)
        {
            menu.Add(MenuItem.Separator());
            menu.Add(MenuItem.Link("account.edit", "/accounts/" + id + "/edit", Ic.Edit));
            menu.Add(MenuItem.Link("accounts.enter_balance", "/accounts/" + id + "/balance", Ic.Plus));
            menu.Add(MenuItem.Post("accounts.refresh", "/accounts/" + id + "/refresh", Ic.Refresh));
            menu.Add(MenuItem.Link("menu.booking", "/bookings/new?account=" + id, Ic.Plus));
            menu.Add(MenuItem.Post(_accountActive ? "account.hide" : "account.show", "/accounts", _accountActive ? Sym.EyeOff : Ic.Eye, false, ("do", _accountActive ? "hide" : "show"), ("id", id.ToString())));
            if (_accountManual) menu.Add(MenuItem.Link("common.delete", "/accounts/" + id + "/delete", Ic.Trash, danger: true));
        }
        return (new Toolbar("bookings.label", _path)
        {
            SearchValue = _query.Q ?? "", SearchPlaceholderKey = "bookings.search", Keep = keep,
            Filters = _guest ? [] : [new ToolbarFilter(BookingsAddress.Href("/bookings/filter", _query, account: true, except: "q"), "filter.title", Sym.Filter, Filters(_query).Count + (!_account && _query.AccountId is not null ? 1 : 0))],
            Menu = _guest ? null : new Menu("bookings.more", [.. menu]),
        }, chips);
    }
}
