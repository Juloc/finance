using System.Collections.Concurrent;

namespace Finance.Jobs;

/// <summary>What the page reads of a job: running or done, the step it is on and how far it is (done of total; total 0 when it cannot say).</summary>
public sealed record JobView(string State, string? Step, long Done, long Total);

/// <summary>
/// The progress of a long request, kept in memory per person (DECISIONS: live progress). The page names a job with <c>?job=&lt;guid&gt;</c> on the request that does the work and asks
/// <c>GET /api/jobs/{id}</c> while it runs; the answer of the work itself is still the answer of its request. An ended job is dropped after a minute, so a page that was lost can still
/// find out that it ended. Nothing here is stored and nothing but numbers and a step name is kept (no row, no name).
/// STOPGAP for the base's progress part (base 0.6.0, CODE-07): when the base brings its own, this registry goes.
/// </summary>
/// <remarks>A step that works through a list reports the place it is at (1 of n), so the page can say "3 von 5"; a step that counts what it did (rows written) reports that.</remarks>
public sealed class JobRegistry(TimeProvider time)
{
    private static readonly TimeSpan EndedFor = TimeSpan.FromMinutes(1), RunningFor = TimeSpan.FromHours(2);
    private const int PerPerson = 20;
    private readonly ConcurrentDictionary<(Guid User, Guid Id), JobProgress> jobs = new();

    /// <summary>Starts a job of the person under the id the page chose, or answers a progress that does nothing when the request names none (or one that is taken).</summary>
    public JobProgress Begin(Guid userId, Guid? id)
    {
        if (id is not { } jobId) return JobProgress.None;
        Sweep();
        if (jobs.Keys.Count(k => k.User == userId) >= PerPerson) return JobProgress.None;
        var job = new JobProgress(time);
        return jobs.TryAdd((userId, jobId), job) ? job : JobProgress.None;
    }

    /// <summary>The job of this person; null for an id that is not theirs, never was, or is dropped (the same answer for all three, DATA-03).</summary>
    public JobView? Find(Guid userId, Guid id)
    {
        Sweep();
        return jobs.TryGetValue((userId, id), out var job) ? job.View() : null;
    }

    private void Sweep()
    {
        var now = time.GetUtcNow();
        foreach (var (key, job) in jobs)
            if (job.IsOld(now, EndedFor, RunningFor)) jobs.TryRemove(key, out _);
    }
}

/// <summary>One job: the work reports its step and how far it is; disposing it ends it.</summary>
public sealed class JobProgress(TimeProvider? time) : IDisposable
{
    /// <summary>What a request without a job gets: every call does nothing, so the work reports without asking whether anybody listens.</summary>
    public static readonly JobProgress None = new(null);

    private readonly Lock gate = new();
    private string? step;
    private long done, total;
    private bool ended;
    private DateTimeOffset touched = time?.GetUtcNow() ?? default;

    public void Step(string name, long doneNow = 0, long totalNow = 0)
    {
        if (time is null) return;
        lock (gate) { (step, done, total, touched) = (name, doneNow, totalNow, time.GetUtcNow()); }
    }

    public void Dispose()
    {
        if (time is null) return;
        lock (gate) { ended = true; touched = time.GetUtcNow(); }
    }

    internal JobView View() { lock (gate) return new(ended ? "done" : "running", step, done, total); }

    internal bool IsOld(DateTimeOffset now, TimeSpan endedFor, TimeSpan runningFor) { lock (gate) return now - touched > (ended ? endedFor : runningFor); }
}
