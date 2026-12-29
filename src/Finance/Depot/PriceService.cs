using Base.Core;
using Finance.Jobs;
using Finance.Accounts;

namespace Finance.Depot;

/// <summary>
/// The job <c>prices</c> and "Kurse aktualisieren" (ARCHITECTURE 15.4): for the securities of <b>open positions</b> (a quantity above zero today, or a trade in the last 30 days) it finds the symbol by the ISIN once
/// and stores the days (the stalest security first) from the first day the security was held (at most 400 days on the first fetch), later from its newest stored day less 5 days, as <c>market</c> prices. The index fund the person chose to compare with is fetched too, back to the first trade of their depots. At most 50 securities a tick, a second
/// apart. A failure is a code kept on the security (never an exception text) and does not stop the next; the job as a whole fails only when everything it tried was unreachable, so the runner backs off. Nothing is
/// guessed: a security that could not be fetched stays priced with the newest price there is, for the days the book allows.
/// </summary>
public sealed class PriceService(PriceFeed feed, PriceConfig config, PricePace pace, SecurityStore securities, DepotStore depot, AccountStore accounts, TimeProvider time, ILogger<PriceService> log)
{
    public const int PerTick = 50, FirstFetchDays = 400, OverlapDays = 5, RecentTradeDays = 30, PerMinute = 6, AtOnce = 2;
    /// <summary>The oldest day the feed reads (<see cref="PriceFeed.ParseChart"/>).</summary>
    private static readonly DateOnly FeedStart = new(2000, 1, 1);
    private static readonly TimeSpan Window = TimeSpan.FromMinutes(1);

    private readonly SemaphoreSlim _gate = new(AtOnce, AtOnce);
    private readonly HashSet<Guid> _running = [];
    private Guid _after;        // the last person a tick reached (in memory: a restart begins at the first, which is fair enough for a job that runs every 12 hours)
    private readonly Dictionary<Guid, Queue<DateTimeOffset>> _recent = [];

    private DateOnly Today => DateOnly.FromDateTime(time.GetLocalNow().DateTime);

    /// <summary>
    /// Every person with a security, <b>starting after the one the last tick reached</b> so a budget of <see cref="PerTick"/> shared by all can never starve the same people at the end of a fixed order. A person who
    /// fails (an answer nobody expected, a database error) is logged by its type and the next is served: one hostile or broken answer never stops the job for everyone.
    /// </summary>
    public async Task RunAsync(CancellationToken ct)
    {
        if (await config.SourceAsync(ct) == PriceSettings.None) return;
        var (attempts, unreachable) = (0, 0);
        var people = (await securities.PeopleAsync(ct)).Order().ToList();
        var start = people.FindIndex(p => p.CompareTo(_after) > 0) is var i and >= 0 ? i : 0;
        foreach (var person in people.Skip(start).Concat(people.Take(start)))
        {
            if (attempts >= PerTick) break;
            _after = person;
            if (!await config.PersonWantsAsync(person, ct)) continue;
            try
            {
                var (a, u) = await FetchForAsync(person, PerTick - attempts, ct);
                (attempts, unreachable) = (attempts + a, unreachable + u);
            }
            catch (Exception e) when (e is not OperationCanceledException) { log.LogWarning("A price fetch for one person threw {Type}", e.GetType().Name); }
        }
        if (attempts > 0 && unreachable == attempts) throw new PriceException("prices.unreachable");
    }

    /// <summary>A person's action: at most 6 a minute, one at a time for the person and two for the installation; <c>409 prices.running</c> while one runs.</summary>
    public async Task<Result<int>> RefreshAsync(Guid userId, CancellationToken ct, JobProgress? progress = null)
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
        try { return (await FetchForAsync(userId, PerTick, ct, progress)).Attempts; }
        finally { _gate.Release(); lock (_running) _running.Remove(userId); }
    }

    private async Task<(int Attempts, int Unreachable)> FetchForAsync(Guid userId, int budget, CancellationToken ct, JobProgress? progress = null)
    {
        var (today, known) = (Today, (await securities.ListAsync(userId, ct)).ToDictionary(s => s.Id));
        var open = new Dictionary<Guid, DateOnly>();       // the security and the first day it was held
        DateOnly? firstTrade = null;
        foreach (var account in (await accounts.AllAsync(userId, ct)).Where(a => a.Kind == "depot"))
        {
            var (trades, snapshots) = (await depot.AllAsync(userId, account.Id, ct), await depot.SnapshotsAsync(userId, account.Id, ct));
            if (trades.Where(t => TradeTypes.MovesQuantity(t.Type)).Min(t => (DateOnly?)t.Day) is { } day && !(firstTrade < day)) firstTrade = day;
            foreach (var id in DepotPositions.Securities(trades, snapshots))
            {
                var held = DepotPositions.QuantityAt(id, today, trades, snapshots) is > 0m || trades.Any(t => t.SecurityId == id && t.Day >= today.AddDays(-RecentTradeDays));
                if (!held) continue;
                var first = trades.Where(t => t.SecurityId == id).Select(t => t.Day).Concat(snapshots.Where(s => s.Positions.Any(p => p.SecurityId == id)).Select(s => s.AsOf)).DefaultIfEmpty(today).Min();
                open[id] = open.TryGetValue(id, out var other) && other < first ? other : first;
            }
        }
        // the index fund the person compares with is no holding, and its prices go back to the first trade (a day that counts may be up to a week old)
        var (index, indexFrom) = (Guid.Empty, today);
        if (firstTrade is { } since && await config.IndexFundAsync(userId, ct) is { } fund && await securities.EnsureAsync(userId, fund.Isin, null, fund.Product, ct) is { Ok: true } made)
        {
            (index, known[made.Value.Id]) = (made.Value.Id, made.Value);
            indexFrom = Max(since.AddDays(-IndexCompare.PriceDays), FeedStart);
            open.TryAdd(index, since);
        }
        var (attempts, unreachable) = (0, 0);
        // the stalest first (one with no stored day at all is the stalest): a budget that ends inside a person's securities leaves the ones just fetched for the next tick, never the same ones at the end of a fixed order
        var newestDays = await securities.NewestMarketDaysAsync(userId, ct);
        foreach (var (id, firstHeld) in open.OrderBy(o => newestDays.TryGetValue(o.Key, out var d) ? d : DateOnly.MinValue).ThenBy(o => o.Key))
        {
            if (attempts >= budget || !known.TryGetValue(id, out var security)) continue;
            progress?.Step("securities", attempts + 1, Math.Min(open.Count, budget));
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
                var from = newestDays.TryGetValue(id, out var n) ? n.AddDays(-OverlapDays) : Max(firstHeld, today.AddDays(-FirstFetchDays));
                // older trades than the stored days reach: asked again from there. A fund younger than that answers from its first day, which costs the same one request
                if (id == index && !(await securities.OldestMarketDayAsync(userId, id, ct) <= indexFrom.AddDays(IndexCompare.PriceDays))) from = indexFrom;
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
