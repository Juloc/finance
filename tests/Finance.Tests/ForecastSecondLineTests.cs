using Finance.Budgets;
using Finance.Forecast;
using Finance.Rates;

namespace Finance.Tests;

/// <summary>What the second line of a kind in "Eingerechnet" is made of: a month's sum, and the day of a salary.</summary>
public class ForecastSecondLineTests
{
    private static readonly DateOnly Today = new(2026, 12, 25);

    [Theory]
    [InlineData("monthly", 120, 120)]
    [InlineData("quarterly", 120, 40)]
    [InlineData("yearly", 120, 10)]
    [InlineData("weekly", 84, 365.25)]
    [InlineData("pay_cycle", 120, 120)]
    public void A_budget_in_a_month(string period, decimal amount, decimal month) => Assert.Equal(month, BudgetCycle.Resolve(period, null, null).PerMonth(amount));

    private static PlayGroup Group(string kind, params (PlayItem Item, Move Move)[] rows) =>
        ForecastPlay.Groups(new ForecastAddress(), [.. rows.Select(r => r.Item)], [.. rows.Select(r => r.Move)], Today, Today.AddDays(90), RateBook.Empty, "EUR", 0, 0).Single(g => g.Kind == kind);

    private static (PlayItem, Move) Contract(int n, decimal month, DateOnly day, bool income, bool on = true)
    {
        var id = new Guid(n, 0, 0, 0, 0, 0, 0, 0, 0, 0, 1);
        return (new PlayItem(id.ToString("D"), "Beispiel", on, month, month, "EUR", income, day, "monthly", PerMonth: month), new Move("contract", id, day, "Beispiel", income ? month : -month, "EUR", false, true, true));
    }

    [Fact]
    public void Contracts_add_up_what_is_on_and_a_salary_names_its_day()
    {
        var contracts = Group(ForecastPlay.Contracts, Contract(1, 800, new DateOnly(2027, 1, 1), false), Contract(2, 40, new DateOnly(2027, 1, 28), false), Contract(3, 15, new DateOnly(2027, 1, 3), false, on: false));
        Assert.Equal((840m, (int?)null), (contracts.Monthly, contracts.Day));
        Assert.Equal(15, Group(ForecastPlay.Salary, Contract(4, 3000, new DateOnly(2027, 1, 15), true)).Day);
        Assert.Null(Group(ForecastPlay.Salary, Contract(5, 3000, new DateOnly(2027, 1, 15), true), Contract(6, 100, new DateOnly(2027, 1, 20), true)).Day);
    }
}
