using Finance.Imports;
using Finance.Tests.Fixtures;
using static Finance.Tests.Fixtures.RevolutWorkbook;

namespace Finance.Tests;

/// <summary>The reader of the Revolut statement against invented rows: both header spellings and languages, xlsx and CSV, skipped and pending rows, fees, several currencies (pure, TEST-01).</summary>
public class RevolutReaderTests
{
    private static readonly DateOnly Today = new(2025, 1, 31);

    private static string[][] Sample =>
    [
        Row("Aufladen", "Giro", "2024-12-14 08:00:00", "2024-12-14 08:00:05", "Einzahlung Beispiel", "1000.0", "0.0", "EUR", "ABGESCHLOSSEN", "1000.0"),
        Row("Kartenbezahlung", "Giro", "2024-12-15 10:23:45", "2024-12-16 03:00:00", "Laden Beispiel", "-19.99", "0.0", "EUR", "ABGESCHLOSSEN", "980.01"),
        Row("Kartenbezahlung", "Giro", "2024-12-17 09:00:00", "2024-12-17 09:00:01", "Storniert Beispiel", "-5.0", "0.0", "EUR", "STORNIERT", "980.01"),
        Row("Umtausch", "Giro", "2024-12-18 12:00:00", "2024-12-18 12:00:02", "Umtausch EUR zu USD", "-100.0", "0.5", "EUR", "ABGESCHLOSSEN", "879.51"),
        Row("Kartenbezahlung", "Giro", "2024-12-19 12:00:00", null, "Offen Beispiel", "-3.5", "0.0", "EUR", "AUSSTEHEND", null),
        Row("Umtausch", "Giro", "2024-12-18 12:00:00", "2024-12-18 12:00:02", "Umtausch EUR zu USD", "110.0", "0.0", "USD", "ABGESCHLOSSEN", "110.0"),
    ];

    private static IReadOnlyList<SourceRows> Read(byte[] file)
    {
        Assert.Equal(ImportFile.Revolut, ImportFile.Detect(file));
        var read = RevolutReader.Read(file, Today);
        Assert.True(read.Ok, read.Error?.Code);
        return read.Value;
    }

    public static TheoryData<string, string[], bool> Files => new()
    {
        { "xlsx, German", German, true }, { "xlsx, broken umlauts", Broken, true }, { "xlsx, English", English, true },
        { "csv, German", German, false }, { "csv, broken umlauts", Broken, false }, { "csv, English", English, false },
    };

    [Theory]
    [MemberData(nameof(Files))]
    public void The_statement_is_read_by_its_header_in_either_spelling_and_format(string _, string[] headers, bool xlsx)
    {
        var accounts = Read(xlsx ? Create(headers, Sample) : Csv(headers, Sample));

        Assert.Equal(["revolut:Giro:EUR", "revolut:Giro:USD"], accounts.Select(a => a.Key));
        Assert.Equal(["Revolut EUR", "Revolut USD"], accounts.Select(a => a.Name));
        var eur = accounts[0];
        Assert.All(accounts, a => Assert.Null(a.IbanLast4));
        Assert.Empty(eur.Refused);
        // the reverted row is gone; the exchange is one booking of amount minus fee; the pending row is pending and has the started day
        Assert.Equal(
        [
            ("2024-12-14", "2024-12-14", 1000.0m, Candidate.Booked, "Einzahlung Beispiel"),
            ("2024-12-15", "2024-12-16", -19.99m, Candidate.Booked, "Laden Beispiel"),
            ("2024-12-18", "2024-12-18", -100.5m, Candidate.Booked, "Umtausch EUR zu USD"),
            ("2024-12-19", null, -3.5m, Candidate.Pending, "Offen Beispiel"),
        ], eur.Candidates.Select(c => (c.BookingDay!.Value.ToString("yyyy-MM-dd"), c.ValueDay?.ToString("yyyy-MM-dd"), c.Money.Amount, c.Status, c.Counterparty)));
        Assert.All(eur.Candidates, c => Assert.Equal("EUR", c.Money.Currency));
        Assert.Equal(["Aufladen", "Kartenbezahlung", headers == English ? "Umtausch · fee 0.50 €" : "Umtausch · Gebühr 0,50 €", "Kartenbezahlung"], eur.Candidates.Select(c => c.Purpose));
        // the Kontostand is the balance after the row (after the fee for the exchange, which is the step of its one row), a pending row has none
        Assert.Equal([1000.0m, 980.01m, 879.51m, null], eur.Candidates.Select(c => c.Balance?.Money.Amount));
        Assert.Equal(("USD", 110.0m), (accounts[1].Currency, accounts[1].Candidates.Single().Money.Amount));
    }

    [Fact]
    public void An_unreadable_amount_refuses_its_row_and_not_the_file()
    {
        var accounts = Read(Create(German, Row("Kartenbezahlung", "Giro", "2024-12-15 10:23:45", null, "Laden", "abc", "0.0", "EUR", "ABGESCHLOSSEN", null),
            Row("Kartenbezahlung", "Giro", "2024-12-16 10:23:45", null, "Laden", "-1.0", "0.0", "EUR", "ABGESCHLOSSEN", null)));
        Assert.Equal((1, 1), (accounts[0].Candidates.Count, accounts[0].Refused.Count));
        Assert.Equal(ImportFile.AmountUnreadable, accounts[0].Refused[0].Reason);
    }

    [Fact]
    public void A_csv_of_another_bank_and_a_finanzguru_workbook_are_not_a_statement()
    {
        Assert.Equal(ImportFile.Csv, ImportFile.Detect("Buchungstag;Betrag;Währung\n01.01.2025;1,00;EUR\n"u8.ToArray()));
        Assert.Equal(Ingest.Finanzguru, ImportFile.Detect(FinanzguruWorkbook.Create(FinanzguruWorkbook.Sample)));
    }

    [Fact]
    public void A_row_without_a_started_day_has_its_completed_day_and_the_balance_steps_by_the_net_amount()
    {
        var accounts = Read(Create(German,
            Row("Aufladen", "Giro", "2024-12-14 08:00:00", "2024-12-14 08:00:05", "Einzahlung Beispiel", "500.0", "0.0", "EUR", "ABGESCHLOSSEN", "500.0"),
            Row("Umtausch", "Giro", null, "2024-12-18 12:00:02", "Umtausch EUR zu USD", "-100.0", "16.76", "EUR", "ABGESCHLOSSEN", "383.24")));
        var exchange = accounts[0].Candidates[1];

        Assert.Equal((new DateOnly(2024, 12, 18), new DateOnly(2024, 12, 18)), (exchange.BookingDay!.Value, exchange.ValueDay!.Value));
        Assert.Equal(-116.76m, exchange.Money.Amount);
        Assert.Equal("Umtausch · Gebühr 16,76 €", exchange.Purpose);
        // balance before + amount - fee = balance after: the plan believes the figures
        Assert.Equal(500.0m + exchange.Money.Amount, exchange.Balance!.Money.Amount);
    }
}
