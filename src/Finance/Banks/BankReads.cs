using System.Collections.Concurrent;
using Base.Core;
using Base.Web;
using Finance.Accounts;
using Finance.Banks.EnableBanking;
using Finance.Banks.FinTs;
using Finance.Jobs;

namespace Finance.Banks;

/// <summary>What a person's "Jetzt aktualisieren" is at a moment: running (with the step it is on, the connection it reads, the account it is at of how many) or ended with the summary of the read or the error that ended it.</summary>
public sealed record BankReadView(string State, Guid? ConnectionId, string? Step, long Done, long Total, SyncSummary? Summary, Error? Error);

/// <summary>
/// A read of a bank that a person asked for, run beside the request that asked (MOVE-1.0.md: "live progress across page loads"): the post starts it and answers at once with the id of the job, the page it leads to shows the progress (the
/// <see cref="JobRegistry"/> holds the step, <see cref="Region"/> of the live stream tells the page to ask again) and finds the outcome here when it has ended. The work is <see cref="BankSyncService.SyncAsync"/> and nothing else: the same
/// lock, the same rest after a rate limit, the same runs in the database. In this process only, as the live hub is; an ended read is kept for ten minutes, so a page that was lost can still say how it ended.
/// </summary>
public sealed class BankReads(JobRegistry jobs, PersonStop stops, BankSyncService sync, BankReplayService replay, BankSyncStore store, AccountStore accounts, ApprovalWaits waits, Base.Web.LiveHub hub, RateLimit limit, TimeProvider time, ILogger<BankReads> log)
{
    /// <summary>The name of the page's live region that shows the read, and the topic of its stream.</summary>
    public const string Region = "read";

    private static readonly TimeSpan Kept = TimeSpan.FromMinutes(10), Longest = TimeSpan.FromMinutes(30);
    private const int StartsPerMinute = 6;

    private sealed record Entry(Guid? ConnectionId, DateTimeOffset At, Result<SyncSummary>? Outcome);

    private readonly ConcurrentDictionary<(Guid User, Guid Job), Entry> _reads = new();

    public static string Topic(Guid userId, Guid job) => "bankread:" + userId.ToString("N") + ":" + job.ToString("N");

    /// <summary>
    /// Starts the read of one connection (<paramref name="connectionId"/>) or of the one bank account that fills <paramref name="accountId"/>, and gives its id. What is not the person's is "not found" and an account no bank fills is
    /// <c>bank.not_linked</c>, as before anything is started (the request's answer, not the job's).
    /// </summary>
    public async Task<Result<Guid>> StartAsync(Guid userId, Guid? connectionId, Guid? accountId, PsuContext psu, CancellationToken ct)
    {
        Guid? bankAccount = null;
        if (accountId is { } account)
        {
            if (await accounts.FindAsync(userId, account, ct) is null) return Error.NotFound();
            if (await store.FindBankAccountAsync(userId, account, ct) is not { } link) return Error.Conflict("bank.not_linked", "No bank fills this account.");
            (connectionId, bankAccount) = (link.ConnectionId, link.BankAccountId);
        }
        if (connectionId is not { } connection || await store.ProviderOfAsync(userId, connection, ct) is null) return Error.NotFound();
        // a few starts a minute for a person: each one holds an entry for ten minutes and starts a task, even when the connection is busy and ends it at once (BANKS-10)
        if (!limit.Allow("bank.read", userId.ToString(), StartsPerMinute, out var wait)) return Error.TooMany(wait);
        Sweep();
        var job = Ids.New();
        var progress = jobs.Begin(userId, job);
        _reads[(userId, job)] = new Entry(connection, time.GetUtcNow(), null);
        var stop = stops.Of(userId);
        var work = Task.Run(async () =>
        {
            Result<SyncSummary> outcome;
            try { outcome = await sync.SyncAsync(userId, connection, "manual", psu, bankAccount, CancellationToken.None, progress); }
            catch (Exception e)
            {
                // the type (and a database exception's message and SqlState), see FailureLog
                log.LogWarning("A read of a bank connection threw {Failure}", FailureLog.Describe(e));
                outcome = Error.Conflict("bank.sync_failed", "The read failed.");
            }
            finally { progress.Dispose(); }
            if (stop.IsCancellationRequested) return;
            _reads[(userId, job)] = new Entry(connection, time.GetUtcNow(), outcome);
            // a bank that wants a TAN: the person comes to the page of the TAN, and a bank that wants the approval in its app is asked by the server meanwhile
            if (outcome.Ok ? outcome.Value.ErrorCode is "bank.tan_needed" : outcome.Error!.Code is "bank.tan_pending") waits.Ensure(userId, connection, 10);
        });
        _ = Watch(userId, job, progress, work);
        return job;
    }

    /// <summary>Starts the replay of the kept answers of every bank account of one connection (no call to the bank): one job, one run, the same page and limit as a read.</summary>
    public async Task<Result<Guid>> StartConnectionReplayAsync(Guid userId, Guid connectionId, CancellationToken ct) =>
        (await store.ReplayTargetsOfConnectionAsync(userId, connectionId, ct)).Count == 0 ? Error.NotFound()
            : StartReplayJob(userId, connectionId, () => replay.ReplayConnectionAsync(userId, connectionId, CancellationToken.None));

