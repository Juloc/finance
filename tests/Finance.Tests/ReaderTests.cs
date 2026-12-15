using System.Text;
using Finance.Imports;
using Finance.Tests.Fixtures;
using static Finance.Tests.Rows;

namespace Finance.Tests;

/// <summary>The readers of slice 1d against the invented fixtures (dev/fixtures), pure: a file in, candidates and refusals out (ARCHITECTURE 5, TEST-01).</summary>
public class ReaderTests
{
    private static readonly Guid Account = Guid.Parse("0190a000-0000-7000-8000-000000000002");

    private static byte[] Fixture(string name) => File.ReadAllBytes(Path.Combine(Repository.Root, "dev", "fixtures", name));

    private static SourceRows Csv(byte[] bytes, string currency = "EUR")
    {
        var table = CsvReader.Table(bytes).Value;
        return CsvReader.Rows(table, CsvReader.Propose(table.Headers), currency);
    }

    private static SourceRows Single(Base.Core.Result<IReadOnlyList<SourceRows>> read)
    {
        Assert.True(read.Ok, read.Error?.Code);
        return Assert.Single(read.Value);
    }

    private static byte[] Utf8(string text) => Encoding.UTF8.GetBytes(text);

    private static (string Day, decimal Amount, string Counterparty, string Purpose)[] Rows(SourceRows source) =>
        [.. source.Candidates.Select(c => (c.Day!.Value.ToString("yyyy-MM-dd"), c.Money.Amount, c.Counterparty, c.Purpose))];

    [Theory]
    [InlineData("bookings.csv", "utf-8")]
    [InlineData("bookings-cp1252.csv", "windows-1252")]
    public void The_bank_csv_is_read_with_its_quotes_umlauts_and_german_numbers(string file, string encoding)
    {
        var table = CsvReader.Table(Fixture(file)).Value;
        var source = CsvReader.Rows(table, CsvReader.Propose(table.Headers), "EUR");

        Assert.Equal((encoding, ';'), (table.Encoding, table.Separator));
        Assert.Equal(["booking_day", "amount", "currency", "counterparty", "purpose"], CsvReader.Propose(table.Headers));
        Assert.Equal(
        [
            ("2026-09-02", -37.80m, "Wochenmarkt Beispielstadt", "Einkauf Gemüse"),
            ("2026-09-05", 2450.00m, "Beispiel Arbeitgeber GmbH", "Gehalt September"),
            ("2026-09-08", -1234.56m, "Möbelhaus Muster", "Bestellung 4711 \"Regal; Eiche\""),
            ("2026-09-10", -9.99m, "Streamingdienst Muster", "Abo September"),
        ], Rows(source));
        Assert.Empty(source.Refused);
    }

    /// <summary>The same file in Windows-1252 is the same bookings: the same keys, so importing both changes nothing the second time.</summary>
    [Fact]
    public void The_cp1252_file_gives_the_keys_of_the_utf8_file()
    {
        var utf8 = Csv(Fixture("bookings.csv"));
        var cp1252 = Csv(Fixture("bookings-cp1252.csv"));

        Assert.Equal(utf8.Key, cp1252.Key);
        Assert.Equal(Ingest.Keys(Account, ImportFile.Csv, utf8.Candidates), Ingest.Keys(Account, ImportFile.Csv, cp1252.Candidates));
    }

    [Fact]
    public void A_csv_row_that_cannot_be_read_is_refused_with_its_reason_and_the_others_are_read()
    {
        var source = Csv(Utf8(
            """
            Datum,Betrag,Währung,Empfänger
            01.10.2026,"1.234",EUR,Bäckerei Beispiel
            02.10.2026,zwölf,EUR,Kiosk Beispiel
            31.02.2026,-1,EUR,Kiosk Beispiel
            03.10.2026,-1,,Kiosk Beispiel
            04.10.2026,-1,EUR,Kiosk Beispiel,zu viel
            05.10.2026,-1.5555,EUR,Kiosk Beispiel
            06.10.2026,-1,ABC,Kiosk Beispiel
            """));

        // money: one dot with three digits after it is grouping (ARCHITECTURE 2), so "1.234" is 1234
        Assert.Equal([("2026-10-01", 1234m, "Bäckerei Beispiel", "")], Rows(source));
        Assert.Equal(
            [(3, "amount_unreadable"), (4, "date_unreadable"), (5, "currency_missing"), (6, "columns_mismatch"), (7, "amount_too_precise"), (8, "currency_unknown")],
            source.Refused.Select(r => (r.Line, r.Reason)));
        Assert.Equal("02.10.2026,zwölf,EUR,Kiosk Beispiel", source.Refused[0].Text);
    }

