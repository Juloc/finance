using Base.Core;
using Base.Data;
using Base.Web;
using Finance.Banks;
using Finance.Imports;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging.Abstractions;

namespace Finance.Tests;

/// <summary>
/// The background runner (ARCHITECTURE 6.3) on a real PostgreSQL with a clock the test moves: due work runs once even with two runners, a failing job
/// backs off and degrades the health without stopping the next job, a week passes in a line, and the loop itself sleeps, ticks and wakes.
/// </summary>
public class RunnerTests(FinanceApp app) : IClassFixture<FinanceApp>
{
    private static readonly DateTimeOffset Start = new(2026, 11, 28, 10, 0, 0, TimeSpan.Zero);
    private static readonly CancellationToken None = CancellationToken.None;

    private static string Name() => "t" + Guid.NewGuid().ToString("N");

    private BankRunner Runner(TimeProvider clock, HealthState health, RunnerWake? wake = null, params RunnerJob[] jobs) =>
        new(app.Db, new JobStateStore(app.Db), jobs, wake ?? new RunnerWake(), health, clock, app.Services.GetRequiredService<IHostApplicationLifetime>(), NullLogger<BankRunner>.Instance);

    private Task<(int Failures, string? Code, DateTimeOffset Next)> StateOf(string job) =>
        app.Db.QueryAsync("select failures, error_code, next_run_at from job_state where job = $1", r => (r.GetInt32(0), r.TextOrNull(1), r.Time(2)), None, job).ContinueWith(t => t.Result.Single());

    [Fact]
    public async Task Due_work_runs_once_even_with_two_runners()
    {
        FinanceApp.SkipIfMissing();
        var clock = new ManualTime(Start);
        var (inside, gate, runs) = (new TaskCompletionSource(), new TaskCompletionSource(), 0);
        var job = new RunnerJob(Name(), TimeSpan.FromHours(1), async _ => { Interlocked.Increment(ref runs); inside.TrySetResult(); await gate.Task; });
        var (a, b) = (Runner(clock, new HealthState(), jobs: job), Runner(clock, new HealthState(), jobs: job));

        var first = a.TickAsync(None);
        await inside.Task;                       // a holds the lock and is in the middle of the job
        Assert.False(await b.TickAsync(None));   // b finds the lock taken: its tick does nothing
        gate.SetResult();
        Assert.True(await first);
        Assert.Equal(1, runs);

        // afterwards the work is not due: whoever ticks sees the time the job wrote, not an instance's memory
        Assert.True(await b.TickAsync(None));
        Assert.True(await a.TickAsync(None));
        Assert.Equal(1, runs);
        clock.Advance(TimeSpan.FromHours(1));
        Assert.True(await b.TickAsync(None));
        Assert.Equal(2, runs);
    }

    [Fact]
    public async Task A_failing_job_backs_off_degrades_the_health_and_stops_no_other_job()
    {
        FinanceApp.SkipIfMissing();
        var clock = new ManualTime(Start);
        var health = new HealthState();
        bool broken = true;
        int goodRuns = 0, badRuns = 0;
        var bad = new RunnerJob(Name(), TimeSpan.FromHours(1), _ => { badRuns++; return broken ? throw new InvalidOperationException("a secret that must not be stored") : Task.CompletedTask; });
        var good = new RunnerJob(Name(), TimeSpan.Zero, _ => { goodRuns++; return Task.CompletedTask; });
        var runner = Runner(clock, health, jobs: [bad, good]);     // the failing job comes first: the next one still runs

        await runner.TickAsync(None);
        Assert.Equal((1, 1), (badRuns, goodRuns));
        var (failures, code, next) = await StateOf(bad.Name);
        Assert.Equal((1, "runner.job_failed", Start + TimeSpan.FromHours(1)), (failures, code, next));     // the code, never what the exception said
        Assert.True(health.Degraded);
        Assert.Contains("runner.job_failed", health.Signals);

        // not due before its back-off is over, while the job without a wait runs at every tick
        clock.Advance(TimeSpan.FromMinutes(59));
        await runner.TickAsync(None);
        Assert.Equal((1, 2), (badRuns, goodRuns));
        clock.Advance(TimeSpan.FromMinutes(1));
        await runner.TickAsync(None);
        Assert.Equal(2, badRuns);
        Assert.Equal((2, Start + TimeSpan.FromHours(3)), ((await StateOf(bad.Name)).Failures, (await StateOf(bad.Name)).Next));   // twice as long the second time
        Assert.True(health.Degraded);

        // the next success clears it
        broken = false;
        clock.Advance(TimeSpan.FromHours(2));
        await runner.TickAsync(None);
        Assert.Equal((0, null, Start + TimeSpan.FromHours(4)), await StateOf(bad.Name));
        Assert.False(health.Degraded);
    }

    [Fact]
    public void The_back_off_doubles_from_the_interval_and_never_passes_a_day()
    {
        var hours = (int n, TimeSpan every) => BankRunner.Backoff(every, n).TotalHours;
        Assert.Equal([1d, 2d, 4d, 8d, 16d, 24d, 24d], Enumerable.Range(1, 7).Select(n => hours(n, TimeSpan.FromHours(1))));
        Assert.Equal(24d, hours(1000, TimeSpan.FromHours(1)));
        // a job that runs at every tick still waits a whole grain, not nothing
        Assert.Equal(BankRunner.Grain, BankRunner.Backoff(TimeSpan.Zero, 1));
        Assert.Equal(BankRunner.Grain * 2, BankRunner.Backoff(TimeSpan.Zero, 2));
        Assert.Equal(TimeSpan.FromHours(24), BankRunner.Backoff(TimeSpan.FromDays(3), 1));
    }

