using Base.Ui;
using Finance.Bookings;
using Finance.Services;

namespace Finance.Pages;

/// <summary>
/// The days beyond a cursor, as the day list of the base writes them for a script to add in place (<c>Fragment</c>): the same rows as the page (one call of <see cref="ReadBookings"/>, two trips), and the link to the days after
/// them. Asked without script it is the page with the shell around the part, so the link of "Earlier" never leads nowhere. The address carries the filters of the page and, for an account's list, <c>accountId</c>.
/// </summary>
[Part("/bookings/days", FinanzenHost.Perm.Read)]
public sealed class BookingsDaysPart(ReadBookings read, Finance.Banks.BankPictures pictures, PersonDay days) : Part
{
    private BookingsQuery _query = new();
    private BookingsView? _view;
    private DateOnly _today;
    private bool _slim;

    public override async ValueTask Load(PageContext c)
    {
        _query = BookingsAddress.Read(c, null);
        _slim = c.Query("slim") == "1";      // the list in a part of another page (an account's, a bank's): cards of two lines, no choosing
        _today = days.Today;
        var result = await c.Run(read, _query);
        if (!result.Ok) { c.Fail(result.Error!); return; }
        _view = result.Value;
    }

    public override IComponent Define()
    {
        var ends = _view!.DayEnds.ToDictionary(e => e.Day);
        var rows = new List<BRow>(_view.Rows.Count);
        var shown = _view.Rows.Select(b => b.Id).ToHashSet();
        foreach (var b in _view.Rows.Where(b => !BookingRows.Doubled(b, _query, shown))) rows.Add(BookingRows.WithAccount(new BRow(b, b.Day is { } d && ends.TryGetValue(d, out var e) ? e : null, _view.Currency, !BookingTimeline.OneAccount(_query)), _view, pictures));
        for (var i = 0; i < rows.Count; i++) rows[i] = rows[i] with { Pair = BookingRows.PairOf(rows[i], _query, shown) };
        (string, string)? slim = _slim ? ("slim", "1") : null;
        var older = _view.Older is { } o ? new DayMore(BookingsAddress.Href("/bookings", _query, after: o, account: true), BookingsAddress.Href("/bookings/days", _query, after: o, account: true, also: slim)) : (DayMore?)null;
        var newer = _view.Newer is { } n ? new DayMore(BookingsAddress.Href("/bookings", _query, before: n, account: true), BookingsAddress.Href("/bookings/days", _query, before: n, account: true, also: slim)) : (DayMore?)null;
        // the rows that come in place get the same check boxes as the page's, joined to its form through form= (a guest has none)
        return BookingRows.List(rows, _today, BookingTimeline.Id, older, newer, true, _view.SharedMode is null && !_slim ? BookingRows.Selection("/bookings") : null, null, dense: !_slim, cards: true);
    }
}
