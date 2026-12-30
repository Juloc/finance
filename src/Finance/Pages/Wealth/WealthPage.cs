using Base.Service;
using Base.Ui;
using Finance.Accounts;
using Finance.Banks;
using Finance.Services;

namespace Finance.Pages;

/// <summary>
/// Vermögen (PAGES.md): the net worth today and its change over the range, the history as a line with its gaps, what it is made of and every thing in it, each a link to its own page. A heavy page: it declares about 150 ms and
/// shows everything at once (decision 7 of the move to base 1.0), because the net worth is the one number that reads every kind of source.
/// </summary>
[Page("/wealth", FinanzenHost.Perm.Read)]
// the trips are the stopgap: accounts, balances, bookings and the depots are read on their own connections (every one counts); the move of M7 brings it to a handful
[Budget(Trips = 60, Kb = 120, Ms = 150)]
public sealed class WealthPage(ReadWealth read, SetAccountCounts setAccount, SetThingCounts setThing, BankPictures pictures) : Page
{
    private WealthView _view = null!;
    private bool _write;
    private string? _look, _off, _month;

    public override async ValueTask Load(PageContext c)
    {
        _write = c.Allows(FinanzenHost.Perm.Write);
        (_look, _off, _month) = (Looks.Of(c), c.Query(WealthLooks.Off), c.Query(WealthLooks.Month));
        var r = await c.Run(read, new WealthQuery(c.Query(WealthCourse.Field), Parts: _look is "b" or "c", Step: _look == "c" ? "month" : null));
        if (!r.Ok) { c.Fail(r.Error!); return; }
        _view = r.Value;
    }

    /// <summary>Another range, or the tick of a row (it counts in the wealth or not, saved at once): the answer is the page's address, and only the parts that change are put in anew.</summary>
    public override async ValueTask<PageResult> Post(PageContext c, FormData form)
    {
        var range = form.Get(WealthCourse.Field) is { } asked && ReadWealth.Ranges.Contains(asked) ? asked : "1y";
        if (form.Get(WealthTick.Field) is { Length: > 0 } kind)
        {
            var (id, on) = (Guid.TryParse(form.Get("id"), out var parsed) ? parsed : Guid.Empty, TickButton.Wanted(form));
            var error = kind == WealthTick.Account
                ? (await c.Run(setAccount, new AccountCounts([new AccountCount(id, AccountCounting.Worth, on)]))).Error
                : (await c.Run(setThing, new ThingCount(kind, id, on))).Error;
            if (error is not null) return PageResult.Fail(error);
        }
        return PageResult.Redirect(WealthLooks.Address(range, Looks.Of(c), c.Query(WealthLooks.Off), null));
    }

    public override void Define(PageBody page)
    {
        page.Title("nav.wealth").HeadUnseen().Layout("stack");
        var groups = WealthGroup.Of(_view, pictures);
        if (_look is { } shown) page.Add(new LookBar("/wealth", shown));
        if (groups.Count == 0)
        {
            page.Add(new EmptyState(Sym.Chart, "wealth.empty.title", "wealth.empty.text", _write ? "/wealth/assets/new" : null, "asset.new"));
            return;
        }
        page.Add(new Piece((ref Html h) =>
        {
            h.Open(Tag.Div); h.Class("stack"u8); h.Class("l"u8);
            if (_look is null) new WealthSides(_view, groups, _write).Write(ref h);
            else WealthLooks.Write(ref h, new(_view, groups, _write, _look, _off, _month));
            new SwapPart(WealthMore.Part, new WealthMore(_view)).Write(ref h);
            h.Close(Tag.Div);
        }));
        List<IComponent> actions = [];
        // one "+": what is new is chosen in its window (a thing of value of a kind, or a loan)
        if (_write) actions.Add(new LinkButton("/wealth/assets/new", "wealth.add", ButtonKind.Primary) { IconName = Ic.Plus, Dialog = true });
        if (_write) actions.Add(new LinkButton(AccountCountingPage.Href + "?back=" + Uri.EscapeDataString(Looks.With("/wealth", _look)), "counting.title", ButtonKind.Quiet) { IconName = Ic.Sliders, InMenu = true });
        actions.Add(new LinkButton("/wealth/rates", "wealth.rates", ButtonKind.Quiet) { IconName = Ic.Coin, InMenu = true });
        page.Add(new ActionBar(null, null, [.. actions]) { Pill = true });
    }
}
