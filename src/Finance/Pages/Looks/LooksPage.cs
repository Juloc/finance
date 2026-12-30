using Base.Core;
using Base.Service;
using Base.Ui;
using Base.Web;
using Finance.Services;

namespace Finance.Pages;

/// <summary>"Zum Aussuchen" (this branch only): the three pages with three looks each, with keys that open them.</summary>
[Page(Looks.Choose, FinanzenHost.Perm.Read)]
[Budget(Trips = 8)]
public sealed class LooksPage(ReadLoans loans, ReadBookingHead head, TimeProvider time) : Page
{
    private Guid? _loan, _account;

    public override async ValueTask Load(PageContext c)
    {
        var r = await c.Run(loans, new None());
        if (!r.Ok) { c.Fail(r.Error!); return; }
        _loan = r.Value.Count == 0 ? null : r.Value[0].Id;
        var today = DateOnly.FromDateTime(time.GetLocalNow().DateTime);
        var accounts = await c.Run(head, new BookingHeadQuery(null, new DateOnly(today.Year, today.Month, 1)));
        if (!accounts.Ok) { c.Fail(accounts.Error!); return; }
        _account = accounts.Value.Accounts.Count == 0 ? null : accounts.Value.Accounts[0].Id;
    }

    public override void Define(PageBody page)
    {
        page.Title("looks.title").Back("/").Layout("stack");
        Choice(page, "loan", _loan is { } id ? "/wealth/loans/" + id.ToString("D") : null);
        Choice(page, "wealth", "/wealth");
        Choice(page, "accounts", "/accounts");
        Choice(page, "bookings", "/bookings");
        if (_account is { } one) Choice(page, "bookings_account", "/accounts/" + one.ToString("D") + "/details");
    }

    private static void Choice(PageBody page, string name, string? address) => page.Add(new Card("looks." + name, new Piece((ref Html h) =>
    {
        h.Open(Tag.Div); h.Class("stack"u8); h.Class("s"u8);
        h.Open(Tag.P); h.T("looks." + (name == "bookings_account" ? "bookings" : name) + "_text"); h.Close(Tag.P);
        if (address is null) new Muted("looks.no_loan").Write(ref h);
        else
        {
            h.Open(Tag.Div); h.Class("cluster"u8);
            foreach (var look in new[] { "a", "b", "c" }) new LinkButton(Looks.With(address, look), "looks.open_" + look, ButtonKind.Tonal).Write(ref h);
            h.Close(Tag.Div);
        }
        h.Close(Tag.Div);
    })));
}
