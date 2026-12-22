using System.Globalization;
using Base.Ui;
using Finance.Depot;
using Finance.Services;
using Finance.Wealth;

namespace Finance.Pages;

/// <summary>"Depots" on Vermögen (the approved draft, MOVE-1.0 M6b): one card per depot account that folds open. The head has the mark, the name, the bank and the day of the bank's report, and the value; inside are the performance over a window, the positions, the purchases the bookings suggest and the trades.</summary>
/// <summary>Pieces as the person reads them: up to eight decimals, the decimal comma in German (the server has no culture data, so the comma is set by hand as the returns' is).</summary>
internal static class DepotText
{
    public static string Pieces(in Html h, decimal quantity) => Pieces(h.Texts.Language == "de", quantity);

    public static string Pieces(bool german, decimal quantity)
    {
        var text = quantity.ToString("0.########", CultureInfo.InvariantCulture);
        return german ? text.Replace('.', ',') : text;
    }
}

internal sealed class DepotCardsView(DepotCards cards, bool write, string range) : IComponent
{
    public void Write(ref Html h)
    {
        if (cards.Items.Count == 0) return;
        h.Open(Tag.Section); h.Class("stack"u8); h.Class("s2"u8);
        new BlockTitle(new T("wealth.group.depots")).Write(ref h);
        foreach (var card in cards.Items) new DepotCardFold(card, cards, write, range, cards.Items.Count == 1).Write(ref h);
        h.Close(Tag.Section);
    }
}

internal sealed class DepotCardFold(DepotCard card, DepotCards cards, bool write, string range, bool open) : IComponent
{
    public void Write(ref Html h)
    {
        var s = card.Summary;
        var id = s.AccountId.ToString("D");
        List<IComponent> body =
        [
            new HiddenHeading("depot.performance"),
            Performance(range),
            new Piece((ref Html w) => { w.Open(Tag.H3); w.Class("grp"u8); w.T("depot.positions.title"); w.Close(Tag.H3); }),
            new Positions(card.View?.Positions ?? []),
        ];
        if (card.View is { Unassigned.Count: > 0 } view) body.Add(new UnassignedHoldings(view.Unassigned));
        if (card.Proposals.Count > 0) body.Add(new ProposalsCard(s.AccountId, card.Proposals, write));
        body.Add(new Trades(s.AccountId, card.Trades, cards.Names, write));
        if (write) body.Add(new ActionBar(null, null,
            new LinkButton("/wealth/prices", "depot.refresh", ButtonKind.Quiet) { IconName = Ic.Refresh },
            new LinkButton($"/wealth/depots/{id}/import", "depot.import.entry", ButtonKind.Quiet) { IconName = Ic.Archive },
            new LinkButton($"/wealth/depots/{id}/trades/new", "trade.new", ButtonKind.Primary) { IconName = Ic.Plus }));
        new FoldCard("wealth.group.depots", [.. body])
        {
            TitleText = s.Name,
            Lead = new Lead(Sym.Chart),
            Open = open,
            SubKey = null,
            SubText = null,
            Actions = [new Piece((ref Html w) =>
            {
                w.Open(Tag.Span); w.Class("rm"u8);
                w.Text(s.Institution);
                if (s.LastReport is { } day) { w.Text(" · "); w.T("depot.report", "day", PlanText.Day(day)); }
                if (s.FromBalance) { w.Text(" · "); w.T("depot.by_hand"); }
                w.Close(Tag.Span);
                w.Open(Tag.Span); w.Class("amt"u8); w.Text(PlanText.Whole(w, PlanText.Num(s.Value.Amount), s.Value.Currency)); w.Close(Tag.Span);
                if (!s.Value.Complete) { w.Open(Tag.Span); w.Class("rm"u8); w.T("wealth.without", "what", WealthText.Missing(w.Texts, s.Value.Missing)); w.Close(Tag.Span); }
            })],
        }.Write(ref h);
    }

