using Base.Core;
using Base.Data;
using Finance.Accounts;
using Finance.Audit;
using Finance.Logic;
using Npgsql;

namespace Finance.Depot;

public sealed record TradeFields(Guid? SecurityId, string Type, DateOnly Day, decimal? Quantity, decimal? Price, decimal? Amount, decimal Fees, decimal Taxes, string Currency, decimal? CostPrice, string Note);

/// <summary>
/// The ledger of a depot and what the bank said it held (ARCHITECTURE 15.1, 15.4). <b>A trade is written under the account's lock and only if no position would go below zero on any day</b> (the walk of
/// <see cref="DepotPositions"/>, with the bank's snapshots): that replaces FullWorth's database trigger. Every statement names the owner (DATA-03); a security or booking of somebody else is refused by the composite keys.
/// </summary>
public sealed class DepotStore(NpgsqlDataSource db, AppAuditStore audit, TimeProvider time)
{
    public const int MaxTrades = 20_000;
    private const string Columns = "id, account_id, security_id, type, day, quantity, price, amount, fees, taxes, currency, cost_price, source, booking_id, note, created_at";

    private static Trade Read(NpgsqlDataReader r) => new(r.GetGuid(0), r.GetGuid(1), r.IsDBNull(2) ? null : r.GetGuid(2), r.GetString(3), r.GetFieldValue<DateOnly>(4), r.IsDBNull(5) ? null : r.GetDecimal(5),
        r.IsDBNull(6) ? null : r.GetDecimal(6), r.IsDBNull(7) ? null : r.GetDecimal(7), r.GetDecimal(8), r.GetDecimal(9), r.GetString(10), r.IsDBNull(11) ? null : r.GetDecimal(11), r.GetString(12), r.IsDBNull(13) ? null : r.GetGuid(13), r.GetString(14), r.Time(15));

    /// <summary>Every trade of the account, for a calculation (a depot has at most <see cref="MaxTrades"/>).</summary>
    public Task<List<Trade>> AllAsync(Guid userId, Guid accountId, CancellationToken ct = default) =>
        db.QueryAsync($"select {Columns} from depot_trades where user_id = $1 and account_id = $2 order by day, created_at, id", Read, ct, userId, accountId);

    /// <summary>Every trade of the account inside the caller's transaction (the import reads the ledger under the account's lock).</summary>
    public ValueTask<List<Trade>> AllAsync(IWriteDb w, Guid userId, Guid accountId, CancellationToken ct = default) =>
        w.QueryAsync($"select {Columns} from depot_trades where user_id = $1 and account_id = $2 order by day, created_at, id", Read, ct, userId, accountId);

    /// <summary>The trades of every depot of the person, for the value of all depots at once.</summary>
    public Task<List<Trade>> AllOfPersonAsync(Guid userId, CancellationToken ct = default) =>
        db.QueryAsync($"select {Columns} from depot_trades where user_id = $1 order by day, created_at, id", Read, ct, userId);

    /// <summary><see cref="AllOfPersonAsync"/> as a statement of a page's batch.</summary>
    public static SqlBatch.Rows<Trade> AddAllOfPerson(SqlBatch batch, Guid userId) =>
        batch.Add($"select {Columns} from depot_trades where user_id = $1 order by day, created_at, id", Read, userId);

    /// <summary>The ledger newest day first, page after page; the cursor is the day and the id of the last row.</summary>
    public async Task<Page<Trade>> ListAsync(Guid userId, Guid accountId, PageRequest page, CancellationToken ct = default)
    {
        (DateOnly Day, Guid Id)? after = null;
        if (page.Cursor is { Length: > 0 } c && c.Split('_') is [var d, var i] && DateOnly.TryParseExact(d, "yyyyMMdd", out var day) && Guid.TryParse(i, out var id)) after = (day, id);
        var rows = await db.QueryAsync($"select {Columns} from depot_trades where user_id = $1 and account_id = $2 and ($3::date is null or (day, id) < ($3, $4)) order by day desc, id desc limit $5",
            Read, ct, userId, accountId, after?.Day, after?.Id ?? Guid.Empty, page.Limit + 1);
        return Page<Trade>.From(rows, page.Limit, t => $"{t.Day:yyyyMMdd}_{t.Id}");
    }

    public async Task<Trade?> FindAsync(Guid userId, Guid id, CancellationToken ct = default) =>
        await db.FirstAsync($"select {Columns} from depot_trades where user_id = $1 and id = $2", Read, ct, userId, id);

