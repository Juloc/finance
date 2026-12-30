using System.Text;
using Finance.Imports;

namespace Finance.Tests;

/// <summary>A stray quote mark loses no row, a line that is cut off is no booking, and an amount is read with the decimals its currency has. Invented data only.</summary>
public class CsvQuoteTests
{
    private static readonly string[] Roles = [CsvReader.BookingDay, CsvReader.Counterparty, CsvReader.Purpose, CsvReader.Amount];
    private const string Head = "Datum;Name;Verwendungszweck;Betrag\n";

    private static SourceRows Read(string text, string currency = "EUR") => CsvReader.Rows(CsvReader.Table(Encoding.UTF8.GetBytes(text)).Value, Roles, currency);

    [Fact]
    public void A_quote_mark_inside_a_cell_is_a_character_and_every_row_stays()
    {
        var rows = Read(Head + "01.12.2026;Markt Beispiel;Rohr 3\" lang;-10,00\n02.12.2026;Kiosk;b;-20,00\n03.12.2026;Laden;Brett 5\" breit;-30,00\n04.12.2026;Kiosk;d;-40,00\n");
        Assert.Empty(rows.Refused);
        Assert.Equal([-10m, -20m, -30m, -40m], rows.Candidates.Select(c => c.Amount.Amount));
        Assert.Equal("Rohr 3\" lang", rows.Candidates[0].Purpose);
    }

    [Theory]
    [InlineData("01.12.2026;\"Markt;a;-10,00\n02.12.2026;Kiosk;b;-20,00\n")]
    [InlineData("01.12.2026;\"Markt;a;-10,00\n02.12.2026;\"Kiosk\";b;-20,00\n03.12.2026;Laden;c;-30,00\n")]
    public void A_quoted_cell_that_never_closes_refuses_the_file_and_swallows_nothing(string body)
    {
        var table = CsvReader.Table(Encoding.UTF8.GetBytes(Head + body));
        Assert.False(table.Ok);
        Assert.Equal("import.quote_open", table.Error!.Code);
    }

    [Fact]
    public void A_quoted_cell_keeps_its_separator_its_line_break_and_its_doubled_quote()
    {
        var rows = Read(Head + "01.12.2026; \"Markt; Beispiel\" ;\"zwei\nZeilen mit \"\"Wort\"\"\";-10,00\n");
        var one = Assert.Single(rows.Candidates);
        Assert.Equal("Markt; Beispiel", one.Counterparty);
        Assert.Contains("\"Wort\"", one.Purpose);
    }

    [Fact]
    public void A_last_line_that_is_cut_off_is_a_refused_row()
    {
        var rows = Read(Head + "01.12.2026;Markt;a;-10,00\n02.12.2026;Kiosk;-2");
        Assert.Single(rows.Candidates);
        Assert.Equal(3, Assert.Single(rows.Refused).Line);
    }

    [Theory]
    [InlineData("KWD", "1,500", "1.5")]
    [InlineData("KWD", "1.234,500", "1234.5")]
    [InlineData("JPY", "1,500", "1500")]
    [InlineData("EUR", "1.500", "1500")]
    public void An_amount_is_read_with_the_decimals_of_its_currency(string currency, string cell, string expected)
    {
        var rows = Read(Head + $"01.12.2026;Markt;a;{cell}\n", currency);
        Assert.Equal(decimal.Parse(expected, System.Globalization.CultureInfo.InvariantCulture), Assert.Single(rows.Candidates).Amount.Amount);
    }
}
