using Base.Core;
using Base.Service;
using Base.Ui;
using Finance.Services;
using Finance.Transfers;

namespace Finance.Pages;

/// <summary>"Kategorie prüfen": the bookings whose category the person has not confirmed, as Buchungen shows them (the filter in the address), without the future above them.</summary>
[Page("/bookings/review", FinanzenHost.Perm.Read)]
public sealed class BookingsReviewPage : Page
{
    public override ValueTask Load(PageContext c)
    {
        c.Redirect("/bookings?unconfirmed=1");
        return ValueTask.CompletedTask;
    }

    public override void Define(PageBody page) { }
}

/// <summary>
/// Mögliche Umbuchungen (ARCHITECTURE 13.2, 16.11): the pairs of bookings the app thinks are the two legs of a transfer between the person's own accounts but is not sure of, sure ones first, as the rows of Aufräumen › Duplikate.
/// "Umbuchung" makes them one transfer; "Keine Umbuchung" says they are not one, for good (the pair is never offered again, and the hint of the start page does not count it). The message takes either back. Two trips.
/// </summary>
[Page(Address, FinanzenHost.Perm.Read)]
public sealed class BookingsTransfersPage(ReadTransferOffers read, LinkTransfer link, DismissTransferPair dismiss, UndoLinkTransfer unlink, OfferTransferPairAgain again, UnlinkTransfer apart, AnswerTransferQuestion answer, UndoTransferAnswer unanswer) : Page
{
    public const string Address = "/bookings/transfers";

    private TransferOffers _offers = new([], new Dictionary<Guid, string>());
    private bool _write;
    private string? _q;

    public override async ValueTask Load(PageContext c)
    {
        _write = c.Allows(FinanzenHost.Perm.Write);
        _q = c.Query("q") is { Length: > 0 } q ? q : null;
        var r = await c.Run(read, new TransferQuery(_q, c.Query("after")));
        if (!r.Ok) { c.Fail(r.Error!); return; }
        _offers = r.Value;
    }

    public override async ValueTask<PageResult> Post(PageContext c, FormData form)
    {
        static Guid? Id(string? s) => Guid.TryParse(s, out var id) ? id : null;
        if (c.Query("undo") == "answer")
        {
            var open = await c.Run(unanswer, new Answered(Id(c.Query("of")) ?? Guid.Empty));
            return open.Ok ? PageResult.Redirect(Address, "tidyup.undone") : open.Error!.Kind == ErrorKind.NotFound ? PageResult.Redirect(Address, "tidyup.undone_gone") : PageResult.Fail(open.Error);
        }
        if (c.Query("undo") is { Length: > 0 } undo)
        {
            var pairBack = new PairInput(Id(c.Query("first")), Id(c.Query("second")));
            var back = undo == "link" ? await c.Run(unlink, pairBack) : await c.Run(again, pairBack);
            return back.Ok ? PageResult.Redirect(Address, "tidyup.undone") : back.Error!.Kind == ErrorKind.NotFound ? PageResult.Redirect(Address, "tidyup.undone_gone") : PageResult.Fail(back.Error);
        }
        if (form.Get("do") == "answer" && Id(form.Get("first")) is { } asked)
        {
            var said = await c.Run(answer, new GroupAnswer(asked, form.Get("yes") == "1", long.TryParse(form.Get("n"), out var n) ? n : -1, form.Get("card"), Id(form.Get("to")), Id(form.Get("only"))));
            return said.Ok ? PageResult.Redirect(Address, "offers.answered", action: new HintAction($"{Address}?undo=answer&of={said.Value.Answer:D}", "common.undo", Post: true))
                : said.Error!.Code == "transfer.question_changed" ? PageResult.Redirect(Address, "err.transfer.question_changed") : PageResult.Fail(said.Error);
        }
        if (form.Get("do") == "apart" && Id(form.Get("first")) is { } one)
        {
            var back = await c.Run(apart, new ById(one));
            return back.Ok ? PageResult.Redirect(Address, "offers.taken_back") : PageResult.Fail(back.Error!);
        }
        var pair = new PairInput(Id(form.Get("first")), Id(form.Get("second")));
        HintAction Undo(string what) => new($"{Address}?undo={what}&first={pair.FirstId:D}&second={pair.SecondId:D}", "common.undo", Post: true);
        if (form.Get("do") == "dismiss")
        {
            var done = await c.Run(dismiss, pair);
            return done.Ok ? PageResult.Redirect(Address, "offers.dismissed", action: Undo("dismiss")) : done.Error!.Code == "transfer.too_many_dismissed" ? PageResult.Redirect(Address, "err.transfer.too_many_dismissed") : PageResult.Fail(done.Error);
        }
        var linked = await c.Run(link, pair);
        // a refused link says why (not found, pending, mismatch...): the service's own error, not one fixed text
        return linked.Ok ? PageResult.Redirect(Address, "booking.linked", action: Undo("link")) : PageResult.Fail(linked.Error!);
    }