    [Fact]
    public void Without_a_currency_column_a_csv_is_in_the_currency_of_its_account()
    {
        var source = Csv(Utf8("Buchungstag\tValuta\tBetrag\n01.10.2026\t02.10.2026\t-3,50\n"), "CHF");

        var row = Assert.Single(source.Candidates);
        Assert.Equal(("CHF", -3.50m, new DateOnly(2026, 10, 1), new DateOnly(2026, 10, 2)), (row.Money.Currency, row.Money.Amount, row.BookingDay!.Value, row.ValueDay!.Value));
    }

    [Fact]
    public void A_csv_without_rows_is_refused()
    {
        Assert.Equal("import.empty", CsvReader.Table(Utf8("Buchungstag;Betrag\n")).Error?.Code);
    }

    [Fact]
    public void The_mt940_statement_is_read_with_its_opening_and_closing_balance()
    {
        var source = Single(Mt940Reader.Read(ImportFile.Decode(Fixture("statement.mt940")).Text, Today, Tokens));

        Assert.Equal((Tokens.Of("DE89370400440532013000"), "…3000", "3000", "EUR"), (source.Key, source.Name, source.IbanLast4, source.Currency));
        Assert.Equal(
        [
            ("2026-09-02", -37.80m, "Wochenmarkt Beispielstadt", "Einkauf Wochenmarkt"),
            ("2026-09-05", 2450.00m, "Beispiel Arbeitgeber GmbH", "Gehalt September"),
        ], Rows(source));
        Assert.Equal(new ReportedBalance(Money.Of(1500m, "EUR").Value, new(2026, 9, 1)), source.Opening);
        Assert.Equal(new ReportedBalance(Money.Of(3912.20m, "EUR").Value, new(2026, 9, 5)), source.Candidates[^1].Balance);
        Assert.Equal(new PlanBalance(1, Ingest.New, null), Ingest.Plan(Account, ImportFile.Mt940, source, new([], []), Today).Balance);
    }

    [Fact]
    public void The_camt_statement_is_read_like_the_mt940_one_and_gives_the_same_keys()
    {
        var camt = Single(CamtReader.Read(Fixture("statement.camt053.xml"), Tokens));
        var mt940 = Single(Mt940Reader.Read(ImportFile.Decode(Fixture("statement.mt940")).Text, Today, Tokens));

        Assert.Equal(Rows(mt940), Rows(camt));
        Assert.Equal((mt940.Key, mt940.Opening, mt940.Candidates[^1].Balance), (camt.Key, camt.Opening, camt.Candidates[^1].Balance));
        // the same statement as MT940 and as CAMT is the same bookings on one account
        Assert.Equal(Ingest.Keys(Account, ImportFile.Mt940, mt940.Candidates), Ingest.Keys(Account, ImportFile.Camt, camt.Candidates));
        Assert.Equal(new PlanBalance(1, Ingest.New, null), Ingest.Plan(Account, ImportFile.Camt, camt, new([], []), Today).Balance);
    }

    /// <summary>ARCHITECTURE 4: a statement's closing balance anchors only when opening + rows = closing to the cent.</summary>
    [Fact]
    public void A_statement_whose_closing_balance_does_not_recompute_anchors_nothing()
    {
        var text = ImportFile.Decode(Fixture("statement.mt940")).Text.Replace(":62F:C260905EUR3912,20", ":62F:C260905EUR3912,21");
        var source = Single(Mt940Reader.Read(text, Today, Tokens));

        Assert.Equal(new PlanBalance(1, Ingest.Refused, Ingest.BalanceMismatch), Ingest.Plan(Account, ImportFile.Mt940, source, new([], []), Today).Balance);
    }

