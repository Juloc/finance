using Base.Core;
using Base.Web;
using Base.Data;
using Finance.Categories;
using Finance.Jobs;
using Finance.Logic;
using Npgsql;

namespace Finance.Ask;

/// <summary>Asks the AI for a person; in the app it is <c>HubAi</c>, in a test a made-up answer.</summary>
public delegate Task<Result<string>> AskQuestionAi(Guid userId, string system, string text, CancellationToken ct);

/// <summary>The entry a question was kept as.</summary>
public sealed record Asked(string Id);

/// <summary>Translates one question into a plan with exactly one call of the AI and keeps it with the question.</summary>
public sealed class AskPlanner(NpgsqlDataSource db, AskQuestionAi ask, TimeProvider time)
{
    /// <summary>The purpose the AI's own page names this task by, where a model can be chosen for it.</summary>
    public const string Purpose = "ask.plan";

    public async Task<JobEnd> RunAsync(Guid userId, string question, JobProgress progress, CancellationToken ct)
    {
        progress.Step("ask");
        var categories = await db.QueryAsync(CategoryPaths.Sql, r => (Id: r.GetGuid(0), Path: r.GetString(1)), ct, userId);
        var today = DateOnly.FromDateTime(time.GetLocalNow().DateTime);
        var answer = await ask(userId, AskPrompt.System, AskPrompt.Text(question, [.. categories.Select(c => c.Path)], today), ct);
        var plan = answer.Ok ? AskPlan.Read(answer.Value, [.. categories.Select(c => c.Id)], today) : null;
        if (plan is null) return JobEnd.Failed(answer.Ok ? AiCodes.FailedError() : answer.Error!);
        return new JobEnd("asked", await KeepAsync(userId, question, plan, ct));
    }

    private Task<Asked> KeepAsync(Guid userId, string question, AskPlan plan, CancellationToken ct) => db.InTransactionAsync(async (conn, tx) =>
    {
        var entry = new AskEntry(Ids.New().ToString("N"), AskHistory.Line(question), plan);
        await AskHistory.ChangeAsync(new ConnDb(conn, tx), userId, h => h.Add(entry), ct);
        return new Asked(entry.Id);
    }, ct);
}
