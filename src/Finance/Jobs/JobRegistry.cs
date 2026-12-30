using System.Collections.Concurrent;
using Base.Core;
using Base.Web;

namespace Finance.Jobs;

/// <summary>What the page reads of a job: running, done or failed; the step it is on and how far it is (done of total; total 0 when it cannot say); how it ended (a word the page knows) and what it made (memory only), or the code of its error.</summary>
public sealed record JobView(string State, string? Step, long Done, long Total, string? Outcome = null, string? Error = null, object? Result = null, long Extra = 0);

/// <summary>How a job ended: a word the page that started it knows ("dry", "applied", "file"), and what it made (kept in memory with the job, never stored); or the error that stopped it.</summary>
public sealed record JobEnd(string Outcome, object? Result = null, Error? Failure = null)
{
    public static JobEnd Failed(Error error) => new("failed", null, error);
}

/// <summary>
/// The long jobs of the person (docs/MOVE-1.0.md, decision 6): an import's dry run and apply, a rollback, an export, a restore. A form post makes the job and answers at once with a redirect to the step's page that carries its id; the job runs
/// beside the request, and the page shows its progress as a live part (<see cref="Base.Ui.LiveRegion"/>: this registry tells the person's stream when a step moves) that can be taken up again by the id after a reload or a lost connection. What is
/// kept is memory only and per person: the step, the numbers, how it ended and what it made (a plan's counts, the path of an export's ZIP); an ended job is dropped after ten minutes (and its file with it), a running one after two hours.
/// Another person's id is "not found", as one that does not exist (DATA-03). The jobs of the 0.x endpoints that have not moved yet use <see cref="Begin"/>: the request itself is the work and reports into it.
/// </summary>
/// <remarks>A step that works through a list reports the place it is at (1 of n), so the page can say "3 von 5"; a step that counts what it did (rows written) reports that.</remarks>
public sealed class JobRegistry(TimeProvider time, LiveHub? hub = null, IHostApplicationLifetime? lifetime = null, ILogger<JobRegistry>? log = null, PersonDay? days = null, PersonStop? stops = null)
{
    /// <summary>The topic of a person's stream, and the region of the page that follows it.</summary>
    public static string Topic(Guid userId) => "jobs:" + userId.ToString("N");

    public const string Region = "job";

    private static readonly TimeSpan EndedFor = TimeSpan.FromMinutes(10), RunningFor = TimeSpan.FromHours(2);
    private const int PerPerson = 20, RunningPerPerson = 4;
    private readonly ConcurrentDictionary<(Guid User, Guid Id), JobProgress> jobs = new();

    /// <summary>Starts a job of the person under the id the page chose, or answers a progress that does nothing when the request names none (or one that is taken). The request itself is the work.</summary>
    public JobProgress Begin(Guid userId, Guid? id)
    {
        if (id is not { } jobId) return JobProgress.None;
        Sweep();
        if (jobs.Keys.Count(k => k.User == userId) >= PerPerson) return JobProgress.None;
        var job = new JobProgress(time, Told(userId));
        return jobs.TryAdd((userId, jobId), job) ? job : JobProgress.None;
    }

    /// <summary>
    /// Runs <paramref name="work"/> beside the request under the id the page will show, and answers whether it started (false: that id is taken, or the person has four running). The work gets its progress and the token of the server's
    /// stopping; <paramref name="about"/> is what the job works on (an import's upload), so a page opened without the job's id can still find it; whatever it ends with is the job's end, an error it returns or throws is the job's error (a code, never the text of an exception).
    /// </summary>
    public bool Start(Guid userId, Guid id, Func<JobProgress, CancellationToken, Task<JobEnd>> work, Guid? about = null)
    {
        Sweep();
        if (jobs.Count(j => j.Key.User == userId && j.Value.IsRunning) >= RunningPerPerson) return false;
        var job = new JobProgress(time, Told(userId)) { About = about };
        if (!jobs.TryAdd((userId, id), job)) return false;
        job.Step("starting");
        var stop = stops?.Of(userId) ?? CancellationToken.None;
        var zone = days?.Zone;       // the request is over before the job is: its person's day goes with it
        _ = Task.Run(async () =>
        {
            using var theirs = zone is null ? null : days!.As(zone);
            using var both = CancellationTokenSource.CreateLinkedTokenSource(stop, lifetime?.ApplicationStopping ?? CancellationToken.None);
            try
            {
                var end = await work(job, both.Token);
                if (end.Failure is { } failure) job.Fail(failure, end.Result); else job.Complete(end.Outcome, end.Result);
            }
            catch (OperationCanceledException) { job.Fail(new Error(ErrorKind.Conflict, "cancelled", "The job was cancelled.")); }
            catch (Exception e)
            {
                // the type only: the message of an exception may hold a row
                log?.LogError("A job ended with {Type}", e.GetType().Name);
                job.Fail(new Error(ErrorKind.Conflict, "failed", "The job failed."));
            }
        });
        return true;
    }