    [Fact]
    public void Mt940_reads_a_lone_separator_as_decimal_a_round_amount_and_refuses_a_line_it_cannot_read()
    {
        var source = Single(Mt940Reader.Read(
            """
            :20:STARTUMS
            :25:DE89370400440532013000
            :60F:C261001KWD0,
            :61:2610011001C1,234NTRFNONREF
            :86:Zinsen
            :61:2610021002D100,NMSCNONREF
            :61:2610031003X5,00NMSCNONREF
            :86:zur kaputten Zeile
            :62F:D261003KWD98,766
            -
            """, Today, Tokens));

        // a dinar has three digits: "1,234" is 1.234, and "100," is 100
        Assert.Equal([("2026-10-01", 1.234m, "", "Zinsen"), ("2026-10-02", -100m, "", "")], Rows(source));
        Assert.Equal(-98.766m, source.Candidates[^1].Balance!.Money.Amount);
        var refused = Assert.Single(source.Refused);
        Assert.Equal((7, "line_unreadable"), (refused.Line, refused.Reason));
        // the information under the line goes with it, not onto the line before
        Assert.Contains("zur kaputten Zeile", refused.Text);
    }

    [Fact]
    public void Statements_of_two_accounts_in_one_file_are_two_sources()
    {
        var one = ImportFile.Decode(Fixture("statement.mt940")).Text;
        var source = Mt940Reader.Read(one + one.Replace(":25:DE89370400440532013000/EUR", ":25:37040044/0532013999"), Today, Tokens);

        Assert.Equal(["…3000", "…3999"], source.Value.Select(s => s.Name));
        Assert.All(source.Value, s => Assert.Equal(2, s.Candidates.Count));
    }

    [Theory]
    [InlineData("<!DOCTYPE Document [<!ENTITY x \"x\">]><Document xmlns=\"urn:iso:std:iso:20022:tech:xsd:camt.053.001.02\"><BkToCstmrStmt/></Document>")]
    [InlineData("<!DOCTYPE Document SYSTEM \"http://192.0.2.1/x.dtd\"><Document xmlns=\"urn:iso:std:iso:20022:tech:xsd:camt.053.001.02\"/>")]
    [InlineData("<?xml version=\"1.0\"?><!DOCTYPE d [<!ENTITY a \"aaaaaaaaaa\"><!ENTITY b \"&a;&a;&a;&a;&a;&a;&a;&a;&a;&a;\">]><d>&b;</d>")]
    public void Xml_with_a_dtd_is_refused(string xml)
    {
        Assert.Equal("import.xml_refused", CamtReader.Read(Utf8(xml), Tokens).Error?.Code);
    }

    [Fact]
    public void Xml_that_is_not_camt_is_refused_as_unknown()
    {
        Assert.Equal("import.format_unknown", CamtReader.Read(Utf8("<Document xmlns=\"urn:example:other\"/>"), Tokens).Error?.Code);
    }

    [Fact]
    public void The_finanzguru_sample_becomes_its_bookings_oldest_first_with_the_split_as_lines_and_an_anchor()
    {
        var source = Single(FinanzguruReader.Read(FinanzguruWorkbook.Create(FinanzguruWorkbook.Sample), Today, Tokens));

        Assert.Equal((Tokens.Of(FinanzguruWorkbook.SampleIban), "Girokonto", "3000", "EUR"), (source.Key, source.Name, source.IbanLast4, source.Currency));
        Assert.Equal(["fg-0001", "fg-0002", "fg-0003", "fg-0004"], source.Candidates.Select(c => c.SourceId));
        Assert.Equal([new CandidateLine(-50.80m, "Lifestyle / Shopping", "Lifestyle", "Shopping"), new CandidateLine(-25.00m, "Wohnen / Haushalt", "Wohnen", "Haushalt")], source.Candidates[2].Lines!);
        Assert.Empty(source.Refused);
        var plan = Ingest.Plan(Account, Ingest.Finanzguru, source, new([], []), Today);
        Assert.All(plan.Rows, r => Assert.Equal(Ingest.New, r.Outcome));
        Assert.Equal(new PlanBalance(3, Ingest.New, null), plan.Balance);
        Assert.Equal(2336.40m, source.Candidates[3].Balance!.Money.Amount);
    }

