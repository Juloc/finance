using System.Globalization;
using Base.Ui;
using Finance.Depot;
using Finance.Services;
using Finance.Wealth;

namespace Finance.Pages;

/// <summary>Pieces as the person reads them: up to eight decimals, the decimal comma in German (the server has no culture data, so the comma is set by hand as the returns' is).</summary>
internal static class DepotText
{
    public static string Pieces(in Html h, decimal quantity) => Pieces(h.Texts.Language == "de", quantity);

    public static string Pieces(bool german, decimal quantity)
    {
        return PlanText.Number(german, quantity, "0.########");
    }
}

/// <summary>How a depot did over a window: the window as keys that change only this card, the two returns, and why one is missing.</summary>
internal sealed class DepotReturn(DepotCard card, DepotCards cards) : IComponent
{
    public const string Part = "depot-return", Field = "pw";

    public void Write(ref Html h)
    {
        var (german, p) = (h.Texts.Language == "de", card.Performance);
        string? Fraction(string? x) => x is null ? null : PlanText.Number(german, PlanText.Num(x) * 100m, "+0.0;-0.0;0.0") + " %";
        new RangeKeys(DepotPage.Address(card.Summary.AccountId), Field, "depot.window", [.. ReadDepotCards.Windows.Select(k => (k, "depot.window." + k))], cards.Window, [Part]).Write(ref h);
        h.Open(Tag.Div); h.Class("we-returns"u8);
        foreach (var (key, value) in new[] { ("depot.twr", Fraction(p?.Twr)), ("depot.mwr", Fraction(p?.Mwr)) })
        {
            h.Open(Tag.Div); h.Open(Tag.Span); h.T(key); h.Close(Tag.Span);
            h.Open(Tag.B); if (value is null) { h.Class("we-none"u8); h.T("depot.unavailable"); } else { h.Class(value[0] == '-' ? "we-down"u8 : "we-up"u8); h.Text(value.Replace('-', '−')); } h.Close(Tag.B); h.Close(Tag.Div);
        }
        h.Close(Tag.Div);
        if (p is { Reason: { } reason } && (p.Twr is null || p.Mwr is null))
            new Muted(new Piece((ref Html w) => { if (p.Missing is { Count: > 0 } gaps) w.T("depot.reason." + reason, "what", Pieces(w, gaps)); else if (!w.TryT("depot.reason." + reason)) w.T("depot.reason.other"); })).Write(ref h);
    }

    /// <summary>The missing payments as words, for this card and the comparison with an index.</summary>
    internal static string Pieces(in Html h, IReadOnlyList<MissingPieces> gaps)
    {
        var parts = new List<string>();
        foreach (var g in gaps)
            parts.Add(h.Plain(g.Pieces > 0 ? "depot.missing_buy" : "depot.missing_sale").Replace("{n}", DepotText.Pieces(h, Math.Abs(g.Pieces)), StringComparison.Ordinal).Replace("{name}", g.Name, StringComparison.Ordinal));
        return string.Join(", ", parts);
    }
}

/// <summary>The positions of a depot, the largest first: each a row with its pieces and price, its share of the depot as a bar, and the value over the gain; it folds open to what else is known. A holding with no price says so, one the ledger does not explain says how many pieces.</summary>
internal sealed class Positions(IReadOnlyList<PositionView> items) : IComponent
{
    public void Write(ref Html h)
    {
        if (items.Count == 0) { new Muted("depot.no_positions").Write(ref h); return; }
        // the shares are of one currency; with more than one there is no scale to draw them on
        var sum = items.Where(p => p.Value is not null).Select(p => p.ValueCurrency).Distinct().Count() == 1 ? items.Sum(p => p.Value is { } v ? PlanText.Num(v) : 0) : 0;
        PartRow.Tray(ref h, items.OrderByDescending(p => p.Value is { } v ? PlanText.Num(v) : 0).Select(p => Row(p, sum)));
    }

