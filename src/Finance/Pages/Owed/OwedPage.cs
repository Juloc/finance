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
[Budget(Calls = 1, Trips = 4)]
public sealed class OwedPage(ReadOwed read) : Page
{
    private OwedMoney? _owed;

    public override async ValueTask Load(PageContext c)
    {
        var r = await c.Run(read, new None());
        if (!r.Ok) { c.Fail(r.Error!); return; }
        _owed = r.Value.Money;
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
        page.Add(new OwedCourse(o));
        if (o.Items.Any(i => i.Plan is null)) page.Add(new Muted("owed.later_hint"));
    }
}
