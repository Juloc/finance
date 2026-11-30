using Base.Core;
using Finance.Accounts;

namespace Finance.Depot;

/// <summary>
/// The job <c>prices</c> and "Kurse aktualisieren" (ARCHITECTURE 15.4): for the securities of <b>open positions</b> (a quantity above zero today, or a trade in the last 30 days) it finds the symbol by the ISIN once
/// and stores the days from the first day the security was held (at most 400 days on the first fetch), later from its newest stored day less 5 days, as <c>market</c> prices. At most 50 securities a tick, a second
/// apart. A failure is a code kept on the security (never an exception text) and does not stop the next; the job as a whole fails only when everything it tried was unreachable, so the runner backs off. Nothing is
/// guessed: a security that could not be fetched stays priced with the newest price there is, for the days the book allows.
/// </summary>
public sealed class PriceService(PriceFeed feed, PriceConfig config, PricePace pace, SecurityStore securities, DepotStore depot, AccountStore accounts, TimeProvider time)
{
    public const int PerTick = 50, FirstFetchDays = 400, OverlapDays = 5, RecentTradeDays = 30, PerMinute = 6, AtOnce = 2;
    private static readonly TimeSpan Window = TimeSpan.FromMinutes(1);

    private readonly SemaphoreSlim _gate = new(AtOnce, AtOnce);
    private readonly HashSet<Guid> _running = [];
    private readonly Dictionary<Guid, Queue<DateTimeOffset>> _recent = [];

    private DateOnly Today => DateOnly.FromDateTime(time.GetLocalNow().DateTime);

    public async Task RunAsync(CancellationToken ct)
    {
        if (await config.SourceAsync(ct) == PriceSettings.None) return;
        var (attempts, unreachable) = (0, 0);
        foreach (var person in await securities.PeopleAsync(ct))
        {
            if (attempts >= PerTick) break;
            if (!await config.PersonWantsAsync(person, ct)) continue;
            var (a, u) = await FetchForAsync(person, PerTick - attempts, ct);
            (attempts, unreachable) = (attempts + a, unreachable + u);
        }
        if (attempts > 0 && unreachable == attempts) throw new PriceException("prices.unreachable");
    }

    /// <summary>A person's action: at most 6 a minute, one at a time for the person and two for the installation; <c>409 prices.running</c> while one runs.</summary>
    public async Task<Result<int>> RefreshAsync(Guid userId, CancellationToken ct)
    {
        if (await config.SourceAsync(ct) == PriceSettings.None || !await config.PersonWantsAsync(userId, ct)) return Error.Invalid("prices.source_off", "The price source is switched off.");
        lock (_recent)
        {
            var (q, now) = (_recent.TryGetValue(userId, out var queue) ? queue : _recent[userId] = new(), time.GetUtcNow());
            while (q.Count > 0 && now - q.Peek() >= Window) q.Dequeue();
            if (q.Count >= PerMinute) return Error.TooMany(30);
            q.Enqueue(now);
        }
        lock (_running) if (!_running.Add(userId)) return Error.Conflict("prices.running", "A price refresh is running.");
        if (!await _gate.WaitAsync(0, CancellationToken.None))
        {
            lock (_running) _running.Remove(userId);
            return Error.TooMany(10);
        }
        try { return (await FetchForAsync(userId, PerTick, ct)).Attempts; }
        finally { _gate.Release(); lock (_running) _running.Remove(userId); }
    }

    private async Task<(int Attempts, int Unreachable)> FetchForAsync(Guid userId, int budget, CancellationToken ct)
    {
        var (today, known) = (Today, (await securities.ListAsync(userId, ct)).ToDictionary(s => s.Id));
        var open = new Dictionary<Guid, DateOnly>();       // the security and the first day it was held
        foreach (var account in (await accounts.AllAsync(userId, ct)).Where(a => a.Kind == "depot"))
        {
            var (trades, snapshots) = (await depot.AllAsync(userId, account.Id, ct), await depot.SnapshotsAsync(userId, account.Id, ct));
            foreach (var id in DepotPositions.Securities(trades, snapshots))
            {
                var held = DepotPositions.QuantityAt(id, today, trades, snapshots) is > 0m || trades.Any(t => t.SecurityId == id && t.Day >= today.AddDays(-RecentTradeDays));
                if (!held) continue;
                var first = trades.Where(t => t.SecurityId == id).Select(t => t.Day).Concat(snapshots.Where(s => s.Positions.Any(p => p.SecurityId == id)).Select(s => s.AsOf)).DefaultIfEmpty(today).Min();
                open[id] = open.TryGetValue(id, out var other) && other < first ? other : first;
            }
        }
        var (attempts, unreachable) = (0, 0);
        foreach (var (id, firstHeld) in open.OrderBy(o => o.Key))
        {
            if (attempts >= budget || !known.TryGetValue(id, out var security)) continue;
            if (attempts++ > 0 && pace.Gap > TimeSpan.Zero) await Task.Delay(pace.Gap, time, ct);
            try
            {
                var symbol = security.PriceSymbol;
                if (symbol is null)
                {
                    if (security.Isin is null) throw new PriceException("prices.not_found");      // the source is asked by ISIN only
                    symbol = await feed.FindSymbolAsync(security.Isin, ct);
                    await securities.SetOutcomeAsync(userId, id, symbol, null, ct);
                    await Task.Delay(pace.Gap, time, ct);
                }
                var newest = await securities.NewestMarketDayAsync(userId, id, ct);
                var from = newest is { } n ? n.AddDays(-OverlapDays) : Max(firstHeld, today.AddDays(-FirstFetchDays));
                var rows = await feed.ChartAsync(symbol, from, today, ct);
                await securities.StorePricesAsync(userId, id, rows, "market", ct);
                await securities.SetOutcomeAsync(userId, id, null, null, ct);
            }
            catch (PriceException e)
            {
                if (e.Code == "prices.unreachable") unreachable++;
                await securities.SetOutcomeAsync(userId, id, null, e.Code, ct);
            }
        }
        return (attempts, unreachable);

        static DateOnly Max(DateOnly a, DateOnly b) => a > b ? a : b;
    }
}
