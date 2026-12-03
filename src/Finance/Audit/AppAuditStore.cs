using System.Text.Json;
using Base.Core;
using Base.Data;
using Npgsql;

namespace Finance.Audit;

/// <summary>
/// What changes something important, one row in <c>app_audit</c> (ARCHITECTURE 8). It is written inside the transaction of the change, so a change
/// without its row (or a row without its change) cannot happen. The detail names the subject and plain facts such as a kind: never a secret and never
/// an amount, which is why it takes text values only and no <see cref="Money"/>.
/// </summary>
public sealed class AppAuditStore(TimeProvider time)
{
    public Task AddAsync(NpgsqlConnection conn, NpgsqlTransaction tx, Guid userId, string action, Guid? subject, IReadOnlyDictionary<string, string>? detail, CancellationToken ct) =>
        conn.ExecAsync(tx, "insert into app_audit (id, user_id, at, action, subject, detail) values ($1, $2, $3, $4, $5, $6::jsonb)", ct,
            Ids.New(), userId, time.GetUtcNow(), action, subject, JsonSerializer.Serialize(detail ?? new Dictionary<string, string>()));

    /// <summary>The same row inside the transaction of a write service (<c>c.Tx</c>), so the change and its entry are one commit.</summary>
    public ValueTask<int> AddAsync(SqlTx tx, Guid userId, string action, Guid? subject, IReadOnlyDictionary<string, string>? detail, CancellationToken ct) =>
        tx.ExecAsync("insert into app_audit (id, user_id, at, action, subject, detail) values ($1, $2, $3, $4, $5, $6::jsonb)", ct,
            Ids.New(), userId, time.GetUtcNow(), action, subject, JsonSerializer.Serialize(detail ?? new Dictionary<string, string>()));

    public ValueTask<int> AddAsync(Finance.Logic.IWriteDb db, Guid userId, string action, Guid? subject, IReadOnlyDictionary<string, string>? detail, CancellationToken ct) =>
        db.ExecAsync("insert into app_audit (id, user_id, at, action, subject, detail) values ($1, $2, $3, $4, $5, $6::jsonb)", ct,
            Ids.New(), userId, time.GetUtcNow(), action, subject, JsonSerializer.Serialize(detail ?? new Dictionary<string, string>()));
}
