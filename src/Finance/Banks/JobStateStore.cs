using Base.Data;
using Npgsql;

namespace Finance.Banks;

/// <summary>
/// <c>job_state</c>: when each background job runs next and how it fared (ARCHITECTURE 6.3). The one table of the app that belongs to no person, so
/// no statement here names an owner; it holds a job's name and its times, never data of anybody. Everything the runner remembers is here and nothing
/// in memory, so a restart in the middle of a week loses nothing.
/// </summary>
public sealed class JobStateStore(NpgsqlDataSource db)
{
    /// <summary>When the job is due next. A job seen for the first time is due at once.</summary>
    public async Task<DateTimeOffset> NextRunAsync(string job, DateTimeOffset now, CancellationToken ct)
    {
        await db.ExecAsync("insert into job_state (job, next_run_at) values ($1, $2) on conflict (job) do nothing", ct, job, now);
        return (await db.QueryAsync("select next_run_at from job_state where job = $1", r => r.Time(0), ct, job)).Single();
    }

    public Task StartedAsync(string job, DateTimeOffset now, CancellationToken ct) =>
        db.ExecAsync("update job_state set last_started_at = $2 where job = $1", ct, job, now);

    public Task FinishedAsync(string job, DateTimeOffset now, DateTimeOffset next, CancellationToken ct) =>
        db.ExecAsync("update job_state set last_finished_at = $2, next_run_at = $3, failures = 0, error_code = null where job = $1", ct, job, now, next);

    /// <summary>Counts the failure and sets the next run from the number of failures in a row, which it returns.</summary>
    public async Task<int> FailedAsync(string job, DateTimeOffset now, string errorCode, Func<int, DateTimeOffset> next, CancellationToken ct)
    {
        var failures = await db.ScalarAsync<int>("update job_state set last_finished_at = $2, failures = failures + 1, error_code = $3 where job = $1 returning failures", ct, job, now, errorCode);
        await db.ExecAsync("update job_state set next_run_at = $2 where job = $1", ct, job, next(failures));
        return failures;
    }

    public async Task<bool> AnyFailingAsync(CancellationToken ct) => await db.ScalarAsync<bool>("select exists (select 1 from job_state where failures > 0)", ct);

    /// <summary>Whether the job's last run failed (and it has not succeeded since): what a page may say about a job, never a text.</summary>
    public async Task<bool> IsFailingAsync(string job, CancellationToken ct) => await db.ScalarAsync<bool>("select exists (select 1 from job_state where job = $1 and failures > 0)", ct, job);
}
