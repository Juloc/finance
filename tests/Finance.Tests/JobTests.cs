using System.Net;
using Base.Core;
using Finance.Jobs;
using Microsoft.Extensions.DependencyInjection;

namespace Finance.Tests;

/// <summary>The progress of a long request (DECISIONS: live progress): kept per person, gone a minute after it ended, and never anybody else's.</summary>
public class JobTests(FinanceApp app) : IClassFixture<FinanceApp>
{
    [Fact]
    public void A_job_shows_its_step_to_its_person_only_and_is_dropped_ten_minutes_after_it_ended()
    {
        var clock = new ManualTime(DateTimeOffset.Parse("2026-11-30T10:00:00Z"));
        var jobs = new JobRegistry(clock);
        var (anna, ben, id) = (Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());
        var job = jobs.Begin(anna, id);
        job.Step("planning", 2, 5);
        Assert.Equal(new JobView("running", "planning", 2, 5), jobs.Find(anna, id));
        Assert.Null(jobs.Find(ben, id));
        Assert.Null(jobs.Find(anna, Guid.NewGuid()));
        job.Dispose();
        clock.Advance(TimeSpan.FromMinutes(9));
        Assert.Equal("done", jobs.Find(anna, id)!.State);
        clock.Advance(TimeSpan.FromMinutes(2));
        Assert.Null(jobs.Find(anna, id));
    }

    [Fact]
    public async Task A_job_that_is_started_runs_beside_the_caller_and_keeps_what_it_made_for_its_person_only()
    {
        var jobs = new JobRegistry(TimeProvider.System);
        var (anna, ben, id) = (Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());
        var release = new TaskCompletionSource();
        Assert.True(jobs.Start(anna, id, async (job, ct) => { job.Step("writing", 3, 9); await release.Task; return new JobEnd("applied", "result"); }));
        // it is running beside this call: the step and the numbers are there, the id is taken, nothing of it is Ben's
        await Eventually(() => jobs.Find(anna, id)?.Step == "writing");
        Assert.Equal("running", jobs.Find(anna, id)!.State);
        Assert.False(jobs.Start(anna, id, (_, _) => Task.FromResult(new JobEnd("x"))));
        Assert.Null(jobs.Find(ben, id));
        release.SetResult();
        await Eventually(() => jobs.Find(anna, id)?.State == "done");
        var done = jobs.Find(anna, id)!;
        Assert.Equal(("applied", "result"), (done.Outcome, (string?)done.Result));
        Assert.Null(jobs.Find(ben, id));
    }

    [Fact]
    public async Task The_latest_job_about_an_upload_is_found_by_the_upload_while_it_runs_and_after_it_ended()
    {
        var jobs = new JobRegistry(TimeProvider.System);
        var (anna, ben, upload, id) = (Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());
        var release = new TaskCompletionSource();
        Assert.True(jobs.Start(anna, id, async (_, _) => { await release.Task; return new JobEnd("applied", "result"); }, upload));
        Assert.Equal("running", jobs.FindLatestAbout(anna, upload)!.State);
        release.SetResult();
        await Eventually(() => jobs.FindLatestAbout(anna, upload)?.State == "done");
        // the ended job is still its answer: a page opened without the job's id shows how it ended
        Assert.Equal("applied", jobs.FindLatestAbout(anna, upload)!.Outcome);
        Assert.Null(jobs.FindLatestAbout(ben, upload));
        Assert.Null(jobs.FindLatestAbout(anna, Guid.NewGuid()));
    }

    [Fact]
    public async Task A_job_that_fails_ends_with_the_code_of_its_error_and_never_the_text_of_an_exception()
    {
        var jobs = new JobRegistry(TimeProvider.System);
        var (anna, asked, broke) = (Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());
        jobs.Start(anna, asked, (_, _) => Task.FromResult(JobEnd.Failed(Error.Conflict("import.not_open", "x"))));
        jobs.Start(anna, broke, (_, _) => throw new InvalidOperationException("a counterparty named Beispiel"));
        await Eventually(() => jobs.Find(anna, asked)?.State == "failed" && jobs.Find(anna, broke)?.State == "failed");
        Assert.Equal("import.not_open", jobs.Find(anna, asked)!.Error);
        Assert.Equal(409, jobs.Failure(anna, asked)!.Status);
        Assert.Equal("failed", jobs.Find(anna, broke)!.Error);
        Assert.DoesNotContain("Beispiel", System.Text.Json.JsonSerializer.Serialize(jobs.Find(anna, broke)));
    }

