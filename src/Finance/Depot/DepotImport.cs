using Base.Core;

namespace Finance.Depot;

/// <summary>One row of a file as the ledger sees it: new, or <see cref="KnownFrom"/> the source of the trade that is there already (<c>manual</c>, <c>booking</c>, <c>file</c>).</summary>
public sealed record PlannedTrade(FileTrade Trade, bool IsNew, string? KnownFrom);

/// <summary>The file against the ledger: what would be written, what is there already, what was refused, and the first position a write would take below zero.</summary>
public sealed record ImportPlan(IReadOnlyList<PlannedTrade> Rows, IReadOnlyList<RefusedTrade> Refused, string? OversellName, DateOnly? OversellDay)
{
    public int New => Rows.Count(r => r.IsNew);
    public int Known => Rows.Count - New;
}

/// <summary>
/// What a depot file does to the ledger (ARCHITECTURE 15.4), pure. <b>Nothing is ever doubled</b>: FullWorth kept a snapshot trade per holding and trimmed it to "the rest" (<c>SnapshotRestRule</c>) whenever a purchase found in a booking
/// explained part of it. Here the bank's holding is a snapshot, not a trade, and a position is the walk from the nearest snapshot over the trades (<see cref="DepotPositions"/>), so a trade on or before the snapshot's day is inside the bank's figure
/// and cannot add to it. What can double is a trade that is already in the ledger: it is recognised and not written again. A file row is known when a trade of the same type, security, pieces and currency is there on the same day with the same value
/// (a trade made from a booking carries the booking's total and may stand a few days off, so only the pieces and <see cref="BookingDays"/> count for it). Each trade in the ledger explains one row, so two equal rows in a file are two trades
/// and the same file twice is nothing new (FullWorth's fingerprint with its count per file).
/// </summary>
public static class DepotImport
{
    public const int BookingDays = 5;

    public static TradeRequest Request(FileTrade t, Guid? securityId = null)
    {
        var needs = TradeTypes.WithSecurity.Contains(t.Type);
        return new(securityId, needs ? t.Isin : null, needs ? t.Wkn : null, needs ? t.Name : null, t.Type, t.Day, t.Quantity, t.Price, t.Amount, t.Fees, t.Taxes, t.Currency, null, "");
    }

    private static string Key(string? name) => string.Concat((name ?? "").ToLowerInvariant().Where(char.IsLetterOrDigit));

    public static ImportPlan Plan(FileTrades file, IReadOnlyList<Trade> existing, IReadOnlyList<Security> securities, IReadOnlyList<Snapshot> snapshots, DateOnly today)
    {
        var refused = new List<RefusedTrade>(file.Refused);
        var judged = new List<(FileTrade Trade, Guid? Security)>();
        foreach (var raw in file.Trades)
        {
            var t = raw;
            var needs = TradeTypes.WithSecurity.Contains(t.Type);
            if (needs && t.Isin is null && t.Wkn is null)
            {
                // FullWorth matched by name only when exactly one security has it: a wrong match costs a depot's history, asking costs a click
                var named = securities.Where(s => Key(s.Name) == Key(t.Name) && Key(t.Name).Length > 0).ToList();
                if (named.Count != 1) { refused.Add(new(t.Row, DepotFileReader.Reason.SecurityMissing, Describe(t))); continue; }
                t = t with { Isin = named[0].Isin, Wkn = named[0].Isin is null ? named[0].Wkn : null };
            }
            if (TradeInput.Read(Request(t), today, out var failure) is null)
            {
                refused.Add(new(t.Row, failure!.Fields?.Values.FirstOrDefault() ?? failure.Code, Describe(t)));
                continue;
            }
            var security = !needs ? null : securities.FirstOrDefault(s => t.Isin is not null && s.Isin == t.Isin)?.Id ?? securities.FirstOrDefault(s => t.Isin is null && s.Isin is null && t.Wkn is not null && s.Wkn == t.Wkn)?.Id;
            judged.Add((t, security));
        }

        var free = existing.ToList();
        var rows = new List<PlannedTrade>();
        foreach (var (t, security) in judged.OrderBy(j => j.Trade.Row))
        {
            var match = security is null && TradeTypes.WithSecurity.Contains(t.Type) ? null : free.FirstOrDefault(e => Same(e, t, security));
            if (match is not null) free.Remove(match);
            rows.Add(new(t, match is null, match?.Source));
        }

        // would the new rows take a position below zero on any day: the ledger refuses that at the write, the page says it before
        var ids = new Dictionary<string, Guid>();
        var made = rows.Where(r => r.IsNew).Select(r =>
        {
            var t = r.Trade;
            var sec = judged.First(j => j.Trade.Row == t.Row).Security ?? (TradeTypes.WithSecurity.Contains(t.Type) ? Synthetic(ids, t) : (Guid?)null);
            return new Trade(Guid.NewGuid(), Guid.Empty, sec, t.Type, t.Day, t.Quantity, t.Price, t.Amount, t.Fees, t.Taxes, t.Currency, null, "file", null, "", DateTimeOffset.UnixEpoch);
        });
        var oversell = DepotLedger.Oversell([.. existing, .. made], snapshots);
        string? name = null;
        if (oversell is { } o)
        {
            var known = securities.FirstOrDefault(s => s.Id == o.Security)?.Name;
            name = SecurityName.Readable(known ?? rows.Select(r => r.Trade).FirstOrDefault(t => ids.TryGetValue(t.Isin ?? t.Wkn ?? "", out var id) && id == o.Security)?.Name ?? "?");
        }
        return new(rows, [.. refused.OrderBy(r => r.Row)], name, oversell?.Day);
    }

