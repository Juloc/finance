using System.Collections.Concurrent;
using Base.Core;
using Base.Web;
using Finance.Categories;

namespace Finance.Jobs;

/// <summary>What the page of a run reads: running (and how far), or ended with an outcome or an error. Nothing but numbers and counts is kept (no row, no name).</summary>
public sealed record ReapplyView(string State, string? Step, long Done, long Total, ReapplyOutcome? Outcome, Error? Error, bool DryRun);

/// <summary>
/// "Erneut anwenden" runs BESIDE the request that starts it (docs/MOVE-1.0.md, risks: live progress across page loads): a form POST must answer at once, so the check or the apply is a task of its own that the page it
/// leads to finds again by its id, with the progress the <see cref="JobRegistry"/> keeps; the live stream tells the page's region while it works. A person has at most one run at a time. An ended run is dropped after ten minutes.
/// </summary>
public sealed class ReapplyRuns(RuleStore rules, JobRegistry jobs, LiveHub hub, TimeProvider time, IHostApplicationLifetime lifetime, ILogger<ReapplyRuns> log)
{
    /// <summary>The topic of a person's live stream for jobs, and the name of the region of a run.</summary>
    public static string Topic(Guid userId) => "jobs:" + userId.ToString("N");
    public const string Region = "job";

    private static readonly TimeSpan Kept = TimeSpan.FromMinutes(10);

    private sealed class Run(bool dryRun, DateTimeOffset started)
    {
        public bool DryRun { get; } = dryRun;
        public DateTimeOffset Started { get; } = started;
        public volatile bool Ended;
        public ReapplyOutcome? Outcome;
        public Error? Error;
    }

    private readonly ConcurrentDictionary<(Guid User, Guid Id), Run> _runs = new();

    /// <summary>Starts a run for the person, or answers the one that is running (a second one would only wait for the scan lock).</summary>
    public Guid Start(Guid userId, bool dryRun)
    {
        Sweep();
        foreach (var ((user, id), run) in _runs) if (user == userId && !run.Ended) return id;
        var job = Ids.New();
        var started = new Run(dryRun, time.GetUtcNow());
        _runs[(userId, job)] = started;
        var progress = jobs.Begin(userId, job);
        _ = Task.Run(async () =>
        {
            // a ticker tells the page's region now and then while it works; the end tells it once more
            using var ticker = new CancellationTokenSource();
            var tick = Task.Run(async () =>
            {
                using var timer = new PeriodicTimer(TimeSpan.FromMilliseconds(500));
                try { while (await timer.WaitForNextTickAsync(ticker.Token)) hub.PublishRegion(Topic(userId), Region); }
                catch (OperationCanceledException) { }
            });
            try
            {
                var done = await rules.ReapplyAsync(userId, dryRun, lifetime.ApplicationStopping, progress);
                if (done.Ok) started.Outcome = done.Value; else started.Error = done.Error;
            }
            catch (Exception e)
            {
                log.LogWarning("A run of the rules failed: {Kind}", e.GetType().Name);
                started.Error = Error.Conflict("reapply.failed", "The check of the rules failed.");
            }
            finally
            {
                progress.Dispose();
                started.Ended = true;
                await ticker.CancelAsync();
                await tick;
                hub.PublishRegion(Topic(userId), Region);
            }
        });
        return job;
    }

    /// <summary>The run of this person; null for an id that is not theirs, never was, or is dropped (the same answer for all three, DATA-03).</summary>
    public ReapplyView? Find(Guid userId, Guid id)
    {
        Sweep();
        if (!_runs.TryGetValue((userId, id), out var run)) return null;
        var view = jobs.Find(userId, id);
        return new(run.Ended ? "done" : "running", view?.Step, view?.Done ?? 0, view?.Total ?? 0, run.Outcome, run.Error, run.DryRun);
    }

    private void Sweep()
    {
        var now = time.GetUtcNow();
        foreach (var (key, run) in _runs)
            if (run.Ended && now - run.Started > Kept) _runs.TryRemove(key, out _);
    }
}
