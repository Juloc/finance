using Base.Data;
using Finance.Goals;
using Finance.Logic;

namespace Finance.Budgets;

/// <summary>What of a closed period went to a savings goal; an amount of 0 says that nothing was left.</summary>
public sealed record BudgetRest(DateOnly PeriodStart, decimal Amount);

public sealed partial class BudgetStore
{
    /// <summary>The days a closed period is waited for before its rest goes: a card payment of the last day is booked a little later.</summary>
    public const int RestDays = 3;

    /// <summary>Takes what a period gave back out of its goal (never below 0). The row stays with an amount of 0, so the period is not moved again. False when there is nothing to take back.</summary>
    public async Task<bool> UndoRestAsync(IWriteDb db, Guid userId, Guid id, DateOnly periodStart, CancellationToken ct)
    {
        var rest = await db.QueryAsync("select goal_id, amount from budget_rests where user_id = $1 and budget_id = $2 and period_start = $3 and amount > 0 and goal_id is not null for update", r => (Goal: r.GetGuid(0), Amount: r.GetDecimal(1)), ct, userId, id, periodStart);
        if (rest is not [var (goal, amount)]) return false;
        await db.ExecAsync("update budget_rests set amount = 0 where user_id = $1 and budget_id = $2 and period_start = $3", ct, userId, id, periodStart);
        await SavingsGoals.PutAsideAsync(db, userId, goal, -amount, time.GetUtcNow(), ct);
        return true;
    }

    /// <summary>The people with a budget whose rest goes to a goal.</summary>
    public Task<List<Guid>> RestPeopleAsync(CancellationToken ct) => sources.Read.QueryAsync("select distinct user_id from budgets where rest_goal_id is not null and is_active and not access_halted(user_id) order by user_id", r => r.GetGuid(0), ct);

    /// <summary>
    /// What was left of the closed periods of a person's budgets goes to the goals that were chosen (ARCHITECTURE 14.2): once for each period, from the period of the day the goal was chosen on, with a step in the course of the goal.
    /// A booking that is corrected afterwards changes nothing in a goal. No money moves: a goal says what the person put aside.
    /// </summary>
    public async Task<int> SaveRestsAsync(Guid userId, CancellationToken ct)
    {
        // the days of this work are those of the person it is for
        using var zone = days.As(await days.ZoneOfAsync(userId, ct));
        await using var sql = new SqlScope(sources.Read);
        var batch = sql.Batch();
        var basics = AddBasics(batch, userId, days.Zone, null, true);
        var since = batch.Add("select id, rest_since from budgets where user_id = $1 and is_active and rest_goal_id is not null and rest_since is not null", r => (Id: r.GetGuid(0), Since: r.GetFieldValue<DateOnly>(1)), userId);
        var done = batch.Add("select budget_id, period_start from budget_rests where user_id = $1", r => (Id: r.GetGuid(0), Start: r.GetFieldValue<DateOnly>(1)), userId);
        await batch.RunAsync(ct);
        var (tree, starts, saved) = (basics.Tree(), since.Items.ToDictionary(s => s.Id, s => s.Since), done.Items.ToHashSet());
        var today = Today;

        var due = new List<(Raw Raw, BudgetPeriod Period, decimal Amount)>();
        foreach (var raw in basics.Raws())
        {
            if (!starts.TryGetValue(raw.Id, out var from)) continue;
            var f = raw.Fields;
            var cycle = BudgetCycle.Resolve(f.Period, f.AnchorOn, f.LengthDays);
            var first = cycle.Current(f.StartsOn is { } s && s > from ? s : from).Start;
            // a budget that ended closes with its last period; else the period that holds today is still open
            var open = cycle.Current(f.EndsOn is { } e && e < today ? e.AddDays(1) : today);
            if (f.EndsOn is { } last && last < today && cycle.Current(last).Start == open.Start) open = cycle.Next(last);
            var carries = f.Carry == "off" ? first : BudgetCarryOver.ActiveFrom(f.CarryStart, f.CarryFrom, f.StartsOn, DateOnly.FromDateTime(raw.CreatedAt.DateTime), cycle);
            var periods = BudgetCarryOver.PriorPeriods(cycle, carries < first ? carries : first, open);
            bool Due(BudgetPeriod p) => p.Start >= first && (f.EndsOn is { } e2 && e2 < p.End ? e2 : p.End).AddDays(RestDays) < today && !saved.Contains((raw.Id, p.Start));
            if (!periods.Any(Due)) continue;
            var scope = Expand(f.Scope, tree);
            var ledger = await LedgerAsync(sql, userId, periods[0].Start, periods[^1].End, scope.Collections, [f.Currency], ct);
            var sums = ledger.DaySums(scope, f.Currency, periods[0].Start, periods[^1].End, false);
            var rests = BudgetCarryOver.Rests(f.Carry, f.Amount, [.. periods.Select(p => Spend(sums, p, f.StartsOn, f.EndsOn, f.Currency))]);
            for (var i = 0; i < periods.Count; i++) if (Due(periods[i])) due.Add((raw, periods[i], rests[i]));
        }
        if (due.Count == 0) return 0;
        return await sources.Write.InTransactionAsync(async (conn, tx) =>
        {
            var (db, moved) = (new ConnDb(conn, tx), 0);
            foreach (var (raw, period, amount) in due)
            {
                var now = time.GetUtcNow();
                // the goal the budget names now; a second run at the same time finds the row and leaves the goal alone
                var goal = (await db.QueryAsync("select g.id from budgets b join savings_goals g on g.user_id = b.user_id and g.id = b.rest_goal_id where b.user_id = $1 and b.id = $2 and g.currency = b.currency for update of g", r => r.GetGuid(0), ct, userId, raw.Id)).FirstOrDefault();
                if (goal == Guid.Empty) continue;
                if (await db.ExecAsync("insert into budget_rests (user_id, budget_id, period_start, goal_id, amount, at) values ($1, $2, $3, $4, $5, $6) on conflict do nothing", ct, userId, raw.Id, period.Start, goal, amount, now) == 0 || amount == 0) continue;
                await SavingsGoals.PutAsideAsync(db, userId, goal, amount, now, ct);
                moved++;
            }
            return moved;
        }, ct);
    }
}
