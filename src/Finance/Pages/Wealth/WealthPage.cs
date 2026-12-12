using Base.Service;
using Base.Ui;
using Finance.Services;

namespace Finance.Pages;

/// <summary>
/// Vermögen (PAGES.md): the net worth today and its change over the range, the history as a line with its gaps, what it is made of, the things owned and the loans. A heavy page: it declares about 150 ms and shows everything at once
/// (MOVE-1.0 decision 7), because the net worth is the one number that reads every kind of source.
/// </summary>
[Page("/wealth", FinanzenHost.Perm.Read)]
// the 30 trips are the stopgap: accounts, balances, bookings and the depot are read on their own connections (every one counts); the move of M6b and M7 brings it to a handful
[Budget(Calls = 1, Trips = 30, Kb = 120, Ms = 150)]
public sealed class WealthPage(ReadWealth read) : Page
{
    private WealthView? _view;
    private bool _write;

    public override async ValueTask Load(PageContext c)
    {
        _write = c.Allows(FinanzenHost.Perm.Write);
        var r = await c.Run(read, new WealthQuery(c.Query("range")));
        if (!r.Ok) { c.Fail(r.Error!); return; }
        _view = r.Value;
    }

    public override void Define(PageBody page)
    {
        var v = _view!;
        page.Title("nav.wealth").WithoutHead().Add(new HiddenHeading("nav.wealth"));
        if (v.Today.Parts.Count == 0 && v.Assets.Count == 0 && v.Loans.Count == 0)
        {
            page.Add(new EmptyState(Sym.Chart, "wealth.empty.title", "wealth.empty.text", _write ? "/wealth/assets/new" : null, "asset.new"));
            return;
        }
        page.Add(new WealthHeadline(v));
        page.Add(new WealthHistory(v));
        page.Add(new Columns(new WealthComposition(v.Today), new WealthHoldings(v.Today)));
        if (v.Assets.Count > 0) page.Add(new Card("wealth.assets", new AssetsTable(v.Assets)) { Flush = true });
        if (v.Loans.Count > 0)
        {
            page.Add(new HiddenHeading("wealth.loans"));
            foreach (var loan in v.Loans) page.Add(new LoanCard(loan, _write));
        }
        List<IComponent> actions = [new LinkButton("/wealth/rates", "wealth.rates", ButtonKind.Quiet) { IconName = Ic.Coin }];
        if (_write) actions.AddRange([new LinkButton("/wealth/loans/new", "wealth.add_loan", ButtonKind.Tonal) { IconName = Ic.Plus }, new LinkButton("/wealth/assets/new", "wealth.add_value", ButtonKind.Primary) { IconName = Ic.Plus }]);
        page.Add(new ActionBar(null, null, [.. actions]));
    }

    /// <summary>Two parts side by side on a wide screen, one under the other on a phone (WealthPage.css).</summary>
    private sealed class Columns(params IComponent[] parts) : IComponent
    {
        public void Write(ref Html h) { h.Open(Tag.Div); h.Class("wealth-cols"u8); foreach (var p in parts) p.Write(ref h); h.Close(Tag.Div); }
    }
}