    /// <summary>The snapshots of one depot, or with no account of all of them (two trips either way).</summary>
    public async Task<List<Snapshot>> SnapshotsAsync(Guid userId, Guid? accountId, CancellationToken ct = default)
    {
        // the positions and what could not be assigned in one trip: a row without a security is of the second kind, and only it has a name
        var rows = await db.QueryAsync(
            """
            select p.snapshot_id, p.security_id, p.quantity, p.price, p.price_currency, p.price_day, p.market_value, p.value_currency, p.cost_price, p.cost_currency, null::text as name
            from depot_snapshot_positions p join depot_snapshots s on s.user_id = p.user_id and s.id = p.snapshot_id where s.user_id = $1 and ($2::uuid is null or s.account_id = $2)
            union all
            select n.snapshot_id, null, n.quantity, null, null, null, n.market_value, n.value_currency, null, null, n.name
            from depot_snapshot_unassigned n join depot_snapshots s on s.user_id = n.user_id and s.id = n.snapshot_id where s.user_id = $1 and ($2::uuid is null or s.account_id = $2)
            """, r => (Snapshot: r.GetGuid(0),
                Position: r.IsDBNull(1) ? null : new SnapPosition(r.GetGuid(1), r.GetDecimal(2), r.IsDBNull(3) ? null : r.GetDecimal(3), r.TextOrNull(4), r.IsDBNull(5) ? null : r.GetFieldValue<DateOnly>(5),
                    r.IsDBNull(6) ? null : r.GetDecimal(6), r.TextOrNull(7), r.IsDBNull(8) ? null : r.GetDecimal(8), r.TextOrNull(9)),
                Apart: r.IsDBNull(1) ? new Unassigned(r.GetString(10), r.IsDBNull(2) ? null : r.GetDecimal(2), r.IsDBNull(6) ? null : r.GetDecimal(6), r.TextOrNull(7)) : null), ct, userId, accountId);
        var positions = rows.Where(r => r.Position is not null).ToLookup(r => r.Snapshot, r => r.Position!);
        var unassigned = rows.Where(r => r.Apart is not null).OrderBy(r => r.Apart!.Name, StringComparer.Ordinal).ToLookup(r => r.Snapshot, r => r.Apart!);
        return await db.QueryAsync("select id, account_id, as_of from depot_snapshots where user_id = $1 and ($2::uuid is null or account_id = $2) order by as_of",
            r => new Snapshot(r.GetGuid(0), r.GetGuid(1), r.GetFieldValue<DateOnly>(2), [.. positions[r.GetGuid(0)]]) { Unassigned = [.. unassigned[r.GetGuid(0)]] }, ct, userId, accountId);
    }

    /// <summary>The depot accounts of the person that have any trade or snapshot: the ones whose value comes from positions (an entered balance is only the fallback of a depot with none).</summary>
    public Task<List<Guid>> AccountsWithPositionsAsync(Guid userId, CancellationToken ct = default) =>
        db.QueryAsync("select account_id from depot_trades where user_id = $1 union select account_id from depot_snapshots where user_id = $1", r => r.GetGuid(0), ct, userId);

    /// <summary>The ledger on the request's own read connection (the page's read; <see cref="ListAsync(Guid, Guid, PageRequest, CancellationToken)"/> is the same on the store's).</summary>
    public static async Task<Page<Trade>> ListAsync(SqlScope sql, Guid userId, Guid accountId, PageRequest page, CancellationToken ct)
    {
        (DateOnly Day, Guid Id)? after = null;
        if (page.Cursor is { Length: > 0 } c && c.Split('_') is [var d, var i] && DateOnly.TryParseExact(d, "yyyyMMdd", out var day) && Guid.TryParse(i, out var id)) after = (day, id);
        var rows = await sql.QueryAsync($"select {Columns} from depot_trades where user_id = $1 and account_id = $2 and ($3::date is null or (day, id) < ($3, $4)) order by day desc, id desc limit $5",
            Read, ct, userId, accountId, after?.Day, after?.Id ?? Guid.Empty, page.Limit + 1);
        return Page<Trade>.From(rows, page.Limit, t => $"{t.Day:yyyyMMdd}_{t.Id}");
    }

    /// <summary>One trade of the person on the request's own read connection; null when it is not theirs.</summary>
    public static async Task<Trade?> FindAsync(SqlScope sql, Guid userId, Guid id, CancellationToken ct) =>
        (await sql.QueryAsync($"select {Columns} from depot_trades where user_id = $1 and id = $2", Read, ct, userId, id)).FirstOrDefault();