    private static Guid Synthetic(Dictionary<string, Guid> ids, FileTrade t)
    {
        var key = t.Isin ?? t.Wkn ?? "";
        return ids.TryGetValue(key, out var id) ? id : ids[key] = Guid.NewGuid();
    }

    private static bool Same(Trade e, FileTrade t, Guid? security)
    {
        if (e.Type != t.Type || e.SecurityId != security || e.Quantity != t.Quantity || e.Currency != t.Currency) return false;
        if (e.Source == "booking") return Math.Abs(e.Day.DayNumber - t.Day.DayNumber) <= BookingDays;
        return e.Day == t.Day && (e.Amount is null || t.Amount is null || e.Amount == t.Amount);
    }

    private static string Describe(FileTrade t) => string.Join(' ', new[] { t.Day.ToString("yyyy-MM-dd"), t.Type, t.Isin ?? t.Wkn ?? t.Name }.Where(x => !string.IsNullOrEmpty(x)));

    /// <summary>Within a day: buys and transfers in first, then splits, then sales, so that no write sees a sale before its pieces.</summary>
    public static IEnumerable<FileTrade> InOrder(IEnumerable<FileTrade> trades) =>
        trades.OrderBy(t => t.Day).ThenBy(t => t.Type switch { "buy" or "transfer_in" => 0, "split" => 1, "sell" or "transfer_out" => 2, _ => 3 }).ThenBy(t => t.Row);
}

/// <summary>A file read and waiting for the person's yes (the preview before the write): the file itself is never kept (ARCHITECTURE 5), only what it said, in memory, fifteen minutes, two per person.</summary>
public sealed record PendingDepotFile(Guid AccountId, string FileName, FileTrades File, DateTimeOffset At);

public sealed class DepotImportPending(TimeProvider time)
{
    private static readonly TimeSpan Lifetime = TimeSpan.FromMinutes(15);
    private readonly Dictionary<(Guid User, Guid Id), PendingDepotFile> _kept = [];

    public void Keep(Guid userId, Guid id, Guid accountId, string fileName, FileTrades file)
    {
        lock (_kept)
        {
            Sweep();
            while (_kept.Count(k => k.Key.User == userId) >= 2) _kept.Remove(_kept.Where(k => k.Key.User == userId).MinBy(k => k.Value.At).Key);
            _kept[(userId, id)] = new(accountId, fileName, file, time.GetUtcNow());
        }
    }

    public PendingDepotFile? Find(Guid userId, Guid id)
    {
        lock (_kept) { Sweep(); return _kept.GetValueOrDefault((userId, id)); }
    }

    public void Forget(Guid userId, Guid id)
    {
        lock (_kept) _kept.Remove((userId, id));
    }

    public void ForgetAll(Guid userId)
    {
        lock (_kept)
            foreach (var key in _kept.Keys.Where(k => k.User == userId).ToArray()) _kept.Remove(key);
    }

    private void Sweep()
    {
        var old = time.GetUtcNow() - Lifetime;
        foreach (var key in _kept.Where(k => k.Value.At < old).Select(k => k.Key).ToArray()) _kept.Remove(key);
    }
}
