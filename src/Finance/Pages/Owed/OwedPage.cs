using Base.Core;
using Base.Service;
using Base.Ui;
using Base.Web;
using Base.Web.Pages;
using Finance.Owed;
using Finance.Services;

namespace Finance.Pages;

/// <summary>"Raten und später bezahlen" (PAGES.md) in one of three looks (<see cref="Looks"/>): A figures and a card for each purchase, B the open sum becoming less with the purchases as rows, C month by month.</summary>
[Page(OwedWords.Href, FinanzenHost.Perm.Read)]
[Budget(Calls = 2, Trips = 5)]
public sealed class OwedPage(ReadOwed read, ReadLooks looks) : Page
{
    private OwedMoney? _owed;
    private bool _admin;
    private char _look = Looks.First;

    public override async ValueTask Load(PageContext c)
    {
        _admin = c.Allows(FinanzenHost.Perm.Admin);
        var r = await c.Run(read, new None());
        if (!r.Ok) { c.Fail(r.Error!); return; }
        _owed = r.Value.Money;
        if (_admin && await c.Run(looks, new None()) is { Ok: true } l) _look = l.Value[Looks.Owed];
    }

    public override void Define(PageBody page)
    {
        page.Title("owed.title").Back("/").HeadUnseen();
        page.Add(new Piece((ref Html h) => { h.Use(OwedWords.Css); h.Use(FigureTile.Css); }));
        if (_owed is not { } o)
        {
            page.Add(new Card(null, new EmptyState(Ic.Check, "owed.none_title", "owed.none_text", "/", "nav.start", Ic.Right)));
            return;
        }
        if (_admin) page.Add(new LookSwitch(Looks.Owed, _look, OwedWords.Href));
        if (o.Short is { } s) page.Add(new Notice(NoticeKind.Warn, new Piece((ref Html w) => w.Text(OwedWords.Short(w, o, s, new Amounts(false))))));
        if (o.Missing.Count > 0) page.Add(new Notice(NoticeKind.Warn, new Piece((ref Html w) => w.T("forecast.missing", "what", string.Join(", ", o.Missing)))));
        page.Add(_look switch { 'b' => new OwedCourse(o), 'c' => new OwedMonths(o), _ => new OwedCards(o) });
        if (o.Items.Any(i => i.Plan is null)) page.Add(new Muted("owed.later_hint"));
    }
}