    private static PartRow Row(PositionView p, decimal sum)
    {
        var (name, currency) = (SecurityName.Readable(p.Name), p.ValueCurrency ?? "EUR");
        return new(new Avatar(name) { Cat = BankLook.Tone(name), Square = true }, new Text(name), new Piece((ref Html h) =>
        {
            if (p.Quantity is { } q) { h.T("depot.pieces", "n", DepotText.Pieces(h, PlanText.Num(q))); h.Text(" · "); }
            if (p.Price is not { } price) h.T("depot.no_price");
            else { h.T("depot.at", "price", PlanText.Money(h, PlanText.Num(price.Price), price.Currency)); if (price.Stale) h.Text(" · " + WealthText.PriceOf(h.Texts, price.Day)); }
        }), new Piece((ref Html h) =>
        {
            if (p.Value is { } v) h.Text(PlanText.Money(h, PlanText.Num(v), currency)); else h.Text("–");
            if (p.Gain is not { } g) return;
            var gain = PlanText.Num(g);
            h.Open(Tag.Span); h.Class("we-gain"u8); h.Class(gain < 0 ? "we-down"u8 : "we-up"u8); h.Text((gain > 0 ? "+" : "") + PlanText.Money(h, gain, currency)); h.Close(Tag.Span);
        }))
        {
            Bar = sum > 0 && p.Value is { } worth ? (0, (double)(PlanText.Num(worth) * 100 / sum), 7) : null,
            Body = new Piece((ref Html h) =>
            {
                h.Open(Tag.Div); h.Class("we-facts"u8);
                new ResultFacts(
                [
                    ("depot.isin", p.Isin is { } isin ? new Text(isin) : null),
                    ("depot.price_day", p.Price is { } price ? new Text(PlanText.Day(price.Day)) : null),
                    ("depot.col.cost", p.CostPrice is { } cost ? new Piece((ref Html w) => w.Text(PlanText.Money(w, PlanText.Num(cost), currency))) : null),
                    ("depot.price_error", p.PriceError is { } e ? new Piece((ref Html w) => { if (!w.TryT("err." + e)) w.T("depot.no_price"); }) : null),
                    ("depot.not_explained", PlanText.Num(p.Unexplained) != 0 ? new Piece((ref Html w) => w.T("depot.unexplained", "n", DepotText.Pieces(w, PlanText.Num(p.Unexplained)))) : null),
                ]).Write(ref h);
                h.Close(Tag.Div);
            }),
        };
    }
}

/// <summary>What the bank's newest report named and no security could be made of: name, pieces and the bank's value, with the words that the depot's value lacks them.</summary>
internal sealed class UnassignedHoldings(IReadOnlyList<UnassignedView> items) : IComponent
{
    public void Write(ref Html h)
    {
        PartRow.Tray(ref h, items.Select(u => new PartRow(PartRow.Tile(Ic.Info, 9), u.Name.Length > 0 ? new Text(SecurityName.Readable(u.Name)) : new T("depot.unnamed"),
            new Piece((ref Html w) => { if (u.Quantity is { } q) w.T("depot.pieces", "n", DepotText.Pieces(w, PlanText.Num(q))); else w.T("depot.unassigned_no_quantity"); }),
            new Piece((ref Html w) => { if (u.Value is { } v) w.Text(PlanText.Money(w, PlanText.Num(v), u.ValueCurrency ?? "EUR")); else w.Text("–"); }))));
        new Muted("depot.unassigned_hint").Write(ref h);
    }
}