    [Fact]
    public async Task A_week_passes_in_a_line_and_an_hourly_job_runs_once_per_hour_not_once_per_missed_hour()
    {
        FinanceApp.SkipIfMissing();
        var clock = new ManualTime(Start);
        int hourly = 0, everyTick = 0;
        var runner = Runner(clock, new HealthState(), jobs: [new RunnerJob(Name(), TimeSpan.FromHours(1), _ => { hourly++; return Task.CompletedTask; }),
            new RunnerJob(Name(), TimeSpan.Zero, _ => { everyTick++; return Task.CompletedTask; })]);

        for (var tick = 0; tick <= 7 * 24 * 4; tick++)
        {
            await runner.TickAsync(None);
            clock.Advance(BankRunner.Grain);
        }
        Assert.Equal((7 * 24 + 1, 7 * 24 * 4 + 1), (hourly, everyTick));

        // an app that was off for a month finds the work due and does it once, not once for every hour it missed
        int caughtUp = 0;
        var late = new RunnerJob(Name(), TimeSpan.FromHours(1), _ => { caughtUp++; return Task.CompletedTask; });
        await Runner(clock, new HealthState(), jobs: late).TickAsync(None);
        var month = new ManualTime(clock.GetUtcNow() + TimeSpan.FromDays(30));
        await Runner(month, new HealthState(), jobs: late).TickAsync(None);
        await Runner(month, new HealthState(), jobs: late).TickAsync(None);
        Assert.Equal(2, caughtUp);
    }

    [Fact]
    public async Task The_expiry_job_clears_old_plans_of_every_person_and_only_those()
    {
        FinanceApp.SkipIfMissing();
        Task<Guid> Run(Person who, string age) => Task.Run(async () =>
        {
            var id = Guid.CreateVersion7();
            await app.Db.ExecAsync(
                $"insert into import_runs (id, user_id, format, file_name, file_sha256, plan, plan_digest, state, counts, created_at) values ($1, $2, 'csv', 'a.csv', $3, $3, $3, 'previewed', '{{}}', now() - interval '{age}')",
                None, id, who.Id, new byte[32]);
            return id;
        });
        var (annaOld, annaNew, benOld) = (await Run(app.Anna, "2 days"), await Run(app.Anna, "1 hour"), await Run(app.Ben, "30 hours"));
        var imports = app.Services.GetRequiredService<ImportStore>();
        var runner = Runner(new ManualTime(Start), new HealthState(), jobs: RunnerJobs.ImportPlans(imports));

        await runner.TickAsync(None);

        var states = (await app.Db.QueryAsync("select id, state, plan is null from import_runs", r => (r.GetGuid(0), r.GetString(1), r.GetBoolean(2)), None)).ToDictionary(x => x.Item1);
        Assert.Equal(("expired", true), (states[annaOld].Item2, states[annaOld].Item3));
        Assert.Equal(("expired", true), (states[benOld].Item2, states[benOld].Item3));
        Assert.Equal(("previewed", false), (states[annaNew].Item2, states[annaNew].Item3));
    }

    [Fact]
    public async Task The_loop_starts_after_a_minute_ticks_at_every_grain_and_wakes_at_once()
    {
        FinanceApp.SkipIfMissing();
        var clock = new StepTime(Start);
        var wake = new RunnerWake();
        var runs = 0;
        var runner = Runner(clock, new HealthState(), wake, new RunnerJob(Name(), TimeSpan.Zero, _ => { Interlocked.Increment(ref runs); return Task.CompletedTask; }));
        await runner.StartAsync(None);
        try
        {
            await Eventually(() => clock.Waiting == 1);          // the minute the app is left in peace after starting
            Assert.Equal(0, runs);
            clock.Advance(TimeSpan.FromMinutes(1));
            await Eventually(() => runs == 1 && clock.Waiting == 1);
            clock.Advance(BankRunner.Grain - TimeSpan.FromSeconds(1));
            await Task.Delay(100);
            Assert.Equal(1, runs);                                // the grain is not over yet
            clock.Advance(TimeSpan.FromSeconds(1));
            await Eventually(() => runs == 2 && clock.Waiting == 1);
            wake.Wake();                                          // the choice of accounts: no waiting for the grain
            await Eventually(() => runs == 3 && clock.Waiting == 1);
        }
        finally { await runner.StopAsync(None); }
    }

    [Fact]
    public void A_wake_that_comes_during_a_tick_is_not_lost()
    {
        var wake = new RunnerWake();
        Assert.False(wake.Next.IsCompleted);
        wake.Wake();
        Assert.True(wake.Next.IsCompleted);          // the runner, asleep or about to sleep, sees it
        wake.Clear();                                // the tick answers it ...
        Assert.False(wake.Next.IsCompleted);
        wake.Wake();                                 // ... and one that comes during the tick is waiting for the next sleep
        Assert.True(wake.Next.IsCompleted);
    }

    private static async Task Eventually(Func<bool> condition)
    {
        for (var i = 0; i < 500 && !condition(); i++) await Task.Delay(20);
        Assert.True(condition(), "the runner did not get there in ten seconds");
    }
}