    public override void Define(PageBody page)
    {
        page.Title("offers.title").Back("/bookings").Layout("stack");
        var open = _offers.Groups.Count;
        if (open == 0 && _offers.LinkedCount == 0) { page.Add(new Card(null, new EmptyState(Ic.Check, "offers.none.title", "offers.none"))); return; }
        page.Add(new Piece((ref Html h) => h.Use(TidyShell.Css)));
        // the questions first, equal ones as one card
        if (open > 0) page.Add(new Piece((ref Html h) => { h.Open(Tag.H2); h.T(open == 1 ? "offers.questions_one" : "offers.questions", "n", TidyShell.Number(open)); h.Close(Tag.H2); h.Open(Tag.P); h.Class("muted"u8); h.T("offers.questions_about"); h.Close(Tag.P); }));
        foreach (var group in _offers.Groups) page.Add(Question(group));
        if (_offers.LinkedCount == 0) return;
        page.Add(new Card(null, new Piece((ref Html h) => { h.Open(Tag.P); h.Open(Tag.B); h.T("offers.run", ("n", TidyShell.Number(_offers.LinkedCount)), ("m", TidyShell.Number(open))); h.Close(Tag.B); h.Close(Tag.P); if (_offers.Since is { } d) { h.Open(Tag.P); h.Class("muted"u8); h.T("offers.since", "day", PlanText.Day(d)); h.Close(Tag.P); } }),
            new RowList([.. _offers.Months.Select(Month)])));
        page.SearchInPage();
        page.Add(new Toolbar("offers.linked", Address) { Search = true, SearchValue = _q ?? "", SearchPlaceholderKey = "offers.search" });
        var more = _offers.Next is { } n ? Address + "?after=" + Uri.EscapeDataString(n) + (_q is null ? "" : "&q=" + Uri.EscapeDataString(_q)) : null;
        page.Add(new Card(null, new RowList([.. _offers.Linked.Select(Done)]), new Pager(more)));
        // behind the "⋯", so a long list needs no scrolling to its end
        if (_write) page.Add(new ActionBar(null, null, [new LinkButton(Address + "/apart", "offers.apart_all", ButtonKind.Quiet) { IconName = Ic.Undo, InMenu = true }]));
    }

    private static ListRow Month(TransferMonth month) => new(null, new Piece((ref Html h) => { h.T("analysis.month" + month.Month.Month); h.Text(" " + month.Month.Year); }), new Piece((ref Html h) =>
    {
        var (income, spending) = (PlanText.Num(month.Income), PlanText.Num(month.Spending));
        if (income == spending) h.T("offers.month_both", "amount", PlanText.Money(h, spending, month.Currency));
        else h.T("offers.month", ("income", PlanText.Money(h, income, month.Currency)), ("spending", PlanText.Money(h, spending, month.Currency)));
    }));

    // one question: what it is, how many and how much since when, the two answers, and each booking on its own folded away
    private Card Question(TransferGroup group)
    {
        var items = group.Items;
        var (first, second) = (items[0].First, items[0].Second);
        var n = items.Count.ToString(System.Globalization.CultureInfo.InvariantCulture);
        var id = first.Id.ToString("D");
        var title = second is { } to ? Account(first) + " → " + Account(to) : Account(first) + " · " + first.Counterparty;
        var sum = items.Sum(i => Math.Abs(PlanText.Num(i.First.Amount)));
        var since = items.Min(i => i.First.Day);
        var line = new Piece((ref Html h) =>
        {
            if (items.Count == 1) { h.Text(TidyShell.Line(PlanText.Money(h, sum, first.Currency), first.Day is { } d ? PlanText.Day(d) : "", second is null ? "" : first.Counterparty)); return; }
            h.T(second is null ? "offers.sum_bookings" : "offers.sum_pairs", ("n", n), ("sum", PlanText.Money(h, sum, first.Currency)),
                ("since", since is { } s ? h.Plain("analysis.month" + s.Month) + " " + s.Year.ToString(System.Globalization.CultureInfo.InvariantCulture) : ""));
        });
        List<IComponent> body = [new RowList([new ListRow(new Avatar { Square = true, IconName = Sym.Arrows, Cat = second is null ? 0 : 5 }, new Text(title), line)])];
        if (second is not null && items.Count == 1) { if (_write) body.Add(new FormActions(PairKeys(items[0]))); }
        else if (_write)
        {
            var yes = items.Count == 1 ? "offers.yes" : "offers.yes_all";
            (string, string)[] Say(string answerTo) => [("do", "answer"), ("first", id), ("n", n), ("card", group.Card), ("yes", answerTo)];
            var say = second is null && group.Account is null
                ? new LinkButton($"/bookings/{id}/transfer?all=1", yes, ButtonKind.Tonal) { IconName = Ic.Check, Words = [("n", n)] }
                : Key([.. Say("1"), .. group.Account is { } account ? new[] { ("to", account.ToString("D")) } : []], yes, Ic.Check, ButtonKind.Tonal, n);
            body.Add(new FormActions(say, Key(Say("0"), items.Count == 1 ? "offers.no" : "offers.no_all", Ic.X, ButtonKind.Quiet, n)));
        }
        if (items.Count > 1)
            body.Add(new FoldCard("offers.show", new RowList([.. items.Select(item =>
            {
                var b = item.First;
                var other = item.Second;
                return new ListRow(null, new Piece((ref Html h) => h.Text(TidyShell.Line(b.Day is { } d ? PlanText.Day(d) : "", PlanText.Money(h, PlanText.Num(b.Amount), b.Currency)))),
                    new Text(other is null ? b.Counterparty : TidyShell.Line(b.Counterparty, other.Counterparty, other.Day is { } o ? PlanText.Day(o) : "")))
                {
                    Extra = !_write ? [] : other is not null ? [new FormActions(PairKeys(item))]
                        :
                        [new FormActions(
                            TidyShell.Key(Address, "offers.yes", Ic.Check, ButtonKind.Tonal, [("do", "answer"), ("first", id), ("only", b.Id.ToString("D")), ("yes", "1"), .. group.Account is { } account ? new[] { ("to", account.ToString("D")) } : []]),
                            TidyShell.Key(Address, "offers.no", Ic.X, ButtonKind.Quiet, ("do", "answer"), ("first", id), ("only", b.Id.ToString("D")), ("yes", "0")))],
                };
            })])) { Quiet = true });
        return new Card(null, [.. body]);
    }

