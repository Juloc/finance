using Finance.Depot;
using Finance.Rates;

namespace Finance.Tax;

/// <summary>A booked row of an own account in the category <c>income.interest</c> (or below it), as booked: the amount is signed and in its own currency.</summary>
public sealed record InterestBooking(Guid Id, Guid AccountId, DateOnly Day, decimal Amount, string Currency);

/// <summary>The pieces of a security the bank showed in a depot at the end of a day.</summary>
public sealed record BankPieces(Guid AccountId, Guid SecurityId, DateOnly Day, decimal Quantity);

/// <summary>A dividend, in EUR at the rate of its day. The amount of a dividend trade is the gross, before fees and taxes.</summary>
public sealed record CapitalDividend(Guid TradeId, Guid AccountId, Guid SecurityId, DateOnly Day, Conversion Amount);

/// <summary>One piece of interest, of a depot trade (<see cref="TradeId"/>, gross) or of a booking (<see cref="BookingId"/>, as booked).</summary>
public sealed record CapitalInterest(Guid AccountId, Guid? TradeId, Guid? BookingId, DateOnly Day, Conversion Amount);

/// <summary>Pieces of a sale that came from one purchase. <see cref="Cost"/> in EUR (the price and the fees at the rate of the purchase day); null when the cost is not known.</summary>
public sealed record MatchedPurchase(Guid? TradeId, Guid AccountId, DateOnly Day, decimal Quantity, Conversion? Cost);

/// <summary>A sale matched first in, first out. <see cref="Proceeds"/> is the gross less the fees (never less the taxes); <see cref="Gain"/> is null when a sold piece has no known cost.</summary>
public sealed record CapitalSale(Guid TradeId, Guid AccountId, Guid SecurityId, DateOnly Day, decimal Quantity, Conversion? Proceeds, Conversion? Gain, IReadOnlyList<MatchedPurchase> Purchases)
{
    public bool Unknown => Gain is null;
}

/// <summary>A tax the bank kept: the taxes of a dividend, an interest or a sale, or a trade of type <c>tax</c>.</summary>
public sealed record CapitalTax(Guid TradeId, Guid AccountId, Guid? SecurityId, string Type, DateOnly Day, Conversion Amount);

/// <summary>What the capital of a year earned as it is recorded. A total that lacks a rate is not complete and names the currency; unknown sales are in no sum.</summary>
public sealed record CapitalReport(int Year, IReadOnlyList<CapitalDividend> Dividends, IReadOnlyList<CapitalInterest> Interest, IReadOnlyList<CapitalSale> Sales, IReadOnlyList<CapitalTax> Taxes,
    Total DividendTotal, Total InterestTotal, Total GainTotal, Total TaxTotal, Total IncomeTotal)
{
    public int UnknownSales => Sales.Count(s => s.Unknown);
    public bool Empty => Dividends.Count == 0 && Interest.Count == 0 && Sales.Count == 0 && Taxes.Count == 0;
}

/// <summary>
/// The capital income of a year from the ledger of the depots and the interest bookings. Pure. It is no tax calculation. <b>What the amounts of a trade mean</b> (<c>DepotFileReader.Value</c>, <c>BrokerText</c>, the check of
/// <c>depot_trades</c>): <c>Amount</c> of a buy, a sale, a dividend and an interest is the gross, before fees and taxes, which stand apart; a buy or sale may have only price and pieces.
/// Sales are matched first in, first out per depot and security: a purchase costs its gross plus its fees, a sale brings its gross less its fees, a split changes the pieces and not the cost, a transfer in costs its
/// <c>CostPrice</c>, and a transfer between own depots takes its purchases along. A sold piece with no known cost makes the whole sale unknown. Pieces the bank showed and the ledger does not explain were bought before
/// it, so they are the first to be sold, at a cost nobody entered: a gain is never said to be known because an older purchase is missing.
/// </summary>
public static class CapitalIncome
{
    /// <summary>The longest time between the two sides of a transfer between own depots.</summary>
    public const int TransferDays = 14;

