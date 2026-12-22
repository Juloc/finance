using Finance.Rates;

namespace Finance.Depot;

/// <summary>A position on one day: the quantity (null: unknown, the walk went below zero), the part of it the ledger does not explain and whether the ledger explains more than the bank ever showed.</summary>
public sealed record PositionAt(decimal? Quantity, decimal Unexplained, bool Overexplained);

/// <summary>
/// A position is a pure function of two kinds of knowledge (ARCHITECTURE 15.4): <b>trades are what the person says happened, snapshots are what the bank says is held</b>. With snapshots the quantity of a day
/// is taken from the nearest snapshot on or after it, minus the trades after the day up to it (a buy subtracts going back, a sell adds, a split divides), or from the newest snapshot before it plus the
/// trades since; the bank's figure is the truth of today and the ledger explains the way there. Without a snapshot (a depot kept by hand) it is the replay of the ledger from zero. A day is the end of that
/// day: the trades of a snapshot's day are in the snapshot. A walk that goes below zero makes the quantity unknown, never a negative one.
/// </summary>
public static class DepotPositions
{
    private static IEnumerable<Trade> Events(IEnumerable<Trade> trades, Guid security) =>
        trades.Where(t => t.SecurityId == security && TradeTypes.MovesQuantity(t.Type) && t.Quantity is not null).OrderBy(t => t.Day).ThenBy(t => t.CreatedAt).ThenBy(t => t.Id);

    private static decimal Apply(decimal q, Trade t) => t.Type switch
    {
        "buy" or "transfer_in" => q + t.Quantity!.Value,
        "sell" or "transfer_out" => q - t.Quantity!.Value,
        "split" => q * t.Quantity!.Value,
        _ => q,
    };

    private static decimal Undo(decimal q, Trade t) => t.Type switch
    {
        "buy" or "transfer_in" => q - t.Quantity!.Value,
        "sell" or "transfer_out" => q + t.Quantity!.Value,
        "split" => q / t.Quantity!.Value,
        _ => q,
    };

    private static decimal? Replay(IEnumerable<Trade> events, DateOnly upTo)
    {
        decimal q = 0;
        foreach (var e in events.Where(e => e.Day <= upTo))
        {
            q = Apply(q, e);
            if (q < 0) return null;
        }
        return q;
    }

    public static decimal? QuantityAt(Guid security, DateOnly day, IReadOnlyList<Trade> trades, IReadOnlyList<Snapshot> snapshots)
    {
        var events = Events(trades, security).ToList();
        if (snapshots.Count == 0) return Replay(events, day);
        decimal Held(Snapshot s) => s.Positions.FirstOrDefault(p => p.SecurityId == security)?.Quantity ?? 0m;
        var next = snapshots.Where(s => s.AsOf >= day).MinBy(s => s.AsOf);
        decimal q;
        if (next is not null)
        {
            q = Held(next);
            foreach (var e in events.Where(e => e.Day > day && e.Day <= next.AsOf).AsEnumerable().Reverse()) q = Undo(q, e);
        }
        else
        {
            var previous = snapshots.MaxBy(s => s.AsOf)!;
            q = Held(previous);
            foreach (var e in events.Where(e => e.Day > previous.AsOf && e.Day <= day)) q = Apply(q, e);
        }
        return q < 0 ? null : q;
    }

    public static PositionAt At(Guid security, DateOnly day, IReadOnlyList<Trade> trades, IReadOnlyList<Snapshot> snapshots)
    {
        var quantity = QuantityAt(security, day, trades, snapshots);
        if (snapshots.Count == 0) return new(quantity, 0m, false);
        // what the ledger does not explain: the bank's figure on its first day against the replay of the ledger up to it
        var first = snapshots.MinBy(s => s.AsOf)!;
        var held = first.Positions.FirstOrDefault(p => p.SecurityId == security)?.Quantity ?? 0m;
        var replayed = Replay(Events(trades, security), first.AsOf);
        if (replayed is null) return new(quantity, 0m, true);
        var gap = held - replayed.Value;
        return new(quantity, Math.Max(0m, gap), gap < 0m);
    }

