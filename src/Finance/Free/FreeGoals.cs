using Base.Data;
using Finance.Forecast;
using Finance.Goals;

namespace Finance.Free;

/// <summary>The goals that want something every month, with their steps: what "Frei" takes off for them. Two statements of the caller's batch.</summary>
public sealed class FreeGoals
{
    private const string Open = "due > current_date and saved < target";
    private SqlBatch.Rows<SavingsGoals.Raw> _goals = null!;
    private SqlBatch.Rows<GoalStep> _steps = null!;

    public static FreeGoals Add(SqlBatch batch, Guid userId) => new()
    {
        _goals = SavingsGoals.AddWhere(batch, userId, Open),
        _steps = GoalSteps.AddWhere(batch, userId, $"goal_id in (select id from savings_goals where user_id = $1 and {Open})"),
    };

    public IReadOnlyList<FreeGoal> Items(DateOnly today)
    {
        var steps = _steps.Items.ToLookup(s => s.GoalId);
        return [.. _goals.Items.Select(g => (Raw: g, SavingsGoals.Row(g, today).PerMonth)).Where(g => g.PerMonth is not null)
            .Select(g => new FreeGoal(g.Raw.Id, g.Raw.Name, g.Raw.Currency, ForecastPlay.Figure(g.PerMonth!) ?? 0, [.. steps[g.Raw.Id]]))];
    }
}
