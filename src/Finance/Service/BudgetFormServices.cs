using Base.Core;
using Base.Data;
using Base.Service;
using Finance.Budgets;
using Finance.Categories;
using Finance.Logic;

namespace Finance.Services;

/// <summary>A savings goal the rest of a budget can go to.</summary>
public sealed record BudgetGoal(Guid Id, string Name, string Currency);

/// <summary>What the form of a budget offers: the categories (only for a new one, whose page of its own comes after), the goals, and the day the salary comes (null: no monthly income is known).</summary>
public sealed record BudgetFormChoices(IReadOnlyList<ChoiceCategory> Categories, IReadOnlyList<BudgetGoal> Goals, int? PayDay, IReadOnlyList<string> Currencies);

[NoTool("what a form of the page offers")]
public sealed class ReadBudgetForm : Service<None, BudgetFormChoices>
{
    public override ServiceInfo Info => new(Op.Read, FinanzenHost.Perm.Write);

    protected override async ValueTask<Result<BudgetFormChoices>> Run(Call<None> c)
    {
        var batch = c.Sql.Batch();
        var categories = batch.Add(
            "select id, parent_id, name, color, icon from categories where user_id = $1 and archived_at is null order by sort, name, id",
            r => new ChoiceCategory(r.GetGuid(0), r.IsDBNull(1) ? null : r.GetGuid(1), r.GetString(2), r.IsDBNull(3) ? null : r.GetInt16(3), r.IsDBNull(4) ? null : r.GetString(4), false), c.UserId);
        var currencies = batch.Add("select currency from accounts where user_id = $1 group by currency order by count(*) desc, currency", r => r.GetString(0), c.UserId);
        var goals = batch.Add("select id, name, currency from savings_goals where user_id = $1 order by lower(name), id", r => new BudgetGoal(r.GetGuid(0), r.GetString(1), r.GetString(2)), c.UserId);
        var pay = batch.Add("select extract(day from anchor_on)::int from contracts where user_id = $1 and direction = 'income' and is_active and cycle = 'monthly' and interval = 1 order by amount desc, id limit 1", r => r.GetInt32(0), c.UserId);
        await batch.RunAsync(c.Ct);
        return new BudgetFormChoices(categories.Items, goals.Items, pay.Items is [var day] ? day : null, currencies.Items);
    }
}

public sealed record BudgetRestQuery(Guid Id, DateOnly PeriodStart);

/// <summary>Takes the rest of one closed period back out of its savings goal. The period stays looked at, so it does not go there again by itself.</summary>
[Tool]
public sealed class UndoBudgetRest(BudgetStore budgets) : Service<BudgetRestQuery, None>
{
    public override ServiceInfo Info => new(Op.Write, FinanzenHost.Perm.Write) { GoesOut = false };

    protected override async ValueTask<Result<None>> Run(Call<BudgetRestQuery> c) => await budgets.UndoRestAsync(new TxDb(c.Tx), c.UserId, c.In.Id, c.In.PeriodStart, c.Ct) ? new None() : Error.NotFound();
}
