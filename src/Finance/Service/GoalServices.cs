using Base.Core;
using Base.Service;
using Finance.Audit;
using Finance.Goals;
using Finance.Logic;

namespace Finance.Services;

// Sparziele, the spending summary and the person's switch for the AI (docs/plans/AI-TOOLS-GOALS.md). Every statement names the person (DATA-03).

public sealed record GoalsView(IReadOnlyList<GoalRow> Goals);
public sealed record AiAccess(bool Enabled);

/// <summary>The person's savings goals, newest first, with the percent saved and what to put aside each month until the day it is due.</summary>
[Tool(Main = true)]
public sealed class ReadSavingsGoals(TimeProvider time) : AiService<None, GoalsView>
{
    public override ServiceInfo Info => new(Op.Read, FinanzenHost.Perm.Read);

    protected override async ValueTask<Result<GoalsView>> RunTool(Call<None> c) =>
        new GoalsView(await SavingsGoals.ListAsync(c.Sql, c.UserId, DateOnly.FromDateTime(time.GetLocalNow().DateTime), c.Ct));
}

/// <summary>One goal for its page. Another person's goal is "not found".</summary>
[NoTool("only feeds the page of a goal")]
public sealed class ReadSavingsGoal(TimeProvider time) : Service<ById, GoalRow>
{
    public override ServiceInfo Info => new(Op.Read, FinanzenHost.Perm.Read);

    protected override async ValueTask<Result<GoalRow>> Run(Call<ById> c) =>
        await SavingsGoals.GetAsync(c.Sql, c.UserId, c.In.Id, DateOnly.FromDateTime(time.GetLocalNow().DateTime), c.Ct) is { } goal ? goal : Error.NotFound();
}

/// <summary>Makes a savings goal. It never moves money: "saved" is only what the person says.</summary>
[Tool]
public sealed class AddSavingsGoal(AppAuditStore audit, TimeProvider time) : AiService<GoalAdd, Guid>
{
    public override ServiceInfo Info => new(Op.Write, FinanzenHost.Perm.Write);

    protected override Error? Validate(GoalAdd input)
    {
        SavingsGoals.Check(input.Name, input.Target, input.Currency ?? "EUR", input.Saved, input.Due, DateOnly.FromDateTime(time.GetLocalNow().DateTime), out var error);
        return error;
    }

    protected override async ValueTask<Result<Guid>> RunTool(Call<GoalAdd> c)
    {
        var db = new TxDb(c.Tx);
        var made = await SavingsGoals.AddAsync(db, c.UserId, c.In, DateOnly.FromDateTime(time.GetLocalNow().DateTime), time.GetUtcNow(), c.Ct);
        if (!made.Ok) return made;
        await audit.AddAsync(db, c.UserId, "goal.created", made.Value, null, c.Ct);
        if (c.Recording) c.Changed("create", "savings_goal", made.Value.ToString("D"), null, System.Text.Json.JsonSerializer.SerializeToNode(new { name = c.In.Name?.Trim(), target = c.In.Target, currency = c.In.Currency ?? "EUR" }));
        return made;
    }
}

/// <summary>Changes the name, the target, the saved figure or the day of a goal; what is left out stays.</summary>
[Tool]
public sealed class UpdateSavingsGoal(AppAuditStore audit, TimeProvider time) : AiService<GoalChange, None>
{
    public override ServiceInfo Info => new(Op.Write, FinanzenHost.Perm.Write);

    protected override async ValueTask<Result<None>> RunTool(Call<GoalChange> c)
    {
        var db = new TxDb(c.Tx);
        var done = await SavingsGoals.UpdateAsync(db, c.UserId, c.In, DateOnly.FromDateTime(time.GetLocalNow().DateTime), time.GetUtcNow(), c.Ct);
        if (!done.Ok) return done.Error!;
        await audit.AddAsync(db, c.UserId, "goal.updated", c.In.Id, null, c.Ct);
        if (c.Recording) c.Changed("update", "savings_goal", c.In.Id.ToString("D"), Shown(done.Value.Before), Shown(done.Value.After));
        return new None();
    }

    private static System.Text.Json.Nodes.JsonNode? Shown(GoalRow g) =>
        System.Text.Json.JsonSerializer.SerializeToNode(new { name = g.Name, target = g.Target, saved = g.Saved, currency = g.Currency, due = g.Due });
}

[NoTool("deletes data; the person deletes on the page")]
public sealed class DeleteSavingsGoal(AppAuditStore audit) : Service<ById, None>
{
    public override ServiceInfo Info => new(Op.Write, FinanzenHost.Perm.Write) { Danger = Danger.Dangerous };

    protected override async ValueTask<Result<None>> Run(Call<ById> c)
    {
        var db = new TxDb(c.Tx);
        var done = await SavingsGoals.DeleteAsync(db, c.UserId, c.In.Id, c.Ct);
        if (!done.Ok) return done.Error!;
        await audit.AddAsync(db, c.UserId, "goal.deleted", c.In.Id, null, c.Ct);
        return new None();
    }
}

/// <summary>What was spent (or earned) in a period, grouped by category, weekday or month, per currency. One statement over the counted rows of the person's own accounts.</summary>
[Tool(Main = true)]
public sealed class ReadSpendingSummary(TimeProvider time) : AiService<SpendingQuery, SpendingSummary>
{
    public override ServiceInfo Info => new(Op.Read, FinanzenHost.Perm.Read);

    protected override Error? Validate(SpendingQuery input) => SpendingSummaries.Check(input, DateOnly.FromDateTime(time.GetLocalNow().DateTime));

    protected override async ValueTask<Result<SpendingSummary>> RunTool(Call<SpendingQuery> c) =>
        await SpendingSummaries.ReadAsync(c.Sql, c.UserId, c.Caller.Language, c.In, DateOnly.FromDateTime(time.GetLocalNow().DateTime), c.Ct);
}

/// <summary>The person's switch "KI darf meine Finanzen lesen" for their page.</summary>
[NoTool("the person's own switch: the AI never reads or sets it")]
public sealed class ReadAiAccess : Service<None, AiAccess>
{
    public override ServiceInfo Info => new(Op.Read, Permissions.Session);

    protected override async ValueTask<Result<AiAccess>> Run(Call<None> c) =>
        new AiAccess((await c.Sql.QueryAsync(AiSwitch.Sql, r => r.GetBoolean(0), c.Ct, c.UserId)).FirstOrDefault());
}

[NoTool("the person's own switch: the AI never reads or sets it")]
public sealed class SaveAiAccess(AppAuditStore audit, TimeProvider time) : Service<AiAccess, None>
{
    public override ServiceInfo Info => new(Op.Write, Permissions.Session);

    protected override async ValueTask<Result<None>> Run(Call<AiAccess> c)
    {
        await c.Tx.ExecAsync("insert into ai_access (user_id, enabled, changed_at) values ($1, $2, $3) on conflict (user_id) do update set enabled = $2, changed_at = $3", c.Ct, c.UserId, c.In.Enabled, time.GetUtcNow());
        await audit.AddAsync(new TxDb(c.Tx), c.UserId, c.In.Enabled ? "ai_access.on" : "ai_access.off", null, null, c.Ct);
        return new None();
    }
}