    /// <summary>Whether the account is the person's and a depot (any other id is "not found" for every depot address).</summary>
    public static async Task<bool> IsDepotAsync(SqlScope sql, Guid userId, Guid accountId, CancellationToken ct) =>
        (await sql.QueryAsync("select kind from accounts where user_id = $1 and id = $2", r => r.GetString(0), ct, userId, accountId)).FirstOrDefault() == "depot";

    /// <summary>Thrown inside a store's own transaction when the statements of the call refused: it rolls the transaction back (a transaction commits whatever a callback returns, only an exception undoes it).</summary>
    private sealed class Refused(Error error) : Exception { public Error Error { get; } = error; }

    /// <summary>The trade written in the transaction of the caller (a write service: the call's, else <see cref="ConnDb"/>), under the account's lock and only if no position would go below zero on any day. The id of the new trade.</summary>
    public async Task<Result<Guid>> AddAsync(IWriteDb w, Guid userId, Guid accountId, TradeFields f, string source, Guid? bookingId, CancellationToken ct = default)
    {
        if ((await w.QueryAsync("select kind from accounts where user_id = $1 and id = $2", r => r.GetString(0), ct, userId, accountId)).FirstOrDefault() != "depot") return Error.NotFound();
        await w.ExecAsync(AccountLock.Sql, ct, accountId);
        if ((await w.QueryAsync("select count(*) from depot_trades where user_id = $1 and account_id = $2", r => r.GetInt64(0), ct, userId, accountId))[0] >= MaxTrades) return Error.Conflict("depot.too_many", "There are too many trades.");
        // a security or a booking of somebody else is "not found" (the composite keys would refuse it too, but as an error that ends the transaction)
        if (f.SecurityId is { } security && (await w.QueryAsync("select 1 from securities where user_id = $1 and id = $2", r => r.GetInt32(0), ct, userId, security)).Count == 0) return Error.NotFound();
        if (bookingId is { } booking)
        {
            if ((await w.QueryAsync("select 1 from bookings where user_id = $1 and id = $2", r => r.GetInt32(0), ct, userId, booking)).Count == 0) return Error.NotFound();
            if ((await w.QueryAsync("select 1 from depot_trades where user_id = $1 and booking_id = $2", r => r.GetInt32(0), ct, userId, booking)).Count > 0) return Error.Conflict("depot.booking_used", "That booking is a trade already.");
        }
        var id = Ids.New();
        await w.ExecAsync(
            """
            insert into depot_trades (id, user_id, account_id, security_id, type, day, quantity, price, amount, fees, taxes, currency, cost_price, source, booking_id, note, created_at)
            values ($1, $2, $3, $4, $5, $6, $7, $8, $9, $10, $11, $12, $13, $14, $15, $16, $17)
            """, ct, id, userId, accountId, f.SecurityId, f.Type, f.Day, f.Quantity, f.Price, f.Amount, f.Fees, f.Taxes, f.Currency, f.CostPrice, source, bookingId, f.Note, time.GetUtcNow());
        var checkd = await CheckAsync(w, userId, accountId, ct);
        return checkd.Ok ? id : checkd.Error!;
    }

    public async Task<Result> UpdateAsync(IWriteDb w, Guid userId, Guid id, TradeFields f, CancellationToken ct = default)
    {
        var owner = await w.QueryAsync("select account_id from depot_trades where user_id = $1 and id = $2", r => r.GetGuid(0), ct, userId, id);
        if (owner.Count == 0) return Error.NotFound();
        var accountId = owner[0];
        await w.ExecAsync(AccountLock.Sql, ct, accountId);
        if (f.SecurityId is { } security && (await w.QueryAsync("select 1 from securities where user_id = $1 and id = $2", r => r.GetInt32(0), ct, userId, security)).Count == 0) return Error.NotFound();
        await w.ExecAsync(
            "update depot_trades set security_id = $3, type = $4, day = $5, quantity = $6, price = $7, amount = $8, fees = $9, taxes = $10, currency = $11, cost_price = $12, note = $13 where user_id = $1 and id = $2",
            ct, userId, id, f.SecurityId, f.Type, f.Day, f.Quantity, f.Price, f.Amount, f.Fees, f.Taxes, f.Currency, f.CostPrice, f.Note);
        return await CheckAsync(w, userId, accountId, ct);
    }

    public async Task<Result<Trade>> UpdateAsync(Guid userId, Guid id, TradeFields f, CancellationToken ct = default)
    {
        try
        {
            await db.InTransactionAsync<Result>(async (conn, tx) =>
            {
                var r = await UpdateAsync(new ConnDb(conn, tx), userId, id, f, ct);
                return r.Ok ? r : throw new Refused(r.Error!);
            }, ct);
            return (await FindAsync(userId, id, ct))!;
        }
        catch (Refused e) { return e.Error; }
    }

