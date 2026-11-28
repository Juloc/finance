using Finance.Balances;

namespace Finance.Tests;

/// <summary>The one rule for the current balance (ARCHITECTURE 4) and the money rules it holds: P0-2 (a balance carries its own currency), P1-6 (per currency the newest wins, the headline is chosen by a fixed rule), P0-4 (no figure is not a wrong figure).</summary>
public class CurrentBalanceTests
{
    private static readonly Guid Account = Guid.CreateVersion7();
    private static readonly DateTimeOffset Noon = new(2026, 11, 20, 12, 0, 0, TimeSpan.Zero);
    private static readonly DateOnly Day = new(2026, 11, 20);

    private static Balance B(decimal amount, string currency = "EUR", string type = "CLBD", DateOnly? asOf = null, DateTimeOffset? capturedAt = null) =>
        new(Guid.CreateVersion7(), Account, amount, currency, type, "file", asOf ?? Day, capturedAt ?? Noon);

    [Fact]
    public void The_latest_day_wins_even_when_an_older_day_was_captured_later()
    {
        var current = B(100m, asOf: Day);
        var older = B(90m, asOf: Day.AddDays(-1), capturedAt: Noon.AddHours(5));

        Assert.Equal(current, CurrentBalance.Choose([older, current], "EUR").Headline);
    }

    [Fact]
    public void On_the_same_day_the_later_capture_wins()
    {
        var earlier = B(100m, type: "ITAV", capturedAt: Noon);
        var later = B(110m, type: "entered", capturedAt: Noon.AddMinutes(1));

        Assert.Equal(later, CurrentBalance.Choose([later, earlier], "EUR").Headline);
    }

    [Theory]
    [InlineData("ITAV", "CLAV")]
    [InlineData("CLAV", "CLBD")]
    [InlineData("CLBD", "ITBD")]
    [InlineData("ITBD", "XPCD")]
    [InlineData("XPCD", "entered")]
    [InlineData("entered", "OPBD")]
    [InlineData("ITAV", "entered")]
    public void On_the_same_day_and_moment_the_type_order_decides(string first, string second)
    {
        var winner = B(1m, type: first);
        var loser = B(2m, type: second);

        Assert.Equal(winner, CurrentBalance.Choose([loser, winner], "EUR").Headline);
        Assert.Equal(winner, CurrentBalance.Choose([winner, loser], "EUR").Headline);
    }

    [Fact]
    public void A_balance_carries_its_own_currency_and_amount_and_currency_come_from_one_row()
    {
        var euro = B(100m, "EUR");
        var dollar = B(250m, "USD", asOf: Day.AddDays(-3));
        var olderDollar = B(999m, "USD", asOf: Day.AddDays(-4));

        var chosen = CurrentBalance.Choose([euro, olderDollar, dollar], "EUR");

        // the USD figure is not dropped because the euro one is newer, and nothing is moved between the two rows
        Assert.Equal([euro, dollar], chosen.PerCurrency);
    }

    [Fact]
    public void The_headline_is_the_declared_currency_otherwise_the_largest_holding()
    {
        var euro = B(10m, "EUR");
        var dollar = B(500m, "USD");
        var franc = B(300m, "CHF");

        Assert.Equal(euro, CurrentBalance.Choose([dollar, franc, euro], "EUR").Headline);
        Assert.Equal(dollar, CurrentBalance.Choose([franc, dollar], "EUR").Headline);
        Assert.Equal([dollar, franc], CurrentBalance.Choose([franc, dollar], "EUR").PerCurrency);
    }

    [Fact]
    public void An_account_without_a_balance_has_no_figure_rather_than_zero()
    {
        var chosen = CurrentBalance.Choose([], "EUR");

        Assert.Null(chosen.Headline);
        Assert.Empty(chosen.PerCurrency);
    }

    [Fact]
    public void The_choice_does_not_depend_on_the_order_the_rows_arrive_in()
    {
        Balance[] rows = [B(1m, type: "XYZA"), B(2m, type: "XYZB"), B(3m, type: "OPBD"), B(4m, "USD"), B(5m, "USD", type: "ITAV"), B(6m, asOf: Day.AddDays(-1), type: "ITAV")];
        var expected = CurrentBalance.Choose(rows, "EUR");

        for (var shift = 1; shift < rows.Length; shift++)
        {
            var turned = rows.Skip(shift).Concat(rows.Take(shift)).Reverse().ToArray();
            Assert.Equal(expected.PerCurrency, CurrentBalance.Choose(turned, "EUR").PerCurrency);
        }
    }
}
