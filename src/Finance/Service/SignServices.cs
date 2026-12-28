using Base.Core;
using Base.Service;

namespace Finance.Services;

/// <summary>The icon and the colour something is shown with; null: none of its own.</summary>
public sealed record Sign(string? Icon, int? Color);

/// <summary>
/// The signs of things of several kinds that stand in one list: a booking, a contract, a planned payment and a budget show their category's (or its parent's), a savings goal its own. One trip, the person's own only; what has none is
/// not in the answer.
/// </summary>
[NoTool("only the signs of a list")]
public sealed class ReadSigns : Service<IReadOnlyList<Guid>, IReadOnlyDictionary<Guid, Sign>>
{
    private const int Most = 1000;

    public override ServiceInfo Info => new(Op.Read, FinanzenHost.Perm.Read);

    protected override async ValueTask<Result<IReadOnlyDictionary<Guid, Sign>>> Run(Call<IReadOnlyList<Guid>> c)
    {
        var signs = new Dictionary<Guid, Sign>();
        if (c.In.Count == 0) return signs;
        var rows = await c.Sql.QueryAsync(
            """
            select x.id, coalesce(k.icon, p.icon), coalesce(k.color, p.color)::int from (
                select id, category_id from bookings where user_id = $1 and id = any($2)
                union all select id, category_id from contracts where user_id = $1 and id = any($2)
                union all select id, category_id from planned_payments where user_id = $1 and id = any($2)
                union all select b.budget_id, (array_agg(b.category_id order by b.category_id))[1] from budget_categories b where b.user_id = $1 and b.budget_id = any($2) group by b.budget_id
            ) x join categories k on k.user_id = $1 and k.id = x.category_id left join categories p on p.user_id = $1 and p.id = k.parent_id
            union all select id, icon, null from savings_goals where user_id = $1 and id = any($2) and icon is not null
            """, r => (Id: r.GetGuid(0), Sign: new Sign(r.IsDBNull(1) ? null : r.GetString(1), r.IsDBNull(2) ? null : r.GetInt32(2))), c.Ct, c.UserId, c.In.Take(Most).ToArray());
        foreach (var (id, sign) in rows) signs[id] = sign;
        return signs;
    }
}
