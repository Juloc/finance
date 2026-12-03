using Base.Data;
using Npgsql;

namespace Finance.Accounts;

/// <summary>
/// The lock of one person's shared structures (ARCHITECTURE 3.1): the category tree, the caps on rules, categories, merchants and collections, the picture quota
/// and the merchant merge. Whoever checks a count or a tree and then writes takes it first, inside its transaction, so two requests cannot both pass the check.
/// It is always taken <b>before</b> any account lock and never while holding one, so the two kinds can never wait for each other.
/// </summary>
public static class PersonLock
{
    public const string Sql = "select pg_advisory_xact_lock(hashtextextended('person:' || $1::text, 0))";

    public static Task TakeAsync(NpgsqlConnection conn, NpgsqlTransaction tx, Guid userId, CancellationToken ct) => conn.ExecAsync(tx, Sql, ct, userId);

    public static ValueTask<int> TakeAsync(Finance.Logic.IWriteDb db, Guid userId, CancellationToken ct) => db.ExecAsync(Sql, ct, userId);

    /// <summary>The longest one statement of an in-request scan (a rule preview, a recategorising) may run; PostgreSQL then cancels it (SQLSTATE 57014), whatever the driver's own limit is.</summary>
    public static Task LimitStatementsAsync(NpgsqlConnection conn, NpgsqlTransaction tx, CancellationToken ct) => conn.ExecAsync(tx, "set local statement_timeout = '30s'", ct);

    /// <summary>
    /// "One in-request scan per person at a time" (a rule preview, a recategorising; an export, with its own <paramref name="name"/>): a lock of the session that is held while other connections do the work.
    /// Null when this person's scan is running already. Dispose it to let the next one in; a dropped connection frees it, too.
    /// </summary>
    public static async Task<IAsyncDisposable?> TryHoldScanAsync(NpgsqlDataSource db, Guid userId, CancellationToken ct, string name = "scan")
    {
        var conn = await db.OpenConnectionAsync(ct);
        try
        {
            if (await conn.Cmd(null, "select pg_try_advisory_lock(hashtextextended($2 || ':' || $1::text, 0))", userId, name).ExecuteScalarAsync(ct) is true) return new Hold(conn, userId, name);
        }
        catch { await conn.DisposeAsync(); throw; }
        await conn.DisposeAsync();
        return null;
    }

    private sealed class Hold(NpgsqlConnection conn, Guid userId, string name) : IAsyncDisposable
    {
        public async ValueTask DisposeAsync()
        {
            try { await conn.Cmd(null, "select pg_advisory_unlock(hashtextextended($2 || ':' || $1::text, 0))", userId, name).ExecuteScalarAsync(); }
            finally { await conn.DisposeAsync(); }
        }
    }
}
