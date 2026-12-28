using System.Globalization;
using Base.Service;
using Base.Ui;
using Finance.Jobs;
using Finance.Services;

namespace Finance.Pages;

/// <summary>
/// "While a plain page cannot refresh itself": without script the page asks again by a refresh of the browser every few seconds while a job runs (PAGE-01); with script the live region does it by the stream, and this does nothing
/// (it is inside <c>noscript</c>). The refresh is the page's own address, so a reload shows where the job is, and the page that follows when it ended.
/// </summary>
public sealed class NoScriptRefresh(int seconds) : IComponent
{
    private static readonly Attr HttpEquiv = Attr.Of("http-equiv"), Content = Attr.Of("content");

    public void Write(ref Html h)
    {
        h.Open(Tag.Noscript);
        h.Open(Tag.Meta); h.Set(HttpEquiv, "refresh"); h.Set(Content, seconds.ToString(CultureInfo.InvariantCulture));
        h.Close(Tag.Noscript);
    }
}

/// <summary>
/// What a job looks like on its page (docs/MOVE-1.0.md, decision 6; the owner's rule: every wait shows live progress, every end is visible): while it runs the step it is on and how far it is (a bar when it can say, 3 of 5), when it
/// ended the way on, when it failed the reason in words and a way to try again. The same markup is the page's own state and the answer of <see cref="JobPart"/>, so the live region swaps only what changed. <c>data-job</c> says
/// <c>running</c>, <c>done</c>, <c>failed</c> or <c>gone</c>; the page's script (<c>JobPanel.js</c>) reads the page again when it says <c>done</c>.
/// </summary>
/// <param name="job">The job as the registry has it; null when it is gone (dropped after ten minutes, or never the person's).</param>
/// <param name="then">The page the person goes on to when it ended (the page that shows the result).</param>
/// <param name="retry">Where "try again" leads (the step the person started the job from).</param>
public sealed class JobPanel(JobView? job, string then, string retry) : IComponent
{
    private static readonly Attr DataJob = Attr.Data("job");

    public void Write(ref Html h)
    {
        h.Use("p/JobPanel.css"); h.Use("p/JobPanel.js");
        var state = job is null ? "gone" : job.State;
        h.Open(Tag.Section); h.Class("card"u8); h.Class("stack"u8); h.Class("job"u8); h.Set(DataJob, state); h.Set(Attr.Role, state == "failed" ? "alert" : "status");
        switch (state)
        {
            case "running": Running(ref h, job!); break;
            case "done":
                h.Open(Tag.P); h.T("job.done"); h.Close(Tag.P);
                new LinkButton(then, "job.go_on", true) { IconName = Ic.Right }.Write(ref h);
                break;
            case "failed":
                h.Open(Tag.P); h.Class("job-error"u8); Icon.Write(ref h, Ic.Alert);
                h.Open(Tag.Span); if (!h.TryT("err." + job!.Error)) h.T("err.failed"); h.Close(Tag.Span);
                h.Close(Tag.P);
                if (job.Result is Finance.Imports.CardProblem problem) Problem(ref h, problem);
                new LinkButton(retry, "job.retry", true) { IconName = Ic.Refresh }.Write(ref h);
                break;
            default:
                h.Open(Tag.P); h.T("job.gone"); h.Close(Tag.P);
                new LinkButton(retry, "job.retry", true) { IconName = Ic.Refresh }.Write(ref h);
                break;
        }
        h.Close(Tag.Section);
    }

    /// <summary>What of a card's statement stood in the way: the row, or the total that does not come out.</summary>
    private static void Problem(ref Html h, Finance.Imports.CardProblem p)
    {
        h.Open(Tag.P); h.Class("hint"u8);
        if (p.Row is { } row) h.T("import.card.problem_row", ("row", row));
        else h.T("import.card.problem_sum", ("computed", MoneyText.Shown(ref h, p.Computed ?? 0, p.Currency)), ("stated", MoneyText.Shown(ref h, p.Stated ?? 0, p.Currency)));
        h.Close(Tag.P);
    }

    private static void Running(ref Html h, JobView job)
    {
        var step = job.Step ?? "starting";
        if (step == ApplyProgress.Step && job.Total > 0)
        {
            // the apply: one steady line and a bar over the accounts that never goes back (ApplyProgress)
            var shown = ApplyProgress.Decode(job.Done, job.Total, job.Extra);
            h.Open(Tag.P); h.Class("job-step"u8);
            h.T("job.step.apply", ("account", shown.Account.ToString(CultureInfo.InvariantCulture)), ("accounts", shown.Accounts.ToString(CultureInfo.InvariantCulture)), ("rows", Fmt.Number(ref h, shown.Rows, 0)));
            h.Close(Tag.P);
            new Meter((int)shown.Value, (int)shown.Max) { LabelKey = "job.progress" }.Write(ref h);
            new Muted("job.leave").Write(ref h);
            new NoScriptRefresh(3).Write(ref h);
            return;
        }
        var done = (int)Math.Min(job.Done, int.MaxValue);
        var total = (int)Math.Min(job.Total, int.MaxValue);
        h.Open(Tag.P); h.Class("job-step"u8);
        if (total > 0) h.T("job.step." + step + ".n", ("done", done.ToString(CultureInfo.InvariantCulture)), ("total", total.ToString(CultureInfo.InvariantCulture)));
        else h.T("job.step." + step);
        h.Close(Tag.P);
        if (total > 0) new Meter(Math.Min(done, total), total) { LabelKey = "job.progress", TextKey = "job.meter" }.Write(ref h);
        new Muted("job.leave").Write(ref h);
        new NoScriptRefresh(3).Write(ref h);
    }
}

/// <summary>The live part of a job page: the panel of the job in the query, asked again by the live region when the registry says a step moved (and every few seconds by the page's script, so a lost stream costs nothing).</summary>
[Part("/jobs/panel", FinanzenHost.Perm.Read)]
public sealed class JobPart(ReadJob read) : Part
{
    private JobView? _job;
    private string _then = "/", _retry = "/";

    public override async ValueTask Load(PageContext c)
    {
        _then = JobAddress.Local(c.Query("then"));
        _retry = JobAddress.Local(c.Query("retry"));
        var found = await c.Run(read, new ById(c.QueryGuid("job") ?? Guid.Empty));
        _job = found.Ok ? found.Value : null;
    }

    public override IComponent Define() => new JobPanel(_job, _then, _retry);

    public override string? TitleKey => "job.title";
}

/// <summary>The live region that holds a job's panel on its page, and the address of the part that answers it.</summary>
public static class JobAddress
{
    public const string Stream = "/api/live/jobs";

    /// <summary>A path of this server from the address, else the start: a job part never leads anywhere else.</summary>
    public static string Local(string? address) => RequestChecks.LocalOrNull(address) ?? "/";

    public static LiveRegion Region(Guid job, JobView? view, string then, string retry) =>
        new(JobRegistry.Region, $"/jobs/panel?job={job:D}&then={Uri.EscapeDataString(then)}&retry={Uri.EscapeDataString(retry)}", Stream, new JobPanel(view, then, retry));
}