    /// <summary>
    /// The pieces the ledger does not explain in a window (more than zero: purchases are missing; less: sales): what the bank held on its first day beyond the replay of the ledger, and what changed between two
    /// snapshots of the window beyond the trades between them. The changes are added up, so a trade the bank books a few days later cancels itself. <c>Appeared</c> says that pieces came or went
    /// inside the window without a trade: a value that moves for no payment, so no return over it is right.
    /// </summary>
    public static (decimal Pieces, bool Appeared) Missing(Guid security, DateOnly from, DateOnly to, IReadOnlyList<Trade> trades, IReadOnlyList<Snapshot> snapshots)
    {
        if (snapshots.Count == 0) return (0m, false);
        var ordered = snapshots.OrderBy(s => s.AsOf).ToList();
        var events = Events(trades, security).ToList();
        decimal Held(Snapshot s) => s.Positions.FirstOrDefault(p => p.SecurityId == security)?.Quantity ?? 0m;
        decimal between = 0;
        for (var i = 1; i < ordered.Count; i++)
        {
            var (a, b) = (ordered[i - 1], ordered[i]);
            if (a.AsOf < from.AddDays(-1) || a.AsOf >= to) continue;      // the change shows on the day after the earlier snapshot
            var expected = events.Where(e => e.Day > a.AsOf && e.Day <= b.AsOf).Aggregate(Held(a), Apply);
            between += Held(b) - expected;
        }
        var held = QuantityAt(security, from.AddDays(-1), trades, snapshots) is > 0m || QuantityAt(security, to, trades, snapshots) is > 0m || events.Any(e => e.Day >= from && e.Day <= to);
        var first = held && Replay(events, ordered[0].AsOf) is { } replayed ? Held(ordered[0]) - replayed : 0m;
        var missing = first > 0m ? first + Math.Max(0m, between) : first + between;
        const decimal dust = 0.000001m;      // a split leaves fractions
        return Math.Abs(missing) < dust ? (0m, false) : (missing, Math.Abs(between) >= dust);
    }

    /// <summary>The securities the person has any quantity event for or the bank reported.</summary>
    public static IEnumerable<Guid> Securities(IReadOnlyList<Trade> trades, IReadOnlyList<Snapshot> snapshots) =>
        trades.Where(t => t.SecurityId is not null && TradeTypes.MovesQuantity(t.Type)).Select(t => t.SecurityId!.Value).Concat(snapshots.SelectMany(s => s.Positions.Select(p => p.SecurityId))).Distinct();
}

/// <summary>
/// The ledger's one rule (ARCHITECTURE 15.4): no trade may take a position below zero on any day. It replaces FullWorth's database trigger. With a bank's snapshot the check is the same walk as the position,
/// so a sale of a part the ledger never explained is allowed as far as the bank showed it.
/// </summary>
public static class DepotLedger
{
    /// <summary>The first security and day on which the position of the ledger would be below zero, or null.</summary>
    public static (Guid Security, DateOnly Day)? Oversell(IReadOnlyList<Trade> trades, IReadOnlyList<Snapshot> snapshots)
    {
        foreach (var security in trades.Where(t => t.SecurityId is not null && TradeTypes.MovesQuantity(t.Type)).Select(t => t.SecurityId!.Value).Distinct())
        {
            var days = trades.Where(t => t.SecurityId == security).Select(t => t.Day).Concat(snapshots.Select(s => s.AsOf)).Distinct().Order();
            foreach (var day in days)
                if (DepotPositions.QuantityAt(security, day, trades, snapshots) is null) return (security, day);
        }
        return null;
    }

    /// <summary>
    /// The moving average cost per piece of a position on a day, <b>in the currency <paramref name="convert"/> converts to</b> (buys with their fees, each converted at its own day's rate; a sale takes out at the
    /// average; a split changes the pieces and not the cost). <see cref="AverageCostResult.PerPiece"/> is <b>null (unknown, never 0 and never the price)</b> as soon as a buy without a price or value is in the position, and
    /// again 0 pieces start afresh. When a buy could not be converted (no rate) the cost is null too and <see cref="AverageCostResult.MissingRate"/> names the currency, so a gain is never made across two currencies.
    /// </summary>
    public static AverageCostResult AverageCost(Guid security, DateOnly day, IReadOnlyList<Trade> trades, Func<decimal, string, DateOnly, Conversion> convert)
    {
        decimal quantity = 0, cost = 0;
        var unknown = false;
        string? missing = null;
        foreach (var t in trades.Where(t => t.SecurityId == security && TradeTypes.MovesQuantity(t.Type) && t.Day <= day && t.Quantity is not null).OrderBy(t => t.Day).ThenBy(t => t.CreatedAt).ThenBy(t => t.Id))
        {
            var q = t.Quantity!.Value;
            switch (t.Type)
            {
                case "buy" or "transfer_in":
                    var paid = t.Type == "buy" ? t.Amount ?? (t.Price is { } p ? p * q : null) : t.CostPrice is { } c ? c * q : null;
                    if (paid is null) unknown = true;
                    else if (convert(paid.Value + (t.Type == "buy" ? t.Fees : 0m), t.Currency, t.Day) is { Value: { } converted }) cost += converted.Amount;
                    else missing = t.Currency;
                    quantity += q;
                    break;
                case "sell" or "transfer_out":
                    if (quantity > 0) cost -= cost / quantity * Math.Min(q, quantity);
                    quantity = Math.Max(0m, quantity - q);
                    break;
                case "split":
                    quantity *= q;
                    break;
            }
            if (quantity == 0) (cost, unknown, missing) = (0m, false, null);
        }
        return unknown || missing is not null || quantity <= 0 ? new(null, unknown ? null : missing) : new(cost / quantity, null);
    }
}

/// <summary>The average cost per piece, or why there is none: unknown (a buy without a price: null both) or a currency with no rate.</summary>
public sealed record AverageCostResult(decimal? PerPiece, string? MissingRate);
