using Base.Data;
using Finance.Budgets;
using Finance.Contracts;
using Npgsql;

namespace Finance.Shares;

/// <summary>A budget of somebody else as far as the person may see it: <c>full</c> with the owner's figures, <c>partial</c> with its name and period only (ARCHITECTURE 17.4). Never its scope.</summary>
public sealed record SharedBudgetDto(Guid Id, string Owner, string Visibility, string Name, string Period,
    string? Amount, string? Currency, DateOnly? PeriodStart, DateOnly? PeriodEnd, string? Effective, string? Spent, string? Left, decimal? Percent, string? State, int? DaysLeft);

/// <summary>A contract of somebody else: <c>full</c> with its amount, cycle, next due day and the day a notice has to be sent, <c>partial</c> with its name and cycle. Never a customer number, a contact or a note.</summary>
public sealed record SharedContractDto(Guid Id, string Owner, string Visibility, string Name, string Cycle, int Interval,
    string? Direction, string? Amount, string? Currency, DateOnly? NextDay, DateOnly? CancelBy, bool? IsActive);

/// <summary>
/// Budgets and contracts shared with their accounts (ARCHITECTURE 17.4): the views <c>shared_budgets</c> and <c>shared_contracts</c> say <i>whether</i> and <i>how much</i> (full only when every account
/// a budget counts, and every booking a contract is paid by in the last year, lies in accounts shared with the person); the figure of a full one is the owner's own, computed by his own stores,
/// so it cannot differ from what he sees. Always read-only.
/// </summary>
public sealed class SharedPlanning
{
    /// <summary>Who may see what: the verdict of a view (<c>shared_budgets</c> or <c>shared_contracts</c>) about one budget or contract of somebody else.</summary>
    public sealed record Verdict(Guid Id, Guid Owner, string OwnerName, string Visibility);

    /// <summary>The statement of the verdicts of a view for the person (<c>$1</c>), without the owners the call may not see (<c>$2</c>, <see cref="ToolReach"/>): the first trip of a page that lists them.</summary>
    public static string VerdictSql(string view) => $"select s.id, s.owner_id, u.name, s.visibility from {view} s join users u on u.id = s.owner_id where s.person_id = $1 and s.owner_id <> all($2::uuid[]) order by u.name, s.id limit 500";

    public static Verdict ReadVerdict(Npgsql.NpgsqlDataReader r) => new(r.GetGuid(0), r.GetGuid(1), r.GetString(2), r.GetString(3));

    /// <summary>The budgets of other people the person may see; the figure of a full one is the owner's own, computed by the same code, so it cannot differ from what he sees.</summary>
    public async Task<List<SharedBudgetDto>> BudgetsAsync(SqlScope sql, BudgetStore budgets, IReadOnlyList<Verdict> verdicts, DateOnly? at, CancellationToken ct = default)
    {
        var list = new List<SharedBudgetDto>();
        foreach (var (id, owner, ownerName, visibility) in verdicts)
        {
            if (await budgets.GetAsync(sql, owner, id, at, ct) is not { } b) continue;
            list.Add(visibility == "full"
                ? new SharedBudgetDto(id, ownerName, visibility, b.Name, b.Period, b.Amount, b.Currency, b.PeriodStart, b.PeriodEnd, b.Effective, b.Spent, b.Left, b.Percent, b.State, b.DaysLeft)
                : new SharedBudgetDto(id, ownerName, visibility, b.Name, b.Period, null, null, null, null, null, null, null, null, null, null));
        }
        return [.. list.OrderBy(b => b.Name, StringComparer.CurrentCultureIgnoreCase)];
    }

    public async Task<List<SharedContractDto>> ContractsAsync(SqlScope sql, ContractStore contracts, IReadOnlyList<Verdict> verdicts, CancellationToken ct = default)
    {
        var list = new List<SharedContractDto>();
        foreach (var (id, owner, ownerName, visibility) in verdicts)
        {
            if (await contracts.GetAsync(sql, owner, id, ct) is not { } c) continue;
            list.Add(visibility == "full"
                ? new SharedContractDto(id, ownerName, visibility, c.Name, c.Cycle, c.Interval, c.Direction, c.Amount, c.Currency, c.NextDay, c.CancelBy, c.IsActive)
                : new SharedContractDto(id, ownerName, visibility, c.Name, c.Cycle, c.Interval, null, null, null, null, null, null));
        }
        return [.. list.OrderBy(c => c.Name, StringComparer.CurrentCultureIgnoreCase)];
    }
}
