using Base.Core;
using Base.Data;
using Finance.Accounts;
using Finance.Audit;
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

    /// <summary>The trades of every depot of the person, for the value of all depots at once.</summary>
    public Task<List<Trade>> AllOfPersonAsync(Guid userId, CancellationToken ct = default) =>
        db.QueryAsync($"select {Columns} from depot_trades where user_id = $1 order by day, created_at, id", Read, ct, userId);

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

    public async Task<List<Snapshot>> SnapshotsAsync(Guid userId, Guid accountId, CancellationToken ct = default)
    {
        var positions = (await db.QueryAsync(
            """
            select p.snapshot_id, p.security_id, p.quantity, p.price, p.price_currency, p.price_day, p.market_value, p.value_currency, p.cost_price, p.cost_currency
            from depot_snapshot_positions p join depot_snapshots s on s.user_id = p.user_id and s.id = p.snapshot_id where s.user_id = $1 and s.account_id = $2
            """, r => (r.GetGuid(0), new SnapPosition(r.GetGuid(1), r.GetDecimal(2), r.IsDBNull(3) ? null : r.GetDecimal(3), r.TextOrNull(4), r.IsDBNull(5) ? null : r.GetFieldValue<DateOnly>(5),
                r.IsDBNull(6) ? null : r.GetDecimal(6), r.TextOrNull(7), r.IsDBNull(8) ? null : r.GetDecimal(8), r.TextOrNull(9))), ct, userId, accountId)).ToLookup(p => p.Item1, p => p.Item2);
        return await db.QueryAsync("select id, account_id, as_of from depot_snapshots where user_id = $1 and account_id = $2 order by as_of",
            r => new Snapshot(r.GetGuid(0), r.GetGuid(1), r.GetFieldValue<DateOnly>(2), [.. positions[r.GetGuid(0)]]), ct, userId, accountId);
    }

    /// <summary>The depot accounts of the person that have any trade or snapshot: the ones whose value comes from positions (an entered balance is only the fallback of a depot with none).</summary>
    public Task<List<Guid>> AccountsWithPositionsAsync(Guid userId, CancellationToken ct = default) =>
        db.QueryAsync("select account_id from depot_trades where user_id = $1 union select account_id from depot_snapshots where user_id = $1", r => r.GetGuid(0), ct, userId);

    public async Task<Result<Trade>> AddAsync(Guid userId, Guid accountId, TradeFields f, string source, Guid? bookingId, CancellationToken ct = default)
    {
        var id = Ids.New();
        try
        {
            var made = await db.InTransactionAsync<Result>(async (conn, tx) =>
            {
                if (await conn.Cmd(tx, "select kind from accounts where user_id = $1 and id = $2", userId, accountId).ExecuteScalarAsync(ct) is not string kind || kind != "depot") return Error.NotFound();
                await conn.ExecAsync(tx, AccountLock.Sql, ct, accountId);
                if (Convert.ToInt64(await conn.Cmd(tx, "select count(*) from depot_trades where user_id = $1 and account_id = $2", userId, accountId).ExecuteScalarAsync(ct)) >= MaxTrades) return Error.Conflict("depot.too_many", "There are too many trades.");
                var now = time.GetUtcNow();
                await conn.ExecAsync(tx,
                    """
                    insert into depot_trades (id, user_id, account_id, security_id, type, day, quantity, price, amount, fees, taxes, currency, cost_price, source, booking_id, note, created_at)
                    values ($1, $2, $3, $4, $5, $6, $7, $8, $9, $10, $11, $12, $13, $14, $15, $16, $17)
                    """, ct, id, userId, accountId, f.SecurityId, f.Type, f.Day, f.Quantity, f.Price, f.Amount, f.Fees, f.Taxes, f.Currency, f.CostPrice, source, bookingId, f.Note, now);
                return await CheckAsync(conn, tx, userId, accountId, ct);
            }, ct);
            return made.Ok ? (await FindAsync(userId, id, ct))! : made.Error!;
        }
        catch (OversellException) { return OversellError; }
        catch (PostgresException e) when (e.SqlState == PostgresErrorCodes.ForeignKeyViolation) { return Error.NotFound(); }
        catch (PostgresException e) when (e.SqlState == PostgresErrorCodes.UniqueViolation) { return Error.Conflict("depot.booking_used", "That booking is a trade already."); }
    }

    public async Task<Result<Trade>> UpdateAsync(Guid userId, Guid id, TradeFields f, CancellationToken ct = default)
    {
        try
        {
            var done = await db.InTransactionAsync<Result>(async (conn, tx) =>
            {
                if (await conn.Cmd(tx, "select account_id from depot_trades where user_id = $1 and id = $2", userId, id).ExecuteScalarAsync(ct) is not Guid accountId) return Error.NotFound();
                await conn.ExecAsync(tx, AccountLock.Sql, ct, accountId);
                await conn.ExecAsync(tx,
                    "update depot_trades set security_id = $3, type = $4, day = $5, quantity = $6, price = $7, amount = $8, fees = $9, taxes = $10, currency = $11, cost_price = $12, note = $13 where user_id = $1 and id = $2",
                    ct, userId, id, f.SecurityId, f.Type, f.Day, f.Quantity, f.Price, f.Amount, f.Fees, f.Taxes, f.Currency, f.CostPrice, f.Note);
                return await CheckAsync(conn, tx, userId, accountId, ct);
            }, ct);
            return done.Ok ? (await FindAsync(userId, id, ct))! : done.Error!;
        }
        catch (OversellException) { return OversellError; }
        catch (PostgresException e) when (e.SqlState == PostgresErrorCodes.ForeignKeyViolation) { return Error.NotFound(); }
    }

    public async Task<Result> DeleteAsync(Guid userId, Guid id, CancellationToken ct = default)
    {
        try
        {
            return await DeleteInnerAsync(userId, id, ct);
        }
        catch (OversellException) { return OversellError; }        // taking out a buy can leave a later sale without its pieces; the delete was rolled back
    }

    private async Task<Result> DeleteInnerAsync(Guid userId, Guid id, CancellationToken ct) =>
        await db.InTransactionAsync<Result>(async (conn, tx) =>
        {
            if (await conn.Cmd(tx, "select account_id from depot_trades where user_id = $1 and id = $2", userId, id).ExecuteScalarAsync(ct) is not Guid accountId) return Error.NotFound();
            await conn.ExecAsync(tx, AccountLock.Sql, ct, accountId);
            await conn.ExecAsync(tx, "delete from depot_trades where user_id = $1 and id = $2", ct, userId, id);
            await CheckAsync(conn, tx, userId, accountId, ct);
            await audit.AddAsync(conn, tx, userId, "depot.trade_deleted", id, null, ct);
            return Result.Success;
        }, ct);

    /// <summary>Thrown inside the transaction of a write that would leave a position below zero: it rolls the write back (a transaction commits whatever a callback returns, only an exception undoes it).</summary>
    private sealed class OversellException : Exception;

    private static readonly Error OversellError = Error.Conflict("depot.oversell", "That trade would take a position below zero.");

    /// <summary>The account's ledger as it is inside the transaction, against its snapshots: refused with <c>depot.oversell</c> when a position would be below zero on any day (the transaction then rolls back).</summary>
    private async Task<Result> CheckAsync(NpgsqlConnection conn, NpgsqlTransaction tx, Guid userId, Guid accountId, CancellationToken ct)
    {
        var trades = new List<Trade>();
        await using (var cmd = conn.Cmd(tx, $"select {Columns} from depot_trades where user_id = $1 and account_id = $2", userId, accountId))
        await using (var r = await cmd.ExecuteReaderAsync(ct)) while (await r.ReadAsync(ct)) trades.Add(Read(r));
        var snapshots = new List<Snapshot>();
        await using (var cmd = conn.Cmd(tx, "select id, as_of from depot_snapshots where user_id = $1 and account_id = $2", userId, accountId))
        await using (var r = await cmd.ExecuteReaderAsync(ct)) while (await r.ReadAsync(ct)) snapshots.Add(new(r.GetGuid(0), accountId, r.GetFieldValue<DateOnly>(1), []));
        for (var i = 0; i < snapshots.Count; i++)
        {
            var positions = new List<SnapPosition>();
            await using var cmd = conn.Cmd(tx, "select security_id, quantity from depot_snapshot_positions where user_id = $1 and snapshot_id = $2", userId, snapshots[i].Id);
            await using var r = await cmd.ExecuteReaderAsync(ct);
            while (await r.ReadAsync(ct)) positions.Add(new(r.GetGuid(0), r.GetDecimal(1), null, null, null, null, null, null, null));
            snapshots[i] = snapshots[i] with { Positions = positions };
        }
        return DepotLedger.Oversell(trades, snapshots) is null ? Result.Success : throw new OversellException();
    }

    // ---- dismissed proposals

    public async Task<HashSet<Guid>> DismissedAsync(Guid userId, CancellationToken ct = default) =>
        [.. await db.QueryAsync("select booking_id from depot_booking_dismissals where user_id = $1", r => r.GetGuid(0), ct, userId)];

    public Task DismissAsync(Guid userId, IReadOnlyList<Guid> bookingIds, CancellationToken ct = default) =>
        db.ExecAsync("insert into depot_booking_dismissals (user_id, booking_id, at) select $1, id, $3 from bookings where user_id = $1 and id = any($2) on conflict do nothing", ct, userId, bookingIds.ToArray(), time.GetUtcNow());

    public async Task<HashSet<Guid>> BookedTradesAsync(Guid userId, CancellationToken ct = default) =>
        [.. await db.QueryAsync("select booking_id from depot_trades where user_id = $1 and booking_id is not null", r => r.GetGuid(0), ct, userId)];
}