    private static IComponent Key((string Name, string Value)[] fields, string label, string icon, ButtonKind kind, string n) =>
        new Form(Address, [.. fields.Select(f => new HiddenField(f.Name, f.Value)), new Button(label, kind) { IconName = icon, Words = [("n", n)] }]) { Layout = "" };

    private IComponent[] PairKeys(TransferItem item)
    {
        (string, string)[] Say(string what) => [("do", what), ("first", item.First.Id.ToString("D")), ("second", item.Second!.Id.ToString("D"))];
        return _write ? [TidyShell.Key(Address, "offers.link", Ic.Check, ButtonKind.Tonal, Say("link")), TidyShell.Key(Address, "offers.dismiss", Ic.X, ButtonKind.Quiet, Say("dismiss"))] : [];
    }

    private ListRow Done(TransferOffer offer)
    {
        var (from, to) = (offer.First, offer.Second);
        return new ListRow(new Avatar { Square = true, IconName = Sym.Arrows, Cat = 0 }, new Text(Account(from) + " → " + Account(to)),
            new Piece((ref Html h) => h.Text(TidyShell.Line(PlanText.Money(h, Math.Abs(PlanText.Num(from.Amount)), from.Currency), from.Day is { } day ? PlanText.Day(day) : "", from.Counterparty))))
        { Extra = _write ? [TidyShell.Key(Address, "offers.apart", Ic.Undo, ButtonKind.Quiet, ("do", "apart"), ("first", from.Id.ToString("D")))] : [] };
    }

    private string Account(TransferLeg leg) => _offers.Accounts.GetValueOrDefault(leg.AccountId, "?");
}

/// <summary>"Alle zurücknehmen": asks once, with the number, and takes back exactly that many; when the number has changed in between, it asks again.</summary>
[Page(BookingsTransfersPage.Address + "/apart", FinanzenHost.Perm.Write)]
public sealed class BookingsTransfersApartPage(ReadTransferOffers read, TakeBackTransferRun back) : Page
{
    private int _count;
    private DateOnly? _since;

    public override async ValueTask Load(PageContext c)
    {
        var r = await c.Run(read, new TransferQuery());
        if (!r.Ok) { c.Fail(r.Error!); return; }
        _count = r.Value.LinkedCount;
        _since = r.Value.Since;
    }

    public override async ValueTask<PageResult> Post(PageContext c, FormData form)
    {
        var done = await c.Run(back, new RunCount(long.TryParse(form.Get("n"), out var n) ? n : -1));
        return done.Ok ? PageResult.Redirect(BookingsTransfersPage.Address, "offers.taken_back")
            : done.Error!.Code == "transfer.run_changed" ? PageResult.Redirect(BookingsTransfersPage.Address + "/apart", null) : PageResult.Fail(done.Error);
    }

    public override void Define(PageBody page) =>
        page.Title("offers.apart_all").AddDialog(new Confirm("offers.apart_all", "offers.apart_ask", "n", _count.ToString(System.Globalization.CultureInfo.InvariantCulture), "offers.apart_all", BookingsTransfersPage.Address + "/apart", BookingsTransfersPage.Address)
        { QuestionValues = [("n", _count.ToString(System.Globalization.CultureInfo.InvariantCulture)), ("day", _since is { } d ? PlanText.Day(d) : "")], IconName = Ic.Undo, Fields = [("n", _count.ToString(System.Globalization.CultureInfo.InvariantCulture))] });
}