    private static string Pieces(in Html h, IReadOnlyList<MissingPieces> gaps)
    {
        var parts = new List<string>();
        foreach (var g in gaps)
            parts.Add(h.Plain(g.Pieces > 0 ? "depot.missing_buy" : "depot.missing_sale").Replace("{n}", DepotText.Pieces(h, Math.Abs(g.Pieces)), StringComparison.Ordinal).Replace("{name}", g.Name, StringComparison.Ordinal));
        return string.Join(", ", parts);
    }

    private Piece Performance(string rangeKey) => new((ref Html w) => Performance(ref w, rangeKey));

    private void Performance(ref Html w, string rangeKey)
    {
        var path = rangeKey == "1y" ? "/wealth" : "/wealth?range=" + rangeKey;
        new Chips("depot.window", [.. ReadDepotCards.Windows.Select(k => new Chip(Chips.Pick(path, "pw", k == "ytd" ? null : k), "depot.window." + k, k == cards.Window))]).Write(ref w);
        var p = card.Performance;
        // the server runs without culture data (globalization-invariant), so "de-DE" cannot be made: the German comma is set by hand
        var comma = w.Texts.Language == "de";
        string? Fraction(string? x)
        {
            if (x is null) return null;
            var t = (PlanText.Num(x) * 100m).ToString("+0.0;-0.0;0.0", CultureInfo.InvariantCulture);
            return (comma ? t.Replace('.', ',') : t) + " %";
        }
        var (twr, mwr) = (Fraction(p?.Twr), Fraction(p?.Mwr));
        new NumberTrio(
            new(new Piece((ref Html x) => { if (twr is not null) x.Text(twr); else x.T("depot.unavailable"); }), new T("depot.twr")),
            new(new Piece((ref Html x) => { if (mwr is not null) x.Text(mwr); else x.T("depot.unavailable"); }), new T("depot.mwr"))).Write(ref w);
        if (p is { Reason: { } reason } && (p.Twr is null || p.Mwr is null)) { new Muted(new Piece((ref Html mw) => { if (p.Missing is { Count: > 0 } gaps) mw.T("depot.reason." + reason, "what", Pieces(mw, gaps)); else if (!mw.TryT("depot.reason." + reason)) mw.T("depot.reason.other"); })).Write(ref w); }
    }
}

