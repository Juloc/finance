using Base.Service;
using Base.Ui;
using Finance.Bookings;
using Finance.Services;
using Finance.Start;

namespace Finance.Pages;

/// <summary>
/// Start, draft B "Banking" (PAGES.md, plans/START-B.md): the money that is available, the hints as chips, the month so far, the next seven days and the last bookings. Every figure is the answer of the function that owns it
/// (<see cref="StartService"/>); the page only lays them out. One column on a phone; on a wide screen the month and the next days stand side by side.
/// </summary>
[Page("/", FinanzenHost.Perm.Read)]
// measured with budget-seed.sql: 2 calls, 47 trips (StartService opens its own connections, 0.x stores), under 100 kB; 55 trips is the measure plus a margin. Stopgap: the reads move onto the request's connection in M7
[Budget(Calls = 2, Trips = 55, Kb = 100, Ms = 150)]
public sealed class StartPage(ReadStart start, ReadBookings bookings, TimeProvider time) : Page
{
    private StartAnswer _answer = null!;
    private IReadOnlyList<BookingDto> _last = [];
    private DateOnly _today;
    private bool _write;

    public override async ValueTask Load(PageContext c)
    {
        _write = c.Allows(FinanzenHost.Perm.Write);
        _today = DateOnly.FromDateTime(time.GetLocalNow().DateTime);
        var a = await c.Run(start, new None());
        if (!a.Ok) { c.Fail(a.Error!); return; }
        _answer = a.Value;
        if (!_answer.HasAccounts) return;
        // the five newest booked rows. NoFuture only leaves the future apart (it is no filter), so the page asks for the days up to today, takes a few more rows than it shows and drops the pending ones; WholeDays false so that the cap holds
        var b = await c.Run(bookings, new BookingsQuery(To: _today, NoFuture: true, Limit: 25, WholeDays: false));
        if (!b.Ok) { c.Fail(b.Error!); return; }
        _last = [.. b.Value.Rows.Where(r => r.Status != "pending" && r.Day is { } d && d <= _today).Take(5)];
    }

    public override void Define(PageBody page)
    {
        var a = _answer;
        page.Title("nav.start").WithoutHead().Add(new HiddenHeading("nav.start"));
        if (!a.HasAccounts)
        {
            List<IComponent> parts = [new EmptyState(Ic.Inbox, "start.none.title", "start.none.text", _write ? "/accounts/new" : null, "account.new")];
            if (_write) parts.Add(new LinkButton("/settings/import", "start.import", ButtonKind.Tonal) { IconName = Sym.Upload });
            page.Add(new Card(null, [.. parts]));
            return;
        }
        page.Add(new StartHero(a));
        page.Add(new StartHints(a.Hints));
        page.Add(new StartColumns(new StartMonth(a, _today), new StartNext(a, _today)));
        page.Add(new StartLast(_last, _today));
        if (a.Failed.Count > 0) page.Add(new Piece(static (ref Html h) => { h.Open(Tag.P); h.Class("rm"u8); h.T("start.parts_incomplete"); h.Close(Tag.P); }));
        if (_write) page.Add(new ActionBar(null, null, new LinkButton("/bookings/new", "booking.new", ButtonKind.Primary) { IconName = Ic.Plus }) { InHeadWide = true });
    }
}
