using Base.Data;
using Npgsql;

namespace Finance.Accounts;

/// <summary>
/// The one-writer-per-account lock (ARCHITECTURE 3.1): whoever writes bookings of an account takes it first, inside its transaction. An import, a
/// booking by hand and, from milestone 2, a sync of the same account all take this one, so they cannot interleave. <c>$1</c> is the account's id.
/// </summary>
public static class AccountLock
{
    public const string Sql = "select pg_advisory_xact_lock(hashtextextended('account:' || $1::text, 0))";

    /// <summary>
    /// Takes the lock of every account of the person, in the order of their ids: for what changes bookings across accounts (a merchant, a learned rule). Two
    /// writers that take several locks always take them in this order, so they can never wait for each other.
    /// </summary>
    public static async Task TakeAllAsync(NpgsqlConnection conn, NpgsqlTransaction tx, Guid userId, CancellationToken ct)
    {
        var accounts = new List<Guid>();
        await using (var cmd = conn.Cmd(tx, "select id from accounts where user_id = $1 order by id", userId))
        await using (var r = await cmd.ExecuteReaderAsync(ct))
            while (await r.ReadAsync(ct)) accounts.Add(r.GetGuid(0));
        foreach (var account in accounts) await conn.ExecAsync(tx, Sql, ct, account);
    }

    /// <summary>
    /// Takes the lock of every account that holds one of the given bookings, in the order of their ids: for a change of a person's own to bookings across accounts (a
    /// collection's membership, which stamps <c>updated_at</c>). Ids that are not the person's have no account and lock nothing.
    /// </summary>
    public static async Task TakeForBookingsAsync(NpgsqlConnection conn, NpgsqlTransaction tx, Guid userId, Guid[] bookingIds, CancellationToken ct)
    {
        var accounts = new List<Guid>();
        await using (var cmd = conn.Cmd(tx, "select distinct account_id from bookings where user_id = $1 and id = any($2) order by 1", userId, bookingIds))
        await using (var r = await cmd.ExecuteReaderAsync(ct))
            while (await r.ReadAsync(ct)) accounts.Add(r.GetGuid(0));
        foreach (var account in accounts) await conn.ExecAsync(tx, Sql, ct, account);
    }

    /// <summary><see cref="TakeAllAsync(NpgsqlConnection, NpgsqlTransaction, Guid, CancellationToken)"/> in the transaction of a service call.</summary>
    public static async Task TakeAllAsync(Finance.Logic.IWriteDb db, Guid userId, CancellationToken ct)
    {
        foreach (var account in await db.QueryAsync("select id from accounts where user_id = $1 order by id", r => r.GetGuid(0), ct, userId)) await db.ExecAsync(Sql, ct, account);
    }

    /// <summary><see cref="TakeForBookingsAsync(NpgsqlConnection, NpgsqlTransaction, Guid, Guid[], CancellationToken)"/> in the transaction of a service call.</summary>
    public static async Task TakeForBookingsAsync(Finance.Logic.IWriteDb db, Guid userId, Guid[] bookingIds, CancellationToken ct)
    {
        foreach (var account in await db.QueryAsync("select distinct account_id from bookings where user_id = $1 and id = any($2) order by 1", r => r.GetGuid(0), ct, userId, bookingIds)) await db.ExecAsync(Sql, ct, account);
    }
}
