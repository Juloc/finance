using Base.Core;
using Base.Data;
using Finance.Accounts;
using Finance.Audit;
using Finance.Banks.FinTs;
using Finance.Bookings;
using Finance.Rates;
using Npgsql;

namespace Finance.Depot;

public sealed record PriceView(string Price, string Currency, DateOnly Day, string Source, bool Stale);
public sealed record PositionView(Guid SecurityId, string? Isin, string? Wkn, string Name, string? Quantity, string Unexplained, bool Overexplained, PriceView? Price, string? Value, string? ValueCurrency,
    string? CostPrice, string? Gain, string? PriceError);
public sealed record DepotView(Guid AccountId, string Name, string Institution, string Currency, DateOnly On, DateOnly? LastReport, TotalDto Value, IReadOnlyList<PositionView> Positions);
public sealed record DepotSummary(Guid AccountId, string Name, string Institution, string Currency, DateOnly? LastReport, int Positions, TotalDto Value, bool FromBalance);
public sealed record ProposalView(Guid BookingId, DateOnly Day, string Text, Guid SecurityId, string SecurityName, string Gross, string Currency, string? Quantity, bool Confident);

/// <summary>
/// The depot as a whole (ARCHITECTURE 15.4): the snapshots made from the bank's reports, the positions with their prices and values, the proposals from the giro bookings, the performance, and the sources the net
/// worth adds up. A position is computed when asked (<see cref="DepotPositions"/>): nothing of it is stored but the bank's snapshot and the person's trades.
/// </summary>
public sealed class DepotService(NpgsqlDataSource db, DepotStore depot, SecurityStore securities, FinTsStore reports, AccountStore accounts, BookingStore bookings, RateStore rates, ReportCurrency report,
    AppAuditStore audit, TimeProvider time, ILogger<DepotService> log)
{
    private DateOnly Today => DateOnly.FromDateTime(time.GetLocalNow().DateTime);

    // ---- the snapshots made from the bank's reports (the runner job)

    /// <summary>
    /// The job <c>depot_snapshots</c>: at most 20 unread reports, oldest first, each into a snapshot of its capture day in one transaction with the person's lock. A holding is a security by ISIN (WKN when there is none);
    /// <b>a holding with neither is counted and the run is partial, never dropped silently</b>; the bank's price becomes a <c>bank</c> price row, and a holding with a market value and no price gets the value over the quantity.
    /// A report of the same day replaces that day's positions. A report that cannot be read is marked read anyway (it would fail at every tick), and the raw report stays for the last-10 rule. Only counts are logged.
    /// </summary>
    public async Task ReadReportsAsync(CancellationToken ct)
    {
        foreach (var report in await reports.NextUnreadReportsAsync(20, ct))
        {
            var (made, skipped) = (0, 0);
            try
            {
                var holdings = report.Body is null ? [] : Mt535Parser.Parse(report.Body);
                await db.InTransactionAsync(async (conn, tx) =>
                {
                    await PersonLock.TakeAsync(conn, tx, report.UserId, ct);
                    var asOf = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(report.CapturedAt, time.LocalTimeZone).DateTime);
                    var positions = new Dictionary<Guid, SnapPosition>();
                    foreach (var h in holdings)
                    {
                        string? isin = Isin.HasShape(h.Isin) ? h.Isin : null, wkn = Isin.IsWkn(h.Wkn) ? h.Wkn : null;
                        if (isin is null && wkn is null) { skipped++; continue; }
                        var security = await securities.FindOrCreateAsync(conn, tx, report.UserId, isin, wkn, h.Name.Trim() is { Length: > 0 } n ? n[..Math.Min(n.Length, 200)] : isin ?? wkn!, ct);
                        if (!security.Ok) { skipped++; continue; }
                        if (h.Quantity <= 0m) continue;
                        var price = h.Price is > 0m ? h.Price : h.MarketValue is > 0m && h.MarketValueCurrency is { Length: 3 } ? h.MarketValue / h.Quantity : null;
                        var priceCurrency = h.Price is > 0m ? h.PriceCurrency ?? h.MarketValueCurrency : h.MarketValueCurrency;
                        var mine = new SnapPosition(security.Value.Id, h.Quantity, price, priceCurrency, h.PriceDate ?? asOf, h.MarketValue, h.MarketValueCurrency, h.CostPrice, h.CostCurrency);
                        positions[mine.SecurityId] = positions.TryGetValue(mine.SecurityId, out var again) ? mine with { Quantity = again.Quantity + mine.Quantity, MarketValue = null, CostPrice = null } : mine;
                    }
                    var snapshot = await conn.Cmd(tx, "select id from depot_snapshots where user_id = $1 and account_id = $2 and as_of = $3", report.UserId, report.AccountId, asOf).ExecuteScalarAsync(ct) as Guid?;
                    if (snapshot is { } existing)
                    {
                        await conn.ExecAsync(tx, "delete from depot_snapshot_positions where user_id = $1 and snapshot_id = $2", ct, report.UserId, existing);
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
                    made = positions.Count;
                    await FinTsStore.MarkReadAsync(conn, tx, report.UserId, report.Id, time.GetUtcNow(), ct);
                }, ct);
            }
            catch (Exception e) when (e is not OperationCanceledException)
            {
                // an unreadable report: counted, marked read, never retried; nothing of its text is logged
                log.LogWarning("A depot report could not be read: {Type}", e.GetType().Name);
                await db.ExecAsync("update bank_raw_reports set read_at = $3 where user_id = $1 and id = $2 and read_at is null", ct, report.UserId, report.Id, time.GetUtcNow());
            }
            log.LogInformation("A depot report was read: {Positions} position(s), {Skipped} without an identifier", made, skipped);
        }
    }

    // ---- positions and values

    /// <summary>An amount as text without trailing zeros: a figure computed from a quantity and a price carries the scale of its factors.</summary>
    private static string Plain(decimal d) => MoneyJson.Text(d / 1.0000000000000000000000000000m);

    private sealed record Ctx(IReadOnlyList<Trade> Trades, IReadOnlyList<Snapshot> Snapshots);

    private async Task<Ctx> LoadAsync(Guid userId, Guid accountId, CancellationToken ct) => new(await depot.AllAsync(userId, accountId, ct), await depot.SnapshotsAsync(userId, accountId, ct));

    /// <summary>The positions of a depot at the end of a day with their prices, values and cost; the figures of a security that cannot be valued say why.</summary>
    private static (List<PositionView> Positions, List<(Security Security, decimal Quantity, PricePoint? Price)> Raw) Build(Ctx ctx, DateOnly day, IReadOnlyDictionary<Guid, Security> known, PriceBook book)
    {
        var (views, raw) = (new List<PositionView>(), new List<(Security, decimal, PricePoint?)>());
        foreach (var id in DepotPositions.Securities(ctx.Trades, ctx.Snapshots))
        {
            if (!known.TryGetValue(id, out var security)) continue;
            var at = DepotPositions.At(id, day, ctx.Trades, ctx.Snapshots);
            if (at.Quantity is not { } q) { views.Add(new(id, security.Isin, security.Wkn, security.Name, null, MoneyJson.Text(at.Unexplained), at.Overexplained, null, null, null, null, null, security.PriceError)); continue; }
            if (q == 0m) continue;
            var price = book.At(id, day);
            string? value = null, valueCurrency = null, cost = null, gain = null;
            if (price is not null) { (value, valueCurrency) = (Plain(decimal.Round(q * price.Price, Money.Digits(price.Currency), MidpointRounding.AwayFromZero)), price.Currency); }
            // the cost per piece: the ledger's average when it explains the whole position, else the bank's figure; unknown stays unknown (never 0, never the price)
            var ledger = at.Unexplained == 0m ? DepotLedger.AverageCost(id, day, ctx.Trades) : null;
            var bank = ctx.Snapshots.Where(s => s.AsOf <= day).MaxBy(s => s.AsOf)?.Positions.FirstOrDefault(p => p.SecurityId == id) is { CostPrice: { } cp } ? cp : (decimal?)null;
            var perPiece = ledger ?? bank;
            if (perPiece is { } per)
            {
                cost = Plain(Math.Round(per, 6, MidpointRounding.AwayFromZero));
                if (price is not null) gain = Plain(decimal.Round(q * (price.Price - per), Money.Digits(price.Currency), MidpointRounding.AwayFromZero));
            }
            views.Add(new(id, security.Isin, security.Wkn, security.Name, MoneyJson.Text(q), MoneyJson.Text(at.Unexplained), at.Overexplained, price is null ? null : new(MoneyJson.Text(price.Price), price.Currency, price.Day, price.Source, price.Stale), value, valueCurrency, cost, gain, security.PriceError));
            raw.Add((security, q, price));
        }
        return ([.. views.OrderBy(v => v.Name, StringComparer.CurrentCultureIgnoreCase)], raw);
    }

    private static TotalDto Total(IEnumerable<(Security Security, decimal Quantity, PricePoint? Price)> raw, RateBook rates, string currency, DateOnly day)
    {
        var sum = new Sum(currency);
        foreach (var (security, q, price) in raw)
            if (price is null) sum.Leave("price:" + security.Name); else sum.Add(rates.Convert(q * price.Price, price.Currency, currency, day));
        return TotalDto.From(sum.Total());
    }

    public async Task<List<DepotSummary>> ListAsync(Guid userId, string? requested, CancellationToken ct)
    {
        var currency = await report.ResolveAsync(userId, requested, ct);
        var (today, known) = (Today, (await securities.ListAsync(userId, ct)).ToDictionary(s => s.Id));
        var book = await securities.BookAsync(userId, ct);
        var result = new List<DepotSummary>();
        var all = (await accounts.AllAsync(userId, ct)).Where(a => a.Kind == "depot" && a.IsActive).ToList();
        var withPositions = (await depot.AccountsWithPositionsAsync(userId, ct)).ToHashSet();
        foreach (var a in all)
        {
            var ctx = await LoadAsync(userId, a.Id, ct);
            var (views, raw) = Build(ctx, today, known, book);
            var rateBook = await rates.LoadAsync(raw.Where(r => r.Price is not null).Select(r => r.Price!.Currency).Append(currency), today, today, ct);
            result.Add(new(a.Id, a.Name, a.Institution, a.Currency, ctx.Snapshots.MaxBy(s => s.AsOf)?.AsOf, views.Count, Total(raw, rateBook, currency, today), !withPositions.Contains(a.Id)));
        }
        return result;
    }

    public async Task<DepotView?> GetAsync(Guid userId, Guid accountId, DateOnly? on, string? requested, CancellationToken ct)
    {
        if (await accounts.FindAsync(userId, accountId, ct) is not { Kind: "depot" } account) return null;
        var (day, currency) = (on ?? Today, await report.ResolveAsync(userId, requested, ct));
        var known = (await securities.ListAsync(userId, ct)).ToDictionary(s => s.Id);
        var ctx = await LoadAsync(userId, accountId, ct);
        var (views, raw) = Build(ctx, day, known, await securities.BookAsync(userId, ct));
        var rateBook = await rates.LoadAsync(raw.Where(r => r.Price is not null).Select(r => r.Price!.Currency).Append(currency), day, day, ct);
        return new(accountId, account.Name, account.Institution, account.Currency, day, ctx.Snapshots.MaxBy(s => s.AsOf)?.AsOf, Total(raw, rateBook, currency, day), views);
    }

    // ---- what the net worth adds up

    /// <summary>
    /// The value sources of the depots that have positions (a trade or a snapshot), by account: one per currency the prices are in, an amount of 0 when everything was sold, and a part with no amount, named by the
    /// security, for a position without a price. A depot with none of this is not in the answer: its entered balance is its fallback ("von Hand"), <b>never both</b> (P1-7).
    /// </summary>
    public async Task<Dictionary<Guid, List<Wealth.SourceValue>>> SourcesAsync(Guid userId, IReadOnlyList<Account> depots, CancellationToken ct)
    {
        var result = new Dictionary<Guid, List<Wealth.SourceValue>>();
        if (depots.Count == 0) return result;
        var (today, known) = (Today, (await securities.ListAsync(userId, ct)).ToDictionary(s => s.Id));
        var book = await securities.BookAsync(userId, ct);
        var withPositions = (await depot.AccountsWithPositionsAsync(userId, ct)).ToHashSet();
        foreach (var a in depots.Where(a => withPositions.Contains(a.Id)))
        {
            var (_, raw) = Build(await LoadAsync(userId, a.Id, ct), today, known, book);
            var list = raw.Where(r => r.Price is not null).GroupBy(r => r.Price!.Currency).OrderBy(g => g.Key, StringComparer.Ordinal)
                .Select(g => new Wealth.SourceValue("depot", "depots", a.Id, null, null, a.Name, g.Key, g.Sum(r => r.Quantity * r.Price!.Price))).ToList();
            list.AddRange(raw.Where(r => r.Price is null).Select(r => new Wealth.SourceValue("depot", "depots", a.Id, null, null, a.Name, a.Currency, null, "price:" + r.Security.Name)));
            if (list.Count == 0) list.Add(new("depot", "depots", a.Id, null, null, a.Name, a.Currency, 0m));
            result[a.Id] = list;
        }
        return result;
    }

    /// <summary>The value of a depot on any day, for the history: the positions of that day times the price of that day, by price currency; what could not be priced is named.</summary>
    public async Task<Dictionary<Guid, DepotValuer>> ValuersAsync(Guid userId, IReadOnlyList<Account> depots, CancellationToken ct)
    {
        var result = new Dictionary<Guid, DepotValuer>();
        if (depots.Count == 0) return result;
        var known = (await securities.ListAsync(userId, ct)).ToDictionary(s => s.Id);
        var book = await securities.BookAsync(userId, ct);
        var withPositions = (await depot.AccountsWithPositionsAsync(userId, ct)).ToHashSet();
        foreach (var a in depots.Where(a => withPositions.Contains(a.Id))) result[a.Id] = new(await LoadAsync(userId, a.Id, ct) is var c ? c.Trades : [], (await depot.SnapshotsAsync(userId, a.Id, ct)), known, book, a.Currency);
        return result;
    }

    // ---- proposals from the giro bookings

    public async Task<List<ProposalView>> ProposalsAsync(Guid userId, Guid accountId, CancellationToken ct) =>
        [.. (await MatchesAsync(userId, accountId, ct)).Select(x => new ProposalView(x.M.BookingId, x.M.Day, x.Text, x.M.SecurityId, x.Name, MoneyJson.Text(x.M.Gross), x.M.Currency, x.M.Quantity is { } q ? MoneyJson.Text(Math.Round(q, 8)) : null, x.M.Confident))];

    private async Task<List<(Proposal M, string Text, string Name)>> MatchesAsync(Guid userId, Guid accountId, CancellationToken ct)
    {
        if (await accounts.FindAsync(userId, accountId, ct) is not { Kind: "depot" }) return [];
        var (candidates, known, book) = (await bookings.SecurityCandidatesAsync(userId, ct), await securities.ListAsync(userId, ct), await securities.BookAsync(userId, ct));
        var (done, dismissed) = (await depot.BookedTradesAsync(userId, ct), await depot.DismissedAsync(userId, ct));
        var ctx = await LoadAsync(userId, accountId, ct);
        var holdings = new Dictionary<Guid, (decimal, decimal?)>();
        foreach (var id in DepotPositions.Securities(ctx.Trades, ctx.Snapshots))
            if (DepotPositions.QuantityAt(id, Today, ctx.Trades, ctx.Snapshots) is { } q and > 0m)
                holdings[id] = (q, ctx.Snapshots.MaxBy(s => s.AsOf)?.Positions.FirstOrDefault(p => p.SecurityId == id)?.CostPrice);
        var text = candidates.ToDictionary(c => c.Id, c => c.Text);
        var matches = BookingMatcher.Match([.. candidates.Where(c => !done.Contains(c.Id) && !dismissed.Contains(c.Id)).Select(c => new BookingCandidate(c.Id, c.Day, c.Amount, c.Currency, c.Text))],
            [.. known.Select(s => new SecurityCandidate(s.Id, s.Isin, s.Wkn))], (s, d) => book.At(s, d)?.Price, holdings);
        var names = known.ToDictionary(s => s.Id, s => s.Name);
        return [.. matches.Select(m => (m, TextOf(text[m.BookingId]), names[m.SecurityId]))];
    }

    private static string TextOf(string raw) => System.Text.RegularExpressions.Regex.Replace(System.Text.RegularExpressions.Regex.Replace(raw, @"\?\d{2}", ""), @"\s+", " ").Trim();

    /// <summary>Makes the trades the person said yes to: one per booking (<c>source = booking</c>), the quantity of the proposal or the one typed. A proposal with no quantity and none typed is refused.</summary>
    public async Task<Result<int>> AcceptAsync(Guid userId, Guid accountId, IReadOnlyList<(Guid BookingId, decimal? Quantity)> chosen, CancellationToken ct)
    {
        var proposals = (await MatchesAsync(userId, accountId, ct)).ToDictionary(x => x.M.BookingId, x => x.M);
        var made = 0;
        foreach (var (bookingId, typed) in chosen)
        {
            if (!proposals.TryGetValue(bookingId, out var p)) return Error.NotFound();
            var quantity = typed ?? p.Quantity;
            if (quantity is not > 0m) return Error.Invalid("depot.quantity_required", "The number of pieces is needed.");
            var trade = await depot.AddAsync(userId, accountId, new(p.SecurityId, "buy", p.Day, quantity, null, p.Gross, 0m, 0m, p.Currency, null, ""), "booking", bookingId, ct);
            if (!trade.Ok) return trade.Error!;
            made++;
        }
        await db.InTransactionAsync(async (conn, tx) => await audit.AddAsync(conn, tx, userId, "depot.proposals_accepted", accountId, new Dictionary<string, string> { ["count"] = made.ToString() }, ct), ct);
        return made;
    }

    // ---- performance

    public async Task<(PerformanceResult Result, DateOnly From)> PerformanceAsync(Guid userId, Guid accountId, Guid? securityId, DateOnly from, DateOnly to, CancellationToken ct)
    {
        var account = (await accounts.FindAsync(userId, accountId, ct))!;
        var (ctx, book, known) = (await LoadAsync(userId, accountId, ct), await securities.BookAsync(userId, ct), (await securities.ListAsync(userId, ct)).ToDictionary(s => s.Id));
        var ids = DepotPositions.Securities(ctx.Trades, ctx.Snapshots).Where(id => securityId is null || id == securityId).ToList();
        var currency = account.Currency;
        var rateBook = await rates.LoadAsync(book.Currencies(ids).Concat(ctx.Trades.Select(t => t.Currency)).Append(currency), from, to, ct);
        decimal? Convert(decimal amount, string from_, DateOnly day) => rateBook.Convert(amount, from_, currency, day).Value?.Amount;
        // a snapshot's first day starts the window when the bank held more than the ledger explains: the time before it is not computed
        var unexplained = ids.Any(id => DepotPositions.At(id, to, ctx.Trades, ctx.Snapshots).Unexplained > 0m);
        var start = unexplained && ctx.Snapshots.Count > 0 ? Max(from, ctx.Snapshots.Min(s => s.AsOf).AddDays(1)) : from;
        decimal? ValueAt(DateOnly day)
        {
            decimal total = 0;
            foreach (var id in ids)
            {
                if (DepotPositions.QuantityAt(id, day, ctx.Trades, ctx.Snapshots) is not { } q) return null;
                if (q == 0m) continue;
                if (book.At(id, day) is not { } price || Convert(q * price.Price, price.Currency, day) is not { } v) return null;
                total += v;
            }
            return total;
        }
        var (flows, dividends, incomplete) = (new List<DatedCashFlow>(), new List<DatedCashFlow>(), false);
        foreach (var t in ctx.Trades.Where(t => t.Day >= start && t.Day <= to && (t.SecurityId is null ? false : ids.Contains(t.SecurityId.Value))))
        {
            decimal? flow = null;
            switch (t.Type)
            {
                case "buy" or "sell":
                    var gross = t.Amount ?? (t.Price is { } p && t.Quantity is { } q ? p * q : null);
                    flow = gross is { } g && Convert(g, t.Currency, t.Day) is { } c ? (t.Type == "buy" ? -(c + ConvertOr0(t.Fees, t)) : c - ConvertOr0(t.Fees, t) - ConvertOr0(t.Taxes, t)) : null;
                    break;
                case "transfer_in" or "transfer_out":
                    flow = book.At(t.SecurityId!.Value, t.Day) is { } pp && t.Quantity is { } tq && Convert(tq * pp.Price, pp.Currency, t.Day) is { } tv ? (t.Type == "transfer_in" ? -tv : tv) : null;
                    break;
                case "dividend":
                    if (t.Amount is { } d && Convert(d, t.Currency, t.Day) is { } dv) dividends.Add(new(t.Day, dv)); else incomplete = true;
                    continue;
                default: continue;
            }
            if (flow is null) incomplete = true; else flows.Add(new(t.Day, flow.Value));
        }
        return (incomplete ? new(null, null, DepotPerformance.Incomplete) : DepotPerformance.Compute(start, to, ValueAt, flows, dividends), start);

        decimal ConvertOr0(decimal amount, Trade t) => amount == 0m ? 0m : Convert(amount, t.Currency, t.Day) ?? 0m;
        static DateOnly Max(DateOnly a, DateOnly b) => a > b ? a : b;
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
            if (DepotPositions.QuantityAt(id, day, trades, snapshots) is not { } q || q == 0m) continue;
            if (book.At(id, day) is { } price) values[price.Currency] = values.GetValueOrDefault(price.Currency) + q * price.Price;
            else if (known.TryGetValue(id, out var s)) unpriced.Add("price:" + s.Name);
        }
        return (values, unpriced);
    }
}
