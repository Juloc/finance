using System.Reflection;

namespace Finance.Tests;

/// <summary>The money rules of SCOPE.md that hold in <see cref="Money"/> itself (ARCHITECTURE 2): exact, in its own currency, never rounded.</summary>
public class MoneyTests
{
    private static Money Of(decimal amount, string currency) => Money.Of(amount, currency).Value;

    [Theory]
    [InlineData(12.345, "EUR")]
    [InlineData(0.001, "USD")]
    [InlineData(1.5, "JPY")]
    [InlineData(1.2345, "KWD")]
    [InlineData(-0.12345, "CLF")]
    public void More_digits_than_the_currency_has_are_refused_and_never_rounded(decimal amount, string currency)
    {
        var result = Money.Of(amount, currency);

        Assert.False(result.Ok);
        Assert.Equal("money.too_many_digits", result.Error!.Code);
    }

    [Theory]
    [InlineData(12.34, "EUR")]
    [InlineData(-1234567.89, "CHF")]
    [InlineData(1500, "JPY")]
    [InlineData(1.234, "KWD")]
    [InlineData(0.125, "BHD")]
    [InlineData(1.2345, "CLF")]
    public void Each_currency_takes_the_digits_of_its_ISO_4217_minor_unit(decimal amount, string currency)
    {
        var money = Of(amount, currency);

        Assert.Equal(amount, money.Amount);
        Assert.Equal(currency, money.Currency);
    }

    // decimal keeps the zeros it was given; 1.500 is no more precise than 1.50, so nothing is refused and nothing is lost.
    [Fact]
    public void Trailing_zeros_are_not_extra_digits()
    {
        Assert.Equal(1.5m, Of(1.500m, "EUR").Amount);
        Assert.Equal(100m, Of(100.0m, "JPY").Amount);
    }

    // FullWorth stamped EUR on what it could not read (inv. data 3.2, P2 "account currency EUR default"); here an unknown code is a visible error.
    [Theory]
    [InlineData("ABC")]
    [InlineData("XXX")]
    [InlineData("XAU")]
    [InlineData("DEM")]
    public void An_unknown_currency_is_refused_and_never_replaced_by_EUR(string currency)
    {
        var result = Money.Of(1m, currency);

        Assert.False(result.Ok);
        Assert.Equal("money.currency_unknown", result.Error!.Code);
    }

    [Theory]
    [InlineData("eur")]
    [InlineData("Eur")]
    [InlineData("EU")]
    [InlineData("EURO")]
    [InlineData(" EUR")]
    [InlineData("")]
    [InlineData(null)]
    public void A_currency_is_three_capital_letters(string? currency)
    {
        var result = Money.Of(1m, currency);

        Assert.False(result.Ok);
        Assert.Equal("money.currency_invalid", result.Error!.Code);
    }

    [Fact]
    public void Two_currencies_never_add_up_to_one_sum()
    {
        Assert.Throws<InvalidOperationException>(() => Of(1m, "EUR") + Of(1m, "USD"));
        Assert.Equal(Of(3.75m, "EUR"), Of(1.25m, "EUR") + Of(2.50m, "EUR"));
    }

    // Floating point cannot hold 0.1; a sum of a thousand cents drifts in double and is exact in decimal.
    [Fact]
    public void Amounts_are_exact_decimals_never_floating_point()
    {
        Assert.Equal(typeof(decimal), typeof(Money).GetProperty(nameof(Money.Amount))!.PropertyType);

        var sum = Of(0m, "EUR");
        for (var i = 0; i < 1000; i++) sum += Of(0.01m, "EUR");

        Assert.Equal(10m, sum.Amount);
        Assert.Equal(Of(0.3m, "EUR"), Of(0.1m, "EUR") + Of(0.2m, "EUR"));
    }

    // SCOPE: an original amount is never overwritten by a conversion. Money offers no way to do it: no setter, no init, no public constructor.
    [Fact]
    public void An_amount_and_its_currency_never_change_once_made()
    {
        var properties = typeof(Money).GetProperties(BindingFlags.Public | BindingFlags.Instance);

        Assert.All(properties, property => Assert.Null(property.SetMethod));
        Assert.Empty(typeof(Money).GetConstructors(BindingFlags.Public | BindingFlags.Instance));
    }
}