/// <summary>The positions of a depot as a table: the security, pieces, price with its day (and "old price"), value, and wide the cost and the gain where a cost is known. A holding with no price says so and leads to the price; one the ledger does not explain says how many pieces.</summary>
internal sealed class Positions(IReadOnlyList<PositionView> items) : IComponent
{
    public void Write(ref Html h)
    {
        // a phone row has no header: there every number carries its word (Column.PhoneText), price and gain on lines of their own
        var texts = h.Texts;
        var german = texts.Language == "de";
        string Word(string key, string what) => WealthText.Say(texts, key) + " " + what;
        string Money(string amount, string? currency) => PlanText.Money(german, PlanText.Num(amount), currency ?? "EUR");
        var columns = new Column<PositionView>[]
        {
            new("depot.col.security", static (ref Html w, PositionView p) =>
            {
                new Avatar(SecurityName.Readable(p.Name)) { Size = AvatarSize.Small }.Write(ref w);
                w.Open(Tag.Span); w.Text(SecurityName.Readable(p.Name));
                if (p.Isin is { } isin) { w.Open(Tag.Span); w.Class("rm"u8); w.Text(" " + isin); w.Close(Tag.Span); }
                if (p.PriceError is { } e) { w.Open(Tag.Span); w.Class("rm"u8); w.Text(" · "); if (!w.TryT("err." + e)) w.T("depot.no_price"); w.Close(Tag.Span); }
                if (PlanText.Num(p.Unexplained) != 0) { w.Open(Tag.Span); w.Class("rm"u8); w.Text(" · "); w.T("depot.unexplained", "n", DepotText.Pieces(w, PlanText.Num(p.Unexplained))); w.Close(Tag.Span); }
                w.Close(Tag.Span);
            }),
            new("depot.col.pieces", static (ref Html w, PositionView p) => { if (p.Quantity is { } q) w.Text(DepotText.Pieces(w, PlanText.Num(q))); })
            { End = true, PhoneOrder = 1, PhoneText = p => p.Quantity is { } q ? WealthText.Say(texts, "depot.pieces").Replace("{n}", DepotText.Pieces(german, PlanText.Num(q)), StringComparison.Ordinal) : null },
            new("depot.col.price", static (ref Html w, PositionView p) =>
            {
                if (p.Price is not { } price) { w.T("depot.no_price"); return; }
                w.Text(PlanText.Money(w, PlanText.Num(price.Price), price.Currency)); w.Text(" · " + PlanText.Day(price.Day));
                if (price.Stale) { w.Text(" · "); w.T("depot.stale"); }
            })
            {
                PhoneOrder = 3, OwnLine = true,
                PhoneText = p => p.Price is { } price ? Word("depot.col.price", Money(price.Price, price.Currency)) + " · " + PlanText.Day(price.Day) + (price.Stale ? " · " + WealthText.Say(texts, "depot.stale") : "") : null,
            },
            new("depot.col.value", static (ref Html w, PositionView p) => { if (p.Value is { } v) w.Text(PlanText.Money(w, PlanText.Num(v), p.ValueCurrency ?? "EUR")); })
            { End = true, PhoneOrder = 2, PhoneText = p => p.Value is { } v ? Word("depot.col.value", Money(v, p.ValueCurrency)) : null },
            new("depot.col.cost", static (ref Html w, PositionView p) => { if (p.CostPrice is { } c) w.Text(PlanText.Money(w, PlanText.Num(c), p.ValueCurrency ?? "EUR")); })
            { From = ColumnFrom.M, End = true, PhoneOrder = 4, PhoneText = p => p.CostPrice is { } c ? Word("depot.col.cost", Money(c, p.ValueCurrency)) : null },
            new("depot.gain", static (ref Html w, PositionView p) => { if (p.Gain is { } g) w.Text(PlanText.Money(w, PlanText.Num(g), p.ValueCurrency ?? "EUR")); })
            { From = ColumnFrom.M, End = true, PhoneOrder = 5, PhoneText = p => p.Gain is { } g ? Word("depot.gain", Money(g, p.ValueCurrency)) : null },
        };
        new Table<PositionView>(items, columns, "depot.no_positions") { LabelKey = "depot.positions.label" }.Write(ref h);
    }
}

/// <summary>What the bank's newest report named and no security could be made of: name, pieces and the bank's value, with their number and the words that the depot's value lacks them.</summary>
internal sealed class UnassignedHoldings(IReadOnlyList<UnassignedView> items) : IComponent
{
    public void Write(ref Html h) => new FoldCard("depot.unassigned",
        new Muted(new T("depot.unassigned_hint")),
        new RowList(items.Select(u => (IComponent)new ListRow(new Lead(Sym.Chart), u.Name.Length > 0 ? new Text(SecurityName.Readable(u.Name)) : new T("depot.unnamed"),
            new Piece((ref Html w) => { if (u.Quantity is { } q) w.T("depot.pieces", "n", DepotText.Pieces(w, PlanText.Num(q))); else w.T("depot.unassigned_no_quantity"); }),
            u.Value is { } v ? [new Piece((ref Html w) => MoneyText.Write(ref w, PlanText.Num(v), u.ValueCurrency ?? "EUR"))] : []))))
    { Open = true, SubText = items.Count.ToString(CultureInfo.InvariantCulture) }.Write(ref h);
}

