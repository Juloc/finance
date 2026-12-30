using System.Globalization;
using Base.Core;
using Base.Service;
using Base.Ui;
using Finance.Depot;
using Finance.Services;

namespace Finance.Pages;

/// <summary>One depot: what it is worth, its positions, how it did over a window, the purchases the account bookings suggest and its newest trades.</summary>
[Page("/wealth/depots/{id:guid}", FinanzenHost.Perm.Read)]
[Budget(Trips = 30)]    // the depot's reads are stopgap wrappers over stores with their own connections (M7)
public sealed class DepotPage(ReadDepotCards read, ReadProposals proposals, AcceptProposals accept, DismissProposals dismiss, ReadIndexCompare index) : Page
{
    public const int RowsFirst = 8, RowsStep = 24;
    private DepotCards _cards = null!;
    private DepotCard _depot = null!;
    private bool _write;
    private IndexView? _index;
    private int _rows = RowsFirst;

    public static string Address(Guid? account) => "/wealth/depots/" + (account ?? Guid.Empty).ToString("D");

    public override async ValueTask Load(PageContext c)
    {
        _write = c.Allows(FinanzenHost.Perm.Write);
        var r = await c.Run(read, new DepotCardsQuery(c.Query(DepotReturn.Field), c.RouteGuid("id") ?? Guid.Empty));
        if (!r.Ok) { c.Fail(r.Error!); return; }
        if (r.Value.Items.Count == 0) { c.Fail(Error.NotFound()); return; }
        (_cards, _depot) = (r.Value, r.Value.Items[0]);
        var compared = await c.Run(index, new IndexQuery(_depot.Summary.AccountId));
        _index = compared.Ok ? compared.Value : null;
        _rows = int.TryParse(c.Query("rows"), out var n) ? Math.Clamp(n, RowsFirst, ReadDepotCards.Newest) : RowsFirst;
    }

    /// <summary>Another window of the return, or an answer to a proposed purchase: take one, take all the sure ones, set one aside.</summary>
    public override async ValueTask<PageResult> Post(PageContext c, FormData form)
    {
        var depot = c.RouteGuid("id") ?? Guid.Empty;
        var here = Address(depot);
        if (form.Get(DepotReturn.Field) is { Length: > 0 } window) return PageResult.Redirect(Chips.Pick(here, DepotReturn.Field, window == "ytd" || !ReadDepotCards.Windows.Contains(window) ? null : window));
        if (!c.Allows(FinanzenHost.Perm.Write)) return PageResult.Fail(Error.Forbidden());
        switch (form.Get("do"))
        {
            case "accept" when Guid.TryParse(form.Get("booking"), out var booking):
            {
                var done = await c.Run(accept, new ProposalsAccept(depot, [new AcceptItem(booking, null)]));
                return done.Ok ? PageResult.Redirect(here, "depot.accepted") : PageResult.Fail(done.Error!);
            }
            case "accept_all":
            {
                var list = await c.Run(proposals, new ById(depot));
                if (!list.Ok) return PageResult.Fail(list.Error!);
                var sure = list.Value.Items.Where(p => p.Confident && p.Quantity is not null).Select(p => new AcceptItem(p.BookingId, null)).ToArray();
                if (sure.Length == 0) return PageResult.Redirect(here);
                var done = await c.Run(accept, new ProposalsAccept(depot, sure));
                return done.Ok ? PageResult.Redirect(here, "depot.accepted") : PageResult.Fail(done.Error!);
            }
            case "dismiss" when Guid.TryParse(form.Get("booking"), out var booking):
            {
                var done = await c.Run(dismiss, new ProposalsDismiss(depot, [booking]));
                return done.Ok ? PageResult.Redirect(here, "depot.dismissed") : PageResult.Fail(done.Error!);
            }
            default: return PageResult.Redirect(here);
        }
    }

    public override void Define(PageBody page)
    {
        var (s, view) = (_depot.Summary, _depot.View);
        page.TitleOf(s.Name).Back("/wealth").HeadUnseen();
        List<IComponent> main = [new ResultPart("depot.positions.title", new Positions(view?.Positions ?? [])) { Bare = true }];
        if (_depot.Proposals.Count > 0) main.Add(new ResultPart("depot.proposals", new ProposalsCard(s.AccountId, _depot.Proposals, _write)) { Bare = true });
        if (view is { Unassigned.Count: > 0 }) main.Add(new ResultPart("depot.unassigned", new UnassignedHoldings(view.Unassigned)) { Bare = true });
        page.Add(new Piece((ref Html h) => h.Use("p/WealthPage.css")));
        List<IComponent> side = _index is { } compared ? [new IndexRow(compared)] : [];
        page.Add(new ResultScreen(Head(), [.. main], [.. side, new ResultPart("depot.performance", new SwapPart(DepotReturn.Part, new DepotReturn(_depot, _cards))),
            new ResultPart("depot.trades", new Trades(s.AccountId, _depot.Trades, _rows, _cards.Names, _write)) { Bare = true }]));
        var here = Address(s.AccountId);
        List<IComponent> actions = [];
        if (_write) actions.AddRange([new LinkButton(here + "/trades/new", "trade.new", ButtonKind.Primary) { IconName = Ic.Plus, Dialog = true }, new LinkButton("/wealth/prices", "depot.refresh", ButtonKind.Quiet) { IconName = Ic.Refresh, Dialog = true },
            new LinkButton(here + "/import", "depot.import.entry", ButtonKind.Quiet) { IconName = Ic.Archive }]);
        actions.Add(new LinkButton("/accounts/" + s.AccountId.ToString("D"), "depot.account", ButtonKind.Quiet) { IconName = "bank", InMenu = _write });
        page.Add(new ActionBar(null, null, [.. actions]) { Pill = true });
    }

    private ResultHead Head()
    {
        var s = _depot.Summary;
        return new ResultHead(new Avatar(s.Name) { IconName = Sym.Chart, Cat = s.Institution.Length > 0 ? BankLook.Tone(s.Institution) : 7, Size = AvatarSize.PageHead }, s.Name, s.Institution.Length > 0 ? new Text(s.Institution) : null,
            new("depot.col.value", new Piece((ref Html h) => h.Text(PlanText.Money(h, PlanText.Num(s.Value.Amount), s.Value.Currency))), new Piece((ref Html h) =>
            {
                if (!s.Value.Complete) h.T("wealth.without", "what", WealthText.Missing(h.Texts, s.Value.Missing));
                else if (s.PriceOf is { } old) h.Text(WealthText.PriceOf(h.Texts, old));
                else if (s.LastReport is { } day) h.T("depot.report", "day", PlanText.Day(day));
                else if (s.FromBalance) h.T("depot.by_hand");
            })),
            new("depot.positions.title", new Text((_depot.View?.Positions.Count ?? 0).ToString(CultureInfo.InvariantCulture))));
    }
}