    /// <summary>So many days a bank may show a sale or a purchase late (it books pieces after the trade).</summary>
    public const int SettleDays = 5;

    // what a split with a rounded factor leaves over is no piece
    private const decimal Dust = 0.000001m;

    private sealed class Lot(Guid? tradeId, Guid accountId, DateOnly day, decimal quantity, decimal? cost, string currency)
    {
        public Guid? TradeId = tradeId;
        public Guid AccountId = accountId;
        public DateOnly Day = day;
        public decimal Quantity = quantity;
        public decimal? Cost = cost;
        public string Currency = currency;
    }

    public static CapitalReport Of(int year, IReadOnlyList<Trade> trades, IReadOnlyList<InterestBooking> bookings, RateBook rates, IReadOnlyList<BankPieces>? shown = null)
    {
        var (first, last) = (new DateOnly(year, 1, 1), new DateOnly(year, 12, 31));
        Conversion Eur(decimal amount, string currency, DateOnly day) => rates.Convert(amount, currency, "EUR", day);

        var inYear = trades.Where(t => t.Day >= first && t.Day <= last).OrderByDescending(t => t.Day).ThenByDescending(t => t.CreatedAt).ThenByDescending(t => t.Id).ToList();
        var dividends = inYear.Where(t => t.Type == "dividend" && t.SecurityId is not null && t.Amount is not null)
            .Select(t => new CapitalDividend(t.Id, t.AccountId, t.SecurityId!.Value, t.Day, Eur(t.Amount!.Value, t.Currency, t.Day))).ToList();

        // a booking that a dividend or an interest of the ledger names counts there, once
        var linked = trades.Where(t => t.Type is "interest" or "dividend" && t.BookingId is not null).Select(t => t.BookingId!.Value).ToHashSet();
        var interest = inYear.Where(t => t.Type == "interest" && t.Amount is not null).Select(t => new CapitalInterest(t.AccountId, t.Id, null, t.Day, Eur(t.Amount!.Value, t.Currency, t.Day)))
            .Concat(bookings.Where(b => b.Day >= first && b.Day <= last && !linked.Contains(b.Id)).Select(b => new CapitalInterest(b.AccountId, null, b.Id, b.Day, Eur(b.Amount, b.Currency, b.Day))))
            .OrderByDescending(i => i.Day).ToList();

        var sales = Match(trades.Where(t => t.Day <= last).ToList(), first, Eur, [.. (shown ?? []).Where(s => s.Day <= last)]);

        var taxes = new List<CapitalTax>();
        foreach (var t in inYear)
        {
            var kept = t.Type switch { "dividend" or "interest" or "sell" => t.Taxes, "tax" => t.Amount ?? t.Taxes, _ => 0m };
            if (kept != 0m) taxes.Add(new(t.Id, t.AccountId, t.SecurityId, t.Type, t.Day, Eur(kept, t.Currency, t.Day)));
        }

        var (dividendSum, interestSum, gainSum, taxSum, income) = (new Sum("EUR"), new Sum("EUR"), new Sum("EUR"), new Sum("EUR"), new Sum("EUR"));
        foreach (var d in dividends) { dividendSum.Add(d.Amount); income.Add(d.Amount); }
        foreach (var i in interest) { interestSum.Add(i.Amount); income.Add(i.Amount); }
        foreach (var s in sales) if (s.Gain is { } gain) { gainSum.Add(gain); income.Add(gain); }
        foreach (var t in taxes) taxSum.Add(t.Amount);
        return new(year, dividends, interest, sales, taxes, dividendSum.Total(), interestSum.Total(), gainSum.Total(), taxSum.Total(), income.Total());
    }

