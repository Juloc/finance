using Base.Core;
using Base.Data;
using Finance.Accounts;
using Finance.Logic;
using Npgsql;

namespace Finance.Depot;

/// <summary>
/// The securities of a person and their prices (ARCHITECTURE 15.1, 15.4). A security is the person's (identified by ISIN, else WKN only); <c>security_prices</c> is per person on purpose: a shared cache of ISINs
/// would say that somebody holds them. Every statement names the owner (DATA-03). A security that a trade or a snapshot names cannot be deleted from under it.
/// </summary>
public sealed class SecurityStore(NpgsqlDataSource db, TimeProvider time, PersonDay days)
{
    public const int MaxSecurities = 2000, MaxManualPrices = 20_000;
    private const string Columns = "id, isin, wkn, name, price_symbol, symbol_checked_on, price_error";

    private static Security Read(NpgsqlDataReader r) => new(r.GetGuid(0), r.TextOrNull(1), r.TextOrNull(2), r.GetString(3), r.TextOrNull(4), r.IsDBNull(5) ? null : r.GetFieldValue<DateOnly>(5), r.TextOrNull(6));

    public Task<List<Security>> ListAsync(Guid userId, CancellationToken ct = default) =>
        db.QueryAsync($"select {Columns} from securities where user_id = $1 order by name, id", Read, ct, userId);

    public Task<Security?> GetAsync(Guid userId, Guid id, CancellationToken ct = default) => db.FirstAsync($"select {Columns} from securities where user_id = $1 and id = $2", Read, ct, userId, id);

    /// <summary>The securities of the person on the request's own read connection (the page's read).</summary>
    public static async Task<List<Security>> ListAsync(SqlScope sql, Guid userId, CancellationToken ct) =>
        await 
        sql.QueryAsync($"select {Columns} from securities where user_id = $1 order by name, id", Read, ct, userId);

    /// <summary>The person's securities inside the caller's transaction.</summary>
    public ValueTask<List<Security>> ListAsync(IWriteDb w, Guid userId, CancellationToken ct) =>
        w.QueryAsync($"select {Columns} from securities where user_id = $1 order by name, id", Read, ct, userId);

    /// <summary>The security with this ISIN (else WKN) or a new one, in the transaction of the caller, which holds the person's lock.</summary>
    public async Task<Result<Security>> FindOrCreateAsync(IWriteDb w, Guid userId, string? isin, string? wkn, string name, CancellationToken ct)
    {
        if (isin is null && wkn is null) return Error.Invalid("security.no_identifier", "A security needs an ISIN or a WKN.");
        var rows = await w.QueryAsync($"select {Columns} from securities where user_id = $1 and (($2::text is not null and isin = $2) or ($2::text is null and $3::text is not null and isin is null and wkn = $3)) limit 1", Read, ct, userId, isin, wkn);
        if (rows.Count > 0) return rows[0];
        if ((await w.QueryAsync("select count(*) from securities where user_id = $1", r => r.GetInt64(0), ct, userId))[0] >= MaxSecurities) return Error.Conflict("security.too_many", "There are too many securities.");
        var id = Ids.New();
        await w.ExecAsync("insert into securities (id, user_id, isin, wkn, name, created_at) values ($1, $2, $3, $4, $5, $6)", ct, id, userId, isin, wkn, name, time.GetUtcNow());
        return new Security(id, isin, wkn, name, null, null, null);
    }

    /// <summary>Renames a security and sets its price symbol (a corrected symbol is asked again: the old error no longer says anything), in the caller's transaction; "not found" when it is not the person's.</summary>
    public async Task<Result> UpdateAsync(IWriteDb w, Guid userId, Guid id, string name, string? symbol, CancellationToken ct) =>
        await w.ExecAsync("update securities set name = $3, price_symbol = $4, price_error = case when price_symbol is distinct from $4 then null else price_error end where user_id = $1 and id = $2", ct, userId, id, name, symbol) == 0 ? Error.NotFound() : Result.Success;

    /// <summary>Deletes a security nothing names: a conflict when a trade or a snapshot still does, "not found" when it is not the person's.</summary>
    public async Task<Result> DeleteAsync(IWriteDb w, Guid userId, Guid id, CancellationToken ct)
    {
        if ((await w.QueryAsync("select 1 from securities where user_id = $1 and id = $2", r => r.GetInt32(0), ct, userId, id)).Count == 0) return Error.NotFound();
        if ((await w.QueryAsync("select 1 from depot_trades where user_id = $1 and security_id = $2 union all select 1 from depot_snapshot_positions where user_id = $1 and security_id = $2", r => r.GetInt32(0), ct, userId, id)).Count > 0)
            return Error.Conflict("security.in_use", "A trade or a report still names this security.");
        await w.ExecAsync("delete from securities where user_id = $1 and id = $2", ct, userId, id);
        return Result.Success;
    }

