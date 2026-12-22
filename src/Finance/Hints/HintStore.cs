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

    /// <summary>The job `hints` (ARCHITECTURE 16.5): the dismissals whose day has passed, for everybody, and nothing else.</summary>
    public Task<int> PurgeAsync(CancellationToken ct) =>
        db.ExecAsync("delete from hint_dismissals where until <= $1", ct, DateOnly.FromDateTime(time.GetLocalNow().DateTime));
}