    /// <summary>Every transfer out that another own depot took in: the same security and pieces within <see cref="TransferDays"/> days, the nearest first.</summary>
    private static Dictionary<Guid, Trade> Pairs(IReadOnlyList<Trade> trades)
    {
        var pairs = new Dictionary<Guid, Trade>();
        var taken = new HashSet<Guid>();
        foreach (var o in trades.Where(t => t.Type == "transfer_out").OrderBy(t => t.Day).ThenBy(t => t.CreatedAt).ThenBy(t => t.Id))
        {
            var into = trades.Where(t => t.Type == "transfer_in" && !taken.Contains(t.Id) && t.SecurityId == o.SecurityId && t.AccountId != o.AccountId && t.Quantity == o.Quantity
                    && Math.Abs(t.Day.DayNumber - o.Day.DayNumber) <= TransferDays)
                .OrderBy(t => Math.Abs(t.Day.DayNumber - o.Day.DayNumber)).ThenBy(t => t.Day).ThenBy(t => t.CreatedAt).FirstOrDefault();
            if (into is null) continue;
            pairs[o.Id] = into;
            taken.Add(into.Id);
        }
        return pairs;
    }

    private static List<CapitalSale> Match(List<Trade> trades, DateOnly first, Func<decimal, string, DateOnly, Conversion> eur, IReadOnlyList<BankPieces> shown)
    {
        var moving = trades.Where(t => TradeTypes.MovesQuantity(t.Type) && t.SecurityId is not null && t.Quantity is not null).ToList();
        var pairs = Pairs(moving);
        var received = pairs.Values.Select(t => t.Id).ToHashSet();
        // within a day: a split first (the day's trades are in the new pieces), then what comes in, then what moves, then what goes out
        var events = moving.Where(t => !received.Contains(t.Id))
            .Select(t => (Trade: t, Day: pairs.TryGetValue(t.Id, out var into) && into.Day < t.Day ? into.Day : t.Day,
                Rank: t.Type switch { "split" => 0, "buy" or "transfer_in" => 1, "transfer_out" when pairs.ContainsKey(t.Id) => 2, _ => 3 }))
            .OrderBy(e => e.Day).ThenBy(e => e.Rank).ThenBy(e => e.Trade.CreatedAt).ThenBy(e => e.Trade.Id);

        var stock = new Dictionary<(Guid Account, Guid Security), List<Lot>>();
        List<Lot> Of(Guid account, Guid security) => stock.TryGetValue((account, security), out var lots) ? lots : stock[(account, security)] = [];
        foreach (var ((account, security), pieces) in Unexplained(moving, shown)) Of(account, security).Add(new(null, account, DateOnly.MinValue, pieces, null, "EUR"));
        var sales = new List<CapitalSale>();
        foreach (var (t, _, _) in events)
        {
            var (security, q) = (t.SecurityId!.Value, t.Quantity!.Value);
            var lots = Of(t.AccountId, security);
            switch (t.Type)
            {
                case "buy":
                    var gross = t.Amount ?? t.Price * q;
                    lots.Add(new(t.Id, t.AccountId, t.Day, q, gross + t.Fees, t.Currency));
                    break;
                case "transfer_in":
                    lots.Add(new(t.Id, t.AccountId, t.Day, q, t.CostPrice * q, t.Currency));
                    break;
                case "split":
                    foreach (var lot in lots) lot.Quantity *= q;
                    break;
                case "transfer_out":
                    var moved = Take(lots, q, out var missing);
                    if (!pairs.TryGetValue(t.Id, out var target)) break;
                    if (missing > 0) moved.Add(new(target.Id, target.AccountId, target.Day, missing, null, target.Currency));
                    foreach (var lot in moved)
                    {
                        // a cost the ledger does not have may be the one entered at the other side
                        if (lot.Cost is null && target.CostPrice is { } price) (lot.Cost, lot.Currency, lot.Day) = (price * lot.Quantity, target.Currency, target.Day);
                        var there = Of(target.AccountId, security);
                        var at = there.FindIndex(l => l.Day > lot.Day);
                        there.Insert(at < 0 ? there.Count : at, lot);
                    }
                    break;
                case "sell":
                    var sold = Take(lots, q, out var unexplained);
                    if (t.Day < first) break;
                    var matched = sold.Select(l => new MatchedPurchase(l.TradeId, l.AccountId, l.Day == DateOnly.MinValue ? t.Day : l.Day, l.Quantity, l.Cost is { } c ? eur(c, l.Currency, l.Day) : null)).ToList();
                    if (unexplained > 0) matched.Add(new(null, t.AccountId, t.Day, unexplained, null));
                    var value = t.Amount ?? t.Price * q;
                    var proceeds = value is { } v ? eur(v - t.Fees, t.Currency, t.Day) : null;
                    sales.Add(new(t.Id, t.AccountId, security, t.Day, q, proceeds, Gain(proceeds, matched), matched));
                    break;
            }
        }
        sales.Reverse();
        return sales;
    }

