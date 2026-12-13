namespace Finance.Tests;

/// <summary>The reader for rates, percents, counts and asset facts (review 2026-12-13, PW-3): nothing is guessed, and nothing wrong becomes 0 or an exception.</summary>
public class PlainNumberTests
{
    [Theory]
    [InlineData("3,125", "3.125")]
    [InlineData("3.125", "3.125")]
    [InlineData("0,875", "0.875")]
    [InlineData("0.875", "0.875")]
    [InlineData("12", "12")]
    [InlineData(" 33,333 ", "33.333")]
    [InlineData("-1,5", "-1.5")]
    [InlineData("100", "100")]
    public void A_rate_takes_the_comma_or_the_point_as_the_decimal_mark(string text, string expected)
    {
        Assert.Equal(decimal.Parse(expected, System.Globalization.CultureInfo.InvariantCulture), PlainNumber.Rate(text, out var wrong));
        Assert.False(wrong);
    }

    [Theory]
    [InlineData("1.234,5")]
    [InlineData("1,234.5")]
    [InlineData("1,2,3")]
    [InlineData("1..2")]
    [InlineData("abc")]
    [InlineData("3,")]
    [InlineData(",5")]
    [InlineData("-")]
    [InlineData("--1")]
    [InlineData("3 %")]
    [InlineData("1e3")]
    public void A_rate_that_is_no_plain_number_is_wrong_and_never_zero(string text)
    {
        Assert.Null(PlainNumber.Rate(text, out var wrong));
        Assert.True(wrong);
    }

    [Theory]
    [InlineData("1.250", "1250")]
    [InlineData("1.250,5", "1250.5")]
    [InlineData("1.250.000", "1250000")]
    [InlineData("31,103", "31.103")]
    [InlineData("85,125", "85.125")]
    [InlineData("0,875", "0.875")]
    [InlineData("1250", "1250")]
    [InlineData("12", "12")]
    [InlineData("-2,5", "-2.5")]
    [InlineData("123.456", "123456")]
    public void A_number_follows_the_german_rule_the_comma_is_the_decimal_mark_and_a_point_groups_by_three(string text, string expected)
    {
        Assert.Equal(decimal.Parse(expected, System.Globalization.CultureInfo.InvariantCulture), PlainNumber.Quantity(text, out var wrong));
        Assert.False(wrong);
    }

    [Theory]
    [InlineData("1.25")]
    [InlineData("1.2")]
    [InlineData("12.3456")]
    [InlineData("1.2500")]
    [InlineData("1.250.00")]
    [InlineData("1234.567")]
    [InlineData("0.500")]
    [InlineData("1,250,5")]
    [InlineData("1.250,5,5")]
    [InlineData("1,250.5")]
    [InlineData("1.250,")]
    [InlineData("x")]
    [InlineData("1,5x")]
    public void A_number_that_breaks_the_rule_is_wrong_and_never_zero_or_an_exception(string text)
    {
        Assert.Null(PlainNumber.Quantity(text, out var wrong));
        Assert.True(wrong);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void Blank_text_is_absent_not_wrong_and_not_zero(string? text)
    {
        Assert.Null(PlainNumber.Rate(text, out var wrongRate));
        Assert.Null(PlainNumber.Quantity(text, out var wrongNumber));
        Assert.False(wrongRate || wrongNumber);
    }

    [Fact]
    public void More_digits_than_a_decimal_keeps_are_refused_not_rounded()
    {
        Assert.Null(PlainNumber.Rate("1,0000000000000000000000000000001", out var wrong));
        Assert.True(wrong);
    }
}
