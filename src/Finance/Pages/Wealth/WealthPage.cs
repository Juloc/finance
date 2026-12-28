using Base.Service;
using Base.Ui;
using Finance.Services;

namespace Finance.Pages;

/// <summary>
/// Vermögen (PAGES.md): the net worth today and its change over the range, the history as a line with its gaps, what it is made of and every thing in it, each a link to its own page. A heavy page: it declares about 150 ms and
/// shows everything at once (MOVE-1.0 decision 7), because the net worth is the one number that reads every kind of source.
/// </summary>
[Page("/wealth", FinanzenHost.Perm.Read)]
// the trips are the stopgap: accounts, balances, bookings and the depots are read on their own connections (every one counts); the move of M7 brings it to a handful
[Budget(Calls = 2, Trips = 60, Kb = 120, Ms = 150)]
public sealed class WealthPage(ReadWealth read, ReadLooks looks) : Page
{
    private WealthView _view = null!;
    private bool _write, _admin;
    private char _look = Looks.First;

    public override async ValueTask Load(PageContext c)
    {
        (_write, _admin) = (c.Allows(FinanzenHost.Perm.Write), c.Allows(FinanzenHost.Perm.Admin));
        var r = await c.Run(read, new WealthQuery(c.Query(WealthCourse.Field)));
        if (!r.Ok) { c.Fail(r.Error!); return; }
        _view = r.Value;
        if (_admin && await c.Run(looks, new None()) is { Ok: true } set) _look = set.Value[Looks.Wealth];
    }

    /// <summary>Another range: the answer is its address, and only the parts it changes are put in anew.</summary>
    public override ValueTask<PageResult> Post(PageContext c, FormData form) =>
        ValueTask.FromResult(PageResult.Redirect(WealthCourse.Address(form.Get(WealthCourse.Field) is { } range && ReadWealth.Ranges.Contains(range) ? range : "1y")));

    public override void Define(PageBody page)
    {
        page.Title("nav.wealth").HeadUnseen().Layout("stack");
        var groups = WealthGroup.Of(_view);
        if (groups.Count == 0)
        {
            page.Add(new EmptyState(Sym.Chart, "wealth.empty.title", "wealth.empty.text", _write ? "/wealth/assets/new" : null, "asset.new"));
            return;
        }
        page.Add(new Piece((ref Html h) =>
        {
            h.Open(Tag.Div); h.Class("we"u8);
            if (_admin) new LookSwitch(Looks.Wealth, _look, WealthCourse.Address(_view.Range)).Write(ref h);
            IComponent look = _look switch { 'b' => new WealthTiles(_view, groups), 'c' => new WealthTowers(_view, groups), _ => new WealthSides(_view, groups) };
            look.Write(ref h);
            new WealthMore(_view).Write(ref h);
            h.Close(Tag.Div);
        }));
        List<IComponent> actions = [];
        if (_write) actions.AddRange([new LinkButton("/wealth/assets/new", "wealth.add_value", ButtonKind.Primary) { IconName = Ic.Plus, Dialog = true }, new LinkButton("/wealth/loans/new", "wealth.add_loan", ButtonKind.Quiet) { IconName = Ic.Plus, Dialog = true }]);
        actions.Add(new LinkButton("/wealth/rates", "wealth.rates", ButtonKind.Quiet) { IconName = Ic.Coin });
        page.Add(new ActionBar(null, null, [.. actions]) { Pill = true });
    }
}