    /// <summary>Takes a trade out in the caller's transaction; taking out a buy can leave a later sale without its pieces, which is refused.</summary>
    public async Task<Result> DeleteAsync(IWriteDb w, Guid userId, Guid id, CancellationToken ct = default)
    {
        var owner = await w.QueryAsync("select account_id from depot_trades where user_id = $1 and id = $2", r => r.GetGuid(0), ct, userId, id);
        if (owner.Count == 0) return Error.NotFound();
        var accountId = owner[0];
        await w.ExecAsync(AccountLock.Sql, ct, accountId);
        await w.ExecAsync("delete from depot_trades where user_id = $1 and id = $2", ct, userId, id);
        var checkd = await CheckAsync(w, userId, accountId, ct);
        if (!checkd.Ok) return checkd;
        await audit.AddAsync(w, userId, "depot.trade_deleted", id, null, ct);
        return Result.Success;
    }

    public async Task<Result> DeleteAsync(Guid userId, Guid id, CancellationToken ct = default)
    {
        try
        {
            return await db.InTransactionAsync<Result>(async (conn, tx) =>
            {
                var r = await DeleteAsync(new ConnDb(conn, tx), userId, id, ct);
                return r.Ok ? r : throw new Refused(r.Error!);
            }, ct);
        }
        catch (Refused e) { return e.Error; }
    }

    private static readonly Error OversellError = Error.Conflict("depot.oversell", "That trade would take a position below zero.");

    /// <summary>The account's ledger as it is inside the transaction, against its snapshots: refused with <c>depot.oversell</c> when a position would be below zero on any day (the caller's transaction then rolls back with the error).</summary>
    private static async Task<Result> CheckAsync(IWriteDb w, Guid userId, Guid accountId, CancellationToken ct)
    {
        var trades = await w.QueryAsync($"select {Columns} from depot_trades where user_id = $1 and account_id = $2", Read, ct, userId, accountId);
        var shots = await w.QueryAsync("select id, as_of from depot_snapshots where user_id = $1 and account_id = $2", r => (r.GetGuid(0), r.GetFieldValue<DateOnly>(1)), ct, userId, accountId);
        var positions = (await w.QueryAsync("select p.snapshot_id, p.security_id, p.quantity from depot_snapshot_positions p join depot_snapshots s on s.user_id = p.user_id and s.id = p.snapshot_id where s.user_id = $1 and s.account_id = $2",
            r => (r.GetGuid(0), new SnapPosition(r.GetGuid(1), r.GetDecimal(2), null, null, null, null, null, null, null)), ct, userId, accountId)).ToLookup(p => p.Item1, p => p.Item2);
        var snapshots = shots.Select(s => new Snapshot(s.Item1, accountId, s.Item2, [.. positions[s.Item1]])).ToList();
        return DepotLedger.Oversell(trades, snapshots) is null ? Result.Success : OversellError;
    }

    // ---- dismissed proposals

    public async Task<HashSet<Guid>> DismissedAsync(Guid userId, CancellationToken ct = default) =>
        [.. await db.QueryAsync("select booking_id from depot_booking_dismissals where user_id = $1", r => r.GetGuid(0), ct, userId)];

    public Task DismissAsync(Guid userId, IReadOnlyList<Guid> bookingIds, CancellationToken ct = default) =>
        db.ExecAsync("insert into depot_booking_dismissals (user_id, booking_id, at) select $1, id, $3 from bookings where user_id = $1 and id = any($2) on conflict do nothing", ct, userId, bookingIds.ToArray(), time.GetUtcNow());

    /// <summary>"Kein Wertpapierkauf": the bookings of the person (never another's) are not proposed again, in the caller's transaction.</summary>
    public ValueTask<int> DismissAsync(IWriteDb w, Guid userId, IReadOnlyList<Guid> bookingIds, CancellationToken ct = default) =>
        w.ExecAsync("insert into depot_booking_dismissals (user_id, booking_id, at) select $1, id, $3 from bookings where user_id = $1 and id = any($2) on conflict do nothing", ct, userId, bookingIds.ToArray(), time.GetUtcNow());

    public async Task<HashSet<Guid>> BookedTradesAsync(Guid userId, CancellationToken ct = default) =>
        [.. await db.QueryAsync("select booking_id from depot_trades where user_id = $1 and booking_id is not null", r => r.GetGuid(0), ct, userId)];
}
