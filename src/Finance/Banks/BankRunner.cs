using Base.Data;
using Base.Web;
using Microsoft.Extensions.Hosting;
using Npgsql;

namespace Finance.Banks;

/// <summary>
/// One piece of work of the runner. <paramref name="Name"/> is its row in <c>job_state</c>, <paramref name="Every"/> how long after a success it is due
/// again (zero: at every tick), <paramref name="Run"/> the work. A job that throws is a failure of that job only.
/// </summary>
public sealed record RunnerJob(string Name, TimeSpan Every, Func<CancellationToken, Task> Run);

/// <summary>
/// The background runner (ARCHITECTURE 6.3): one <see cref="BackgroundService"/> that wakes every 15 minutes, or when <see cref="RunnerWake"/> says so, and
/// runs the jobs that are due. The 15 minutes are only the grain: what is due is decided by <c>job_state</c> in the database, so a restart loses
/// nothing and two instances never do the same work, because a tick needs an advisory lock and without it is skipped. Time comes from the
/// <see cref="TimeProvider"/> (CODE-05), so a test moves a week in one line. A job's failure stops no other job and shows in the health (CONTRACT-01).
/// </summary>
public sealed class BankRunner(NpgsqlDataSource db, JobStateStore state, IEnumerable<RunnerJob> work, RunnerWake wake, HealthState health, TimeProvider time,
    IHostApplicationLifetime lifetime, ILogger<BankRunner> log) : BackgroundService
{
    public static readonly TimeSpan Grain = TimeSpan.FromMinutes(15);

    /// <summary>A connection that has failed this many times in a row is <c>failing</c> (it still backs off by itself).</summary>
    public const int FailingFrom = 3;
    private static readonly TimeSpan StartDelay = TimeSpan.FromMinutes(1), LongestBackoff = TimeSpan.FromHours(24);

    /// <summary>The signal of the health: some job ended in an exception and has not succeeded since (cleared by its next success).</summary>
    public const string JobFailedSignal = "runner.job_failed";

    // the lock is per schema as well as per database: two apps (or two tests) in different schemas of one database must not hold each other off
    private const string LockKey = "hashtextextended('finance.runner:' || current_schema(), 0)";

    private readonly RunnerJob[] _jobs = [.. work];

    /// <summary>
    /// The wait after the n-th failure in a row: twice as long each time, from the job's own interval (at least one grain, so a job that runs at every
    /// tick does not hammer a broken thing), and never longer than a day. A back-off is for a fault; the same shape serves a connection later.
    /// </summary>
    public static TimeSpan Backoff(TimeSpan every, int failures) =>
        TimeSpan.FromTicks((long)Math.Min((every > Grain ? every : Grain).Ticks * Math.Pow(2, Math.Min(failures, 30) - 1), LongestBackoff.Ticks));

    protected override async Task ExecuteAsync(CancellationToken stop)
    {
        try
        {
            var started = new TaskCompletionSource();
            using (lifetime.ApplicationStarted.Register(() => started.TrySetResult()))
            using (stop.Register(() => started.TrySetCanceled(stop)))
                await started.Task;
            await Task.Delay(StartDelay, time, stop);
            log.LogInformation("The runner starts: {Jobs}", string.Join(", ", _jobs.Select(j => j.Name)));
            while (true)
            {
                try { await TickAsync(stop); }
                catch (Exception e) when (e is not OperationCanceledException) { log.LogWarning(e, "A tick of the runner failed"); }
                await SleepAsync(stop);
            }
        }
        catch (OperationCanceledException) when (stop.IsCancellationRequested) { /* the app stops */ }
    }

    private async Task SleepAsync(CancellationToken stop)
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(stop);
        await Task.WhenAny(Task.Delay(Grain, time, limit.Token), wake.Next);
        await limit.CancelAsync();
        stop.ThrowIfCancellationRequested();
        wake.Clear();
    }

    /// <summary>
    /// One tick: takes the lock, runs every job that is due, one after another in their order, each in its own <c>try</c>, and sets the health.
    /// Returns false when another instance holds the lock (this tick does nothing).
    /// </summary>
    public async Task<bool> TickAsync(CancellationToken ct)
    {
        await using var conn = await db.OpenConnectionAsync(ct);
        if (!await TryLockAsync(conn, ct)) return false;
        try
        {
            foreach (var job in _jobs) await RunIfDueAsync(job, ct);
            health.Set(JobFailedSignal, await state.AnyFailingAsync(ct));
        }
        finally { await conn.Cmd(null, $"select pg_advisory_unlock({LockKey})").ExecuteScalarAsync(CancellationToken.None); }
        return true;
    }

    private static async Task<bool> TryLockAsync(NpgsqlConnection conn, CancellationToken ct) =>
        (bool)(await conn.Cmd(null, $"select pg_try_advisory_lock({LockKey})").ExecuteScalarAsync(ct))!;

    private async Task RunIfDueAsync(RunnerJob job, CancellationToken ct)
    {
        var now = time.GetUtcNow();
        if (await state.NextRunAsync(job.Name, now, ct) > now) return;
        await state.StartedAsync(job.Name, now, ct);
        try
        {
            await job.Run(ct);
            await state.FinishedAsync(job.Name, time.GetUtcNow(), time.GetUtcNow() + job.Every, ct);
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            // the exception is logged, never stored: the table holds a code, not what a failing statement happened to say
            log.LogWarning(e, "The job {Job} failed", job.Name);
            var failures = await state.FailedAsync(job.Name, time.GetUtcNow(), JobFailedSignal, n => time.GetUtcNow() + Backoff(job.Every, n), ct);
            log.LogWarning("The job {Job} has failed {Failures} time(s) in a row", job.Name, failures);
        }
    }
}

/// <summary>
/// The way to ask the runner for a tick now (the choice of accounts does, so the first read of a bank does not wait for the grain). A signal of its
/// own, not a method of the runner, so the rest of the app depends on a signal and not on a hosted service.
/// </summary>
public sealed class RunnerWake
{
    private TaskCompletionSource _signal = New();

    private static TaskCompletionSource New() => new(TaskCreationOptions.RunContinuationsAsynchronously);

    public void Wake() => _signal.TrySetResult();

    /// <summary>Completes at the next <see cref="Wake"/>, or at once when one came since the last <see cref="Clear"/>.</summary>
    public Task Next => _signal.Task;

    /// <summary>The runner has answered the wakes so far (it is about to tick): the next one is a new one.</summary>
    public void Clear() => Interlocked.Exchange(ref _signal, New());
}
