using Base.Core;
using Base.Data;
using Finance.Logic;
using Finance.Accounts;
using Finance.Audit;
using Finance.Banks.FinTs;
using Finance.Bookings;
using Finance.Rates;
using Npgsql;

namespace Finance.Depot;

public sealed record PriceView(string Price, string Currency, DateOnly Day, string Source, bool Stale);
public sealed record PositionView(Guid SecurityId, string? Isin, string? Wkn, string Name, string? Quantity, string Unexplained, bool Overexplained, PriceView? Price, string? Value, string? ValueCurrency,
    string? CostPrice, string? Gain, string? PriceError, string? CostMissing = null);
public sealed record DepotView(Guid AccountId, string Name, string Institution, string Currency, DateOnly On, DateOnly? LastReport, TotalDto Value, IReadOnlyList<PositionView> Positions, IReadOnlyList<UnassignedView> Unassigned);
/// <summary>A holding the bank named without a number a security is known by (or without a quantity): shown, never part of the value.</summary>
public sealed record UnassignedView(string Name, string? Quantity, string? Value, string? ValueCurrency);
public sealed record DepotSummary(Guid AccountId, string Name, string Institution, string Currency, DateOnly? LastReport, int Positions, TotalDto Value, bool FromBalance)
{
    /// <summary>The oldest day of an old price in <see cref="Value"/>.</summary>
    public DateOnly? PriceOf { get; init; }
}
public sealed record ProposalView(Guid BookingId, DateOnly Day, string Text, Guid SecurityId, string SecurityName, string Gross, string Currency, string? Quantity, bool Confident);

/// <summary>Everything the positions of every depot of a person are made of, read once (the net worth and its history need the same): a fixed number of trips, whatever the number of depots.</summary>
/// <summary>The rows of one person that the page of a depot computes from (<see cref="DepotService.ReadPageAsync"/>).</summary>
public sealed record DepotRead(DepotHoldings Held, IReadOnlyList<Security> Securities, IReadOnlyList<Account> Accounts, HashSet<Guid> Dismissed,
    List<(Guid Id, DateOnly Day, decimal Amount, string Currency, string Text)> Candidates);

public sealed record DepotHoldings(IReadOnlyDictionary<Guid, Security> Known, PriceBook Book, ILookup<Guid, Trade> Trades, ILookup<Guid, Snapshot> Snapshots)
{
    /// <summary>The depot has a trade or a snapshot: its value comes from its positions.</summary>
    public bool Has(Guid accountId) => Trades.Contains(accountId) || Snapshots.Contains(accountId);
}

