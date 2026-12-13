using Base.Service;
using Base.Ui;
using Finance.Depot;
using Finance.Services;

namespace Finance.Pages;

/// <summary>
/// Vermögen (PAGES.md): the net worth today and its change over the range, the history as a line with its gaps, what it is made of, the things owned and the loans. A heavy page: it declares about 150 ms and shows everything at once
/// (MOVE-1.0 decision 7), because the net worth is the one number that reads every kind of source.
/// </summary>
[Page("/wealth", FinanzenHost.Perm.Read)]
// the 80 trips are the stopgap: accounts, balances, bookings and the depot are read on their own connections (every one counts), and each depot card reads its positions, proposals, trades and
// performance with its own (measured: 75 with one depot); the move of M7 brings it to a handful
[Budget(Calls = 2, Trips = 80, Kb = 120, Ms = 150)]
public sealed class WealthPage(ReadWealth read, ReadDepotCards depots, ReadProposals proposals, AcceptProposals accept, DismissProposals dismiss) : Page
{
    private WealthView? _view;
    private DepotCards? _depots;
    private bool _write;
    private string _range = "1y";

    public override async ValueTask Load(PageContext c)
    {
        _write = c.Allows(FinanzenHost.Perm.Write);
        var r = await c.Run(read, new WealthQuery(c.Query("range")));
        if (!r.Ok) { c.Fail(r.Error!); return; }
        _view = r.Value;
        _range = r.Value.Range;
        if (r.Value.Today.Parts.Any(p => p.Group == "depots" && p.Count > 0))
        {
            var d = await c.Run(depots, new DepotCardsQuery(c.Query("pw")));
            if (!d.Ok) { c.Fail(d.Error!); return; }
            _depots = d.Value;
        }
    }

    /// <summary>The buttons of the depot cards: take a proposed purchase, take all the sure ones, or set one aside.</summary>
    public override async ValueTask<PageResult> Post(PageContext c, FormData form)
    {
        if (!Guid.TryParse(form.Get("depot"), out var depot)) return PageResult.Redirect("/wealth");
        switch (form.Get("do"))
        {
            case "accept" when Guid.TryParse(form.Get("booking"), out var booking):
            {
                var done = await c.Run(accept, new ProposalsAccept(depot, [new AcceptItem(booking, null)]));
                return done.Ok ? PageResult.Redirect("/wealth", "depot.accepted") : PageResult.Fail(done.Error!);
            }
            case "accept_all":
            {
                var list = await c.Run(proposals, new ById(depot));
                if (!list.Ok) return PageResult.Fail(list.Error!);
                var sure = list.Value.Items.Where(p => p.Confident && p.Quantity is not null).Select(p => new AcceptItem(p.BookingId, null)).ToArray();
                if (sure.Length == 0) return PageResult.Redirect("/wealth");
                var done = await c.Run(accept, new ProposalsAccept(depot, sure));
                return done.Ok ? PageResult.Redirect("/wealth", "depot.accepted") : PageResult.Fail(done.Error!);
            }
            case "dismiss" when Guid.TryParse(form.Get("booking"), out var booking):
            {
                var done = await c.Run(dismiss, new ProposalsDismiss(depot, [booking]));
                return done.Ok ? PageResult.Redirect("/wealth", "depot.dismissed") : PageResult.Fail(done.Error!);
            }
            default: return PageResult.Redirect("/wealth");
        }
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
        if (_depots is not null) page.Add(new DepotCardsView(_depots, _write, _range));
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