    /// <summary>A price the person typed, in the caller's transaction (see <see cref="AddManualPriceAsync(Guid, Guid, DateOnly, decimal, string, CancellationToken)"/>).</summary>
    public async Task<Result> AddManualPriceAsync(IWriteDb w, Guid userId, Guid securityId, DateOnly day, decimal price, string currency, CancellationToken ct)
    {
        await PersonLock.TakeAsync(w, userId, ct);
        if ((await w.QueryAsync("select 1 from securities where user_id = $1 and id = $2", r => r.GetInt32(0), ct, userId, securityId)).Count == 0) return Error.NotFound();
        var replaces = (await w.QueryAsync("select 1 from security_prices where user_id = $1 and security_id = $2 and day = $3 and source = 'manual'", r => r.GetInt32(0), ct, userId, securityId, day)).Count > 0;
        if (!replaces && (await w.QueryAsync("select count(*) from security_prices where user_id = $1 and source = 'manual'", r => r.GetInt64(0), ct, userId))[0] >= MaxManualPrices)
            return Error.Conflict("security.too_many_prices", "There are too many prices.");
        await w.ExecAsync(
            """
            insert into security_prices (user_id, security_id, day, source, price, currency) values ($1, $2, $3, 'manual', $4, $5)
            on conflict (security_id, day, source) do update set price = excluded.price, currency = excluded.currency
            """, ct, userId, securityId, day, price, currency);
        return Result.Success;
    }

    /// <summary>The security with this ISIN (else WKN) or a new one, inside a transaction that holds the person's lock. A holding with neither identifier is not a security.</summary>
    public async Task<Result<Security>> FindOrCreateAsync(NpgsqlConnection conn, NpgsqlTransaction tx, Guid userId, string? isin, string? wkn, string name, CancellationToken ct)
    {
        if (isin is null && wkn is null) return Error.Invalid("security.no_identifier", "A security needs an ISIN or a WKN.");
        var rows = new List<Security>();
        await using (var cmd = conn.Cmd(tx, $"select {Columns} from securities where user_id = $1 and (($2::text is not null and isin = $2) or ($2::text is null and $3::text is not null and isin is null and wkn = $3)) limit 1", userId, isin, wkn))
        await using (var r = await cmd.ExecuteReaderAsync(ct)) while (await r.ReadAsync(ct)) rows.Add(Read(r));
        if (rows.Count > 0) return rows[0];
        if (Convert.ToInt64(await conn.Cmd(tx, "select count(*) from securities where user_id = $1", userId).ExecuteScalarAsync(ct)) >= MaxSecurities) return Error.Conflict("security.too_many", "There are too many securities.");
        var id = Ids.New();
        await conn.ExecAsync(tx, "insert into securities (id, user_id, isin, wkn, name, created_at) values ($1, $2, $3, $4, $5, $6)", ct, id, userId, isin, wkn, name, time.GetUtcNow());
        return new Security(id, isin, wkn, name, null, null, null);
    }

    /// <summary>The security a person names by ISIN or WKN, made when it is new (under the person's lock, with the cap).</summary>
    public Task<Result<Security>> EnsureAsync(Guid userId, string? isin, string? wkn, string name, CancellationToken ct = default) =>
        db.InTransactionAsync<Result<Security>>(async (conn, tx) =>
        {
            await PersonLock.TakeAsync(conn, tx, userId, ct);
            return await FindOrCreateAsync(conn, tx, userId, isin, wkn, name, ct);
        }, ct);

    public Task<int> UpdateAsync(Guid userId, Guid id, string name, string? symbol, CancellationToken ct = default) =>
        // a corrected symbol is asked again: the old error no longer says anything
        db.ExecAsync("update securities set name = $3, price_symbol = $4, price_error = case when price_symbol is distinct from $4 then null else price_error end where user_id = $1 and id = $2", ct, userId, id, name, symbol);

    /// <summary>Deletes a security nothing names; false when a trade or a snapshot still does (the foreign keys restrict), null when it is not the person's.</summary>
    public async Task<bool?> DeleteAsync(Guid userId, Guid id, CancellationToken ct = default)
    {
        try { return await db.ExecAsync("delete from securities where user_id = $1 and id = $2", ct, userId, id) > 0 ? true : null; }
        catch (PostgresException e) when (e.SqlState is PostgresErrorCodes.ForeignKeyViolation or PostgresErrorCodes.RestrictViolation) { return false; }
    }

