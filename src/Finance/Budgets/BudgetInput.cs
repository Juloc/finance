using Base.Core;

namespace Finance.Budgets;

public sealed record ScopeCategoryRequest(Guid? Id, bool? IncludeChildren);
public sealed record BudgetRequest(string? Name, decimal? Amount, string? Currency, string? Period, DateOnly? AnchorOn, int? LengthDays, DateOnly? StartsOn, DateOnly? EndsOn, string? Carry, string? CarryStart,
    DateOnly? CarryFrom, bool? IsActive, ScopeCategoryRequest[]? Categories, Guid[]? Accounts, Guid[]? Merchants, Guid[]? Collections,
    decimal? CarryCap = null, Guid? RestGoalId = null);
public sealed record SuggestRequest(string? Currency, string? Period, DateOnly? AnchorOn, int? LengthDays, ScopeCategoryRequest[]? Categories, Guid[]? Accounts, Guid[]? Merchants, Guid[]? Collections);

/// <summary>What a person may send about budgets, and the check of it: every wrong field is named (FORM-02), every day lies inside the dates the plan knows (<see cref="PlanDates"/>).</summary>
public static class BudgetInput
{
    private const int MaxScope = 50;

    public static BudgetScope Scope(Validator v, ScopeCategoryRequest[]? categories, Guid[]? accounts, Guid[]? merchants, Guid[]? collections)
    {
        if ((categories?.Length ?? 0) > MaxScope) v.Fail("categories", Validator.OutOfRange);
        if ((accounts?.Length ?? 0) > MaxScope) v.Fail("accounts", Validator.OutOfRange);
        if ((merchants?.Length ?? 0) > MaxScope) v.Fail("merchants", Validator.OutOfRange);
        if ((collections?.Length ?? 0) > MaxScope) v.Fail("collections", Validator.OutOfRange);
        if (categories?.Any(c => c.Id is null) == true) v.Fail("categories", Validator.NotValid);
        return v.Ok ? new([.. (categories ?? []).Select(c => new ScopeCategory(c.Id!.Value, c.IncludeChildren ?? true))], [.. accounts ?? []], [.. merchants ?? []], [.. collections ?? []]) : BudgetScope.Everything;
    }

    /// <summary>The day a status is asked for lies in the same window as the days of a budget: a day at the end of the calendar would overflow its period.</summary>
    public static Error? At(DateOnly? at, DateOnly today)
    {
        var v = new Validator();
        PlanDates.Check(v, "at", at, today);
        return v.Error;
    }

    public static BudgetFields? Fields(BudgetRequest b, DateOnly today, out Error? error)
    {
        var v = new Validator();
        var name = v.Text("name", b.Name, 100);
        var money = MoneyJson.Read(v, b.Amount, b.Currency);
        if (b.Amount is < 0) v.Fail("amount", Validator.OutOfRange);
        var period = v.OneOf("period", b.Period ?? "monthly", BudgetCycle.Periods);
        if (period is "pay_cycle" or "custom" && b.AnchorOn is null) v.Fail("anchorOn", Validator.Required);
        var length = period == "custom" ? v.Int("lengthDays", b.LengthDays, 1, 3660) : (int?)null;
        var anchor = b.AnchorOn;
        if (period == "project")
        {
            // one span: its first and last day are all it has, and nothing is rolled anywhere
            if (b.StartsOn is null) v.Fail("startsOn", Validator.Required);
            if (b.EndsOn is null) v.Fail("endsOn", Validator.Required);
            if (b.StartsOn is { } first && b.EndsOn is { } last && last >= first) { anchor = first; length = v.Int("endsOn", last.DayNumber - first.DayNumber + 1, 1, 3660); }
        }
        var carry = v.OneOf("carry", period == "project" ? "off" : b.Carry ?? "off", BudgetCarryOver.Modes);
        // an upper limit only means something where a rest is collected
        var cap = carry is "positive" or "full" ? b.CarryCap : null;
        if (cap is < 0) v.Fail("carryCap", Validator.OutOfRange);
        else if (cap is { } most && money is not null && !Money.Of(most, money.Currency).Ok) v.Fail("carryCap", "money.too_many_digits");
        var start = v.OneOf("carryStart", b.CarryStart ?? "first", BudgetCarryOver.Starts);
        if (start == "from_date" && b.CarryFrom is null) v.Fail("carryFrom", Validator.Required);
        if (b.StartsOn is { } from && b.EndsOn is { } to && to < from) v.Fail("endsOn", "budget.dates");
        foreach (var (field, day) in new[] { ("anchorOn", b.AnchorOn), ("startsOn", b.StartsOn), ("endsOn", b.EndsOn), ("carryFrom", b.CarryFrom) }) PlanDates.Check(v, field, day, today);
        var scope = Scope(v, b.Categories, b.Accounts, b.Merchants, b.Collections);
        error = v.Error;
        return v.Ok ? new BudgetFields(name, money!.Amount, money.Currency, period, anchor, length, b.StartsOn, b.EndsOn, carry, start, start == "from_date" ? b.CarryFrom : null, b.IsActive ?? true, scope, cap,
            // a rest that is collected stays with the budget, and a project has no next period
            carry is "positive" or "full" || period == "project" ? null : b.RestGoalId) : null;
    }
}