/// <summary>"Käufe aus Kontobuchungen (3)", folded: a row per proposal with the booking's day and text, the pieces (or a link to enter them) and "Take it" / "Not a purchase"; "Take all sure ones" under them when some are confident.</summary>
internal sealed class ProposalsCard(Guid account, IReadOnlyList<ProposalView> items, bool write) : IComponent
{
    public void Write(ref Html h)
    {
        var id = account.ToString("D");
        var rows = items.Select(p => (IComponent)new ListRow(new Lead(Ic.Plus), new Text(SecurityName.Readable(p.SecurityName)), new Piece((ref Html w) =>
        {
            w.Text(PlanText.Day(p.Day) + " · " + p.Text + " · " + PlanText.Money(w, PlanText.Num(p.Gross), p.Currency) + " · ");
            if (p.Quantity is { } q) w.T("depot.pieces", "n", DepotText.Pieces(w, PlanText.Num(q))); else w.T("depot.quantity_needed");
        }), write ? Buttons(p, id) : [])).ToArray();
        List<IComponent> body = [new RowList(rows)];
        if (write && items.Any(p => p.Confident && p.Quantity is not null))
            body.Add(new PostButton("/wealth", "depot.accept_confident") { Fields = [("do", "accept_all"), ("depot", id)], Kind = ButtonKind.Tonal, IconName = Ic.Check, Mini = false });
        new FoldCard("depot.proposals", [.. body]) { SubText = items.Count.ToString(CultureInfo.InvariantCulture) }.Write(ref h);
    }

    private static IComponent[] Buttons(ProposalView p, string id) =>
    [
        p.Quantity is null
            ? new LinkButton($"/wealth/depots/{id}/proposals/{p.BookingId:D}", "depot.accept", ButtonKind.Tonal) { IconName = Ic.Check }
            : new PostButton("/wealth", "depot.accept") { Fields = [("do", "accept"), ("depot", id), ("booking", p.BookingId.ToString("D"))], Kind = ButtonKind.Tonal, IconName = Ic.Check },
        new PostButton("/wealth", "depot.dismiss") { Fields = [("do", "dismiss"), ("depot", id), ("booking", p.BookingId.ToString("D"))], IconName = Ic.X },
    ];
}

/// <summary>"Geschäfte": the newest trades with the type word, pieces, price and amount, and the menu of a row: change, delete (which asks first).</summary>
internal sealed class Trades(Guid account, IReadOnlyList<TradeDto> items, IReadOnlyDictionary<Guid, string> names, bool write) : IComponent
{
    private static string Icon(string type) => type switch { "buy" or "transfer_in" or "deposit" => Ic.Plus, "dividend" or "interest" => Sym.Coins, _ => Ic.Minus };

    public void Write(ref Html h)
    {
        h.Open(Tag.H3); h.Class("grp"u8); h.T("depot.trades"); h.Close(Tag.H3);
        if (items.Count == 0) { new Muted("depot.no_trades").Write(ref h); return; }
        var id = account.ToString("D");
        new RowList(items.Select(t => (IComponent)new ListRow(new Lead(Icon(t.Type)), new Piece((ref Html w) =>
        {
            w.T("trade.type." + t.Type);
            if (t.SecurityId is { } s && names.TryGetValue(s, out var name)) w.Text(" · " + SecurityName.Readable(name));
        }), new Piece((ref Html w) =>
        {
            w.Text(PlanText.Day(t.Day));
            if (t.Quantity is { } q) { w.Text(" · "); w.T("depot.pieces", "n", DepotText.Pieces(w, PlanText.Num(q))); }
            if (t.Price is { } p) { w.Text(" · "); w.T("depot.at", "price", PlanText.Money(w, PlanText.Num(p), t.Currency)); }
            if (t.BookingId is not null) { w.Text(" · "); w.T("depot.from_booking"); }
        }), [.. Amount(t), .. write ? [Menu(id, t)] : Array.Empty<IComponent>()]))).Write(ref h);
    }

    private static IComponent[] Amount(TradeDto t) => t.Amount is { } a ? [new Piece((ref Html w) => w.Text(PlanText.Money(w, PlanText.Num(a), t.Currency)))] : [];

    private static IComponent Menu(string id, TradeDto t) => new Menu("depot.trade_menu",
        MenuItem.Link("trade.edit", $"/wealth/depots/{id}/trades/{t.Id:D}", Ic.Edit),
        MenuItem.Link("common.delete", $"/wealth/depots/{id}/trades/{t.Id:D}/delete", Ic.Trash, danger: true));
}
