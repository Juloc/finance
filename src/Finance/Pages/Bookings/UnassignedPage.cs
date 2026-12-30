using Base.Ui;
using Finance.Bookings;
using Finance.Expected;
using Finance.Services;

namespace Finance.Pages;

/// <summary>What is to come and names no account (the line above the days to come leads here): one row each, leading to where the account is set. The same filters as the list it came from.</summary>
[Page("/bookings/unassigned", FinanzenHost.Perm.Read)]
[Budget(Ms = 200)]
public sealed class UnassignedPage(ReadBookings read) : Page
{
    private BookingsView? _view;

    public override async ValueTask Load(PageContext c)
    {
        var query = BookingsAddress.Read(c, null) with { After = null, Before = null };
        var result = await c.Run(read, query);
        if (!result.Ok) { c.Fail(result.Error!); return; }
        _view = result.Value;
    }

    public override void Define(PageBody page)
    {
        page.Title("bookings.unassigned_title").Back("/bookings").Add(new Piece((ref Html h) =>
        {
            var rows = _view!.Unassigned;
            if (rows.Count == 0) { new Card(null, new Muted(new T("bookings.unassigned_none"))).Write(ref h); return; }
            new RowList(rows.Select(Row)).Write(ref h);
        }));
    }

    private static ListRow Row(ExpectedItem r) => new(new Lead(r.Amount > 0 ? "arrow-down" : "arrow-up"), new Text(r.Label),
        new Piece((ref Html h) =>
        {
            h.Text(PlanText.Day(r.Day));
        }),
        new Piece((ref Html h) => MoneyText.Write(ref h, r.Amount, r.Currency, plusSign: true)))
    {
        Href = r.Source switch { ExpectedGenerator.PlannedSource => "/planned/" + r.RefId, ExpectedGenerator.CardSource => "/accounts/" + r.RefId + CardWords.Part, _ => "/contracts/" + r.RefId },
    };
}
