using System.Globalization;
using Base.Core;
using Base.Service;
using Base.Ui;
using Finance.Hints;
using Finance.Services;

namespace Finance.Pages;

/// <summary>
/// Aufräumen › Duplikate (PAGES.md): every pair of bookings that may be one payment, with both answers beside it. The same question stands on Start one at a time (<see cref="SamePaymentPart"/>). The message takes an answer back, and it
/// stands in the history (<see cref="HistoryPage"/>). Three looks (<see cref="TidyList"/>).
/// </summary>
[Page(Address, FinanzenHost.Perm.Read)]
public sealed class TidyDoublesPage(ReadTidyDoubles read, AnswerHint answer, UndoHint unanswer, ReadLooks looks) : Page
{
    public const string Address = "/tidy/double";

    private IReadOnlyList<TidyDouble> _pairs = [];
    private bool _write, _admin;
    private char _look = Looks.First;
    private string? _at;

    public override async ValueTask Load(PageContext c)
    {
        _write = c.Allows(FinanzenHost.Perm.Write);
        _admin = c.Allows(FinanzenHost.Perm.Admin);
        var r = await c.Run(read, new None());
        if (!r.Ok) { c.Fail(r.Error!); return; }
        _pairs = r.Value;
        _at = c.Query("at");
        if (_admin && await c.Run(looks, new None()) is { Ok: true } l) _look = l.Value[Looks.TidyList];
    }

    public override async ValueTask<PageResult> Post(PageContext c, FormData form)
    {
        // only the question of this page: the same service answers the other hints too
        if (c.Query("again") is { Length: > 0 } again)
        {
            var home = HistoryPage.Back(c, Address);
            if (!SamePayment.TryKey(again, out _, out _)) return PageResult.Redirect(home, "tidyup.undone_gone");
            var back = await c.Run(unanswer, new HintDismiss(again));
            return back.Ok ? PageResult.Redirect(home, "tidyup.undone") : back.Error!.Kind == ErrorKind.NotFound ? PageResult.Redirect(home, "tidyup.undone_gone") : PageResult.Fail(back.Error);
        }
        var key = form.Get("key");
        if (!SamePayment.TryKey(key, out _, out _)) return PageResult.Redirect(Address, "tidyup.doubles_gone");
        var same = form.Get("do") == "same";
        var done = await c.Run(answer, new HintAnswer(key, same ? HintStore.Done : HintStore.Ignored));
        if (!done.Ok) return done.Error!.Kind == ErrorKind.NotFound ? PageResult.Redirect(Address, "tidyup.doubles_gone") : PageResult.Fail(done.Error);
        return PageResult.Redirect(TidyShell.After(Address, form.Get("next")), same ? "same.hidden" : "same.two_noted", action: new HintAction(Address + "?again=" + Uri.EscapeDataString(key), "common.undo", Post: true));
    }

    public override void Define(PageBody page)
    {
        page.Title("tidyup.title").Layout("stack");
        page.Add(TidyShell.Head(Address, _pairs.Count, TidyPage.Said("tidyup.head_doubles", _pairs.Count), 0, _admin ? new LookSwitch(Looks.TidyList, _look, Address) : null));
        var items = _pairs.Select(Item).ToList();
        if (items.Count == 0) page.Add(new Card(null, new EmptyState(Ic.Check, "tidyup.none.doubles_title", "tidyup.none.doubles")));
        else page.Add(new TidyList(_look, "tidy-doubles", "tidyup.payees", "nav.bookings", items, _at, _write));
        if (_write) page.Add(TidyShell.Bar(null, null, TidyList.Skip(_look, Address, items, _at)));
    }

    private static string Name(TidyDouble d) => d.Pair.Sides.OrderByDescending(s => s.Kept).Select(s => s.Counterparty).FirstOrDefault(n => n.Length > 0) ?? "–";

    private static TidyItem Item(TidyDouble d)
    {
        var both = new Piece((ref Html h) =>
        {
            h.Open(Tag.Div); h.Class("tu-two"u8);
            for (var i = 0; i < d.Pair.Sides.Count; i++) Side(ref h, d.Pair.Sides[i], d.Purposes[i]);
            if (d.Pair.Missing.Count > 0)
            {
                var words = new List<string>(d.Pair.Missing.Count);
                foreach (var what in d.Pair.Missing) words.Add(h.Plain("same.own_" + what));
                h.Open(Tag.Small); h.Class("tu-note"u8); h.T("same.missing", "what", string.Join(", ", words)); h.Close(Tag.Small);
            }
            h.Close(Tag.Div);
        });
        return new TidyItem(d.Pair.Key, new Avatar(Name(d)) { Square = true }, Name(d), new Piece((ref Html h) => h.Text(TidyShell.Line(PlanText.Money(h, PlanText.Num(d.Pair.Sides[0].Amount), d.Pair.Sides[0].Currency), d.Account))), both, both, next =>
        [
            TidyShell.Key(Address, "same.one", Ic.Check, ButtonKind.Tonal, next, ("key", d.Pair.Key), ("do", "same")),
            TidyShell.Key(Address, "same.two", Ic.X, ButtonKind.Quiet, next, ("key", d.Pair.Key), ("do", "two")),
        ]) { Plain = true };
    }

    /// <summary>One of the two: its day, where it comes from, what for, and whether it counts on when they are the same. Opens the booking.</summary>
    private static void Side(ref Html h, SamePaymentSide side, string purpose)
    {
        h.Open(Tag.A); h.Class("tu-side"u8); if (!side.Kept) h.Class("off"u8); h.Set(Attr.Href, "/bookings/" + side.Id.ToString("D"));
        h.Open(Tag.B); h.Text(AnalysisWords.Day(h, side.Day) + " " + side.Day.Year.ToString(CultureInfo.InvariantCulture)); h.Close(Tag.B);
        h.Open(Tag.Span); h.T("same.from_" + side.Origin); if (purpose.Length > 0) { h.Text(" · "); h.Text(purpose); } h.Close(Tag.Span);
        h.Open(Tag.Small); h.T(side.Kept ? "tidyup.double_stays" : "same.not_counted"); h.Close(Tag.Small);
        h.Close(Tag.A);
    }
}
