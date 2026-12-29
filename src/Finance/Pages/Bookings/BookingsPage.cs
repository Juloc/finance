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
public sealed class BookingsPage(ReadBookings read, TimeProvider time, Finance.Banks.BankPictures pictures) : BookingsListPage(read, time, pictures)
{
    protected override Guid? Account(PageContext c) => null;
    protected override string Path(PageContext c) => "/bookings";
}

/// <summary>The page of one account is Buchungen of that account (the owner's decision, PAGES.md): the same list with the account in the address and its name as the heading.</summary>
[Page("/accounts/{id:guid}", FinanzenHost.Perm.Read)]
[Budget(Kb = 110, Ms = 200)]
public sealed class AccountBookingsPage(ReadBookings read, TimeProvider time, Finance.Banks.BankPictures pictures) : BookingsListPage(read, time, pictures)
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
public abstract class BookingsListPage(ReadBookings read, TimeProvider time, Finance.Banks.BankPictures pictures) : Page
{
    private BookingsQuery _query = new();
    private BookingsView _view = null!;
    private string _path = "/bookings";
    private string _here = "/bookings";
    private DateOnly _today;
    private bool _write, _guest, _account;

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
    }

    private bool OneAccount => _account || _query.AccountIds is { Length: 1 };

    /// <summary>The rows of the list: the future days on top (the farthest first), then today and the past.</summary>
    private List<BRow> Rows()
    {
        var ends = _view.DayEnds.ToDictionary(e => e.Day);
        var expected = (_view.ExpectedEnds ?? []).ToDictionary(e => e.Day);
        var all = new List<BRow>(_view.Ahead.Count + _view.Rows.Count + (_view.Plan?.Count ?? 0));
        // the future: the real rows that are pending or dated after today and what contracts and budgets expect, the farthest day on top and within a day by what it is (pending, contract, budget)
        var future = _view.Ahead.Select(b => (Day: b.Day ?? DateOnly.MinValue, Rank: 0, Id: b.Id, Row: new BRow(b, null, _view.Currency, !OneAccount, false, null, b.Day is { } d && expected.TryGetValue(d, out var x) ? x : null)))
            .Concat((_view.Plan ?? []).Select(i => (i.Day, Rank: Finance.Expected.ExpectedGenerator.Rank(i.Source), Id: i.RefId, Row: BRow.OfPlan(i, !OneAccount, expected.GetValueOrDefault(i.Day), _view.Look?.Names(i.AccountId, i.CategoryId)))))
            .OrderByDescending(x => x.Day).ThenBy(x => x.Rank).ThenBy(x => x.Id).Select(x => x.Row).ToList();
        // the list opens at today: on the first page the head of the first day that is not in the future holds the anchor, with the future days above it
        var anchored = _query.After is not null || _query.Before is not null;
        foreach (var r in future.Concat(_view.Rows.Select(b => new BRow(b, null, _view.Currency, !OneAccount))))
        {
            var today = !anchored && r.B.Day is { } day && day <= _today;
            anchored |= today;
            all.Add(BookingRows.WithAccount(r, _view, pictures) with { Today = today, End = r.Day <= _today && ends.TryGetValue(r.Day, out var e) ? e : null });
        }
        return WarnOnce(all);
    }

    /// <summary>The warning that not every account has a balance stands once: at the newest day up to today that lacks one, else at the nearest day to come.</summary>
    private List<BRow> WarnOnce(List<BRow> all)
    {
        static bool Lacks(BRow r) => r.Expected is { Complete: false } || r.Expected is null && r.End is { Complete: false };
        var at = all.FirstOrDefault(r => r.Day <= _today && Lacks(r)) ?? all.LastOrDefault(Lacks);
        if (at is not null) for (var i = 0; i < all.Count; i++) if (all[i].Day == at.Day) all[i] = all[i] with { Warn = true };
        return all;
    }

    /// <summary>The list, then the keys of the action pill that the pattern does not know: "Datei einlesen" and "Auswählen" (no loose button in the page).</summary>
    public override void Define(PageBody page)
    {
        page.SearchInPage();    // the search stands on the page on a phone too, as a line of its own
        page.Add(Bar());      // a part of the page itself, not of the list's spec: only there the frame finds its filter and shows it in the top bar of a phone
        Spec().Apply(page);
        page.Add(new Piece((ref Html h) => { h.Use("c/DialogHost.js"); h.Use("p/BookingsFilterDialog.js"); }));      // the filter opens over this page, and a dialog brings no script of its own
        List<IComponent> actions = [];
        if (_write && !_guest) actions.AddRange([new LinkButton("/settings/import", "menu.import", ButtonKind.Quiet) { IconName = Sym.Upload }, new DaySelectButton("bk") { IconName = "check-all" }]);
        actions.AddRange(RareActions());
        if (actions.Count > 0) page.Add(new ActionBar(null, null, [.. actions]));
        page.Add(new Piece((ref Html h) => h.Use(BookingRows.Css)));
        // the key back to today, which the page's script shows while today is out of sight
        if (_query.After is null && _query.Before is null) page.Add(new Piece(TodayKey));
    }

    private static void TodayKey(ref Html h)
    {
        h.Open(Tag.A); h.Class("btn"u8); h.Class("go"u8); h.Class("fin-today"u8); h.Set(Attr.Href, "#today"); h.Flag(Attr.Hidden);
        Icon.WriteSmall(ref h, Ic.Calendar);
        h.Open(Tag.Span); h.T("day.today"); h.Close(Tag.Span);
        h.Close(Tag.A);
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
        // an account's list is the list of Buchungen with the account as an active filter, not a page with the account as its title (PAGES.md)
        var older = _view.Older is { } o ? new DayMore(BookingsAddress.Href(_path, _query, after: o, account: false), BookingsAddress.Href("/bookings/days", _query, after: o, account: true)) : (DayMore?)null;
        var newer = _view.Newer is { } n ? new DayMore(BookingsAddress.Href(_path, _query, before: n), BookingsAddress.Href("/bookings/days", _query, before: n, account: true))
            : _query.Before is not null || _query.After is not null ? new DayMore(BookingsAddress.Href(_path, _query)) : (DayMore?)null;
        var selection = _guest ? null : BookingRows.Selection(_here);
        var empty = _query.Q is null && Filters(_query).Count == 0
            ? new EmptyState(Ic.List, "bookings.empty.title", "bookings.empty.text", _write && !_guest && (!_account || _view.Account?.ByHand == true) ? "/bookings/new" + (_account ? "?account=" + _query.AccountId : "") : null, "booking.new")
            : new EmptyState(Ic.Search, "bookings.nothing.title", "bookings.nothing.text");
        return new ListSpec<BRow>
        {
            TitleKey = "bookings.label",
            HeadHidden = true,
            Action = _write && !_guest && (!_account || _view.Account?.ByHand == true) ? new ListAction("/bookings/new" + (_account ? "?account=" + _query.AccountId : ""), "bookings.new") : null,
            // the days are the app's own body (a card for every day, its own Earlier and Later and its own empty state)
            Body = BookingRows.List(Rows(), _today, "bk", older, newer, false, selection, empty, _write && !_guest, cards: true),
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
        if (_query.AccountIds is not null) Chip("filter.accounts", "accountIds");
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
