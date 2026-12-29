using Base.Ui;
using Finance.Bookings;
using Finance.Services;

namespace Finance.Pages;

/// <summary>
/// The days beyond a cursor, as the day list of the base writes them for a script to add in place (<c>Fragment</c>): the same rows as the page (one call of <see cref="ReadBookings"/>, two trips), and the link to the days after
/// them. Asked without script it is the page with the shell around the part, so the link of "Earlier" never leads nowhere. The address carries the filters of the page and, for an account's list, <c>accountId</c>.
/// </summary>
[Part("/bookings/days", FinanzenHost.Perm.Read)]
public sealed class BookingsDaysPart(ReadBookings read, TimeProvider time, Finance.Banks.BankPictures pictures) : Part
{
    private BookingsQuery _query = new();
    private BookingsView? _view;
    private DateOnly _today;

    public override async ValueTask Load(PageContext c)
    {
        _query = BookingsAddress.Read(c, null);
        _today = DateOnly.FromDateTime(time.GetLocalNow().DateTime);
        var result = await c.Run(read, _query);
        if (!result.Ok) { c.Fail(result.Error!); return; }
        _view = result.Value;
    }

    public override IComponent Define()
    {
        var ends = _view!.DayEnds.ToDictionary(e => e.Day);
        var rows = new List<BRow>(_view.Rows.Count);
        foreach (var b in _view.Rows) rows.Add(BookingRows.WithAccount(new BRow(b, b.Day is { } d && ends.TryGetValue(d, out var e) ? e : null, _view.Currency, _query.AccountId is null && _query.AccountIds is not { Length: 1 }), _view, pictures));
        var older = _view.Older is { } o ? new DayMore(BookingsAddress.Href("/bookings", _query, after: o, account: true), BookingsAddress.Href("/bookings/days", _query, after: o, account: true)) : (DayMore?)null;
        var newer = _view.Newer is { } n ? new DayMore(BookingsAddress.Href("/bookings", _query, before: n, account: true), BookingsAddress.Href("/bookings/days", _query, before: n, account: true)) : (DayMore?)null;
        // the rows that come in place get the same check boxes as the page's, joined to its form through form= (a guest has none)
        return BookingRows.List(rows, _today, "bk", older, newer, true, _view.SharedMode is null ? BookingRows.Selection("/bookings") : null, null, cards: true);
    }
}
