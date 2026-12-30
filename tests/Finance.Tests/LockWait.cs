using Base.Data;
using Npgsql;

namespace Finance.Tests;

/// <summary>A test that says "this waits for that lock" asks the database, not the clock: <c>pg_blocking_pids</c> names who holds back whom.</summary>
internal static class LockWait
{
    /// <summary>True as soon as another session waits for a lock the backend <paramref name="holder"/> holds; false when <paramref name="work"/> ends first (it did not wait).</summary>
    public static async Task<bool> BlockedByAsync(NpgsqlDataSource db, int holder, Task work)
    {
        var until = DateTime.UtcNow + TimeSpan.FromSeconds(30);
        while (!work.IsCompleted)
        {
            var waiting = await db.ScalarAsync<long>("select count(*) from pg_stat_activity where datname = current_database() and $1 = any(pg_blocking_pids(pid))", CancellationToken.None, holder);
            if (waiting > 0) return true;
            if (DateTime.UtcNow > until) throw new TimeoutException("Nothing waited for the lock and the work did not end.");
            await Task.Delay(10);
        }
        return false;
    }
}
