using Base.Core;
using Base.Data;
using Base.Service;
using Finance.Budgets;
using Finance.Categories;
using Finance.Logic;

namespace Finance.Services;

/// <summary>A savings goal the rest of a budget can go to.</summary>
public sealed record BudgetGoal(Guid Id, string Name, string Currency);

/// <summary>What the form of a budget offers: the categories (archived ones too, for a budget that names one), the accounts, the goals, and the day the salary comes (null: no monthly income is known).</summary>
public sealed record BudgetFormChoices(IReadOnlyList<ChoiceCategory> Categories, IReadOnlyList<BudgetGoal> Goals, int? PayDay, IReadOnlyList<string> Currencies)
{
    public IReadOnlyList<ChoiceName> Accounts { get; init; } = [];

    /// <summary>The accounts a new budget starts with: those more than half of the person's active budgets name (none without such a majority).</summary>
    public IReadOnlyList<Guid> UsualAccounts { get; init; } = [];
}

[NoTool("what a form of the page offers")]
public sealed class ReadBudgetForm : Service<None, BudgetFormChoices>
{
    public override ServiceInfo Info => new(Op.Read, FinanzenHost.Perm.Write);

    protected override async ValueTask<Result<BudgetFormChoices>> Run(Call<None> c)
    {
        var batch = c.Sql.Batch();
        var categories = batch.Add(
            "select id, parent_id, name, color, icon, archived_at is not null from categories where user_id = $1 order by sort, name, id",
            r => new ChoiceCategory(r.GetGuid(0), r.IsDBNull(1) ? null : r.GetGuid(1), r.GetString(2), r.IsDBNull(3) ? null : r.GetInt16(3), r.IsDBNull(4) ? null : r.GetString(4), r.GetBoolean(5)), c.UserId);
        var accounts = AccountChoices.Add(batch, c.UserId);
        var usual = batch.Add(
            """
            select x.account_id from budget_accounts x
            join budgets b on b.user_id = x.user_id and b.id = x.budget_id
            join accounts a on a.user_id = x.user_id and a.id = x.account_id
            where x.user_id = $1 and b.is_active and a.is_active
            group by x.account_id having count(*) * 2 > (select count(*) from budgets where user_id = $1 and is_active)
            """, r => r.GetGuid(0), c.UserId);
        var currencies = batch.Add("select currency from accounts where user_id = $1 group by currency order by count(*) desc, currency", r => r.GetString(0), c.UserId);
        var goals = batch.Add("select id, name, currency from savings_goals where user_id = $1 order by lower(name), id", r => new BudgetGoal(r.GetGuid(0), r.GetString(1), r.GetString(2)), c.UserId);
        var pay = batch.Add("select extract(day from anchor_on)::int from contracts where user_id = $1 and direction = 'income' and is_active and cycle = 'monthly' and interval = 1 order by amount desc, id limit 1", r => r.GetInt32(0), c.UserId);
        await batch.RunAsync(c.Ct);
        return new BudgetFormChoices(categories.Items, goals.Items, pay.Items is [var day] ? day : null, currencies.Items) { Accounts = accounts.Items, UsualAccounts = usual.Items };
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
