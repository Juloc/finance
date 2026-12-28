using System.Globalization;
using Base.Core;
using Base.Service;
using Base.Ui;
using Finance.Hints;
using Finance.Services;

namespace Finance.Pages;

/// <summary>
/// Aufräumen › Doppelte (PAGES.md): every pair of bookings that may be one payment, with both answers beside it, and the last answers with their way back. The same question stands on Start one at a time (<see cref="SamePaymentPage"/>).
/// Two versions, the switch is for an administrator only: a list, or a card for each pair with the two bookings side by side.
/// </summary>
[Page(Address, FinanzenHost.Perm.Read)]
public sealed class TidyDoublesPage(ReadTidyDoubles read, AnswerHint answer, UndoHint unanswer, ChooseTidyVersion choose) : Page
{
    public const string Address = "/tidy/double";

    private TidyDoublesView _view = null!;
    private bool _write, _admin;

    public override async ValueTask Load(PageContext c)
    {
        _write = c.Allows(FinanzenHost.Perm.Write);
        _admin = c.Allows(FinanzenHost.Perm.Admin);
        var r = await c.Run(read, new None());
        if (!r.Ok) { c.Fail(r.Error!); return; }
        _view = r.Value;
    }

    public override async ValueTask<PageResult> Post(PageContext c, FormData form)
    {
        if (form.Get(TidyPage.VersionField) is { Length: > 0 } version)
        {
            var chosen = await c.Run(choose, new TidyVersionChoice(version == "2" ? 2 : 1));
            return chosen.Ok ? PageResult.Redirect(Address) : PageResult.Fail(chosen.Error!);
        }
        // only the question of this page: the same service answers the other hints too
        var key = form.Get("key");
        if (!SamePayment.TryKey(key, out _, out _)) return PageResult.Redirect(Address, "tidyup.doubles_gone");
        var choice = form.Get("do");
        var done = choice == "back" ? await c.Run(unanswer, new HintDismiss(key)) : await c.Run(answer, new HintAnswer(key, choice == "same" ? HintStore.Done : HintStore.Ignored));
        if (!done.Ok) return done.Error!.Kind == ErrorKind.NotFound ? PageResult.Redirect(Address, "tidyup.doubles_gone") : PageResult.Fail(done.Error);
        return PageResult.Redirect(Address, choice switch { "back" => "tidyup.undone", "same" => "same.hidden", _ => "same.two_noted" });
    }

    public override void Define(PageBody page)
    {
        page.Title("tidyup.title").Layout("stack").HeadUnseen();
        page.Add(new Piece((ref Html h) => h.Use(TidyWords.Css)));
        page.Add(new El(Tag.Div, new OrderCapsule("tidyup")).Class("tu-top"));
        page.Add(TidyWords.Top(Address, _view.Open.Count, _view.Open.Count == 1 ? "tidyup.head_double" : "tidyup.head_doubles", _view.Version, _admin, null));
        if (_view.Open.Count == 0) page.Add(new Card(null, new EmptyState(Ic.Check, "tidyup.none.doubles_title", "tidyup.none.doubles")));
        else page.Add(new Piece(Open));
        if (_view.Answered.Count > 0)
            page.Add(new Card("tidyup.doubles_last", new RowList(_view.Answered.Select(d => new ListRow(new Lead(d.Answer == HintStore.Done ? Ic.Check : Ic.X), new Piece((ref Html h) => h.Text(Name(d))),
                new Piece((ref Html h) => { h.T(d.Answer == HintStore.Done ? "tidyup.double_same" : "tidyup.double_two"); h.Text(" · "); h.Text(AnalysisWords.Day(h, d.Pair.Sides[0].Day)); h.Text(" · "); h.Text(PlanText.Money(h, PlanText.Num(d.Pair.Sides[0].Amount), d.Pair.Sides[0].Currency)); }),
                _write ? [new PostButton(Address, "common.undo") { IconName = Ic.Refresh, Mini = true, Fields = [("do", "back"), ("key", d.Pair.Key)] }] : [])))));
    }

    private static string Name(TidyDouble d) => d.Pair.Sides.OrderByDescending(s => s.Kept).Select(s => s.Counterparty).FirstOrDefault(n => n.Length > 0) ?? "–";

    private void Open(ref Html h)
    {
        h.Open(Tag.Ul); h.Class(_view.Version == 2 ? "tu-cards"u8 : "tu-pairs"u8);
        foreach (var d in _view.Open)
        {
            h.Open(Tag.Li);
            h.Open(Tag.Div); h.Class("tu-card-head"u8);
            h.Open(Tag.B); h.Text(Name(d)); h.Close(Tag.B);
            h.Open(Tag.B); h.Class("tu-sum"u8); h.Text(PlanText.Money(h, PlanText.Num(d.Pair.Sides[0].Amount), d.Pair.Sides[0].Currency)); h.Close(Tag.B);
            h.Open(Tag.Small); h.Text(d.Account); h.Close(Tag.Small);
            h.Close(Tag.Div);
            h.Open(Tag.Div); h.Class("tu-two"u8);
            for (var i = 0; i < d.Pair.Sides.Count; i++) Side(ref h, d.Pair.Sides[i], d.Purposes[i]);
            h.Close(Tag.Div);
            if (_write)
            {
                h.Open(Tag.Div); h.Class("tu-card-keys"u8);
                Key(ref h, d, "same", "same.one", Ic.Check, ButtonKind.Tonal);
                Key(ref h, d, "two", "same.two", Ic.X, ButtonKind.Quiet);
                h.Close(Tag.Div);
            }
            if (d.Pair.Missing.Count > 0)
            {
                var words = new List<string>(d.Pair.Missing.Count);
                foreach (var what in d.Pair.Missing) words.Add(h.Plain("same.own_" + what));
                h.Open(Tag.Small); h.Class("tu-note"u8); h.T("same.missing", "what", string.Join(", ", words)); h.Close(Tag.Small);
            }
            h.Close(Tag.Li);
        }
        h.Close(Tag.Ul);
    }

    private static void Key(ref Html h, TidyDouble d, string answer, string label, string icon, ButtonKind kind) =>
        new Form(Address, new HiddenField("key", d.Pair.Key), new HiddenField("do", answer), new Button(label, kind) { IconName = icon, Size = ButtonSize.Small }) { Layout = "" }.Write(ref h);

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