    [Fact]
    public void A_finanzguru_reference_that_is_its_own_id_is_no_iban_and_has_no_last_four()
    {
        var source = Single(FinanzguruReader.Read(FinanzguruWorkbook.Create(
            FinanzguruWorkbook.Row("03.10.2026", -1m, "Laden Beispiel", "Gut", "Lifestyle", "Shopping", "fg-21", reference: "0b9f3c1e-5a7d-4c2e-8f10-3a6d9e24db68", referenceName: "Tasche EUR")), Today, Tokens));

        Assert.Null(source.IbanLast4);
        Assert.Equal("Tasche EUR", source.Name);
        Assert.Null(FinanzguruReader.RefLast4("0B9F3C1E-5A7D-4C2E-8F10-3A6D9E24DB68"));
        Assert.Equal("3000", FinanzguruReader.RefLast4(FinanzguruWorkbook.SampleIban));
    }

    [Fact]
    public void A_finanzguru_split_that_does_not_add_up_is_refused_with_its_reason()
    {
        var rows = FinanzguruWorkbook.Sample.Select(r => new Dictionary<string, string?>(r)).ToArray();
        rows[3]["Betrag"] = "-24.99";
        var source = Single(FinanzguruReader.Read(FinanzguruWorkbook.Create(rows), Today, Tokens));

        var plan = Ingest.Plan(Account, Ingest.Finanzguru, source, new([], []), Today);
        var original = plan.Rows.Single(r => source.Candidates[r.Row].SourceId == "fg-0003");
        Assert.Equal((Ingest.Refused, Ingest.SplitMismatch), (original.Outcome, original.Reason));
        Assert.Equal(1, plan.Counts().Refused[Ingest.SplitMismatch]);
    }

    [Fact]
    public void Split_parts_without_their_original_and_an_original_without_parts_are_refused()
    {
        var source = Single(FinanzguruReader.Read(FinanzguruWorkbook.Create(
            FinanzguruWorkbook.Row("03.10.2026", -10m, "Laden Beispiel", "Teil", "Lifestyle", "Shopping", "fg-11", "fg-99", "Teilbuchung"),
            FinanzguruWorkbook.Row("03.10.2026", -10m, "Laden Beispiel", "Ganz", "Lifestyle", "Shopping", "fg-12", splitType: "Original"),
            FinanzguruWorkbook.Row("03.10.2026", -10m, "Laden Beispiel", "Seltsam", "Lifestyle", "Shopping", "fg-13", splitType: "Halbe"),
            FinanzguruWorkbook.Row("03.10.2026", -1m, "Laden Beispiel", "Gut", "Lifestyle", "Shopping", "fg-14")), Today, Tokens));

        Assert.Equal(["fg-14"], source.Candidates.Select(c => c.SourceId));
        Assert.Equal([(2, "split_no_original"), (3, "split_no_parts"), (4, "split_type_unknown")], source.Refused.Select(r => (r.Line, r.Reason)));
    }

    /// <summary>1c's rule (ARCHITECTURE 4): the Kontostand anchors only if it recomputes; a wrong figure is worse than none.</summary>
    [Fact]
    public void A_kontostand_that_does_not_recompute_gives_no_anchor()
    {
        var rows = FinanzguruWorkbook.Sample.Select(r => new Dictionary<string, string?>(r)).ToArray();
        rows[0]["Kontostand"] = "2336.41";
        var source = Single(FinanzguruReader.Read(FinanzguruWorkbook.Create(rows), Today, Tokens));

        Assert.Equal(new PlanBalance(3, Ingest.Refused, Ingest.BalanceMismatch), Ingest.Plan(Account, Ingest.Finanzguru, source, new([], []), Today).Balance);
    }