/// <summary>
/// The depot as a whole (ARCHITECTURE 15.4): the snapshots made from the bank's reports, the positions with their prices and values, the proposals from the giro bookings, the performance, and the sources the net
/// worth adds up. A position is computed when asked (<see cref="DepotPositions"/>): nothing of it is stored but the bank's snapshot and the person's trades.
/// </summary>
public sealed class DepotService(NpgsqlDataSource db, DepotStore depot, SecurityStore securities, FinTsStore reports, AccountStore accounts, BookingStore bookings, RateStore rates, ReportCurrency report,
    AppAuditStore audit, TimeProvider time, ILogger<DepotService> log, PersonDay days)
{
    private DateOnly Today => days.Today;

    // ---- the snapshots made from the bank's reports (the runner job)

    /// <summary>
    /// The job <c>depot_snapshots</c>: at most 20 unread reports, oldest first, each into a snapshot of its capture day in one transaction with the person's lock and the depot's. A holding is a security by ISIN (WKN
    /// when there is none); <b>a holding with neither, or with no quantity to read, stands beside the snapshot as not assigned</b> (shown, counted, and named by the value it is missing from); the bank's price becomes a <c>bank</c> price row (<see cref="HoldingPrice"/>: a bond priced in percent
    /// is priced per unit of its nominal), and a holding with a market value and no price gets the value over the quantity. A report of the same day replaces that day's positions. <b>A report that gives no usable
    /// holding makes no snapshot</b> (an empty one would value the depot at 0 and call it complete): it is marked read with its problem and the net worth names the depot until a later report makes a snapshot. A report
    /// that cannot be read is marked read anyway (it would fail at every tick), and the raw report stays for the last-10 rule; a database that did not answer is no unreadable report: it is read at a later tick. Only
    /// counts are logged.
    /// </summary>
    public async Task ReadReportsAsync(CancellationToken ct)
    {
        foreach (var report in await reports.NextUnreadReportsAsync(20, ct))
        {
            var (made, apart) = (0, new List<Unassigned>());
            try
            {
                var holdings = report.Body is null ? [] : Mt535Parser.Parse(report.Body);
                using var zone = days.As(await days.ZoneOfAsync(report.UserId, ct));
                await db.InTransactionAsync(async (conn, tx) =>
                {
                    apart.Clear();
                    await PersonLock.TakeAsync(conn, tx, report.UserId, ct);
                    await conn.ExecAsync(tx, AccountLock.Sql, ct, report.AccountId);
                    var asOf = days.DayOf(report.CapturedAt);
                    var positions = new Dictionary<Guid, SnapPosition>();
                    // a block the parser made nothing of has neither a name nor a number: still one holding of the bank
                    for (var i = report.Body is null ? 0 : Mt535Parser.Count(report.Body) - holdings.Count; i > 0; i--) apart.Add(new("", null, null, null));
                    foreach (var h in holdings)
                    {
                        if (h.QuantityRead && h.Quantity == 0m) continue;      // the bank says it holds none of it: nothing is missing
                        string? isin = Isin.HasShape(h.Isin) ? h.Isin : null, wkn = Isin.IsWkn(h.Wkn) ? h.Wkn : null;
                        if ((isin is null && wkn is null) || h.Quantity <= 0m) { apart.Add(Apart(h)); continue; }
                        var security = await securities.FindOrCreateAsync(conn, tx, report.UserId, isin, wkn, h.Name.Trim() is { Length: > 0 } n ? n[..Math.Min(n.Length, 200)] : isin ?? wkn!, ct);
                        if (!security.Ok) { apart.Add(Apart(h)); continue; }
                        var (price, priceCurrency) = HoldingPrice(h);
                        var mine = new SnapPosition(security.Value.Id, h.Quantity, price, priceCurrency, h.PriceDate ?? asOf, h.MarketValue, h.MarketValueCurrency, h.CostPrice, h.CostCurrency);
                        positions[mine.SecurityId] = positions.TryGetValue(mine.SecurityId, out var again) ? mine with { Quantity = again.Quantity + mine.Quantity, MarketValue = null, CostPrice = null } : mine;
                    }
                    // a statement that says itself that the depot holds nothing is an empty depot: its empty snapshot is written (the value is 0, and complete). Any other report that gave no holding stays missing
                    var holdsNothing = report.Body is not null && Mt535Parser.StatesNoHoldings(report.Body);
                    if (positions.Count == 0 && !holdsNothing)
                    {
                        await FinTsStore.MarkReadAsync(conn, tx, report.UserId, report.Id, time.GetUtcNow(), report.Body is null ? "unreadable" : "empty", ct);
                        return;
                    }
                    var snapshot = await conn.Cmd(tx, "select id from depot_snapshots where user_id = $1 and account_id = $2 and as_of = $3", report.UserId, report.AccountId, asOf).ExecuteScalarAsync(ct) as Guid?;
                    if (snapshot is { } existing)
                    {
                        await conn.ExecAsync(tx, "delete from depot_snapshot_positions where user_id = $1 and snapshot_id = $2", ct, report.UserId, existing);
                        await conn.ExecAsync(tx, "delete from depot_snapshot_unassigned where user_id = $1 and snapshot_id = $2", ct, report.UserId, existing);
                        await conn.ExecAsync(tx, "update depot_snapshots set report_id = $3, captured_at = $4 where user_id = $1 and id = $2", ct, report.UserId, existing, report.Id, report.CapturedAt);
                    }
                    else
                    {
                        snapshot = Ids.New();
                        await conn.ExecAsync(tx, "insert into depot_snapshots (id, user_id, account_id, as_of, report_id, captured_at) values ($1, $2, $3, $4, $5, $6)", ct, snapshot, report.UserId, report.AccountId, asOf, report.Id, report.CapturedAt);
                    }
                    foreach (var p in positions.Values)
                    {
                        await conn.ExecAsync(tx,
                            """
                            insert into depot_snapshot_positions (snapshot_id, user_id, security_id, quantity, price, price_currency, price_day, market_value, value_currency, cost_price, cost_currency)
                            values ($1, $2, $3, $4, $5, $6, $7, $8, $9, $10, $11)
                            """, ct, snapshot, report.UserId, p.SecurityId, p.Quantity, p.Price, p.PriceCurrency, p.PriceDay, p.MarketValue, p.ValueCurrency, p.CostPrice, p.CostCurrency);
                        if (p.Price is > 0m && p.PriceCurrency is { Length: 3 } c && c.All(char.IsAsciiLetterUpper))
                            await conn.ExecAsync(tx,
                                """
                                insert into security_prices (user_id, security_id, day, source, price, currency) values ($1, $2, $3, 'bank', $4, $5)
                                on conflict (security_id, day, source) do update set price = excluded.price, currency = excluded.currency
                                """, ct, report.UserId, p.SecurityId, p.PriceDay ?? asOf, p.Price, c);
                    }
                    foreach (var u in apart)
                        await conn.ExecAsync(tx, "insert into depot_snapshot_unassigned (id, user_id, snapshot_id, name, quantity, market_value, value_currency) values ($1, $2, $3, $4, $5, $6, $7)", ct,
                            Ids.New(), report.UserId, snapshot, u.Name, u.Quantity, u.MarketValue, u.ValueCurrency);
                    made = positions.Count;
                    await FinTsStore.MarkReadAsync(conn, tx, report.UserId, report.Id, time.GetUtcNow(), null, ct);
                }, ct);
            }
            catch (NpgsqlException e) when (e.IsTransient)
            {
                log.LogWarning("A depot report waits for the next run: the database did not answer ({Type})", e.GetType().Name);
                return;
            }
            catch (Exception e) when (e is not OperationCanceledException)
            {
                // an unreadable report: counted, marked read, never retried; nothing of its text is logged
                log.LogWarning("A depot report could not be read: {Type}", e.GetType().Name);
                await db.ExecAsync("update bank_raw_reports set read_at = $3, read_problem = 'unreadable' where user_id = $1 and id = $2 and read_at is null", ct, report.UserId, report.Id, time.GetUtcNow());
            }
            log.LogInformation("A depot report was read: {Positions} position(s), {Apart} not assigned", made, apart.Count);
        }
    }

    private static Unassigned Apart(FinTsHolding h)
    {
        var name = h.Name.Trim();
        return new(name[..Math.Min(name.Length, 200)], h.QuantityRead ? h.Quantity : null, h.MarketValue, h.MarketValueCurrency is { Length: 3 } c ? c : null);
    }

    /// <summary>
    /// The bank's price of a holding as <b>a price per unit</b> with its currency. A price in currency is taken as it is. A bond is priced in percent of its nominal (and its quantity is the nominal): the unit price
    /// is then the market value over the nominal, else the percentage over 100 in the market value's currency; with neither currency there is no price (a percentage has none of its own, and one is never guessed).
    /// A holding with no price but a market value gets the value over the quantity.
    /// </summary>
    public static (decimal? Price, string? Currency) HoldingPrice(FinTsHolding h)
    {
        var valueCurrency = h.MarketValueCurrency is { Length: 3 } c ? c : null;
        if (h.PricePercent)
            return h.MarketValue is > 0m && valueCurrency is not null ? (h.MarketValue / h.Quantity, valueCurrency)
                : h.Price is > 0m && valueCurrency is not null ? (h.Price / 100m, valueCurrency) : (null, null);
        if (h.Price is > 0m) return (h.Price, h.PriceCurrency ?? h.MarketValueCurrency);
        return h.MarketValue is > 0m && valueCurrency is not null ? (h.MarketValue / h.Quantity, valueCurrency) : (null, h.MarketValueCurrency);
    }

    // ---- positions and values

    /// <summary>An amount as text without trailing zeros: a figure computed from a quantity and a price carries the scale of its factors.</summary>
    private static string Plain(decimal d) => MoneyJson.Text(d / 1.0000000000000000000000000000m);

    private sealed record Ctx(IReadOnlyList<Trade> Trades, IReadOnlyList<Snapshot> Snapshots);

    private async Task<Ctx> LoadAsync(Guid userId, Guid accountId, CancellationToken ct) => new(await depot.AllAsync(userId, accountId, ct), await depot.SnapshotsAsync(userId, accountId, ct));

    /// <summary>
    /// The positions of a depot at the end of a day with their prices, values and cost; the figures of a security that cannot be valued say why. A security whose quantity is unknown (the walk went below zero) is
    /// returned apart, to be named by every total, never left out silently. <paramref name="rates"/> null leaves the cost out (the net worth does not need it); with it, <b>the cost is in the price's currency</b>:
    /// every buy is converted at its own day's rate, and a missing rate leaves the cost and the gain out and says which currency (<see cref="PositionView.CostMissing"/>), never a gain across two currencies.
    /// </summary>
    private static (List<PositionView> Positions, List<(Security Security, decimal Quantity, PricePoint? Price)> Raw, List<Security> Unknown) Build(Ctx ctx, DateOnly day, IReadOnlyDictionary<Guid, Security> known, PriceBook book, RateBook? rates, string accountCurrency)
    {
        var (views, raw, unknown) = (new List<PositionView>(), new List<(Security, decimal, PricePoint?)>(), new List<Security>());
        foreach (var id in DepotPositions.Securities(ctx.Trades, ctx.Snapshots))
        {
            if (!known.TryGetValue(id, out var security)) continue;
            var at = DepotPositions.At(id, day, ctx.Trades, ctx.Snapshots);
            if (at.Quantity is not { } q) { unknown.Add(security); views.Add(new(id, security.Isin, security.Wkn, security.Name, null, MoneyJson.Text(at.Unexplained), at.Overexplained, null, null, null, null, null, security.PriceError)); continue; }
            if (q == 0m) continue;
            var price = book.At(id, day);
            string? value = null, valueCurrency = null, cost = null, gain = null, costMissing = null;
            if (price is not null) { (value, valueCurrency) = (Plain(decimal.Round(q * price.Price, Money.Digits(price.Currency), MidpointRounding.AwayFromZero)), price.Currency); }
            if (rates is not null)
            {
                // the cost per piece in the price's currency (else the depot's): the ledger's average when it explains the whole position, else the bank's figure; unknown stays unknown (never 0, never the price)
                var target = price?.Currency ?? accountCurrency;
                Conversion Convert(decimal amount, string from, DateOnly d) => rates.Convert(amount, from, target, d);
                var ledger = at.Unexplained == 0m ? DepotLedger.AverageCost(id, day, ctx.Trades, Convert) : null;
                decimal? perPiece = ledger?.PerPiece;
                costMissing = ledger?.MissingRate;
                if (ledger?.PerPiece is null && costMissing is null && ctx.Snapshots.Where(s => s.AsOf <= day).MaxBy(s => s.AsOf) is { } snap && snap.Positions.FirstOrDefault(p => p.SecurityId == id) is { CostPrice: { } cp, CostCurrency: { } cc })
                {
                    var converted = Convert(cp, cc, snap.AsOf);
                    (perPiece, costMissing) = (converted.Value?.Amount, converted.MissingCurrency);
                }
                if (perPiece is { } per)
                {
                    cost = Plain(Math.Round(per, 6, MidpointRounding.AwayFromZero));
                    if (price is not null) gain = Plain(decimal.Round(q * (price.Price - per), Money.Digits(price.Currency), MidpointRounding.AwayFromZero));
                }
            }
            views.Add(new(id, security.Isin, security.Wkn, security.Name, MoneyJson.Text(q), MoneyJson.Text(at.Unexplained), at.Overexplained, price is null ? null : new(MoneyJson.Text(price.Price), price.Currency, price.Day, price.Source, price.Stale), value, valueCurrency, cost, gain, security.PriceError, costMissing));
            raw.Add((security, q, price));
        }
        return ([.. views.OrderBy(v => SecurityName.Readable(v.Name), StringComparer.CurrentCultureIgnoreCase)], raw, unknown);
    }

    /// <summary>The rates a depot's own figures need on a day: every currency of its trades, of the bank's cost figures and of the prices of its securities, from its first day on.</summary>
    private Task<RateBook> RatesForAsync(Ctx ctx, PriceBook book, string accountCurrency, string currency, DateOnly day, CancellationToken ct) =>
        rates.LoadAsync(ctx.Trades.Select(t => t.Currency).Concat(ctx.Snapshots.SelectMany(s => s.Positions).Select(p => p.CostCurrency ?? accountCurrency))
            .Concat(book.Currencies(DepotPositions.Securities(ctx.Trades, ctx.Snapshots))).Append(accountCurrency).Append(currency),
            ctx.Trades.Select(t => t.Day).Concat(ctx.Snapshots.Select(s => s.AsOf)).Append(day).Min(), day, ct);

    private static TotalDto Total(IEnumerable<(Security Security, decimal Quantity, PricePoint? Price)> raw, IEnumerable<Security> unknown, IEnumerable<Unassigned> apart, RateBook rates, string currency, DateOnly day)
    {
        var sum = new Sum(currency);
        foreach (var (security, q, price) in raw)
            if (price is null) sum.Leave("price:" + SecurityName.Readable(security.Name)); else sum.Add(rates.Convert(q * price.Price, price.Currency, currency, day));
        foreach (var security in unknown) sum.Leave("quantity:" + SecurityName.Readable(security.Name));
        foreach (var u in apart) sum.Leave(u.Gap);
        return TotalDto.From(sum.Total());
    }

    /// <summary>
    /// What the page of a depot computes from, read once in one trip and handed to <see cref="ListAsync"/>, <see cref="GetAsync"/>, <see cref="ProposalsAsync"/> and <see cref="PerformanceAsync"/>, which else each read it
    /// again. It lives for one call and holds one person's rows.
    /// </summary>
    public static async Task<DepotRead> ReadPageAsync(SqlScope sql, Guid userId, CancellationToken ct)
    {
        var batch = sql.Batch();
        var securities = SecurityStore.AddList(batch, userId);
        var prices = SecurityStore.AddPrices(batch, userId);
        var trades = DepotStore.AddAllOfPerson(batch, userId);
        var snapshots = DepotStore.AddSnapshots(batch, userId);
        var accounts = AccountStore.AddAll(batch, userId);
        var dismissed = DepotStore.AddDismissed(batch, userId);
        var candidates = BookingStore.AddSecurityCandidates(batch, userId);
        await batch.RunAsync(ct);
        var held = new DepotHoldings(securities.Items.ToDictionary(x => x.Id), new PriceBook(prices.Items), trades.Items.ToLookup(t => t.AccountId), snapshots().ToLookup(x => x.AccountId));
        return new(held, securities.Items, accounts.Items, [.. dismissed.Items], candidates.Items);
    }

    private async Task<Ctx> CtxAsync(Guid userId, Guid accountId, DepotRead? read, CancellationToken ct) => read is null ? await LoadAsync(userId, accountId, ct) : Of(read.Held, accountId);
    private async Task<Account?> AccountAsync(Guid userId, Guid accountId, DepotRead? read, CancellationToken ct) => read is null ? await accounts.FindAsync(userId, accountId, ct) : read.Accounts.FirstOrDefault(a => a.Id == accountId);
    private async Task<IReadOnlyList<Security>> SecuritiesAsync(Guid userId, DepotRead? read, CancellationToken ct) => read is null ? await securities.ListAsync(userId, ct) : read.Securities;
    private async Task<PriceBook> BookAsync(Guid userId, DepotRead? read, CancellationToken ct) => read is null ? await securities.BookAsync(userId, ct) : read.Held.Book;

    public async Task<List<DepotSummary>> ListAsync(Guid userId, string? requested, CancellationToken ct, DepotRead? read = null)
    {
        var currency = await report.ResolveAsync(userId, requested, ct);
        var (today, known) = (Today, (await SecuritiesAsync(userId, read, ct)).ToDictionary(s => s.Id));
        var book = await BookAsync(userId, read, ct);
        var result = new List<DepotSummary>();
        var all = (read?.Accounts ?? await accounts.AllAsync(userId, ct)).Where(a => a.Kind == "depot" && a.IsActive).ToList();
        var withPositions = read is null ? (await depot.AccountsWithPositionsAsync(userId, ct)).ToHashSet() : all.Where(a => read.Held.Has(a.Id)).Select(a => a.Id).ToHashSet();
        foreach (var a in all)
        {
            var ctx = await CtxAsync(userId, a.Id, read, ct);
            var (views, raw, unknown) = Build(ctx, today, known, book, null, a.Currency);
            var rateBook = await rates.LoadAsync(raw.Where(r => r.Price is not null).Select(r => r.Price!.Currency).Append(currency), today, today, ct);
            result.Add(new(a.Id, a.Name, a.Institution, a.Currency, ctx.Snapshots.MaxBy(s => s.AsOf)?.AsOf, views.Count, Total(raw, unknown, Unassigned.On(ctx.Snapshots, today), rateBook, currency, today), !withPositions.Contains(a.Id)) { PriceOf = OldestStale(raw.Select(r => r.Price)) });
        }
        return result;
    }

    public async Task<DepotView?> GetAsync(Guid userId, Guid accountId, DateOnly? on, string? requested, CancellationToken ct, DepotRead? read = null)
    {
        if (await AccountAsync(userId, accountId, read, ct) is not { Kind: "depot" } account) return null;
        var (day, currency) = (on ?? Today, await report.ResolveAsync(userId, requested, ct));
        var known = (await SecuritiesAsync(userId, read, ct)).ToDictionary(s => s.Id);
        var ctx = await CtxAsync(userId, accountId, read, ct);
        var book = await BookAsync(userId, read, ct);
        var rateBook = await RatesForAsync(ctx, book, account.Currency, currency, day, ct);
        var (views, raw, unknown) = Build(ctx, day, known, book, rateBook, account.Currency);
        var apart = Unassigned.On(ctx.Snapshots, day);
        return new(accountId, account.Name, account.Institution, account.Currency, day, ctx.Snapshots.MaxBy(s => s.AsOf)?.AsOf, Total(raw, unknown, apart, rateBook, currency, day), views,
            [.. apart.Select(u => new UnassignedView(u.Name, u.Quantity is { } q ? MoneyJson.Text(q) : null, u.MarketValue is { } v ? MoneyJson.Text(v) : null, u.ValueCurrency))]);
    }

    /// <summary>The oldest day of a price a figure was made with that is no longer fresh; null when every price is.</summary>
    private static DateOnly? OldestStale(IEnumerable<PricePoint?> prices) => prices.Where(p => p is { Stale: true }).Min(p => (DateOnly?)p!.Day);

    // ---- what the net worth adds up

    /// <summary>
    /// The value sources of the depots that have positions (a trade or a snapshot), by account: one per currency the prices are in, an amount of 0 when everything was sold, and a part with no amount, named by the
    /// security, for a position without a price. A depot with none of this is not in the answer: its entered balance is its fallback ("von Hand"), <b>never both</b> (P1-7).
    /// </summary>
    public async Task<Dictionary<Guid, List<Wealth.SourceValue>>> SourcesAsync(Guid userId, IReadOnlyList<Account> depots, CancellationToken ct, DepotHoldings? held = null)
    {
        var result = new Dictionary<Guid, List<Wealth.SourceValue>>();
        if (depots.Count == 0) return result;
        var today = Today;
        held ??= await ReadAsync(userId, ct);
        foreach (var a in depots.Where(a => held.Has(a.Id)))
        {
            var ctx = Of(held, a.Id);
            var (_, raw, unknown) = Build(ctx, today, held.Known, held.Book, null, a.Currency);
            var list = raw.Where(r => r.Price is not null).GroupBy(r => r.Price!.Currency).OrderBy(g => g.Key, StringComparer.Ordinal)
                .Select(g => new Wealth.SourceValue("depot", "depots", a.Id, null, null, a.Name, g.Key, g.Sum(r => r.Quantity * r.Price!.Price)) { PriceOf = OldestStale(g.Select(r => r.Price)) }).ToList();
            list.AddRange(raw.Where(r => r.Price is null).Select(r => new Wealth.SourceValue("depot", "depots", a.Id, null, null, a.Name, a.Currency, null, "price:" + SecurityName.Readable(r.Security.Name))));
            list.AddRange(unknown.Select(u => new Wealth.SourceValue("depot", "depots", a.Id, null, null, a.Name, a.Currency, null, "quantity:" + SecurityName.Readable(u.Name))));
            list.AddRange(Unassigned.On(ctx.Snapshots, today).Select(u => new Wealth.SourceValue("depot", "depots", a.Id, null, null, a.Name, a.Currency, null, u.Gap)));
            if (list.Count == 0) list.Add(new("depot", "depots", a.Id, null, null, a.Name, a.Currency, 0m));
            result[a.Id] = list;
        }
        return result;
    }

    /// <summary>What every depot of the person is made of, once: a caller that needs it twice (today and the history) hands it to both.</summary>
    public async Task<DepotHoldings> ReadAsync(Guid userId, CancellationToken ct) => new((await securities.ListAsync(userId, ct)).ToDictionary(x => x.Id), await securities.BookAsync(userId, ct),
        (await depot.AllOfPersonAsync(userId, ct)).ToLookup(t => t.AccountId), (await depot.SnapshotsAsync(userId, null, ct)).ToLookup(x => x.AccountId));

    private static Ctx Of(DepotHoldings held, Guid accountId) => new([.. held.Trades[accountId]], [.. held.Snapshots[accountId]]);

    /// <summary>
    /// The depots whose newest report gave no snapshot (it named no usable holding, or did not open) and that no later snapshot covers: one part with no amount, named by the depot, so the total reads incomplete
    /// instead of the depot reading as 0 or as its older positions (ARCHITECTURE 15.4). It adds nothing to the sum and merges into the depot's own row when the day is measured.
    /// </summary>
    public async Task<List<Wealth.SourceValue>> ReportGapsAsync(Guid userId, IReadOnlyList<Account> depots, CancellationToken ct)
    {
        if (depots.Count == 0) return [];
        var open = await reports.DepotsWithUnreadReportAsync(userId, ct);
        return [.. depots.Where(a => open.Contains(a.Id)).Select(a => new Wealth.SourceValue("depot", "depots", a.Id, null, null, a.Name, a.Currency, null, "report:" + a.Name))];
    }

    /// <summary>The value of a depot on any day, for the history: the positions of that day times the price of that day, by price currency; what could not be priced is named. What the bank's report could not assign is named by today's value only: it is no reason to leave every day of the line empty.</summary>
    public async Task<Dictionary<Guid, DepotValuer>> ValuersAsync(Guid userId, IReadOnlyList<Account> depots, CancellationToken ct, DepotHoldings? held = null)
    {
        var result = new Dictionary<Guid, DepotValuer>();
        if (depots.Count == 0) return result;
        held ??= await ReadAsync(userId, ct);
        foreach (var a in depots.Where(a => held.Has(a.Id)))
            result[a.Id] = new([.. held.Trades[a.Id]], [.. held.Snapshots[a.Id]], held.Known, held.Book, a.Currency);
        return result;
    }

    // ---- proposals from the giro bookings

    public async Task<List<ProposalView>> ProposalsAsync(Guid userId, Guid accountId, CancellationToken ct, DepotRead? read = null) =>
        [.. (await MatchesAsync(userId, accountId, ct, read)).Select(x => new ProposalView(x.M.BookingId, x.M.Day, x.Text, x.M.SecurityId, x.Name, MoneyJson.Text(x.M.Gross), x.M.Currency, x.M.Quantity is { } q ? MoneyJson.Text(Math.Round(q, 8)) : null, x.M.Confident))];

    private async Task<List<(Proposal M, string Text, string Name)>> MatchesAsync(Guid userId, Guid accountId, CancellationToken ct, DepotRead? read = null)
    {
        if (await AccountAsync(userId, accountId, read, ct) is not { Kind: "depot" }) return [];
        var (candidates, all, book) = (read?.Candidates ?? await bookings.SecurityCandidatesAsync(userId, ct), await SecuritiesAsync(userId, read, ct), await BookAsync(userId, read, ct));
        // a fund that is there only to be compared with is nothing the person holds: no booking is read as its purchase
        List<Trade> ledger = read is null ? await depot.AllOfPersonAsync(userId, ct) : [.. read.Held.Trades.SelectMany(g => g)];
        var used = DepotPositions.Securities(ledger, read is null ? await depot.SnapshotsAsync(userId, null, ct) : [.. read.Held.Snapshots.SelectMany(g => g)]).ToHashSet();
        var known = all.Where(s => !IndexFunds.OnlyCompared(s, used)).ToList();
        var done = read is null ? await depot.BookedTradesAsync(userId, ct) : ledger.Where(t => t.BookingId is not null).Select(t => t.BookingId!.Value).ToHashSet();
        var dismissed = read?.Dismissed ?? await depot.DismissedAsync(userId, ct);
        var ctx = await CtxAsync(userId, accountId, read, ct);
        var holdings = new Dictionary<Guid, (decimal, decimal?)>();
        foreach (var id in DepotPositions.Securities(ctx.Trades, ctx.Snapshots))
            if (DepotPositions.QuantityAt(id, Today, ctx.Trades, ctx.Snapshots) is { } q and > 0m)
                holdings[id] = (q, ctx.Snapshots.MaxBy(s => s.AsOf)?.Positions.FirstOrDefault(p => p.SecurityId == id)?.CostPrice);
        var text = candidates.ToDictionary(c => c.Id, c => c.Text);
        var matches = BookingMatcher.Match([.. candidates.Where(c => !done.Contains(c.Id) && !dismissed.Contains(c.Id)).Select(c => new BookingCandidate(c.Id, c.Day, c.Amount, c.Currency, c.Text))],
            [.. known.Select(s => new SecurityCandidate(s.Id, s.Isin, s.Wkn))], (s, d) => book.At(s, d) is { } p && d.DayNumber - p.Day.DayNumber <= PriceBook.GuessDays ? p.Price : null, holdings);
        var names = known.ToDictionary(s => s.Id, s => s.Name);
        return [.. matches.Select(m => (m, TextOf(text[m.BookingId]), names[m.SecurityId]))];
    }

    private static string TextOf(string raw) => System.Text.RegularExpressions.Regex.Replace(System.Text.RegularExpressions.Regex.Replace(raw, @"\?\d{2}", ""), @"\s+", " ").Trim();

    /// <summary>Makes the trades the person said yes to: one per booking (<c>source = booking</c>), all in the caller's transaction, the quantity of the proposal or the one typed. A proposal with no quantity and none typed is refused.</summary>
    public async Task<Result<int>> AcceptAsync(IWriteDb w, Guid userId, Guid accountId, IReadOnlyList<(Guid BookingId, decimal? Quantity)> chosen, CancellationToken ct)
    {
        var proposals = (await MatchesAsync(userId, accountId, ct)).ToDictionary(x => x.M.BookingId, x => x.M);
        var made = 0;
        foreach (var (bookingId, typed) in chosen)
        {
            if (!proposals.TryGetValue(bookingId, out var p)) return Error.NotFound();
            var quantity = typed ?? p.Quantity;
            if (quantity is not > 0m) return Error.Invalid("depot.quantity_required", "The number of pieces is needed.");
            var trade = await depot.AddAsync(w, userId, accountId, new(p.SecurityId, "buy", p.Day, quantity, null, p.Gross, 0m, 0m, p.Currency, null, ""), "booking", bookingId, ct);
            if (!trade.Ok) return trade.Error!;
            made++;
        }
        await audit.AddAsync(w, userId, "depot.proposals_accepted", accountId, new Dictionary<string, string> { ["count"] = made.ToString() }, ct);
        return made;
    }

    // ---- performance

    private static List<Guid> IdsOf(Ctx ctx) => [.. DepotPositions.Securities(ctx.Trades, ctx.Snapshots)];

    /// <summary>The securities of a depot at the end of a day in one currency; null when one of them is unknown, unpriced or has no rate.</summary>
    private static decimal? ValueOf(Ctx ctx, IReadOnlyList<Guid> ids, DateOnly day, PriceBook book, Func<decimal, string, DateOnly, decimal?> convert)
    {
        decimal total = 0;
        foreach (var id in ids)
        {
            if (DepotPositions.QuantityAt(id, day, ctx.Trades, ctx.Snapshots) is not { } q) return null;
            if (q == 0m) continue;
            if (book.At(id, day) is not { } price || convert(q * price.Price, price.Currency, day) is not { } v) return null;
            total += v;
        }
        return total;
    }

    /// <summary>
    /// What a flow is (the one definition, for the returns and the comparison with an index): a buy with its fees enters, a sale less fees and taxes and a transfer at that day's price move money, a dividend is a
    /// return and stands apart. <c>Incomplete</c>: a flow that cannot be priced or converted.
    /// </summary>
    private static (List<DatedCashFlow> Flows, List<DatedCashFlow> Dividends, bool Incomplete) FlowsOf(Ctx ctx, IReadOnlyList<Guid> ids, DateOnly from, DateOnly to, PriceBook book, Func<decimal, string, DateOnly, decimal?> convert)
    {
        var (flows, dividends, incomplete) = (new List<DatedCashFlow>(), new List<DatedCashFlow>(), false);
        foreach (var t in ctx.Trades.Where(t => t.Day >= from && t.Day <= to && (t.SecurityId is null ? false : ids.Contains(t.SecurityId.Value))))
        {
            decimal? flow = null;
            switch (t.Type)
            {
                case "buy" or "sell":
                    var gross = t.Amount ?? (t.Price is { } p && t.Quantity is { } q ? p * q : null);
                    // a fee or a tax with no rate leaves the flow out (and the figure incomplete), never counts as 0
                    flow = gross is { } g && convert(g, t.Currency, t.Day) is { } c && InDay(t.Fees, t) is { } fees && InDay(t.Taxes, t) is { } taxes ? (t.Type == "buy" ? -(c + fees) : c - fees - taxes) : null;
                    break;
                case "transfer_in" or "transfer_out":
                    flow = book.At(t.SecurityId!.Value, t.Day) is { } pp && t.Quantity is { } tq && convert(tq * pp.Price, pp.Currency, t.Day) is { } tv ? (t.Type == "transfer_in" ? -tv : tv) : null;
                    break;
                case "dividend":
                    if (t.Amount is { } d && convert(d, t.Currency, t.Day) is { } dv) dividends.Add(new(t.Day, dv)); else incomplete = true;
                    continue;
                default: continue;
            }
            if (flow is null) incomplete = true; else flows.Add(new(t.Day, flow.Value));
        }
        return (flows, dividends, incomplete);

        decimal? InDay(decimal amount, Trade t) => amount == 0m ? 0m : convert(amount, t.Currency, t.Day);
    }

    /// <summary>The pieces of a window no payment of the ledger explains, by security.</summary>
    private static List<(Guid Id, (decimal Pieces, bool Appeared) Gap)> GapsOf(Ctx ctx, IReadOnlyList<Guid> ids, DateOnly from, DateOnly to) =>
        [.. ids.Select(id => (Id: id, Gap: DepotPositions.Missing(id, from, to, ctx.Trades, ctx.Snapshots))).Where(x => x.Gap.Pieces != 0m)];

    private static List<MissingPieces> Named(List<(Guid Id, (decimal Pieces, bool Appeared) Gap)> gaps, IReadOnlyDictionary<Guid, Security> known) =>
        [.. gaps.Select(x => new MissingPieces(known.TryGetValue(x.Id, out var s) ? SecurityName.Readable(s.Name) : "?", x.Gap.Pieces)).OrderBy(x => x.Name, StringComparer.Ordinal)];

    public async Task<(PerformanceResult Result, DateOnly From)> PerformanceAsync(Guid userId, Guid accountId, Guid? securityId, DateOnly from, DateOnly to, CancellationToken ct, DepotRead? read = null)
    {
        var account = (await AccountAsync(userId, accountId, read, ct))!;
        var (ctx, book, known) = (await CtxAsync(userId, accountId, read, ct), await BookAsync(userId, read, ct), (await SecuritiesAsync(userId, read, ct)).ToDictionary(s => s.Id));
        var ids = IdsOf(ctx).Where(id => securityId is null || id == securityId).ToList();
        var currency = account.Currency;
        var rateBook = await rates.LoadAsync(book.Currencies(ids).Concat(ctx.Trades.Select(t => t.Currency)).Append(currency), from, to, ct);
        decimal? Convert(decimal amount, string from_, DateOnly day) => rateBook.Convert(amount, from_, currency, day).Value?.Amount;
        // a snapshot's first day starts the window when the bank held more than the ledger explains: the time before it is not computed
        var unexplained = ids.Any(id => DepotPositions.At(id, to, ctx.Trades, ctx.Snapshots).Unexplained > 0m);
        var start = unexplained && ctx.Snapshots.Count > 0 ? Max(from, ctx.Snapshots.Min(s => s.AsOf).AddDays(1)) : from;
        var (flows, dividends, incomplete) = FlowsOf(ctx, ids, start, to, book, Convert);
        var result = incomplete ? new(null, null, DepotPerformance.Incomplete) : DepotPerformance.Compute(start, to, day => ValueOf(ctx, ids, day, book, Convert), flows, dividends);
        // pieces no payment of the ledger explains: the money-weighted return is a figure of the payments, so there is none; pieces that appear inside the window also spoil the time-weighted one
        var gaps = GapsOf(ctx, ids, from, to);
        if (gaps.Count > 0) result = new(gaps.Any(x => x.Gap.Appeared) ? null : result.Twr, null, DepotPerformance.Purchases, Named(gaps, known));
        return (result, start);

        static DateOnly Max(DateOnly a, DateOnly b) => a > b ? a : b;
    }

    // ---- the comparison with an index fund

    /// <summary>The depot's flows and values in <paramref name="currency"/> beside the same money in the index fund (<see cref="IndexCompare"/>). A depot whose return is refused for missing purchases is refused here with the same reason.</summary>
    public async Task<IndexComparison> CompareAsync(Guid userId, Guid accountId, IndexFund fund, string currency, CancellationToken ct)
    {
        var (ctx, book, known) = (await LoadAsync(userId, accountId, ct), await securities.BookAsync(userId, ct), (await securities.ListAsync(userId, ct)).ToDictionary(s => s.Id));
        var ids = IdsOf(ctx);
        var today = Today;
        var firstDay = ctx.Trades.Select(t => t.Day).Concat(ctx.Snapshots.Select(s => s.AsOf)).DefaultIfEmpty(today).Min();
        if (GapsOf(ctx, ids, firstDay, today) is { Count: > 0 } gaps) return new(null, DepotPerformance.Purchases, Missing: Named(gaps, known));
        var index = known.Values.FirstOrDefault(s => s.Isin == fund.Isin)?.Id ?? Guid.Empty;
        var rateBook = await rates.LoadAsync(book.Currencies(ids.Append(index)).Concat(ctx.Trades.Select(t => t.Currency)).Append(currency), firstDay, today, ct);
        decimal? Convert(decimal amount, string from, DateOnly day) => rateBook.Convert(amount, from, currency, day).Value?.Amount;
        var (flows, dividends, incomplete) = FlowsOf(ctx, ids, firstDay, today, book, Convert);
        return incomplete ? new(null, IndexCompare.NoFlowValue) : IndexCompare.Compare(flows, dividends, book, index, rateBook, currency, day => ValueOf(ctx, ids, day, book, Convert), today);
    }
}

