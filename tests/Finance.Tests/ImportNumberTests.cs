using System.Text.RegularExpressions;
using Tail = Finance.ImportNumber.ThreeDigitTail;

namespace Finance.Tests;

/// <summary>
/// The one number parser (SCOPE: "imported numbers are parsed by one parser that knows no culture"; FullWorth P0-1). Ported from FullWorth's
/// <c>ImportNumberTests</c> and <c>ImportNumberIsTheOnlyParserTests</c>; the culture and non-breaking-space cases are new.
/// </summary>
public class ImportNumberTests
{
    /// <summary>The defect itself: a German culture with thousands allowed read "1234.56" as 123456. The answer may not depend on the host.</summary>
    [Theory]
    [InlineData("de-DE")]
    [InlineData("en-US")]
    [InlineData("fr-CH")]
    [InlineData("")]
    public void A_number_is_read_from_its_separators_never_from_a_culture(string culture)
    {
        using var _ = new CultureScope(culture);

        Assert.Equal(1234.56m, ImportNumber.Parse("1234.56", Tail.Grouping));
        Assert.Equal(1234.56m, ImportNumber.Parse("1234,56", Tail.Grouping));
        Assert.Equal(1234.56m, ImportNumber.Parse("1.234,56", Tail.Grouping));
        Assert.Equal(1234.56m, ImportNumber.Parse("1,234.56", Tail.Grouping));
    }

    [Theory]
    [InlineData("1.234,56", 1234.56)]
    [InlineData("1,234.56", 1234.56)]
    [InlineData("-1.234,56", -1234.56)]
    [InlineData("1.234.567,89", 1234567.89)]
    [InlineData("1,234,567.89", 1234567.89)]
    public void Mixed_separators_take_the_last_one_as_the_decimal_separator(string text, decimal expected)
    {
        Assert.Equal(expected, ImportNumber.Parse(text, Tail.Grouping));
        Assert.Equal(expected, ImportNumber.Parse(text, Tail.Decimal));
    }

    // A group is three digits, so one separator with one, two or more than three digits after it is the decimal mark.
    [Theory]
    [InlineData("1234.56", 1234.56)]
    [InlineData("1234,56", 1234.56)]
    [InlineData("0.99", 0.99)]
    [InlineData("0,5", 0.5)]
    [InlineData("-0.99", -0.99)]
    [InlineData("12.3456789", 12.3456789)]
    public void A_single_separator_that_cannot_be_grouping_is_the_decimal_separator(string text, decimal expected)
    {
        Assert.Equal(expected, ImportNumber.Parse(text, Tail.Grouping));
        Assert.Equal(expected, ImportNumber.Parse(text, Tail.Decimal));
    }

    // "1.234" is 1234 in a German statement and 1.234 in an English price list; only the caller knows which field it reads.
    [Theory]
    [InlineData("1.234")]
    [InlineData("1,234")]
    public void Three_trailing_digits_follow_the_callers_policy(string text)
    {
        Assert.Equal(1234m, ImportNumber.Parse(text, Tail.Grouping));
        Assert.Equal(1.234m, ImportNumber.Parse(text, Tail.Decimal));
    }

    [Theory]
    [InlineData("1234", 1234)]
    [InlineData("-1234", -1234)]
    [InlineData("0", 0)]
    public void Plain_integers_pass_through(string text, decimal expected)
    {
        Assert.Equal(expected, ImportNumber.Parse(text, Tail.Grouping));
    }

    // What bank exports write: currency symbols, the spaces German and French exports group with, the trailing debit sign of MT940 exports.
    [Theory]
    [InlineData("€ 1.234,56", 1234.56)]
    [InlineData("1 234,56 €", 1234.56)]
    [InlineData("1 234,56 €", 1234.56)]
    [InlineData("1 234,56", 1234.56)]
    [InlineData("$1,234.56", 1234.56)]
    [InlineData("1'234.56", 1234.56)]
    [InlineData("1.234,56-", -1234.56)]
    [InlineData("1.234,56+", 1234.56)]
    public void Decoration_and_trailing_signs_are_understood(string text, decimal expected)
    {
        Assert.Equal(expected, ImportNumber.Parse(text, Tail.Grouping));
    }

    // A large amount in a currency without decimals: the case that used to be inflated silently.
    [Fact]
    public void Large_zero_decimal_amounts_keep_their_magnitude()
    {
        Assert.Equal(15000000m, ImportNumber.Parse("15.000.000", Tail.Grouping));
        Assert.Equal(15000000m, ImportNumber.Parse("15,000,000", Tail.Grouping));
        Assert.Equal(15000000m, ImportNumber.Parse("15000000", Tail.Grouping));
    }

