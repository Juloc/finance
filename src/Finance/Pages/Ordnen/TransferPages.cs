using System.Globalization;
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
/// Mögliche Umbuchungen (ARCHITECTURE 13.2, 16.11): the pairs of bookings the app thinks are the two legs of a transfer between the person's own accounts but is not sure of, sure ones first. "Verknüpfen" makes them one transfer;
/// "Keine Umbuchung" says they are not one, for good (the pair is never offered again, and the hint of the start page does not count it). Two trips.
/// </summary>
[Page("/bookings/transfers", FinanzenHost.Perm.Read)]
public sealed class BookingsTransfersPage(ReadTransferOffers read, LinkTransfer link, DismissTransferPair dismiss) : Page
{
    private TransferOffers _offers = new([], new Dictionary<Guid, string>());
    private bool _write;

    public override async ValueTask Load(PageContext c)
    {
        _write = c.Allows(FinanzenHost.Perm.Write);
        var r = await c.Run(read, default);
        if (!r.Ok) { c.Fail(r.Error!); return; }
        _offers = r.Value;
    }

    public override async ValueTask<PageResult> Post(PageContext c, FormData form)
    {
        var pair = new PairInput(Guid.TryParse(form.Get("first"), out var a) ? a : null, Guid.TryParse(form.Get("second"), out var b) ? b : null);
        if (form.Get("do") == "dismiss")
        {
            var done = await c.Run(dismiss, pair);
            return done.Ok ? PageResult.Redirect("/bookings/transfers", "offers.dismissed") : done.Error!.Code == "transfer.too_many_dismissed" ? PageResult.Redirect("/bookings/transfers", "err.transfer.too_many_dismissed") : PageResult.Fail(done.Error);
        }
        var linked = await c.Run(link, pair);
        // a refused link says why (not found, pending, mismatch...): the service's own error, not one fixed text
        return linked.Ok ? PageResult.Redirect("/bookings/transfers", "booking.linked") : PageResult.Fail(linked.Error!);
    }

    public override void Define(PageBody page)
    {
        page.Title("offers.title").Back("/bookings").Layout("narrow stack");
        if (_offers.Offers.Count == 0) { page.Add(new EmptyState(Ic.Check, "offers.none")); return; }
        foreach (var offer in _offers.Offers) page.Add(new Card(null, new OfferPair(offer, _offers.Accounts, _write)));
    }

    private sealed class OfferPair(TransferOffer offer, IReadOnlyDictionary<Guid, string> accounts, bool write) : IComponent
    {
        public void Write(ref Html h)
        {
            new OrderRows([Leg(offer.First), Leg(offer.Second)]).Write(ref h);
            h.Open(Tag.Div); h.Class("offer-foot"u8);
            h.Open(Tag.Span); h.Class("muted"u8); h.T("booking.sure." + offer.Confidence); h.Close(Tag.Span);
            if (write)
            {
                PostButton.Write(ref h, "/bookings/transfers", "booking.link", ButtonKind.Primary, null, false, [("do", "link"), ("first", offer.First.Id.ToString()), ("second", offer.Second.Id.ToString())]);
                PostButton.Write(ref h, "/bookings/transfers", "offers.dismiss", ButtonKind.Quiet, null, false, [("do", "dismiss"), ("first", offer.First.Id.ToString()), ("second", offer.Second.Id.ToString())]);
            }
            h.Close(Tag.Div);
        }

        private OrderRow Leg(TransferLeg leg) =>
            new("/bookings/" + leg.Id, leg.Counterparty.Length > 0 ? leg.Counterparty : "–", (leg.Day?.ToString("dd.MM.yyyy", CultureInfo.InvariantCulture) ?? "") + " · " + accounts.GetValueOrDefault(leg.AccountId, "?"), Sym.Arrows, 0, null, new MoneyAmount(leg.Amount, leg.Currency));
    }
}