    [Fact]
    public void A_balance_dated_after_today_is_not_part_of_the_check()
    {
        var rows = FinanzguruWorkbook.Sample.Select(r => new Dictionary<string, string?>(r)).ToArray();
        var source = Single(FinanzguruReader.Read(FinanzguruWorkbook.Create(rows), new DateOnly(2026, 9, 11), Tokens));

        // the row of the 12th is not booked yet on the 11th: the anchor is the balance of the 10th
        Assert.Null(source.Candidates[3].Balance);
        Assert.Equal(new PlanBalance(2, Ingest.New, null), Ingest.Plan(Account, Ingest.Finanzguru, source, new([], []), Today).Balance);
    }

    [Fact]
    public void Several_accounts_in_one_export_are_several_sources()
    {
        var source = FinanzguruReader.Read(FinanzguruWorkbook.Create(
            FinanzguruWorkbook.Row("02.10.2026", -2m, "Kiosk Beispiel", "", "", "", "fg-1"),
            FinanzguruWorkbook.Row("02.10.2026", -3m, "Kiosk Beispiel", "", "", "", "fg-2", reference: "", referenceName: "Bargeld"),
            FinanzguruWorkbook.Row("01.10.2026", -4m, "Kiosk Beispiel", "", "", "", "fg-3"),
            FinanzguruWorkbook.Row("01.10.2026", -5m, "Kiosk Beispiel", "", "", "", "fg-4", reference: "", referenceName: "")), Today, Tokens).Value;

        Assert.Equal(["Girokonto", "Bargeld"], source.Select(s => s.Name));
        Assert.Equal(["fg-3", "fg-1"], source[0].Candidates.Select(c => c.SourceId));
        Assert.Equal(["fg-2"], source[1].Candidates.Select(c => c.SourceId));
        // a row that names no account is refused, and shown with the first account of the file
        Assert.Equal([(5, "no_account")], source[0].Refused.Select(r => (r.Line, r.Reason)));
    }

    /// <summary>OOXML stores a number cell invariant: "1.234" there is 1.234 (refused as EUR), never 1234 (P0-1); a day may be an Excel serial.</summary>
    [Fact]
    public void A_number_cell_is_read_invariant_and_a_day_may_be_a_serial()
    {
        static string Cell(string r, string text) => $"<c r=\"{r}\" t=\"inlineStr\"><is><t>{text}</t></is></c>";
        string[] headers = ["Buchungstag", "Betrag", "Waehrung", "Buchungs-ID", "Referenzkonto", "Name Referenzkonto", "Beguenstigter/Auftraggeber", "Verwendungszweck",
            "E-Ref", "Analyse-Hauptkategorie", "Analyse-Unterkategorie", "Analyse-Umbuchung", "Referenz-Original-ID", "Split-Typ"];
        var head = string.Concat(headers.Select((h, i) => Cell($"{(char)('A' + i)}1", h)));
        var sheet = $"""
            <worksheet xmlns="http://schemas.openxmlformats.org/spreadsheetml/2006/main"><sheetData>
            <row r="1">{head}</row>
            <row r="2"><c r="A2"><v>46296</v></c><c r="B2"><v>-1234.5</v></c>{Cell("C2", "EUR")}{Cell("D2", "fg-1")}{Cell("F2", "Girokonto")}</row>
            <row r="3"><c r="A3"><v>46296</v></c><c r="B3"><v>1.234</v></c>{Cell("C3", "EUR")}{Cell("D3", "fg-2")}{Cell("F3", "Girokonto")}</row>
            </sheetData></worksheet>
            """;
        var source = Single(FinanzguruReader.Read(FinanzguruWorkbook.Zip(("xl/worksheets/sheet1.xml", Utf8(sheet))), Today, Tokens));

        var row = Assert.Single(source.Candidates);
        Assert.Equal((new DateOnly(2026, 10, 1), -1234.5m), (row.BookingDay!.Value, row.Money.Amount));
        Assert.Equal((3, "amount_too_precise"), (source.Refused[0].Line, source.Refused[0].Reason));
    }

