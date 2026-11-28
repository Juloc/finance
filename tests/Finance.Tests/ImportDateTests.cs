namespace Finance.Tests;

/// <summary>
/// The one date parser, ported from FullWorth's <c>ImportDateTests</c>. FullWorth parsed with the host's culture, and "03.04.2026" (3 April) read as
/// 4 March under en-US and the invariant culture a container runs with: the same file gave bookings a month apart on two hosts.
/// </summary>
public class ImportDateTests
{
    [Theory]
    [InlineData("de-DE")]
    [InlineData("en-US")]
    [InlineData("")]
    public void A_german_date_means_the_same_thing_on_every_host(string culture)
    {
        using var _ = new CultureScope(culture);

        Assert.Equal(new DateOnly(2026, 4, 3), ImportDate.Parse("03.04.2026"));
    }

    [Theory]
    [InlineData("de-DE")]
    [InlineData("en-US")]
    [InlineData("")]
    public void Every_supported_shape_means_the_same_thing_on_every_host(string culture)
    {
        using var _ = new CultureScope(culture);

        Assert.Equal(new DateOnly(2026, 4, 3), ImportDate.Parse("2026-04-03"));
        Assert.Equal(new DateOnly(2026, 4, 3), ImportDate.Parse("2026/04/03"));
        Assert.Equal(new DateOnly(2026, 4, 3), ImportDate.Parse("3.4.2026"));
        Assert.Equal(new DateOnly(2026, 4, 3), ImportDate.Parse("20260403"));
        Assert.Equal(new DateOnly(2026, 4, 3), ImportDate.Parse("03-04-2026"));
        // A timestamp is a date with a time attached, not an unreadable value.
        Assert.Equal(new DateOnly(2026, 4, 3), ImportDate.Parse("2026-04-03T14:22:05Z"));
        Assert.Equal(new DateOnly(2026, 4, 3), ImportDate.Parse("2026-04-03 14:22:05"));
    }

    // Day-first, the order FullWorth read its imports with.
    [Fact]
    public void A_slash_date_is_read_day_first()
    {
        Assert.Equal(new DateOnly(2026, 4, 3), ImportDate.Parse("03/04/2026"));
    }

    // A second field above 12 can only be a day, so month-first still resolves rather than failing.
    [Fact]
    public void A_slash_date_that_can_only_be_month_first_still_resolves()
    {
        Assert.Equal(new DateOnly(2026, 4, 13), ImportDate.Parse("04/13/2026"));
    }

    // No parser can resolve 04/03, so the ambiguity can be reported instead of hidden.
    [Fact]
    public void An_ambiguous_slash_date_is_recognised_as_ambiguous()
    {
        Assert.True(ImportDate.IsAmbiguousSlashDate("04/03/2026"));
        Assert.False(ImportDate.IsAmbiguousSlashDate("04/13/2026"));
        Assert.False(ImportDate.IsAmbiguousSlashDate("03.04.2026"));
        // The same number twice is one date either way.
        Assert.False(ImportDate.IsAmbiguousSlashDate("04/04/2026"));
    }

    // FullWorth O-1: never today, never DateOnly.MinValue. An unreadable date stays missing, or a booking lands on a day nothing happened.
    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("not a date")]
    [InlineData("32.13.2026")]
    [InlineData("2026-13-45")]
    public void An_unreadable_date_is_missing_rather_than_guessed(string? value)
    {
        Assert.Null(ImportDate.TryParse(value));
        if (!string.IsNullOrWhiteSpace(value)) Assert.Contains($"'{value}'", Assert.Throws<FormatException>(() => ImportDate.Parse(value)).Message);
    }

    // A spreadsheet stores a date as a day count from 1899-12-30, but only the reader of a spreadsheet may take a bare number as one.
    [Fact]
    public void An_excel_serial_is_only_a_date_where_a_spreadsheet_is_expected()
    {
        Assert.Equal(new DateOnly(2026, 4, 3), ImportDate.Parse("46115", allowExcelSerial: true));
        Assert.Null(ImportDate.TryParse("46115"));
    }

    // The bounds keep an amount from being read as a date: 1234.56 is money, not a day in 1903.
    [Fact]
    public void An_amount_is_not_mistaken_for_an_excel_serial()
    {
        Assert.Null(ImportDate.TryParse("1234.56", allowExcelSerial: true));
        Assert.Null(ImportDate.TryParse("-42", allowExcelSerial: true));
    }
}