    public Task SetOutcomeAsync(Guid userId, Guid id, string? symbol, string? error, CancellationToken ct) =>
        db.ExecAsync("update securities set price_symbol = coalesce($3, price_symbol), symbol_checked_on = case when $3::text is not null then $5 else symbol_checked_on end, price_error = $4 where user_id = $1 and id = $2",
            ct, userId, id, symbol, error, days.Today);

    // ---- prices

    public Task StorePricesAsync(Guid userId, Guid securityId, IReadOnlyList<(DateOnly Day, decimal Price, string Currency)> rows, string source, CancellationToken ct) =>
        db.InTransactionAsync(async (conn, tx) =>
        {
            foreach (var r in rows)
                await conn.ExecAsync(tx,
                    """
                    insert into security_prices (user_id, security_id, day, source, price, currency) values ($1, $2, $3, $4, $5, $6)
                    on conflict (security_id, day, source) do update set price = excluded.price, currency = excluded.currency
                    """, ct, userId, securityId, r.Day, source, r.Price, r.Currency);
        }, ct);

    /// <summary>A price the person typed, one per security and day (a new one for the same day replaces it). At most <see cref="MaxManualPrices"/> a person: the table of a person must not grow without end through a loop of requests; a security of somebody else is "not found".</summary>
    public Task<Result> AddManualPriceAsync(Guid userId, Guid securityId, DateOnly day, decimal price, string currency, CancellationToken ct) =>
        db.InTransactionAsync<Result>(async (conn, tx) =>
        {
            await PersonLock.TakeAsync(conn, tx, userId, ct);
            if (await conn.Cmd(tx, "select 1 from securities where user_id = $1 and id = $2", userId, securityId).ExecuteScalarAsync(ct) is null) return Error.NotFound();
            var replaces = await conn.Cmd(tx, "select 1 from security_prices where user_id = $1 and security_id = $2 and day = $3 and source = 'manual'", userId, securityId, day).ExecuteScalarAsync(ct) is not null;
            if (!replaces && Convert.ToInt64(await conn.Cmd(tx, "select count(*) from security_prices where user_id = $1 and source = 'manual'", userId).ExecuteScalarAsync(ct)) >= MaxManualPrices)
                return Error.Conflict("security.too_many_prices", "There are too many prices.");
            await conn.ExecAsync(tx,
                """
                insert into security_prices (user_id, security_id, day, source, price, currency) values ($1, $2, $3, 'manual', $4, $5)
                on conflict (security_id, day, source) do update set price = excluded.price, currency = excluded.currency
                """, ct, userId, securityId, day, price, currency);
            return Result.Success;
        }, ct);

    public async Task<PriceBook> BookAsync(Guid userId, CancellationToken ct = default) =>
        new(await db.QueryAsync("select security_id, day, source, price, currency from security_prices where user_id = $1", r => new PriceRow(r.GetGuid(0), r.GetFieldValue<DateOnly>(1), r.GetString(2), r.GetDecimal(3), r.GetString(4)), ct, userId));

    /// <summary>The newest stored market day of each security of the person that has one: the job fetches the stalest first, and a security with none is the stalest of all.</summary>
    public async Task<Dictionary<Guid, DateOnly>> NewestMarketDaysAsync(Guid userId, CancellationToken ct = default) =>
        (await db.QueryAsync("select security_id, max(day) from security_prices where user_id = $1 and source = 'market' group by security_id", r => (r.GetGuid(0), r.GetFieldValue<DateOnly>(1)), ct, userId)).ToDictionary(x => x.Item1, x => x.Item2);

    /// <summary>The oldest stored market day of a security, or null: an index fund is fetched back to the person's first trade.</summary>
    public async Task<DateOnly?> OldestMarketDayAsync(Guid userId, Guid securityId, CancellationToken ct = default) =>
        (await db.QueryAsync("select min(day) from security_prices where user_id = $1 and security_id = $2 and source = 'market' having count(*) > 0", r => r.GetFieldValue<DateOnly>(0), ct, userId, securityId)) is [var day] ? day : null;

    public Task<List<Guid>> PeopleAsync(CancellationToken ct = default) => db.QueryAsync("select distinct user_id from securities where not access_halted(user_id)", r => r.GetGuid(0), ct);
}