    /// <summary>The person's access ended: their jobs are gone (with what they made, a running one as soon as it ends). Who runs them is stopped by <see cref="PersonStop"/>.</summary>
    public void EndFor(Guid userId)
    {
        foreach (var key in jobs.Keys.Where(k => k.User == userId))
            if (jobs.TryRemove(key, out var job)) job.Drop();
    }

    /// <summary>The job of this person; null for an id that is not theirs, never was, or is dropped (the same answer for all three, DATA-03).</summary>
    public JobView? Find(Guid userId, Guid id)
    {
        Sweep();
        return jobs.TryGetValue((userId, id), out var job) ? job.View() : null;
    }

    /// <summary>The latest job of this person on <paramref name="about"/> (an apply or a map of an upload), running or ended while the registry still keeps it; or null.</summary>
    public JobView? FindLatestAbout(Guid userId, Guid about)
    {
        Sweep();
        return jobs.Where(j => j.Key.User == userId && j.Value.About == about).OrderByDescending(j => j.Value.Touched).FirstOrDefault().Value?.View();
    }

    /// <summary>The error a failed job of this person ended with (what a test or a caller needs beyond the code the page shows).</summary>
    public Error? Failure(Guid userId, Guid id) => jobs.TryGetValue((userId, id), out var job) ? job.Failure : null;

    /// <summary>Takes what an ended job made out of the registry (an export's file is then the caller's: it is sent once and deleted), or null.</summary>
    public T? Take<T>(Guid userId, Guid id) where T : class
    {
        return jobs.TryGetValue((userId, id), out var job) && job.Made is T ? job.TakeMade() as T : null;
    }

    private Action Told(Guid userId) => hub is null ? static () => { } : () => hub.PublishRegion(Topic(userId), Region);

    private void Sweep()
    {
        var now = time.GetUtcNow();
        foreach (var (key, job) in jobs)
            if (job.IsOld(now, EndedFor, RunningFor) && jobs.TryRemove(key, out _)) job.Drop();
    }
}

/// <summary>One job: the work reports its step and how far it is; ending it (completing, failing or disposing) tells the page.</summary>
public sealed class JobProgress(TimeProvider? time, Action? told = null) : IDisposable
{
    /// <summary>What a request without a job gets: every call does nothing, so the work reports without asking whether anybody listens.</summary>
    public static readonly JobProgress None = new(null);

    private static readonly TimeSpan Moved = TimeSpan.FromMilliseconds(250);
    private readonly Lock gate = new();
    private string? step, outcome, error;
    private long done, total, extra;
    private bool ended, dropped;
    private object? made;
    private Error? failure;
    private DateTimeOffset touched = time?.GetUtcNow() ?? default, told_at;

    /// <summary>What the job works on, when a page asks for it by that and not by the job's id.</summary>
    internal Guid? About { get; init; }
    internal DateTimeOffset Touched { get { lock (gate) return touched; } }
    internal bool IsRunning { get { lock (gate) return !ended; } }
    internal object? Made { get { lock (gate) return made; } }
    internal Error? Failure { get { lock (gate) return failure; } }

    public void Step(string name, long doneNow = 0, long totalNow = 0, long extraNow = 0)
    {
        if (time is null) return;
        bool tell;
        lock (gate)
        {
            (step, done, total, extra, touched) = (name, doneNow, totalNow, extraNow, time.GetUtcNow());
            // a step that moves a thousand times a second tells the page a few times a second, and a new step at once
            tell = told is not null && (touched - told_at > Moved || doneNow == 0);
            if (tell) told_at = touched;
        }
        if (tell) told!();
    }

    public void Complete(string how, object? result)
    {
        if (time is null) return;
        lock (gate)
        {
            if (dropped) (result as IDisposable)?.Dispose();
            (ended, outcome, made, touched) = (true, how, dropped ? null : result, time.GetUtcNow());
        }
        told?.Invoke();
    }

    /// <summary>What went wrong, and what the page can say about it beyond the code (the row of a statement that is not understood).</summary>
    public void Fail(Error why, object? about = null)
    {
        if (time is null) return;
        lock (gate) { (ended, outcome, error, touched, failure, made) = (true, "failed", why.Code, time.GetUtcNow(), why, about); }
        told?.Invoke();
    }

    /// <summary>The request that was the work is over (a 0.x endpoint's job).</summary>
    public void Dispose()
    {
        if (time is null) return;
        lock (gate) { ended = true; touched = time.GetUtcNow(); }
        told?.Invoke();
    }

    internal JobView View() { lock (gate) return new(error is not null ? "failed" : ended ? "done" : "running", step, done, total, outcome, error, made, extra); }

    internal bool IsOld(DateTimeOffset now, TimeSpan endedFor, TimeSpan runningFor) { lock (gate) return now - touched > (ended ? endedFor : runningFor); }

    /// <summary>The job is dropped: what it made and kept on the disk goes with it.</summary>
    internal void Drop()
    {
        lock (gate) dropped = true;
        (TakeMade() as IDisposable)?.Dispose();
    }

    internal object? TakeMade() { lock (gate) { var m = made; made = null; return m; } }
}
