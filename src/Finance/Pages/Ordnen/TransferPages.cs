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
public sealed class BookingsTransfersPage(ReadTransferOffers read, LinkTransfer link, DismissTransferPair dismiss, UndoLinkTransfer unlink, OfferTransferPairAgain again, MarkTransfer mark, UnlinkTransfer apart, UndoTransferAnswer unanswer) : Page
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
        if (c.Query("undo") == "yes")
        {
            var open = await c.Run(unanswer, new ById(Id(c.Query("first")) ?? Guid.Empty));
            return open.Ok ? PageResult.Redirect(Address, "tidyup.undone") : open.Error!.Kind == ErrorKind.NotFound ? PageResult.Redirect(Address, "tidyup.undone_gone") : PageResult.Fail(open.Error);
        }
        if (c.Query("undo") is { Length: > 0 } undo)
        {
            var pairBack = new PairInput(Id(c.Query("first")), Id(c.Query("second")));
            var back = undo == "link" ? await c.Run(unlink, pairBack) : await c.Run(again, pairBack);
            return back.Ok ? PageResult.Redirect(Address, "tidyup.undone") : back.Error!.Kind == ErrorKind.NotFound ? PageResult.Redirect(Address, "tidyup.undone_gone") : PageResult.Fail(back.Error);
        }
        if (form.Get("do") == "no" && Id(form.Get("first")) is { } alone)
        {
            var said = await c.Run(mark, new TransferChange(alone, false, null) { ForAll = true });
            return said.Ok ? PageResult.Redirect(Address, "offers.answered") : PageResult.Fail(said.Error!);
        }
        if (form.Get("do") == "yes" && Id(form.Get("first")) is { } asked && Id(form.Get("to")) is { } account)
        {
            var yes = await c.Run(mark, new TransferChange(asked, true, account) { ForAll = true });
            return yes.Ok ? PageResult.Redirect(Address, "booking.linked", action: new HintAction($"{Address}?undo=yes&first={asked:D}", "common.undo", Post: true)) : PageResult.Fail(yes.Error!);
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
        var open = _offers.Offers.Count + _offers.Questions.Count;
        if (open == 0 && _offers.LinkedCount == 0) { page.Add(new Card(null, new EmptyState(Ic.Check, "offers.none.title", "offers.none"))); return; }
        page.Add(new Piece((ref Html h) => h.Use(TidyShell.Css)));
        // the questions first
        if (_offers.Offers.Count > 0) page.Add(new TidyList("transfer-offers", TidyShell.Waiting(_offers.Offers.Count, TidyPage.Said("offers.head", _offers.Offers.Count)), [.. _offers.Offers.Select(Item)], _write));
        if (_offers.Questions.Count > 0) page.Add(new TidyList("transfer-questions", TidyShell.Waiting(_offers.Questions.Count, TidyPage.Said("offers.alone", _offers.Questions.Count)), [.. _offers.Questions.Select(Question)], _write));
        if (_offers.LinkedCount == 0) return;
        page.Add(new Card(null, new Piece((ref Html h) => { h.Open(Tag.P); h.Open(Tag.B); h.T("offers.run", ("n", TidyShell.Number(_offers.LinkedCount)), ("m", TidyShell.Number(open))); h.Close(Tag.B); h.Close(Tag.P); }),
            new RowList([.. _offers.Months.Select(Month)])));
        page.Add(new Toolbar("offers.linked", Address) { Search = true, SearchValue = _q ?? "", SearchPlaceholderKey = "offers.search" });
        var more = _offers.Next is { } n ? Address + "?after=" + Uri.EscapeDataString(n) + (_q is null ? "" : "&q=" + Uri.EscapeDataString(_q)) : null;
        page.Add(new Card(null, new RowList([.. _offers.Linked.Select(Done)]), new Pager(more)));
        if (_write) page.Add(new LinkButton(Address + "/apart", "offers.apart_all", ButtonKind.Quiet) { IconName = Ic.Undo });
    }

    private static ListRow Month(TransferMonth month) => new(null, new Piece((ref Html h) => { h.T("analysis.month" + month.Month.Month); h.Text(" " + month.Month.Year); }), new Piece((ref Html h) =>
    {
        var (income, spending) = (PlanText.Num(month.Income), PlanText.Num(month.Spending));
        if (income == spending) h.T("offers.month_both", "amount", PlanText.Money(h, spending, month.Currency));
        else h.T("offers.month", ("income", PlanText.Money(h, income, month.Currency)), ("spending", PlanText.Money(h, spending, month.Currency)));
    }));

    private TidyItem Question(TransferQuestion question)
    {
        var b = question.Booking;
        var id = b.Id.ToString("D");
        var both = new Piece((ref Html h) => { h.Open(Tag.Div); h.Class("tu-two"u8); Leg(ref h, b); h.Close(Tag.Div); });
        return new TidyItem(new Avatar { Square = true, IconName = Sym.Arrows, Cat = 0 }, Account(b) + " · " + b.Counterparty, new Piece((ref Html h) => h.T("offers.ask")), both,
        [
            question.Account is { } known ? TidyShell.Key(Address, "offers.yes", Ic.Check, ButtonKind.Tonal, ("do", "yes"), ("first", id), ("to", known.ToString("D")))
                : new LinkButton($"/bookings/{id}/transfer?all=1", "offers.yes", ButtonKind.Tonal) { IconName = Ic.Check },
            TidyShell.Key(Address, "offers.no", Ic.X, ButtonKind.Quiet, ("do", "no"), ("first", id)),
        ]);
    }

    private ListRow Done(TransferOffer offer)
    {
        var (from, to) = (offer.First, offer.Second);
        return new ListRow(new Avatar { Square = true, IconName = Sym.Arrows, Cat = 0 }, new Text(Account(from) + " → " + Account(to)),
            new Piece((ref Html h) => h.Text(TidyShell.Line(PlanText.Money(h, Math.Abs(PlanText.Num(from.Amount)), from.Currency), from.Day is { } day ? PlanText.Day(day) : "", from.Counterparty))))
        { Extra = _write ? [TidyShell.Key(Address, "offers.apart", Ic.Undo, ButtonKind.Quiet, ("do", "apart"), ("first", from.Id.ToString("D")))] : [] };
    }

    private TidyItem Item(TransferOffer offer)
    {
        // where the money left stands first
        var (from, to) = PlanText.Num(offer.First.Amount) <= 0 ? (offer.First, offer.Second) : (offer.Second, offer.First);
        var both = new Piece((ref Html h) => { h.Open(Tag.Div); h.Class("tu-two"u8); Leg(ref h, from); Leg(ref h, to); h.Close(Tag.Div); });
        (string, string)[] Say(string what) => [("do", what), ("first", offer.First.Id.ToString("D")), ("second", offer.Second.Id.ToString("D"))];
        return new TidyItem(new Avatar { Square = true, IconName = Sym.Arrows, Cat = 5 }, Account(from) + " → " + Account(to),
            new Piece((ref Html h) => h.Text(TidyShell.Line(PlanText.Money(h, Math.Abs(PlanText.Num(from.Amount)), from.Currency), h.Plain("booking.sure." + offer.Confidence)))), both,
        [
            TidyShell.Key(Address, "offers.link", Ic.Check, ButtonKind.Tonal, Say("link")),
            TidyShell.Key(Address, "offers.dismiss", Ic.X, ButtonKind.Quiet, Say("dismiss")),
        ]);
    }

    private string Account(TransferLeg leg) => _offers.Accounts.GetValueOrDefault(leg.AccountId, "?");

    private static void Leg(ref Html h, TransferLeg leg)
    {
        h.Open(Tag.A); h.Class("tu-side"u8); h.Set(Attr.Href, "/bookings/" + leg.Id.ToString("D"));
        h.Open(Tag.B); h.Text(PlanText.Money(h, PlanText.Num(leg.Amount), leg.Currency)); h.Close(Tag.B);
        h.Open(Tag.Span); h.Text(TidyShell.Line(leg.Day is { } day ? PlanText.Day(day) : "", leg.Counterparty)); h.Close(Tag.Span);
        h.Close(Tag.A);
    }
}

