using Base.Core;
using Base.Service;
using Base.Ui;
using Base.Web;
using Base.Web.Pages;
using Finance.Owed;
using Finance.Services;

namespace Finance.Pages;

/// <summary>"Raten und später bezahlen" (PAGES.md): three figures, the purchases with how far each is paid, how the payments and what is open change, and month by month what goes off.</summary>
[Page(OwedWords.Href, FinanzenHost.Perm.Read)]
[Budget(Calls = 2, Trips = 5)]
public sealed class OwedPage(ReadOwed read, ReadLooks looks) : Page
{
    private OwedMoney? _owed;
    private bool _admin;
    private char _look = Looks.First;

    public override async ValueTask Load(PageContext c)
    {
        var r = await c.Run(read, new None());
        if (!r.Ok) { c.Fail(r.Error!); return; }
        _owed = r.Value.Money;
        _admin = c.Allows(FinanzenHost.Perm.Admin);
        if (_admin && await c.Run(looks, new None()) is { Ok: true } set) _look = set.Value[Looks.OwedPage];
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
        if (o.Short is { } s) page.Add(new Notice(NoticeKind.Warn, new Piece((ref Html w) => w.Text(OwedWords.Short(w, o, s, new Amounts(false))))));
        if (o.Missing.Count > 0) page.Add(new Notice(NoticeKind.Warn, new Piece((ref Html w) => w.T("forecast.missing", "what", string.Join(", ", o.Missing)))));
        if (_admin) page.Add(new LookSwitch(Looks.OwedPage, _look, OwedWords.Href));
        page.Add(new OwedCourse(o, _look));
    }
}
