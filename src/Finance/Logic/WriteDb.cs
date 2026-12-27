using Base.Data;
using Npgsql;

namespace Finance.Logic;

/// <summary>
/// The statements of a write that more than one caller shares (the person's lock, the locks of the accounts, the audit row, the judging of contract links): the transaction of a service call (<see cref="SqlTx"/>) or a
/// connection and transaction of a store that has not moved yet (<see cref="ConnDb"/>). One body for both, so a rule that reads and writes in a transaction is written once.
/// </summary>
public interface IWriteDb
{
    ValueTask<List<T>> QueryAsync<T>(string sql, Func<NpgsqlDataReader, T> map, CancellationToken ct, params object?[] args);

    ValueTask<int> ExecAsync(string sql, CancellationToken ct, params object?[] args);
}

/// <summary>The transaction of a write service.</summary>
public sealed class TxDb(SqlTx tx) : IWriteDb
{
    public ValueTask<List<T>> QueryAsync<T>(string sql, Func<NpgsqlDataReader, T> map, CancellationToken ct, params object?[] args) => tx.QueryAsync(sql, map, ct, args);

    public ValueTask<int> ExecAsync(string sql, CancellationToken ct, params object?[] args) => tx.ExecAsync(sql, ct, args);
}

/// <summary>The reading connection of a request, for a read that shares its statements with a write.</summary>
public sealed class ScopeDb(SqlScope sql) : IWriteDb
{
    public ValueTask<List<T>> QueryAsync<T>(string text, Func<NpgsqlDataReader, T> map, CancellationToken ct, params object?[] args) => sql.QueryAsync(text, map, ct, args);

    public ValueTask<int> ExecAsync(string text, CancellationToken ct, params object?[] args) => throw new InvalidOperationException("A read only.");
}

/// <summary>A connection and transaction a store opened itself (stopgap of the move: the stores that have not become logic yet).</summary>
public sealed class ConnDb(NpgsqlConnection conn, NpgsqlTransaction? tx) : IWriteDb
{
    public async ValueTask<List<T>> QueryAsync<T>(string sql, Func<NpgsqlDataReader, T> map, CancellationToken ct, params object?[] args)
    {
        var rows = new List<T>();
        await using var cmd = conn.Cmd(tx, sql, args);
        await using var r = await cmd.ExecuteReaderAsync(ct);
        while (await r.ReadAsync(ct)) rows.Add(map(r));
        return rows;
    }

    public async ValueTask<int> ExecAsync(string sql, CancellationToken ct, params object?[] args) => await conn.ExecAsync(tx, sql, ct, args);
}
