using Base.Core;
using Base.Data;
using Base.Service;
using Base.Web.Settings;
using Finance.Budgets;
using Finance.Logic;

namespace Finance.Services;

/// <summary>Which version of the form of a budget the person sees (1 or 2). Only an administrator can choose; everybody else has version 1.</summary>
public static class BudgetFormVersion
{
    public const string Key = "budget.form";
}

/// <summary>A savings goal the rest of a budget can go to.</summary>
public sealed record BudgetGoal(Guid Id, string Name, string Currency);

/// <summary>What the form of a budget offers: the categories (only for a new one, whose page of its own comes after), the goals, and the day the salary comes (null: no monthly income is known).</summary>
public sealed record BudgetFormChoices(IReadOnlyList<ChoiceName> Categories, IReadOnlyList<BudgetGoal> Goals, int? PayDay, int Version);

[NoTool("what a form of the page offers")]
public sealed class ReadBudgetForm(SettingRules rules) : Service<None, BudgetFormChoices>
{
    public override ServiceInfo Info => new(Op.Read, FinanzenHost.Perm.Write);

    protected override async ValueTask<Result<BudgetFormChoices>> Run(Call<None> c)
    {
        var batch = c.Sql.Batch();
        var categories = batch.Add(
            """
            select c.id, case when p.name is null then c.name else p.name || ' › ' || c.name end as label from categories c left join categories p on p.user_id = c.user_id and p.id = c.parent_id
            where c.user_id = $1 and c.archived_at is null order by lower(coalesce(p.name, c.name)), p.name is not null, lower(c.name), c.id
            """, r => new ChoiceName(r.GetGuid(0), r.GetString(1)), c.UserId);
        var goals = batch.Add("select id, name, currency from savings_goals where user_id = $1 order by lower(name), id", r => new BudgetGoal(r.GetGuid(0), r.GetString(1), r.GetString(2)), c.UserId);
        var pay = batch.Add("select extract(day from anchor_on)::int from contracts where user_id = $1 and direction = 'income' and is_active and cycle = 'monthly' and interval = 1 order by amount desc, id limit 1", r => r.GetInt32(0), c.UserId);
        await batch.RunAsync(c.Ct);
        var version = (await c.Sql.PersonAsync(rules, c.UserId, c.Ct)).GetValueOrDefault(BudgetFormVersion.Key) == "2" ? 2 : 1;
        return new BudgetFormChoices(categories.Items, goals.Items, pay.Items is [var day] ? day : null, version);
    }
}

[NoTool("how a form of the page looks, chosen by an administrator")]
public sealed class ChooseBudgetForm : Service<PlannedFormChoice, None>
{
    public override ServiceInfo Info => new(Op.Write, FinanzenHost.Perm.Admin) { GoesOut = false };

    protected override async ValueTask<Result<None>> Run(Call<PlannedFormChoice> c)
    {
        await c.Tx.ExecAsync("insert into user_settings (user_id, key, value) values ($1, $2, $3::text::jsonb) on conflict (user_id, key) do update set value = excluded.value, updated_at = now()", c.Ct,
            c.UserId, BudgetFormVersion.Key, c.In.Version == 2 ? "2" : "1");
        return new None();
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
