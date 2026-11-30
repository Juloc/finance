using Base.Core;
using Base.Data;
using Finance.Accounts;
using Npgsql;

namespace Finance.Hints;

/// <summary>The dismissals of hints (ARCHITECTURE 16.4): a key and the day it stops being hidden. At most <see cref="MaxDismissals"/> per person, counted and written under the person's lock.</summary>
public sealed class HintStore(NpgsqlDataSource db, TimeProvider time)
{
    public const int MaxDismissals = 500, HiddenDays = 30;

    public async Task<HashSet<string>> HiddenAsync(Guid userId, DateOnly today, CancellationToken ct) =>
        [.. await db.QueryAsync("select key from hint_dismissals where user_id = $1 and until > $2", r => r.GetString(0), ct, userId, today)];

    public async Task<Result> DismissAsync(Guid userId, string key, DateOnly today, CancellationToken ct) =>
        await db.InTransactionAsync<Result>(async (conn, tx) =>
        {
            await PersonLock.TakeAsync(conn, tx, userId, ct);
            if (Convert.ToInt64(await conn.Cmd(tx, "select count(*) from hint_dismissals where user_id = $1 and key <> $2", userId, key).ExecuteScalarAsync(ct)) >= MaxDismissals)
                return Error.Conflict("hint.too_many", "Too many hints are hidden.");
            await conn.ExecAsync(tx, "insert into hint_dismissals (user_id, key, until) values ($1, $2, $3) on conflict (user_id, key) do update set until = excluded.until", ct, userId, key, today.AddDays(HiddenDays));
            return Result.Success;
        }, ct);

    /// <summary>The job `hints` (ARCHITECTURE 16.5): the dismissals whose day has passed, for everybody, and nothing else.</summary>
    public Task<int> PurgeAsync(CancellationToken ct) =>
        db.ExecAsync("delete from hint_dismissals where until <= $1", ct, DateOnly.FromDateTime(time.GetLocalNow().DateTime));
}