    [Fact]
    public void A_zip_with_too_many_parts_is_refused_before_it_is_opened()
    {
        var parts = Enumerable.Range(0, 65).Select(i => ($"xl/part{i}.xml", Utf8("<x/>"))).ToArray();

        Assert.Equal("import.zip_refused", FinanzguruReader.Read(FinanzguruWorkbook.Zip(parts), Today, Tokens).Error?.Code);
    }

    [Fact]
    public void A_zip_bomb_is_refused_by_its_ratio()
    {
        var bomb = new byte[20 * 1024 * 1024];      // zeros compress far beyond 100:1

        Assert.Equal("import.zip_refused", FinanzguruReader.Read(FinanzguruWorkbook.Zip(("xl/worksheets/sheet1.xml", bomb)), Today, Tokens).Error?.Code);
    }

    [Fact]
    public void A_part_the_reader_never_opens_may_pack_tightly()
    {
        // Finanzguru's styles pack about 228:1 (a real export, 2026-12-14); the reader never opens them, so they are no bomb
        using var source = new System.IO.Compression.ZipArchive(new MemoryStream(FinanzguruWorkbook.Create(FinanzguruWorkbook.Sample)), System.IO.Compression.ZipArchiveMode.Read);
        var parts = source.Entries.Select(e => { using var s = e.Open(); using var m = new MemoryStream(); s.CopyTo(m); return (e.FullName, m.ToArray()); }).ToList();
        parts.Add(("xl/styles.xml", new byte[2 * 1024 * 1024]));

        var read = FinanzguruReader.Read(FinanzguruWorkbook.Zip([.. parts]), Today, Tokens);

        Assert.True(read.Ok, read.Error?.Code);
    }

    [Fact]
    public void A_sheet_with_a_dtd_is_refused()
    {
        var sheet = "<!DOCTYPE worksheet [<!ENTITY x SYSTEM \"file:///etc/passwd\">]><worksheet xmlns=\"http://schemas.openxmlformats.org/spreadsheetml/2006/main\"><sheetData><row r=\"1\"><c r=\"A1\" t=\"inlineStr\"><is><t>&x;</t></is></c></row></sheetData></worksheet>";

        Assert.Equal("import.xml_refused", FinanzguruReader.Read(FinanzguruWorkbook.Zip(("xl/worksheets/sheet1.xml", Utf8(sheet))), Today, Tokens).Error?.Code);
    }

    [Fact]
    public void An_export_without_a_needed_column_or_with_one_twice_is_refused()
    {
        static byte[] Headers(params string[] names) => FinanzguruWorkbook.Zip(("xl/worksheets/sheet1.xml", Utf8(
            "<worksheet xmlns=\"http://schemas.openxmlformats.org/spreadsheetml/2006/main\"><sheetData><row r=\"1\">"
            + string.Concat(names.Select(n => $"<c t=\"inlineStr\"><is><t>{n}</t></is></c>")) + "</row></sheetData></worksheet>")));

        Assert.Equal("import.columns_missing", FinanzguruReader.Read(Headers("Betrag", "Datum"), Today, Tokens).Error?.Code);
        Assert.Equal("import.columns_duplicate", FinanzguruReader.Read(Headers("Betrag", "Betrag"), Today, Tokens).Error?.Code);
        Assert.Equal("import.xlsx_invalid", FinanzguruReader.Read([0x50, 0x4b, 0x03, 0x04, 1, 2, 3], Today, Tokens).Error?.Code);
    }

    [Theory]
    [InlineData("bookings.csv", ImportFile.Csv)]
    [InlineData("bookings-cp1252.csv", ImportFile.Csv)]
    [InlineData("statement.mt940", ImportFile.Mt940)]
    [InlineData("statement.camt053.xml", ImportFile.Camt)]
    public void The_format_is_told_by_the_content(string file, string format)
    {
        Assert.Equal(format, ImportFile.Detect(Fixture(file)));
        Assert.Equal(Ingest.Finanzguru, ImportFile.Detect(FinanzguruWorkbook.Create(FinanzguruWorkbook.Sample)));
    }
}
