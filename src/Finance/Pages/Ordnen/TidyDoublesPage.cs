using System.Globalization;
using Base.Core;
using Base.Service;
using Base.Ui;
using Finance.Hints;
using Finance.Services;

namespace Finance.Pages;

/// <summary>
/// Aufräumen › Duplikate (PAGES.md): every pair of bookings that may be one payment, with both answers beside it. The same question stands on Start one at a time (<see cref="SamePaymentPart"/>). The message takes an answer back, and it
/// stands in the history (<see cref="HistoryPage"/>).
/// </summary>
[Page(Address, FinanzenHost.Perm.Read)]
public sealed class TidyDoublesPage(ReadTidyDoubles read, AnswerSamePayment answer, UndoHint unanswer, SayTwoAccounts two, UndoMerge unmerge, Finance.Banks.BankPictures pictures) : Page
{
    public const string Address = "/tidy/double";

    private TidyDoubles _found = new([], [], []);
    private bool _write;

    public override async ValueTask Load(PageContext c)
    {
        _write = c.Allows(FinanzenHost.Perm.Write);
        var r = await c.Run(read, new None());
        if (!r.Ok) { c.Fail(r.Error!); return; }
        _found = r.Value;
    }

    public override async ValueTask<PageResult> Post(PageContext c, FormData form)
    {
        if (c.QueryGuid("unmerge") is { } merged)
        {
            var home = HistoryPage.Back(c, Address);
            var back = await c.Run(unmerge, new ById(merged));
            return back.Ok ? PageResult.Redirect(home, "tidyup.undone") : back.Error!.Kind == ErrorKind.NotFound ? PageResult.Redirect(home, "tidyup.undone_gone") : PageResult.Fail(back.Error);
        }
        if (form.Get("do") == "accounts" && Guid.TryParse(form.Get("file"), out var file) && Guid.TryParse(form.Get("bank"), out var bank))
        {
            var said = await c.Run(two, new AccountsAsk(file, bank));
            return !said.Ok ? PageResult.Fail(said.Error!)
                : PageResult.Redirect(Address, "merge.two_noted", action: new HintAction(Address + "?again=" + Uri.EscapeDataString(Finance.Merges.Doubles.TwoKey(file, bank)), "common.undo", Post: true));
        }
        // only the question of this page: the same service answers the other hints too
        if (c.Query("again") is { Length: > 0 } again)
        {
            var home = HistoryPage.Back(c, Address);
            if (!SamePayment.TryKey(again, out _, out _) && !again.StartsWith(Finance.Merges.Doubles.TwoPrefix, StringComparison.Ordinal)) return PageResult.Redirect(home, "tidyup.undone_gone");
            var back = await c.Run(unanswer, new HintDismiss(again));
            return back.Ok ? PageResult.Redirect(home, "tidyup.undone") : back.Error!.Kind == ErrorKind.NotFound ? PageResult.Redirect(home, "tidyup.undone_gone") : PageResult.Fail(back.Error);
        }
        var key = form.Get("key");
        if (!SamePayment.TryKey(key, out _, out _)) return PageResult.Redirect(Address, "tidyup.doubles_gone");
        var same = form.Get("do") == "same";
        var done = await c.Run(answer, new SamePaymentAnswer(key, same ? HintStore.Done : HintStore.Ignored, form.Get("merge") == "1"));
        if (!done.Ok) return done.Error!.Kind == ErrorKind.NotFound ? PageResult.Redirect(Address, "tidyup.doubles_gone") : done.Error.Code == "merge.changed" ? PageResult.Redirect(Address, "merge.look_again") : PageResult.Fail(done.Error);
        if (done.Value.Merge is { } made) return PageResult.Redirect(Address, "merge.done", [("n", 1)], MergeWords.Undo(made));
        return PageResult.Redirect(Address, same ? "same.hidden" : "same.two_noted", action: new HintAction(Address + "?again=" + Uri.EscapeDataString(key), "common.undo", Post: true));
    }

    public override void Define(PageBody page)
    {
        page.Title("tidyup.title").Layout("stack");
        page.Add(TidyShell.Head(Address));
        var (pairs, accounts, clear) = (_found.Single, _found.Accounts, _found.Clear);
        // what a window over the page changes is one part: after a merge it is put in place anew, the page is not loaded again and never stands empty (decision 1053 of base)
        var parts = new List<IComponent>();
        foreach (var a in accounts) parts.Add(Accounts(a, _write, pictures));
        foreach (var card in clear) parts.Add(Clear(card, _write, pictures));
        var items = pairs.Select(d => Item(d, pictures)).ToList();
        if (items.Count == 0 && accounts.Count + clear.Count == 0) parts.Add(new Card(null, new EmptyState(Ic.Check, "tidyup.none.doubles_title", "tidyup.none.doubles")));
        else if (items.Count > 0) parts.Add(new TidyList("tidy-doubles", TidyShell.Waiting(pairs.Count, TidyPage.Said("tidyup.head_doubles", pairs.Count)), items, _write));
        page.Add(new SwapPart("doubles", new El(Tag.Div, [.. parts]).Class("stack")) { AfterDialog = true });
        if (_write) page.Add(TidyShell.Bar(null, null));
    }