/// <summary>The value of one depot on any day for the history (ARCHITECTURE 15.3): <see cref="At"/> gives, per price currency, the positions of that day times their prices, and the securities it could not price.</summary>
public sealed class DepotValuer(IReadOnlyList<Trade> trades, IReadOnlyList<Snapshot> snapshots, IReadOnlyDictionary<Guid, Security> known, PriceBook book, string accountCurrency)
{
    public string AccountCurrency => accountCurrency;
    public DateOnly? FirstDay { get; } = trades.Select(t => (DateOnly?)t.Day).Concat(snapshots.Select(s => (DateOnly?)s.AsOf)).Min();

    /// <summary>The currencies the depot's securities were ever priced in (a series for each).</summary>
    public IReadOnlyList<string> Currencies { get; } = [.. snapshots.SelectMany(s => s.Positions).Select(p => p.SecurityId).Concat(trades.Where(t => t.SecurityId is not null).Select(t => t.SecurityId!.Value)).Distinct()
        .SelectMany(id => book.CurrenciesOf(id)).Append(accountCurrency).Distinct().Order(StringComparer.Ordinal)];

    public (Dictionary<string, decimal> Values, List<string> Unpriced) At(DateOnly day)
    {
        var (values, unpriced) = (new Dictionary<string, decimal>(), new List<string>());
        foreach (var id in DepotPositions.Securities(trades, snapshots))
        {
            if (DepotPositions.QuantityAt(id, day, trades, snapshots) is not { } q)
            {
                if (known.TryGetValue(id, out var unknownQuantity)) unpriced.Add("quantity:" + SecurityName.Readable(unknownQuantity.Name));      // the walk went below zero: named, never left out
                continue;
            }
            if (q == 0m) continue;
            if (book.At(id, day) is { } price) values[price.Currency] = values.GetValueOrDefault(price.Currency) + q * price.Price;
            else if (known.TryGetValue(id, out var s)) unpriced.Add("price:" + SecurityName.Readable(s.Name));
        }
        return (values, unpriced);
    }
}
