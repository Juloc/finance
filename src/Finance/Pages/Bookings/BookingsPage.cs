using Base.Core;
using Finance.Categories;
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
// 4 trips: the two of the list and the one that asks for the notice of the fill (the notice is on the plain list only, not on an account's)
[Page("/bookings", FinanzenHost.Perm.Read)]
[Budget(Ms = 200, Trips = 4)]
public sealed class BookingsPage(ReadBookings read, TimeProvider time, ReadFillNotice fill) : BookingsListPage(read, time, fill)
{
    protected override Guid? Account(PageContext c) => null;
    protected override string Path(PageContext c) => "/bookings";
}

/// <summary>The page of one account is Buchungen of that account (the owner's decision, PAGES.md): the same list with the account in the address and its name as the heading.</summary>
[Page("/accounts/{id:guid}", FinanzenHost.Perm.Read)]
[Budget(Ms = 200)]
public sealed class AccountBookingsPage(ReadBookings read, TimeProvider time, ReadFillNotice fill) : BookingsListPage(read, time, fill)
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
public abstract class BookingsListPage(ReadBookings read, TimeProvider time, ReadFillNotice fill) : Page
{
    private BookingsQuery _query = new();
    private BookingsView _view = null!;
    private string _path = "/bookings";
    private string _here = "/bookings";
    private DateOnly _today;
    private bool _write, _guest, _account;
    private FillNotice? _fill;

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
        if (_view.Account is { Depot: true }) { c.Redirect("/wealth"); return; }
        _guest = _view.SharedMode is not null;
        // the notice of what the app categorised by itself is the person's own: not on a shared account's list, and only on the first page of a list that is not narrowed
        if (!_guest && !_account && _query.After is null && _query.Before is null && (await c.Run(fill, new None())) is { Ok: true } n) _fill = n.Value.Notice;
    }

    /// <summary>The rows of the list: the future days on top (the farthest first), then today and the past.</summary>
    private List<BRow> Rows()
    {
        var ends = _view.DayEnds.ToDictionary(e => e.Day);
        var expected = (_view.ExpectedEnds ?? []).ToDictionary(e => e.Day);
        var all = new List<BRow>(_view.Ahead.Count + _view.Rows.Count + (_view.Plan?.Count ?? 0));
        // the future: the real rows that are pending or dated after today and what contracts and budgets expect, the farthest day on top and within a day by what it is (pending, contract, budget)
        var future = _view.Ahead.Select(b => (Day: b.Day ?? DateOnly.MinValue, Rank: 0, Id: b.Id, Row: new BRow(b, null, _view.Currency, !_account, false, null, b.Day is { } d && expected.TryGetValue(d, out var x) ? x : null)))
            .Concat((_view.Plan ?? []).Select(i => (i.Day, Rank: Finance.Expected.ExpectedGenerator.Rank(i.Source), Id: i.RefId, Row: BRow.OfPlan(i, !_account, expected.GetValueOrDefault(i.Day)))))
            .OrderByDescending(x => x.Day).ThenBy(x => x.Rank).ThenBy(x => x.Id).Select(x => x.Row).ToList();
        // the list opens at today: on the first page the head of the first day that is not in the future holds the anchor, with the future days above it
        var anchored = _query.After is not null || _query.Before is not null;
        foreach (var r in future.Concat(_view.Rows.Select(b => new BRow(b, null, _view.Currency, !_account))))
        {
            var today = !anchored && r.B.Day is { } day && day <= _today;
            anchored |= today;
            all.Add(r with { Today = today, End = r.Day <= _today && ends.TryGetValue(r.Day, out var e) ? e : null });
        }
        return all;
    }

    public override void Define(PageBody page)
    {
        // an account's list is the list of Buchungen with the account as an active filter, not a page with the account as its title (PAGES.md)
        page.Title("bookings.label").WithoutHead().Add(new HiddenHeading("bookings.label"));
        var older = _view.Older is { } o ? new DayMore(BookingsAddress.Href(_path, _query, after: o, account: false), BookingsAddress.Href("/bookings/days", _query, after: o, account: true)) : (DayMore?)null;
        var newer = _view.Newer is { } n ? new DayMore(BookingsAddress.Href(_path, _query, before: n), BookingsAddress.Href("/bookings/days", _query, before: n, account: true))
            : _query.Before is not null || _query.After is not null ? new DayMore(BookingsAddress.Href(_path, _query)) : (DayMore?)null;
        var selection = _guest ? null : BookingRows.Selection(_here);
        var bar = Bar();
        page.Add(bar);
        if (_fill is { } notice) page.Add(new FillNoticePart(notice, _write, "/bookings"));
        var empty = _query.Q is null && Filters(_query).Count == 0
            ? new EmptyState(Ic.List, "bookings.empty.title", "bookings.empty.text", _write && !_guest ? "/bookings/new" : null, "booking.new")
            : new EmptyState(Ic.Search, "bookings.nothing.title", "bookings.nothing.text");
        page.Add(BookingRows.List(Rows(), _today, "bk", older, newer, false, selection, empty));
        if (_write && !_guest) page.Add(new ActionBar(null, null, new LinkButton("/bookings/new" + (_account ? "?account=" + _query.AccountId : ""), "booking.new", ButtonKind.Primary) { IconName = Ic.Plus }) { InHeadWide = true });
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
        if (_query.From is not null || _query.To is not null) chips.Add(new ToolbarChip((_query.From?.ToString("dd.MM.yyyy") ?? "…") + " – " + (_query.To?.ToString("dd.MM.yyyy") ?? "…"), BookingsAddress.Href(_path, _query with { From = null, To = null })));
        foreach (var category in _query.CategoryIds ?? []) chips.Add(new ToolbarChip(_view.Named?.Categories.GetValueOrDefault(category) ?? "?", BookingsAddress.Href(_path, _query with { CategoryIds = _query.CategoryIds!.Where(x => x != category).ToArray() is { Length: > 0 } rest ? rest : null })));
        if (_query.CollectionId is { } col) Named(_view.Named?.Collection, "collectionId");
        if (_query.ContractId is { } con) Named(_view.Named?.Contract, "contractId");
        if (_query.MerchantId is not null) Chip("filter.merchant", "merchantId");
        if (_query.Counted) Chip("filter.counted", "counted");
        if (_query.Uncategorised) Chip("filter.uncategorised", "uncategorised");
        if (_query.NotSavings) Chip("filter.not_savings", "notSavings");
        if (_query.AccountIds is not null) Chip("filter.accounts", "accountIds");
        if (_query.NoFuture && !_query.Counted) Chip("filter.no_future", "noFuture");
        if (_query.Unconfirmed) Chip("filter.review", "unconfirmed");
        if (_query.Transfers) Chip("filter.transfers", "transfers");
        var keep = BookingsAddress.Pairs(_query).Where(p => p.Name != "q" && !(_account && p.Name == "accountId")).ToList();
        List<MenuItem> menu = [MenuItem.Link("menu.import", "/settings/import", Ic.Plus), MenuItem.Link("nav.accounts", "/accounts", Ic.List)];
        if (_account && !_guest && _query.AccountId is { } id)
        {
            menu.Add(MenuItem.Separator());
            menu.Add(MenuItem.Link("account.edit", "/accounts/" + id + "/edit", Ic.Edit));
            menu.Add(MenuItem.Link("menu.share", "/accounts/" + id + "/share", Ic.User));
            menu.Add(MenuItem.Link("accounts.enter_balance", "/accounts/" + id + "/balance", Ic.Plus));
            if (_view.Account?.Bank == true) menu.Add(MenuItem.Post("accounts.refresh", "/accounts/" + id + "/refresh", Ic.Refresh));
            menu.Add(MenuItem.Link("menu.booking", "/bookings/new?account=" + id, Ic.Plus));
            menu.Add(MenuItem.Post((_view.Account?.Active ?? true) ? "account.hide" : "account.show", "/accounts", (_view.Account?.Active ?? true) ? Sym.EyeOff : Ic.Eye, false, ("do", (_view.Account?.Active ?? true) ? "hide" : "show"), ("id", id.ToString())));
            if ((_view.Account?.Manual == true)) menu.Add(MenuItem.Link("common.delete", "/accounts/" + id + "/delete", Ic.Trash, danger: true));
        }
        return new Toolbar("bookings.label", _path)
        {
            Chips = [.. chips], SearchValue = _query.Q ?? "", SearchPlaceholderKey = "bookings.search", Keep = keep,
            Filters = _guest ? [] : [new ToolbarFilter(BookingsAddress.Href("/bookings/filter", _query, account: true, also: ("at", _path)), "filter.title", Sym.Filter, Filters(_query).Count + (!_account && _query.AccountId is not null ? 1 : 0))],
            Menu = _guest ? null : new Menu("bookings.more", [.. menu]),
        };
    }
}