/// <summary>"Alle zurücknehmen": asks once, with the number, and takes back exactly that many; when the number has changed in between, it asks again.</summary>
[Page(BookingsTransfersPage.Address + "/apart", FinanzenHost.Perm.Write)]
public sealed class BookingsTransfersApartPage(ReadTransferOffers read, TakeBackTransferRun back) : Page
{
    private int _count;

    public override async ValueTask Load(PageContext c)
    {
        var r = await c.Run(read, new TransferQuery());
        if (!r.Ok) { c.Fail(r.Error!); return; }
        _count = r.Value.LinkedCount;
    }

    public override async ValueTask<PageResult> Post(PageContext c, FormData form)
    {
        var done = await c.Run(back, new RunCount(long.TryParse(form.Get("n"), out var n) ? n : -1));
        return done.Ok ? PageResult.Redirect(BookingsTransfersPage.Address, "offers.taken_back")
            : done.Error!.Code == "transfer.run_changed" ? PageResult.Redirect(BookingsTransfersPage.Address + "/apart", null) : PageResult.Fail(done.Error);
    }

    public override void Define(PageBody page) =>
        page.Title("offers.apart_all").AddDialog(new Confirm("offers.apart_all", "offers.apart_ask", "n", _count.ToString(System.Globalization.CultureInfo.InvariantCulture), "offers.apart_all", BookingsTransfersPage.Address + "/apart", BookingsTransfersPage.Address)
        { IconName = Ic.Undo, Fields = [("n", _count.ToString(System.Globalization.CultureInfo.InvariantCulture))] });
}
