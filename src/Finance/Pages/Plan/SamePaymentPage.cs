using System.Globalization;
using Base.Core;
using Base.Ui;
using Finance.Hints;
using Finance.Services;

namespace Finance.Pages;

/// <summary>
/// "Ist das dieselbe Zahlung?" (PAGES.md): the two bookings and the two answers, a window over Start. An answer posts here and goes back to Start; its message carries "Zurück", which posts here again with <c>?undo=1</c>
/// (the pair is gone from the question then, so the way back reads nothing).
/// </summary>
[Page("/bookings/same/{first:guid}/{second:guid}", FinanzenHost.Perm.Read)]
public sealed class SamePaymentPage(ReadSamePayment read, AnswerSamePayment answer, UndoHint unanswer, UndoMerge unmerge) : Page
{
    private SamePaymentView _view = null!;
    private bool _write;

    private static string Key(PageContext c) => SamePayment.Key(c.RouteGuid("first") ?? Guid.Empty, c.RouteGuid("second") ?? Guid.Empty);

    private static string Here(PageContext c) => $"/bookings/same/{c.RouteGuid("first"):D}/{c.RouteGuid("second"):D}";

    public override async ValueTask Load(PageContext c)
    {
        _write = c.Allows(FinanzenHost.Perm.Write);
        var result = await c.Run(read, new HintDismiss(Key(c)));
        if (!result.Ok) { c.Fail(result.Error!); return; }
        _view = result.Value;
    }

    public override async ValueTask<PageResult> Post(PageContext c, FormData form)
    {
        if (c.QueryGuid("unmerge") is { } merged)
        {
            var apart = await c.Run(unmerge, new ById(merged));
            return apart.Ok ? PageResult.Redirect("/", "contracts.undone") : PageResult.Fail(apart.Error!);
        }
        if (c.Query("undo") is not null)
        {
            var back = await c.Run(unanswer, new HintDismiss(Key(c)));
            return back.Ok ? PageResult.Redirect("/", "contracts.undone") : PageResult.Fail(back.Error!);
        }
        var choice = form.Get("do");
        if (choice is not ("same" or "two")) return PageResult.Fail(Error.Invalid("invalid", "The request is not valid."));
        var done = await c.Run(answer, new SamePaymentAnswer(Key(c), choice == "same" ? HintStore.Done : HintStore.Ignored, form.Get("merge") == "1"));
        if (!done.Ok && done.Error!.Code == "merge.changed") return PageResult.Redirect("/", "merge.look_again");
        if (done.Ok && done.Value.Merge is { } made) return PageResult.Redirect("/", "merge.done", [("n", 1)], new HintAction(Here(c) + "?unmerge=" + made.ToString("D"), "contracts.back", Post: true));
        return done.Ok
            ? PageResult.Redirect("/", choice == "same" ? "same.hidden" : "same.two_noted", action: new HintAction(Here(c) + "?undo=1", "contracts.back", Post: true))
            : PageResult.Fail(done.Error!);
    }

    public override void Define(PageBody page)
    {
        var here = $"/bookings/same/{_view.Sides[0].Id:D}/{_view.Sides[1].Id:D}";
        var content = new List<IComponent> { new RowList(_view.Sides.Select(s => Row(s, _view.Merges))) { Variant = ListVariant.Tray } };
        if (_view.Merges) content.Add(MergeWords.Line("merge.one_of_them"));
        else if (_view.Missing.Count > 0)
            content.Add(new Piece((ref Html h) =>
            {
                var words = new List<string>(_view.Missing.Count);
                foreach (var what in _view.Missing) words.Add(h.Plain("same.own_" + what));
                h.Open(Tag.P); h.Class("muted"u8); h.T("same.missing", "what", string.Join(", ", words)); h.Close(Tag.P);
            }));
        var end = new List<IComponent>();
        if (_write)
        {
            content.Add(new Form(here, new HiddenField("do", "two")) { Id = "same-two" });
            content.Add(new Form(here, new HiddenField("do", "same"), new HiddenField("merge", _view.Merges ? "1" : "0")) { Id = "same-one" });
            end.Add(new Button("same.two", ButtonKind.Quiet) { IconName = Ic.X, FormId = "same-two" });
            end.Add(new Button("same.one", ButtonKind.Primary) { IconName = Ic.Check, FormId = "same-one" });
        }
        page.Title("same.title").AddDialog(new DialogCard("same.title", "/", [.. content], [], [.. end], 'm'));
    }

    private static IComponent Row(SamePaymentSide side, bool merges) => new ListRow(
        new Avatar() { IconName = side.Origin == "bank" ? "bank" : side.Origin == "file" ? "file" : Ic.Edit, Cat = 0, Square = true },
        new Piece((ref Html h) => h.Text(side.Counterparty.Length > 0 ? side.Counterparty : "–")),
        new Piece((ref Html h) =>
        {
            h.Text(h.Plain("booking.short_day").Replace("{day}", side.Day.Day.ToString(CultureInfo.InvariantCulture), StringComparison.Ordinal).Replace("{month}", StartFrame.Month(h, side.Day), StringComparison.Ordinal));
            h.Text(" · "); h.T("same.from_" + side.Origin);
            if (!side.Kept && !merges) { h.Text(" · "); h.T("same.not_counted"); }
        }),
        new Piece((ref Html h) => MoneyText.Write(ref h, PlanText.Num(side.Amount), side.Currency)));
}