    [Fact]
    public void Blank_input_is_absent_rather_than_zero()
    {
        Assert.False(ImportNumber.TryParse(null, Tail.Grouping, out _));
        Assert.False(ImportNumber.TryParse("   ", Tail.Grouping, out _));
        Assert.False(ImportNumber.TryParse("€", Tail.Grouping, out _));
        Assert.Throws<FormatException>(() => ImportNumber.Parse("", Tail.Grouping));
    }

    [Theory]
    [InlineData("abc")]
    [InlineData("12abc")]
    [InlineData("1..2")]
    [InlineData("-")]
    public void Unparseable_text_throws_instead_of_becoming_a_number(string text)
    {
        var error = Assert.Throws<FormatException>(() => ImportNumber.Parse(text, Tail.Grouping));

        Assert.Contains($"'{text}'", error.Message);
    }

    /// <summary>
    /// The rule holds only while nobody writes a second parser: in FullWorth three importers had built their own again after P0-1 was fixed. No
    /// number in the app may skip ImportNumber, except PlainNumber: the reader of a rate, a percent, a count or a fact that is no amount (PW-3), where ImportNumber would guess.
    /// </summary>
    [Fact]
    public void Only_ImportNumber_parses_a_decimal_in_the_app()
    {
        var app = Path.Combine(Repository.Root, "src", "Finance");

        var offenders = Directory.EnumerateFiles(app, "*.cs", SearchOption.AllDirectories)
            .Where(file => !file.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}") && Path.GetFileName(file) is not ("ImportNumber.cs" or "PlainNumber.cs"))
            .Where(file => Regex.IsMatch(WithoutComments(File.ReadAllText(file)), @"\bdecimal\.(Try)?Parse\s*\("))
            .Select(file => Path.GetRelativePath(app, file))
            .ToArray();

        Assert.True(offenders.Length == 0, "These files parse a decimal themselves instead of using ImportNumber: " + string.Join(", ", offenders));
    }

    // A guard that reads prose reports the sentence that explains why the guard exists.
    private static string WithoutComments(string code) =>
        Regex.Replace(Regex.Replace(code, @"/\*.*?\*/", "", RegexOptions.Singleline), @"(?m)^\s*//.*$", "");

    // IMP-8, AI-7: a group of thousands never follows a leading zero, so "0,125" is an eighth and "0.500" a half, never 125 or 500.
    [Theory]
    [InlineData("0,125", 0.125)]
    [InlineData("0.500", 0.5)]
    [InlineData("0,500", 0.5)]
    [InlineData("-0,125", -0.125)]
    public void A_leading_zero_is_never_a_group_of_thousands(string text, double expected)
    {
        Assert.Equal((decimal)expected, ImportNumber.Parse(text, Tail.Grouping));
        Assert.Equal((decimal)expected, ImportNumber.Parse(text, Tail.Decimal));
    }

    // ORDNEN-5: where a thousands separator is meant, "1.000" is a thousand; a zero in front still makes it a decimal.
    [Theory]
    [InlineData("1.000", 1000)]
    [InlineData("1,000", 1000)]
    [InlineData("12.345", 12345)]
    public void One_separator_and_three_digits_after_a_nonzero_head_is_a_thousands_group_for_money(string text, double expected) =>
        Assert.Equal((decimal)expected, ImportNumber.Parse(text, Tail.Grouping));

    [Theory]
    [InlineData("0.123.456")]
    [InlineData("00,500")]
    public void A_group_after_a_leading_zero_is_refused_or_read_as_a_decimal_never_as_thousands(string text)
    {
        Assert.NotEqual(123456m, ImportNumber.TryParse(text, Tail.Grouping, out var n) ? n : 0m);
        Assert.NotEqual(500m, ImportNumber.TryParse(text, Tail.Grouping, out var m) ? m : 0m);
    }

    // A Try method never throws: blank and text that is no number are false.
    [Theory]
    [InlineData("abc")]
    [InlineData("1.2.3x")]
    [InlineData("1..2")]
    [InlineData("1e5")]
    [InlineData("--5")]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData(null)]
    [InlineData("€")]
    public void TryParse_says_false_and_never_throws(string? text)
    {
        Assert.False(ImportNumber.TryParse(text, Tail.Grouping, out var amount));
        Assert.Equal(0m, amount);
        Assert.False(ImportNumber.TryParse(text, Tail.Decimal, out _));
    }

    [Fact]
    public void TryParse_gives_the_number_when_it_is_one()
    {
        Assert.True(ImportNumber.TryParse(" 1.234,56- ", Tail.Grouping, out var amount));
        Assert.Equal(-1234.56m, amount);
    }
}
