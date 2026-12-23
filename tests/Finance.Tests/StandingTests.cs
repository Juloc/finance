using Finance.Accounts;
using Finance.Balances;

namespace Finance.Tests;

/// <summary>The three figures of an account: booked, noted, left. No database: the rule alone.</summary>
public class StandingTests
{
    private static readonly Guid Account = Guid.NewGuid();
    private static readonly DateOnly Day = new(2026, 11, 10);

    private static Balance At(decimal amount, string type, string currency = "EUR", int minute = 0) =>
        new(Guid.NewGuid(), Account, amount, currency, type, "enable_banking", Day, new DateTimeOffset(2026, 11, 10, 8, minute, 0, TimeSpan.Zero));

    [Fact]
    public void What_is_noted_comes_off_the_booked_balance_and_a_noted_income_goes_on_top()
    {
        var s = Assert.Single(Standing.Of([At(100m, "CLBD")], "EUR", [new NotedSum(Account, "EUR", -14.25m, 2)]));
        Assert.Equal((100m, -14.25m, 85.75m, 2), (s.Booked, s.Noted, s.Free, s.NotedCount));
        Assert.Equal(150m, Assert.Single(Standing.Of([At(100m, "CLBD")], "EUR", [new NotedSum(Account, "EUR", 50m, 1)])).Free);
        Assert.Equal((0m, 0), (Assert.Single(Standing.Of([At(100m, "CLBD")], "EUR", [])).Noted, Assert.Single(Standing.Of([At(100m, "CLBD")], "EUR", [])).NotedCount));
    }

    [Fact]
    public void An_available_balance_has_the_noted_rows_off_already_so_they_do_not_count_twice()
    {
        var s = Assert.Single(Standing.Of([At(85.75m, "CLAV")], "EUR", [new NotedSum(Account, "EUR", -14.25m, 2)]));
        Assert.Equal((100m, 85.75m), (s.Booked, s.Free));
    }

    [Fact]
    public void Currencies_stay_apart_in_an_account_and_in_a_sum()
    {
        var one = Standing.Of([At(100m, "CLBD"), At(7m, "CLBD", "CHF")], "EUR", [new NotedSum(Account, "CHF", -2m, 1)]);
        Assert.Equal(["CHF 5", "EUR 100"], one.OrderBy(s => s.Currency, StringComparer.Ordinal).Select(s => $"{s.Currency} {s.Free:0}"));
        Assert.Equal(["CHF 10", "EUR 200"], Standing.Sum([.. one, .. one]).Select(s => $"{s.Currency} {s.Free:0}"));
    }
}