    private Result<Guid> StartReplayJob(Guid userId, Guid connectionId, Func<Task<Result<SyncSummary>>> replayJob)
    {
        if (!limit.Allow("bank.read", userId.ToString(), StartsPerMinute, out var wait)) return Error.TooMany(wait);
        Sweep();
        var job = Ids.New();
        var progress = jobs.Begin(userId, job);
        _reads[(userId, job)] = new Entry(connectionId, time.GetUtcNow(), null);
        var work = Task.Run(async () =>
        {
            Result<SyncSummary> outcome;
            try { outcome = await replayJob(); }
            catch (Exception e)
            {
                log.LogWarning("A replay of kept bank data threw {Failure}", FailureLog.Describe(e));
                outcome = Error.Conflict("bank.sync_failed", "The read failed.");
            }
            finally { progress.Dispose(); }
            _reads[(userId, job)] = new Entry(connectionId, time.GetUtcNow(), outcome);
        });
        _ = Watch(userId, job, progress, work);
        return job;
    }

    /// <summary>Tells the page's region to ask again whenever the step or the place in the list changes, and once more when the read has ended.</summary>
    private async Task Watch(Guid userId, Guid job, JobProgress progress, Task work)
    {
        JobView? last = null;
        while (!work.IsCompleted)
        {
            await Task.WhenAny(work, Task.Delay(250));
            if (jobs.Find(userId, job) is { } now && now != last) { last = now; hub.PublishRegion(Topic(userId, job), Region); }
        }
        hub.PublishRegion(Topic(userId, job), Region);
    }

    /// <summary>The person's access ended: what was said about their reads is gone.</summary>
    public void EndFor(Guid userId)
    {
        foreach (var key in _reads.Keys.Where(k => k.User == userId)) _reads.TryRemove(key, out _);
    }

    /// <summary>The read of this person, or null for one that is not theirs, never was, or is long gone (the same answer for all three, DATA-03).</summary>
    public BankReadView? Find(Guid userId, Guid job)
    {
        Sweep();
        if (!_reads.TryGetValue((userId, job), out var read)) return null;
        var step = jobs.Find(userId, job);
        return read.Outcome is { } outcome
            ? new BankReadView("done", read.ConnectionId, null, 0, 0, outcome.Ok ? outcome.Value : null, outcome.Ok ? null : outcome.Error)
            : new BankReadView("running", read.ConnectionId, step?.Step, step?.Done ?? 0, step?.Total ?? 0, null, null);
    }

    private void Sweep()
    {
        var now = time.GetUtcNow();
        foreach (var (key, read) in _reads)
            if (now - read.At > (read.Outcome is null ? Longest : Kept)) _reads.TryRemove(key, out _);
    }
}

/// <summary>
/// The wait for a person's approval in the app of their bank (a FinTS decoupled TAN): the server asks the bank on the person's behalf every fifteen seconds (the person's own limit of five asks a minute stays free for their button) until
/// the bank says yes, the approval is refused or it times out, and tells the page's region after each answer. One wait for a connection at a time. In this process only: a restart ends it, and the page's own "Jetzt prüfen" asks once.
/// </summary>
public sealed class ApprovalWaits(FinTsService fints, PersonStop stops, Base.Web.LiveHub hub, ILogger<ApprovalWaits> log)
{
    public const string Region = "tan";
    private const int Asks = 40;
    private static readonly TimeSpan Every = TimeSpan.FromSeconds(15);

    private readonly ConcurrentDictionary<(Guid User, Guid Connection), byte> _running = new();

    public static string Topic(Guid userId, Guid connection) => "banktan:" + userId.ToString("N") + ":" + connection.ToString("N");

    /// <summary>The person's access ended: no wait of theirs counts as running (<see cref="PersonStop"/> ends the asking).</summary>
    public void EndFor(Guid userId)
    {
        foreach (var key in _running.Keys.Where(k => k.User == userId)) _running.TryRemove(key, out _);
    }

    /// <summary>Whether a wait for this connection runs.</summary>
    public bool Runs(Guid userId, Guid connection) => _running.ContainsKey((userId, connection));

    /// <summary>Starts the wait unless one runs for this connection; the first ask comes after <paramref name="firstSeconds"/> (what the bank announced).</summary>
    public void Ensure(Guid userId, Guid connection, int firstSeconds)
    {
        if (!_running.TryAdd((userId, connection), 0)) return;
        var stop = stops.Of(userId);
        _ = Task.Run(async () =>
        {
            try
            {
                var wait = TimeSpan.FromSeconds(Math.Clamp(firstSeconds, 5, 120));
                for (var i = 0; i < Asks; i++)
                {
                    await Task.Delay(wait, stop);
                    var answer = await fints.PollAsync(userId, connection, stop);
                    hub.PublishRegion(Topic(userId, connection), Region);
                    if (!answer.Ok || answer.Value.Challenge is null) return;
                    wait = Every;
                }
            }
            catch (OperationCanceledException) when (stop.IsCancellationRequested) { /* the person's access ended */ }
            catch (Exception e) { log.LogWarning("The wait for an approval ended with {Type}", e.GetType().Name); }
            finally
            {
                _running.TryRemove((userId, connection), out _);
                hub.PublishRegion(Topic(userId, connection), Region);
            }
        });
    }
}
