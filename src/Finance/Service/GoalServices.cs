using Base.Core;
using Base.Service;
using Finance.Accounts;
using Finance.Audit;
using Finance.Balances;
using Finance.Bookings;
using Finance.Goals;
using Finance.Logic;

namespace Finance.Services;

// Sparziele, and the spending summary (docs/plans/AI-TOOLS-GOALS.md). Every statement names the person (DATA-03).

public sealed record GoalsView(IReadOnlyList<GoalRow> Goals)
{
    /// <summary>What came onto the savings accounts, per currency: for the page only.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public IReadOnlyList<SavingsFigures> Savings { get; init; } = [];

    /// <summary>The course of each goal, from its steps: for the page only.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public IReadOnlyDictionary<Guid, GoalCourse> Courses { get; init; } = new Dictionary<Guid, GoalCourse>();

    /// <summary>What the active savings accounts that have a figure hold, per currency (as their cards say it): for the page only.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public IReadOnlyDictionary<string, decimal> OnSavings { get; init; } = new Dictionary<string, decimal>();
}

/// <summary>One goal's course (<see cref="GoalSteps"/>): the last six months, what moved, what was put aside a month and the month it was reached.</summary>
public sealed record GoalCourse(IReadOnlyList<decimal?> MonthEnds, IReadOnlyList<GoalMove> Moves, decimal? PerMonth, DateOnly? Reached);

/// <summary>The person's savings goals, newest first, with the percent saved and what to put aside each month until the day it is due.</summary>
[Tool(Main = true)]
public sealed class ReadSavingsGoals(TimeProvider time) : Service<None, GoalsView>
{
    public override ServiceInfo Info => new(Op.Read, FinanzenHost.Perm.Read);

    protected override async ValueTask<Result<GoalsView>> Run(Call<None> c)
    {
        var today = DateOnly.FromDateTime(time.GetLocalNow().DateTime);
        var batch = c.Sql.Batch();
        var goals = SavingsGoals.Add(batch, c.UserId);
        var saved = SavingsAccounts.Add(batch, c.UserId, today);
        var steps = GoalSteps.Add(batch, c.UserId);
        // the balance of the savings accounts as their cards say it (Standing)
        const string savings = "select id from accounts where user_id = $1 and kind = 'savings' and is_active";
        var balances = batch.Add(PlacesRead.LatestBalances(savings), BalanceStore.Read, c.UserId);
        var noted = batch.Add(PlacesRead.NotedOf(savings), Standing.ReadNoted, c.UserId);
        var accounts = batch.Add("select id, currency from accounts where user_id = $1 and kind = 'savings' and is_active", r => (Id: r.GetGuid(0), Currency: r.GetString(1).Trim()), c.UserId);
        await batch.RunAsync(c.Ct);
        var stepsOf = steps.Items.ToLookup(s => s.GoalId);
        var courses = goals.Items.ToDictionary(g => g.Id, g =>
        {
            IReadOnlyList<GoalStep> own = [.. stepsOf[g.Id]];
            return new GoalCourse(GoalSteps.MonthEnds(own, today), GoalSteps.Moves(own), GoalSteps.PerMonth(own, today, Money.Digits(g.Currency)), GoalSteps.Reached(own, g.Target));
        });
        var held = Standing.Sum(accounts.Items.SelectMany(a => Standing.Of(balances.Items.Where(b => b.AccountId == a.Id), a.Currency, noted.Items.Where(n => n.AccountId == a.Id))));
        return new GoalsView([.. goals.Items.Select(g => SavingsGoals.Row(g, today))]) { Savings = SavingsAccounts.Of(saved.Items, today), Courses = courses, OnSavings = held.ToDictionary(s => s.Currency, s => s.Free) };
    }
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
public sealed class AddSavingsGoal(AppAuditStore audit, TimeProvider time) : Service<GoalAdd, Guid>
{
    public override ServiceInfo Info => new(Op.Write, FinanzenHost.Perm.Write) { GoesOut = false };

    protected override Error? Validate(GoalAdd input)
    {
        SavingsGoals.Check(input.Name, input.Target, input.Currency ?? "EUR", input.Saved, input.Due, DateOnly.FromDateTime(time.GetLocalNow().DateTime), out var error);
        return error;
    }

    protected override async ValueTask<Result<Guid>> Run(Call<GoalAdd> c)
    {
        var db = new TxDb(c.Tx);
        var made = await SavingsGoals.AddAsync(db, c.UserId, c.In, DateOnly.FromDateTime(time.GetLocalNow().DateTime), time.GetUtcNow(), c.Ct);
        if (!made.Ok) return made;
        await audit.AddAsync(db, c.UserId, "goal.created", made.Value, null, c.Ct);
        if (c.Recording) c.Changed("create", "savings_goal", made.Value.ToString("D"), null, System.Text.Json.JsonSerializer.SerializeToNode(new { name = c.In.Name?.Trim(), target = c.In.Target, currency = c.In.Currency ?? "EUR", icon = c.In.Icon }));
        return made;
    }
}

/// <summary>Changes the name, the target, the saved figure or the day of a goal; what is left out stays.</summary>
[Tool]
public sealed class UpdateSavingsGoal(AppAuditStore audit, TimeProvider time) : Service<GoalChange, None>
{
    public override ServiceInfo Info => new(Op.Write, FinanzenHost.Perm.Write) { GoesOut = false };

    protected override async ValueTask<Result<None>> Run(Call<GoalChange> c)
    {
        var db = new TxDb(c.Tx);
        var done = await SavingsGoals.UpdateAsync(db, c.UserId, c.In, DateOnly.FromDateTime(time.GetLocalNow().DateTime), time.GetUtcNow(), c.Ct);
        if (!done.Ok) return done.Error!;
        await audit.AddAsync(db, c.UserId, "goal.updated", c.In.Id, null, c.Ct);
        if (c.Recording) c.Changed("update", "savings_goal", c.In.Id.ToString("D"), Shown(done.Value.Before), Shown(done.Value.After));
        return new None();
    }

    private static System.Text.Json.Nodes.JsonNode? Shown(GoalRow g) =>
        System.Text.Json.JsonSerializer.SerializeToNode(new { name = g.Name, target = g.Target, saved = g.Saved, currency = g.Currency, due = g.Due, icon = g.Icon });
}

[Tool]
public sealed class DeleteSavingsGoal(AppAuditStore audit) : Service<ById, None>
{
    public override ServiceInfo Info => new(Op.Write, FinanzenHost.Perm.Write) { Danger = Danger.Dangerous, GoesOut = false };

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
public sealed class ReadSpendingSummary(TimeProvider time) : Service<SpendingQuery, SpendingSummary>
{
    public override ServiceInfo Info => new(Op.Read, FinanzenHost.Perm.Read) { ForeignText = true };

    protected override Error? Validate(SpendingQuery input) => SpendingSummaries.Check(input, DateOnly.FromDateTime(time.GetLocalNow().DateTime));

    protected override async ValueTask<Result<SpendingSummary>> Run(Call<SpendingQuery> c) =>
        await SpendingSummaries.ReadAsync(c.Sql, c.UserId, c.Caller.Language, c.In, DateOnly.FromDateTime(time.GetLocalNow().DateTime), c.Ct);
}