    [Fact]
    public async Task A_person_has_at_most_four_jobs_running_and_a_dropped_job_takes_its_file_with_it()
    {
        var clock = new ManualTime(DateTimeOffset.Parse("2026-11-30T10:00:00Z"));
        var jobs = new JobRegistry(clock);
        var anna = Guid.NewGuid();
        var hold = new TaskCompletionSource();
        for (var i = 0; i < 4; i++) Assert.True(jobs.Start(anna, Guid.NewGuid(), async (_, _) => { await hold.Task; return new JobEnd("x"); }));
        Assert.False(jobs.Start(anna, Guid.NewGuid(), (_, _) => Task.FromResult(new JobEnd("x"))));
        Assert.True(jobs.Start(Guid.NewGuid(), Guid.NewGuid(), (_, _) => Task.FromResult(new JobEnd("x"))));       // another person has their own four
        hold.SetResult();
        var path = Path.Combine(Path.GetTempPath(), "finanzen-export-test-" + Guid.NewGuid().ToString("N") + ".zip");
        await File.WriteAllBytesAsync(path, [1, 2, 3]);
        var made = Guid.NewGuid();
        // the four are ending: the fifth is let in as soon as one has
        await Eventually(() => jobs.Start(anna, made, (_, _) => Task.FromResult(new JobEnd("file", new Finance.Services.ExportDownload(path, "x.zip", 3)))));
        await Eventually(() => jobs.Find(anna, made)?.State == "done");
        Assert.True(File.Exists(path));
        clock.Advance(TimeSpan.FromMinutes(11));
        Assert.Null(jobs.Find(anna, made));
        Assert.False(File.Exists(path));
    }

    private static async Task Eventually(Func<bool> condition)
    {
        var ok = condition();
        for (var i = 0; i < 500 && !ok; i++) { await Task.Delay(10); ok = condition(); }
        Assert.True(ok);
    }

    [Fact]
    public void A_request_without_a_job_or_with_a_taken_id_reports_into_nothing()
    {
        var jobs = new JobRegistry(new ManualTime(DateTimeOffset.UtcNow));
        var (anna, id) = (Guid.NewGuid(), Guid.NewGuid());
        jobs.Begin(anna, null).Step("x", 1, 2);
        var first = jobs.Begin(anna, id);
        first.Step("a", 1, 2);
        jobs.Begin(anna, id).Step("b", 2, 2);
        Assert.Equal("a", jobs.Find(anna, id)!.Step);
    }

    [Fact]
    public async Task A_rules_run_is_a_job_for_its_person_and_nobody_else_and_ends_with_its_outcome()
    {
        FinanceApp.SkipIfMissing();
        // "Erneut anwenden" starts a job of the registry beside the request (StartReapply): the person that started it asks how far it is, nobody else
        var jobs = app.Services.GetRequiredService<JobRegistry>();
        await using var scope = app.Services.CreateAsyncScope();
        var request = scope.ServiceProvider.GetRequiredService<Base.Service.RequestScope>();
        await request.ResolveCallerAsync(app.Anna.Cookie[(app.Anna.Cookie.IndexOf('=') + 1)..], CancellationToken.None);
        var started = await request.Run(scope.ServiceProvider.GetRequiredService<Finance.Services.StartReapply>(), new Finance.Services.ReapplyInput(true), CancellationToken.None);
        Assert.True(started.Ok);
        var id = started.Value;
        while (jobs.Find(app.Anna.Id, id)?.State is "running") await Task.Delay(20);
        Assert.Equal("done", jobs.Find(app.Anna.Id, id)!.State);
        Assert.IsType<Finance.Categories.ReapplyOutcome>(jobs.Find(app.Anna.Id, id)!.Result);
        Assert.Null(jobs.Find(app.Ben.Id, id));
    }
}
