using System.Net;
using Base.Core;
using Finance.Jobs;

namespace Finance.Tests;

/// <summary>The progress of a long request (DECISIONS: live progress): kept per person, gone a minute after it ended, and never anybody else's.</summary>
public class JobTests(FinanceApp app) : IClassFixture<FinanceApp>
{
    [Fact]
    public void A_job_shows_its_step_to_its_person_only_and_is_dropped_a_minute_after_it_ended()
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
        clock.Advance(TimeSpan.FromSeconds(30));
        Assert.Equal("done", jobs.Find(anna, id)!.State);
        clock.Advance(TimeSpan.FromSeconds(31));
        Assert.Null(jobs.Find(anna, id));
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
    public async Task A_long_request_that_names_a_job_leaves_it_for_its_person_and_nobody_else()
    {
        FinanceApp.SkipIfMissing();
        var id = Guid.NewGuid();
        await app.Anna.OkAsync(app.Anna.Post($"/api/rules/reapply?job={id}", new { dryRun = true }));
        var (status, body) = await app.Anna.Get($"/api/jobs/{id}");
        Assert.Equal(HttpStatusCode.OK, status);
        Assert.Equal("done", body.GetProperty("state").GetString());
        var (other, _) = await app.Ben.Get($"/api/jobs/{id}");
        Assert.Equal(HttpStatusCode.NotFound, other);
    }
}
