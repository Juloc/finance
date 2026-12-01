using System.Text.Json;
using Base.Core;
using Base.Data;

namespace Finance.Audit;

/// <summary>The audit row of a change, written inside the transaction of the service that makes it (ARCHITECTURE 8): a change without its row cannot happen. Plain facts only, never a secret and never an amount.</summary>
public static class AuditLog
{
    public static ValueTask<int> AddAsync(SqlTx tx, TimeProvider time, Guid userId, string action, Guid? subject, IReadOnlyDictionary<string, string>? detail, CancellationToken ct) =>
        tx.ExecAsync("insert into app_audit (id, user_id, at, action, subject, detail) values ($1, $2, $3, $4, $5, $6::jsonb)", ct,
            Ids.New(), userId, time.GetUtcNow(), action, subject, JsonSerializer.Serialize(detail ?? new Dictionary<string, string>()));
}
