using Base.Core;
using Base.Data;
using Base.Service;
using Base.Web;
using Finance.Ask;
using Finance.Jobs;
using Finance.Logic;
using Npgsql;

namespace Finance.Services;

/// <summary>What Fragen starts from: the person's questions, the questions that are ready, and whether the AI may be asked.</summary>
public sealed record AskState(AskHistory History, IReadOnlyList<ReadyQuestion> Ready, bool Ai);

[NoTool("feeds the page; a tool reads the bookings and the analysis itself")]
public sealed class ReadAsk(HubAi hub, TimeProvider time) : Service<None, AskState>
{
    public override ServiceInfo Info => new(Op.Read, FinanzenHost.Perm.Read);

    protected override async ValueTask<Result<AskState>> Run(Call<None> c)
    {
        var batch = c.Sql.Batch();
        var stored = batch.Add("select value::text from user_settings where user_id = $1 and key = $2", r => r.GetString(0), c.UserId, AskHistory.Key);
        var keys = batch.Add("select key, id from categories where user_id = $1 and archived_at is null and key is not null", r => (Key: r.GetString(0), Id: r.GetGuid(1)), c.UserId);
        await batch.RunAsync(c.Ct);
        var categories = keys.Items.GroupBy(k => k.Key).ToDictionary(g => g.Key, g => g.First().Id);
        return new AskState(AskHistory.Read(stored.Items.FirstOrDefault()), AskReady.Of(categories, DateOnly.FromDateTime(time.GetLocalNow().DateTime)), await hub.AvailableAsync(c.UserId, c.Ct));
    }
}

public sealed record AskPlans(AskPlan[] Plans);

/// <summary>The answers to plans, in their order, from the person's own rows. No AI is asked.</summary>
[NoTool("feeds the page; a tool reads the bookings and the analysis itself")]
public sealed class AnswerAsk(AskAnswers answers) : Service<AskPlans, AskAnswer[]>
{
    /// <summary>Most answers a page asks for at once: the ready ones, the conversation and one more.</summary>
    public const int Most = 24;

    public override ServiceInfo Info => new(Op.Read, FinanzenHost.Perm.Read);

    protected override Error? Validate(AskPlans input)
    {
        var v = new Validator();
        if (input.Plans.Length > Most) v.Fail("plans", Validator.OutOfRange);
        return v.Error;
    }

    protected override async ValueTask<Result<AskAnswer[]>> Run(Call<AskPlans> c)
    {
        var list = new AskAnswer[c.In.Plans.Length];
        var repaid = await AskAnswers.RepaidAsync(c.Sql, c.UserId, c.In.Plans, c.Ct);
        for (var i = 0; i < list.Length; i++) list[i] = await answers.OfAsync(c.Sql, c.UserId, c.In.Plans[i], repaid, c.Ct);
        return list;
    }
}

public sealed record AskQuestion(string? Question);

/// <summary>Either the entry that holds the answer already (the same question, a plan that holds on any day), or the job that asks the AI.</summary>
public sealed record AskStarted(string? Entry, Guid? Job);

/// <summary>
/// A question in the person's own words. A question asked before whose plan names no day, and whose categories still are there, is answered from that plan; any other goes to the AI, once, in a job.
/// </summary>
[NoTool("an AI does not ask itself")]
public sealed class AskInWords(HubAi hub, AskPlanner ai, JobRegistry jobs, NpgsqlDataSource db) : Service<AskQuestion, AskStarted>
{
    // Op.Execute: it starts work beside the request
    public override ServiceInfo Info => new(Op.Execute, FinanzenHost.Perm.Write);

    protected override Error? Validate(AskQuestion input)
    {
        var v = new Validator();
        if (AskHistory.Line(input.Question).Length == 0) v.Fail("question", Validator.Required);
        else if (input.Question!.Trim().Length > AskPrompt.MaxQuestion) v.Fail("question", Validator.TooLong);
        return v.Error;
    }

    protected override async ValueTask<Result<AskStarted>> Run(Call<AskQuestion> c)
    {
        var (person, question) = (c.UserId, AskHistory.Line(c.In.Question));
        var stored = await db.ScalarAsync<string?>("select value::text from user_settings where user_id = $1 and key = $2", c.Ct, person, AskHistory.Key);
        if (AskHistory.Read(stored).Same(question) is { Plan.Lasts: true } kept
            && (kept.Plan.Categories is not { } used || await db.ScalarAsync<long>("select count(*) from categories where user_id = $1 and id = any($2)", c.Ct, person, used) == used.Length))
            return new AskStarted(kept.Id, null);
        if (!await hub.AvailableAsync(person, c.Ct)) return AiCodes.OffError();
        var id = Ids.New();
        return jobs.Start(person, id, (progress, ct) => ai.RunAsync(person, question, progress, ct)) ? new AskStarted(null, id) : StartImportUpload.JobBusy;
    }
}

/// <summary>The question to forget; none: all of them.</summary>
public sealed record AskForget(string? Id, bool Undo = false);

[NoTool("the person removes their own questions on the page")]
public sealed class ForgetAsk : Service<AskForget, None>
{
    public override ServiceInfo Info => new(Op.Write, FinanzenHost.Perm.Write) { GoesOut = false };

    protected override async ValueTask<Result<None>> Run(Call<AskForget> c)
    {
        await AskHistory.ChangeAsync(new TxDb(c.Tx), c.UserId, h => c.In.Undo ? h.Restore() : c.In.Id is { } id ? h.Remove(id) : h.Clear(), c.Ct);
        return new None();
    }
}