/// <summary>The purchases the account bookings suggest: each with the booking's day and text, and its two answers; "take all sure ones" under them when some are confident.</summary>
internal sealed class ProposalsCard(Guid account, IReadOnlyList<ProposalView> items, bool write) : IComponent
{
    public void Write(ref Html h)
    {
        var here = DepotPage.Address(account);
        PartRow.Tray(ref h, items.Select(p => new PartRow(PartRow.Tile(Ic.Plus, 2), new Text(SecurityName.Readable(p.SecurityName)), new Piece((ref Html w) =>
        {
            w.Text(PlanText.Day(p.Day) + " · " + p.Text + " · ");
            if (p.Quantity is { } q) w.T("depot.pieces", "n", DepotText.Pieces(w, PlanText.Num(q))); else w.T("depot.quantity_needed");
        }), new Piece((ref Html w) => w.Text(PlanText.Money(w, PlanText.Num(p.Gross), p.Currency))))
        {
            Open = true,
            Body = write ? new Piece((ref Html w) => { w.Open(Tag.Div); w.Class("we-answers"u8); foreach (var b in Buttons(p, here)) b.Write(ref w); w.Close(Tag.Div); }) : null,
        }));
        if (write && items.Count(p => p.Confident && p.Quantity is not null) > 1)
            new KeyRow(new PostButton(here, "depot.accept_confident") { Fields = [("do", "accept_all")], Kind = ButtonKind.Tonal, IconName = Ic.Check, Mini = false }).Write(ref h);
    }

    private static IComponent[] Buttons(ProposalView p, string here) =>
    [
        p.Quantity is null
            ? new LinkButton($"{here}/proposals/{p.BookingId:D}", "depot.accept", ButtonKind.Tonal) { IconName = Ic.Check, Dialog = true }
            : new PostButton(here, "depot.accept") { Fields = [("do", "accept"), ("booking", p.BookingId.ToString("D"))], Kind = ButtonKind.Tonal, IconName = Ic.Check, Mini = false },
        new PostButton(here, "depot.dismiss") { Fields = [("do", "dismiss"), ("booking", p.BookingId.ToString("D"))], IconName = Ic.X, Mini = false },
    ];
}

/// <summary>The newest trades, each a row that opens it.</summary>
internal sealed class Trades(Guid account, IReadOnlyList<TradeDto> items, int shown, IReadOnlyDictionary<Guid, string> names, bool write) : IComponent
{
    private static (string Icon, int Cat) Look(string type) => type switch { "buy" or "transfer_in" or "deposit" => (Ic.Plus, 2), "dividend" or "interest" => (Sym.Coins, 6), _ => (Ic.Minus, 1) };

    public void Write(ref Html h)
    {
        if (items.Count == 0) { new Muted("depot.no_trades").Write(ref h); return; }
        var here = DepotPage.Address(account);
        PartRow.Tray(ref h, items.Take(shown).Select(t => new PartRow(PartRow.Tile(Look(t.Type).Icon, Look(t.Type).Cat), new Piece((ref Html w) =>
        {
            w.T("trade.type." + t.Type);
            if (t.SecurityId is { } s && names.TryGetValue(s, out var name)) w.Text(" · " + SecurityName.Readable(name));
        }), new Piece((ref Html w) =>
        {
            w.Text(PlanText.Day(t.Day));
            if (t.Quantity is { } q) { w.Text(" · "); w.T("depot.pieces", "n", DepotText.Pieces(w, PlanText.Num(q))); }
            if (t.Price is { } p) { w.Text(" · "); w.T("depot.at", "price", PlanText.Money(w, PlanText.Num(p), t.Currency)); }
            if (t.BookingId is not null) { w.Text(" · "); w.T("depot.from_booking"); }
        }), new Piece((ref Html w) => { if (t.Amount is { } a) w.Text(PlanText.Money(w, PlanText.Num(a), t.Currency)); })) { Href = write ? $"{here}/trades/{t.Id:D}" : null }));
        if (items.Count > shown) new KeyRow(new LinkButton(here + "?rows=" + (shown + DepotPage.RowsStep).ToString(CultureInfo.InvariantCulture), "depot.more_trades", ButtonKind.Neutral) { IconName = Ic.List }).Write(ref h);
    }
}