    /// <summary>
    /// The pieces the bank showed beyond what the ledger holds, for each depot and security, counted in the pieces of the time before the first trade (a split in between is taken back). A purchase or a sale the bank shows
    /// some days late is no difference (<see cref="SettleDays"/>).
    /// </summary>
    private static IEnumerable<KeyValuePair<(Guid Account, Guid Security), decimal>> Unexplained(IReadOnlyList<Trade> moving, IReadOnlyList<BankPieces> shown)
    {
        var most = new Dictionary<(Guid, Guid), decimal>();
        foreach (var all in shown.GroupBy(s => (s.AccountId, s.SecurityId)))
        {
            var own = moving.Where(t => t.AccountId == all.Key.AccountId && t.SecurityId == all.Key.SecurityId).OrderBy(t => t.Day).ThenBy(t => t.Type == "split" ? 0 : 1).ToList();
            foreach (var s in all)
            {
                var (held, factor) = (0m, 1m);
                var highest = 0m;
                foreach (var t in own.TakeWhile(t => t.Day <= s.Day))
                {
                    // the most the ledger held in the last days: what it held when they began counts too
                    if (t.Day > s.Day.AddDays(-SettleDays)) highest = Math.Max(highest, held);
                    if (t.Type == "split") (held, factor, highest) = (held * t.Quantity!.Value, factor * t.Quantity.Value, highest * t.Quantity.Value);
                    else held += t.Type is "buy" or "transfer_in" ? t.Quantity!.Value : -t.Quantity!.Value;
                }
                var more = (s.Quantity - Math.Max(highest, held)) / factor;
                if (more > Dust && more > most.GetValueOrDefault(all.Key)) most[all.Key] = more;
            }
        }
        return most;
    }

    /// <summary>The oldest pieces, taken out of the lots with their part of the cost; <paramref name="missing"/> is what no lot covers.</summary>
    private static List<Lot> Take(List<Lot> lots, decimal quantity, out decimal missing)
    {
        var taken = new List<Lot>();
        missing = quantity;
        while (missing > Dust && lots.Count > 0)
        {
            var lot = lots[0];
            if (lot.Quantity <= missing + Dust)
            {
                taken.Add(lot);
                missing -= lot.Quantity;
                lots.RemoveAt(0);
                continue;
            }
            var part = lot.Cost * missing / lot.Quantity;
            taken.Add(new(lot.TradeId, lot.AccountId, lot.Day, missing, part, lot.Currency));
            (lot.Quantity, lot.Cost) = (lot.Quantity - missing, lot.Cost - part);
            missing = 0;
        }
        if (missing <= Dust) missing = 0;
        return taken;
    }

    private static Conversion? Gain(Conversion? proceeds, IReadOnlyList<MatchedPurchase> purchases)
    {
        if (proceeds is null || purchases.Any(p => p.Cost is null)) return null;
        var cost = 0m;
        foreach (var p in purchases)
        {
            if (p.Cost!.Value is not { } value) return p.Cost;
            cost += value.Amount;
        }
        return proceeds.Value is { } got ? new(new Derived(got.Amount - cost, "EUR"), null, []) : proceeds;
    }
}