    /// <summary>"Girokonto: 37 Zahlungen stehen doppelt, 1.240,50 € zu viel Ausgaben" and the way to the list.</summary>
    private static IComponent Clear(ClearDouble card, bool write, Finance.Banks.BankPictures pictures) => new Piece((ref Html h) =>
    {
        h.Use(TidyShell.Css); h.Use(TidyShell.Js);
        h.Open(Tag.Section); h.Class("tu-part"u8);
        h.Open(Tag.H3);
        if (card.Face is { } face) { new AccountMark(face, pictures) { Inline = true }.Write(ref h); h.Text(" "); }
        h.Text(card.Name + ": "); h.Plural("merge.stand_twice", card.Count);
        h.Close(Tag.H3);
        if (card.TooMuch.Count > 0) { h.Open(Tag.P); h.T("merge.too_much", "sum", MergeWords.Sums(h, card.TooMuch)); h.Close(Tag.P); }
        if (write)
        {
            h.Open(Tag.Div); h.Class("tu-keys"u8);
            new LinkButton(MergeWords.PairsAddress + card.Account.ToString("D"), "merge.show", ButtonKind.Primary) { IconName = Ic.List, Dialog = true }.Write(ref h);
            h.Close(Tag.Div);
        }
        h.Close(Tag.Section);
    });

    private static IComponent Accounts(DoubleAccountsView v, bool write, Finance.Banks.BankPictures pictures) => new Piece((ref Html h) =>
    {
        h.Use(TidyShell.Css);
        h.Open(Tag.Section); h.Class("tu-part"u8);
        h.Open(Tag.H3); h.T("merge.account_title", ("file", v.FileName), ("bank", v.BankName)); h.Close(Tag.H3);
        DoubleAccountsPage.Numbers(v, pictures).Write(ref h);
        if (write)
        {
            h.Open(Tag.Div); h.Class("tu-keys"u8);
            new LinkButton(MergeWords.AccountsAddress + v.File.ToString("D") + "/" + v.Bank.ToString("D"), "merge.do", ButtonKind.Primary) { IconName = Ic.Check, Dialog = true }.Write(ref h);
            TidyShell.Key(Address, "merge.two", Ic.X, ButtonKind.Quiet, ("do", "accounts"), ("file", v.File.ToString("D")), ("bank", v.Bank.ToString("D"))).Write(ref h);
            h.Close(Tag.Div);
        }
        h.Close(Tag.Section);
    });

    private static string Name(TidyDouble d) => d.Pair.Sides.OrderByDescending(s => s.Kept).Select(s => s.Counterparty).FirstOrDefault(n => n.Length > 0) ?? "–";

    private static TidyItem Item(TidyDouble d, Finance.Banks.BankPictures pictures)
    {
        var merges = d.Pair.Merges;
        var both = new Piece((ref Html h) =>
        {
            h.Open(Tag.Div); h.Class("tu-two"u8);
            for (var i = 0; i < d.Pair.Sides.Count; i++) Side(ref h, d.Pair.Sides[i], d.Purposes[i], merges);
            if (merges) { h.Open(Tag.Small); h.Class("tu-note"u8); h.T("merge.one_of_them"); h.Close(Tag.Small); }
            else if (d.Pair.Missing.Count > 0)
            {
                var words = new List<string>(d.Pair.Missing.Count);
                foreach (var what in d.Pair.Missing) words.Add(h.Plain("same.own_" + what));
                h.Open(Tag.Small); h.Class("tu-note"u8); h.T("same.missing", "what", string.Join(", ", words)); h.Close(Tag.Small);
            }
            h.Close(Tag.Div);
        });
        return new TidyItem(new Avatar(Name(d)) { Square = true }, Name(d), new Piece((ref Html h) => { h.Text(PlanText.Money(h, PlanText.Num(d.Pair.Sides[0].Amount), d.Pair.Sides[0].Currency)); h.Text(" · "); AccountMark.Line(ref h, d.Face, d.Account, pictures); }), both,
        [
            TidyShell.Key(Address, "same.one", Ic.Check, ButtonKind.Tonal, ("key", d.Pair.Key), ("do", "same"), ("merge", merges ? "1" : "0")),
            TidyShell.Key(Address, "same.two", Ic.X, ButtonKind.Quiet, ("key", d.Pair.Key), ("do", "two")),
        ]);
    }

    /// <summary>One of the two: its day, where it comes from, what for, and whether it counts on when they are the same. Opens the booking.</summary>
    private static void Side(ref Html h, SamePaymentSide side, string purpose, bool merges)
    {
        h.Open(Tag.A); h.Class("tu-side"u8); if (!side.Kept && !merges) h.Class("off"u8); h.Set(Attr.Href, "/bookings/" + side.Id.ToString("D"));
        h.Open(Tag.B); h.Text(AnalysisWords.Day(h, side.Day) + " " + side.Day.Year.ToString(CultureInfo.InvariantCulture)); h.Close(Tag.B);
        h.Open(Tag.Span); h.T("same.from_" + side.Origin); if (purpose.Length > 0) { h.Text(" · "); h.Text(purpose); } h.Close(Tag.Span);
        if (!merges) { h.Open(Tag.Small); h.T(side.Kept ? "tidyup.double_stays" : "same.not_counted"); h.Close(Tag.Small); }
        h.Close(Tag.A);
    }
}
