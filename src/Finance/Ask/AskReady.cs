namespace Finance.Ask;

/// <summary>A question the app knows the plan of: asked without the AI. <see cref="Key"/> names it in the address and in the texts (<c>ask.ready.&lt;key&gt;</c>).</summary>
public sealed record ReadyQuestion(string Key, AskPlan Plan);

public static class AskReady
{
    /// <summary>The ready questions as of <paramref name="today"/>; one about a category only when the person has it (<paramref name="categories"/>: the id of each active category by its key).</summary>
    public static IReadOnlyList<ReadyQuestion> Of(IReadOnlyDictionary<string, Guid> categories, DateOnly today)
    {
        var month = new DateOnly(today.Year, today.Month, 1);
        var before = month.AddMonths(-1);
        // this month so far against the same days of the one before, as the analysis compares a running month
        var sameDays = before.AddDays(today.Day - 1);
        var ready = new List<ReadyQuestion>
        {
            new("largest", new(AskPlan.Largest, "out", From: month, To: today)),
            new("compare", new(AskPlan.Compare, "out", From: month, To: today, CompareFrom: before, CompareTo: sameDays < month ? sameDays : month.AddDays(-1))),
        };
        if (categories.TryGetValue("food.groceries", out var food)) ready.Add(new("groceries", new(AskPlan.AverageMonth, "out", [food], From: month.AddMonths(-12), To: month.AddDays(-1))));
        ready.Add(new("contracts", new(AskPlan.Contracts)));
        if (categories.TryGetValue("income.salary", out var salary)) ready.Add(new("salary", new(AskPlan.Latest, "in", [salary])));
        ready.Add(new("year", new(AskPlan.Sum, "out", From: new DateOnly(today.Year, 1, 1), To: today)));
        return ready;
    }
}
