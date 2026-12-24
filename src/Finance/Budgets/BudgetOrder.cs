namespace Finance.Budgets;

/// <summary>The order of the rows on Budgets, the most important first (draft "Budgets A"): over the limit, then nearly, then the rest by how much is used; paused ones last. Pure.</summary>
public static class BudgetOrder
{
    public static List<BudgetRow> ByUrgency(IEnumerable<BudgetRow> budgets) =>
        [.. budgets.OrderBy(b => b.IsActive ? b.State switch { "over" => 0, "near" => 1, _ => 2 } : 3).ThenByDescending(b => b.Percent).ThenBy(b => b.Name, StringComparer.CurrentCultureIgnoreCase).ThenBy(b => b.Id)];
}
