using Base.Core;
using Base.Service;
using Base.Ui;
using Finance.Bookings;
using Finance.Overview;
using Finance.Services;

namespace Finance.Pages;

/// <summary>
/// The overview of the bookings behind a figure (<c>/overview?direction=out&amp;from=…&amp;categoryIds=…&amp;counted=1</c>): the address is the one of Buchungen (the analysis, a budget, a contract and an account link with the query of the rows they
/// count), so the set is exactly the rows of the figure, and the sum of its rows is that figure. The page says in words which set it is, and has one way on to the plain list. Two trips (the checks and sums, the rows).
/// </summary>
// the names, sums and rows of the set (one trip; a budget's set takes two more to find its rows, counted money that went out one more for the loan payments) with the shell
[Page("/overview", FinanzenHost.Perm.Read)]
[Budget(Calls = 2, Trips = 4)]
public sealed class OverviewPage(ReadOverview read, TimeProvider time, Finance.Banks.BankPictures pictures) : Page
{
    private BookingsQuery _query = new();
    private OverviewView _view = null!;
    private bool _all;
    private Guid? _budget;
    private DateOnly _today;

    public override async ValueTask Load(PageContext c)
    {
        _today = DateOnly.FromDateTime(time.GetLocalNow().DateTime);
        _query = BookingsAddress.Read(c, null);
        _all = c.QueryFlag("all") == true;
        _budget = c.QueryGuid("budget");
        var result = await c.Run(read, new OverviewQuery(_query, null, c.Query("after"), _all, _budget));
        if (!result.Ok) { c.Fail(result.Error!); return; }
        _view = result.Value;
    }

    public override void Define(PageBody page)
    {
        page.Title("overview.title").Back("/bookings");
        page.Add(new Piece((ref Html h) => Says(ref h)));
        var keep = BookingsAddress.Pairs(_query);
        if (_budget is { } budget) keep.Add(("budget", budget.ToString()));
        page.Add(new AmountOverview(_view, "/overview", keep, _all, _today, false) { Until = _query.To, Pictures = pictures });
        if (_budget is null) page.Add(new LinkButton(BookingsAddress.Href("/bookings", _query, account: true), "overview.open_list", ButtonKind.Quiet) { IconName = Ic.Right });
    }

    /// <summary>The set in words: what the address filters by (the category, the contract, the collection, the direction, the days).</summary>
    private void Says(ref Html h)
    {
        var parts = new List<(string Value, bool IsKey)>();
        foreach (var id in _query.CategoryIds ?? []) parts.Add((_view.Named?.Categories.GetValueOrDefault(id) ?? "?", false));
        if (_query.Uncategorised) parts.Add(("filter.uncategorised", true));
        if (_query.ContractId is not null) parts.Add((_view.Named?.Contract ?? "?", false));
        if (_query.CollectionId is not null) parts.Add((_view.Named?.Collection ?? "?", false));
        if (_query.MerchantId is not null) parts.Add(("filter.merchant", true));
        if (_query.Direction is { } d) parts.Add(("filter." + d, true));
        if (_query.From is not null || _query.To is not null) parts.Add(((_query.From?.ToString("dd.MM.yyyy") ?? "…") + " – " + (_query.To?.ToString("dd.MM.yyyy") ?? "…"), false));
        if (parts.Count == 0) parts.Add(("bookings.label", true));
        h.Open(Tag.P); h.Class("rm"u8);
        for (var i = 0; i < parts.Count; i++)
        {
            if (i > 0) h.Text(" · ");
            if (parts[i].IsKey) h.T(parts[i].Value); else h.Text(parts[i].Value);
        }
        h.Close(Tag.P);
    }
}
