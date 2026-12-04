using System.Buffers.Binary;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Base.Core;
using Finance.Imports;
using Finance.Tests.Fixtures;
using static Finance.Tests.Rows;

namespace Finance.Tests;

/// <summary>
/// The findings of the independent review of milestone 1 (STATE.md), pure: what a hostile or merely odd file must not make the readers hold, believe or
/// write. The ones that need the database are in <see cref="ReviewApiTests"/>.
/// </summary>
public class HardeningTests
{
    private static readonly Guid Account = Guid.Parse("0190a000-0000-7000-8000-000000000003");

    private static byte[] Utf8(string text) => Encoding.UTF8.GetBytes(text);

    private const string Main = "http://schemas.openxmlformats.org/spreadsheetml/2006/main";

    private static readonly string[] Headers = ["Buchungstag", "Betrag", "Waehrung", "Buchungs-ID", "Referenzkonto", "Name Referenzkonto", "Beguenstigter/Auftraggeber",
        "Verwendungszweck", "E-Ref", "Analyse-Hauptkategorie", "Analyse-Unterkategorie", "Analyse-Umbuchung", "Referenz-Original-ID", "Split-Typ"];

    private static string Inline(string reference, string text) => $"<c r=\"{reference}\" t=\"inlineStr\"><is><t>{text}</t></is></c>";

    private static string HeaderRow() => "<row r=\"1\">" + string.Concat(Headers.Select((h, i) => Inline($"{(char)('A' + i)}1", h))) + "</row>";

    private static string Sheet(params string[] rows) => $"<worksheet xmlns=\"{Main}\"><sheetData>{HeaderRow()}{string.Concat(rows)}</sheetData></worksheet>";

    private static byte[] Workbook(string sheet, string? sharedStrings = null) =>
        sharedStrings is null ? FinanzguruWorkbook.Zip(("xl/worksheets/sheet1.xml", Utf8(sheet))) : FinanzguruWorkbook.Zip(("xl/worksheets/sheet1.xml", Utf8(sheet)), ("xl/sharedStrings.xml", Utf8(sharedStrings)));

    // --- 1. accounts per file

    [Fact]
    public void A_file_of_more_than_20_accounts_is_refused_by_every_reader_and_20_are_read()
    {
        static string Mt940(int accounts) => string.Concat(Enumerable.Range(0, accounts).Select(i =>
            $":20:S{i}\n:25:ACCOUNT-{i:D4}\n:60F:C260901EUR1,00\n:61:2609020902D1,00NMSCNONREF\n:62F:C260902EUR0,00\n-\n"));
        static byte[] Camt(int accounts) => Utf8("<Document xmlns=\"urn:iso:std:iso:20022:tech:xsd:camt.053.001.02\"><BkToCstmrStmt>" + string.Concat(Enumerable.Range(0, accounts).Select(i =>
            $"<Stmt><Acct><Id><IBAN>ACCOUNT-{i:D4}</IBAN></Id><Ccy>EUR</Ccy></Acct><Ntry><Amt Ccy=\"EUR\">1.00</Amt><CdtDbtInd>DBIT</CdtDbtInd><BookgDt><Dt>2026-09-02</Dt></BookgDt></Ntry></Stmt>")) + "</BkToCstmrStmt></Document>");
        static byte[] Finanzguru(int accounts) => FinanzguruWorkbook.Create([.. Enumerable.Range(0, accounts).Select(i =>
            FinanzguruWorkbook.Row("02.10.2026", -1m, "Kiosk Beispiel", "", "", "", $"fg-{i}", reference: $"ACCOUNT-{i:D4}"))]);

        foreach (var read in new Func<int, Result<IReadOnlyList<SourceRows>>>[]
        {
            n => Mt940Reader.Read(Mt940(n), Today, Tokens), n => CamtReader.Read(Camt(n), Tokens), n => FinanzguruReader.Read(Finanzguru(n), Today, Tokens),
        })
        {
            Assert.Equal(20, read(20).Value.Count);
            Assert.Equal("import.too_many_accounts", read(21).Error?.Code);
        }
    }

    // --- 2. the balance check and the rows that are not written

    [Fact]
    public void A_figure_that_counts_a_refused_row_is_no_anchor()
    {
        // fg-2 stands twice: its second row is refused, so it is not written, and 100 - 10 - 20 - 20 only adds up if it is counted
        var source = Source(Row("2026-10-01", -10m, id: "fg-1", balance: 90m), Row("2026-10-02", -20m, id: "fg-2"), Row("2026-10-02", -20m, id: "fg-2"),
            Row("2026-10-03", -5m, id: "fg-3", balance: 45m)) with { Opening = new(Money.Of(100m, "EUR").Value, new(2026, 9, 30)) };

        var plan = Ingest.Plan(Account, Ingest.Finanzguru, source, new([], []), Today);

        Assert.Equal(Ingest.Refused, plan.Rows[2].Outcome);
        Assert.Equal(new PlanBalance(3, Ingest.Refused, Ingest.BalanceMismatch), plan.Balance);
        // without the doubled row the same figures recompute (100 - 10 = 90, 90 - 20 - 5 = 65: here 45, so make it add up) and anchor
        var clean = Source(Row("2026-10-01", -10m, id: "fg-1", balance: 90m), Row("2026-10-02", -20m, id: "fg-2"), Row("2026-10-03", -5m, id: "fg-3", balance: 65m))
            with { Opening = source.Opening };
        Assert.Equal(new PlanBalance(2, Ingest.New, null), Ingest.Plan(Account, Ingest.Finanzguru, clean, new([], []), Today).Balance);
    }

    // --- 4. figures from the future

    [Fact]
    public void A_figure_of_a_day_to_come_is_refused()
    {
        var source = Source(Row("2026-11-29", -1m, balance: 99m), Row("2026-11-30", -1m, balance: 98m)) with { Opening = new(Money.Of(100m, "EUR").Value, new(2026, 11, 28)) };

        Assert.Equal(new PlanBalance(1, Ingest.Refused, Ingest.BalanceFuture), Ingest.Plan(Account, "csv", source, new([], []), Today).Balance);
        Assert.Equal(new PlanBalance(1, Ingest.New, null), Ingest.Plan(Account, "csv", source, new([], []), new(2026, 11, 30)).Balance);
    }

    [Fact]
    public void An_mt940_year_more_than_one_year_ahead_is_refused_not_read_as_20YY()
    {
        static SourceRows Read(string day) => Mt940Reader.Read($":20:S\n:25:DE89370400440532013000\n:60F:C{day}EUR1,00\n:61:{day}{day[2..]}D1,00NMSCNONREF\n:62F:C{day}EUR0,00\n-\n", Today, Tokens).Value.Single();

        var near = Read("271001");      // within a year of 2026-11-28
        var far = Read("291001");
        Assert.Equal(new DateOnly(2027, 10, 1), near.Candidates.Single().BookingDay);
        Assert.Empty(far.Candidates);
        Assert.Equal("date_unreadable", far.Refused.Single().Reason);
        Assert.Null(far.Opening);
    }

    // --- 5. digits and magnitude

    [Fact]
    public void More_than_28_significant_digits_are_refused_not_rounded_away()
    {
        Assert.Throws<FormatException>(() => ImportNumber.Parse("1.000000000000000000000000000001", ImportNumber.ThreeDigitTail.Decimal));
        Assert.Throws<FormatException>(() => ImportNumber.Parse("12345678901234567890123456789", ImportNumber.ThreeDigitTail.Decimal));
        Assert.Equal(1234567890123456789012345678m, ImportNumber.Parse("1234567890123456789012345678", ImportNumber.ThreeDigitTail.Decimal));
        Assert.Equal(0.0000000000000000000000000001m, ImportNumber.Parse("0.0000000000000000000000000001", ImportNumber.ThreeDigitTail.Decimal));
    }

    [Fact]
    public void An_amount_of_a_quadrillion_or_more_is_no_money()
    {
        Assert.Equal("money.too_large", Money.Of(1_000_000_000_000_000m, "EUR").Error?.Code);
        Assert.Equal("money.too_large", Money.Of(-1_000_000_000_000_000m, "EUR").Error?.Code);
        Assert.True(Money.Of(999_999_999_999_999.99m, "EUR").Ok);
        var table = CsvReader.Table(Utf8("Datum;Betrag\n01.10.2026;1.000.000.000.000.000,00\n")).Value;
        var source = CsvReader.Rows(table, CsvReader.Propose(table.Headers), "EUR");
        Assert.Equal("amount_too_large", Assert.Single(source.Refused).Reason);
    }

    // --- 3. memory of one upload

    [Fact]
    public void Shared_strings_and_cells_past_the_header_are_read_and_dropped_as_the_sheet_says()
    {
        // every string is shared, so that a string that is skipped over would shift all that follow it; column Z is beyond the header row's last column
        string[] values = [.. Enumerable.Range(0, Headers.Length).Select(_ => "")];
        values[0] = "02.10.2026"; values[1] = "-1.50"; values[2] = "EUR"; values[3] = "fg-1"; values[4] = "DE89370400440532013000"; values[5] = "Girokonto"; values[6] = "Bäckerei Beispiel"; values[7] = "Brötchen";
        var strings = Headers.Concat(values).Append("beyond").ToArray();
        var shared = $"<sst xmlns=\"{Main}\">" + string.Concat(strings.Select(s => $"<si><t>{s}</t></si>")) + "</sst>";
        var header = "<row r=\"1\">" + string.Concat(Headers.Select((_, i) => $"<c r=\"{(char)('A' + i)}1\" t=\"s\"><v>{i}</v></c>")) + "</row>";
        var row = "<row r=\"2\">" + string.Concat(values.Select((_, i) => $"<c r=\"{(char)('A' + i)}2\" t=\"s\"><v>{Headers.Length + i}</v></c>")) + $"<c r=\"Z2\" t=\"s\"><v>{strings.Length - 1}</v></c></row>";
        var sheet = $"<worksheet xmlns=\"{Main}\"><sheetData>{header}{row}</sheetData></worksheet>";

        var source = FinanzguruReader.Read(Workbook(sheet, shared), Today, Tokens).Value.Single();

        var c = Assert.Single(source.Candidates);
        Assert.Equal(("fg-1", "Bäckerei Beispiel", "Brötchen", -1.5m), (c.SourceId, c.Counterparty, c.Purpose, c.Money.Amount));
        Assert.DoesNotContain("beyond", Encoding.UTF8.GetString(c.Raw));
    }

    [Fact]
    public void A_row_with_more_cells_than_an_export_has_is_refused()
    {
        string Cells(int n) => string.Concat(Enumerable.Range(1, n).Select(i => $"<c r=\"A{i}\"><v>1</v></c>"));
        var wide = Workbook($"<worksheet xmlns=\"{Main}\"><sheetData>{HeaderRow()}<row r=\"2\">{Cells(201)}</row></sheetData></worksheet>");
        var fine = Workbook($"<worksheet xmlns=\"{Main}\"><sheetData>{HeaderRow()}<row r=\"2\">{Cells(200)}</row></sheetData></worksheet>");

        Assert.Equal("import.zip_refused", FinanzguruReader.Read(wide, Today, Tokens).Error?.Code);
        Assert.NotEqual("import.zip_refused", FinanzguruReader.Read(fine, Today, Tokens).Error?.Code);
    }

    [Fact]
    public void More_shared_strings_or_more_text_in_them_than_an_export_has_are_refused()
    {
        string Shared(IEnumerable<string> texts) => $"<sst xmlns=\"{Main}\">" + string.Concat(texts.Select(t => $"<si><t>{t}</t></si>")) + "</sst>";
        // distinct strings, since a repeating file would be stopped by the ratio of its packing first
        var many = Shared(Enumerable.Range(0, 600_001).Select(i => i.ToString("D8", CultureInfo.InvariantCulture)));
        var long1 = Shared(Enumerable.Range(0, 800).Select(i => new string((char)('a' + i % 26), 30_000)));
        var cell = Shared([new string('a', 40_000)]);

        Assert.All(new[] { many, long1, cell }, shared => Assert.Equal("import.zip_refused", FinanzguruReader.Read(Workbook(Sheet(), shared), Today, Tokens).Error?.Code));
    }

    [Fact]
    public void A_csv_of_more_rows_than_the_limit_is_refused_while_it_is_split()
    {
        string File(int rows) => "Datum;Betrag\n" + string.Concat(Enumerable.Repeat("01.10.2026;-1,00\n\n", rows));    // blank lines do not count

        Assert.Equal(ImportFile.MaxRows, CsvReader.Table(Utf8(File(ImportFile.MaxRows))).Value.Records.Count);
        Assert.Equal("import.too_many_rows", CsvReader.Table(Utf8(File(ImportFile.MaxRows + 1))).Error?.Code);
    }

    // --- 6. the ZIP before it is opened

    private static byte[] Valid() => FinanzguruWorkbook.Create(FinanzguruWorkbook.Sample);

    /// <summary>The offset of the end record, whose fields a lying file changes.</summary>
    private static int EndRecord(byte[] zip) => zip.AsSpan().LastIndexOf(new byte[] { 0x50, 0x4b, 0x05, 0x06 });

    [Fact]
    public void A_zip_whose_end_record_lies_is_refused_before_its_directory_is_read()
    {
        // the count says 65 entries: refused by the count, not by reading them
        var count = Valid();
        BinaryPrimitives.WriteUInt16LittleEndian(count.AsSpan(EndRecord(count) + 10), 65);
        Assert.Equal("import.zip_refused", FinanzguruReader.Read(count, Today, Tokens).Error?.Code);

        // the size of the directory says a gigabyte: refused by the size
        var size = Valid();
        BinaryPrimitives.WriteUInt32LittleEndian(size.AsSpan(EndRecord(size) + 12), 1_000_000_000);
        Assert.Equal("import.zip_refused", FinanzguruReader.Read(size, Today, Tokens).Error?.Code);

        // the directory does not end where the end record starts: it is not where it says
        var moved = Valid();
        BinaryPrimitives.WriteUInt32LittleEndian(moved.AsSpan(EndRecord(moved) + 12), (uint)(BinaryPrimitives.ReadUInt32LittleEndian(moved.AsSpan(EndRecord(moved) + 12)) - 1));
        Assert.Equal("import.xlsx_invalid", FinanzguruReader.Read(moved, Today, Tokens).Error?.Code);

        // fewer entries than there are: .NET notices, and the file is not a workbook
        var fewer = FinanzguruWorkbook.Zip(("xl/a.xml", Utf8("<a/>")), ("xl/b.xml", Utf8("<b/>")), ("xl/worksheets/sheet1.xml", Utf8(Sheet())));
        BinaryPrimitives.WriteUInt16LittleEndian(fewer.AsSpan(EndRecord(fewer) + 10), 1);
        BinaryPrimitives.WriteUInt16LittleEndian(fewer.AsSpan(EndRecord(fewer) + 8), 1);
        Assert.Equal("import.xlsx_invalid", FinanzguruReader.Read(fewer, Today, Tokens).Error?.Code);
    }

    [Fact]
    public void A_part_that_unpacks_to_more_than_it_declares_is_refused()
    {
        // a sheet of rows that is longer than the size its directory entry and its local header declare
        var sheet = Utf8(Sheet(Enumerable.Range(2, 400).Select(i => Inline($"A{i}", "Bäckerei Beispiel") is var c ? $"<row r=\"{i}\">{c}</row>" : "").ToArray()));
        var zip = FinanzguruWorkbook.Zip(("xl/worksheets/sheet1.xml", sheet));
        var directory = zip.AsSpan().LastIndexOf(new byte[] { 0x50, 0x4b, 0x01, 0x02 });
        var local = zip.AsSpan().IndexOf(new byte[] { 0x50, 0x4b, 0x03, 0x04 });
        BinaryPrimitives.WriteUInt32LittleEndian(zip.AsSpan(directory + 24), (uint)sheet.Length / 4);
        BinaryPrimitives.WriteUInt32LittleEndian(zip.AsSpan(local + 22), (uint)sheet.Length / 4);

        var code = FinanzguruReader.Read(zip, Today, Tokens).Error?.Code;

        Assert.Contains(code, new[] { "import.xlsx_invalid", "import.xml_refused", "import.zip_refused" });
    }

    // --- 7. the token of an account

    [Fact]
    public void The_token_of_an_account_is_an_HMAC_with_a_key_that_HKDF_derives_from_the_server_key()
    {
        var serverKey = Enumerable.Repeat((byte)7, 32).ToArray();
        var key = HKDF.DeriveKey(HashAlgorithmName.SHA256, serverKey, 32, info: Encoding.ASCII.GetBytes("finance/iban"));
        var expected = Convert.ToHexStringLower(HMACSHA256.HashData(key, Encoding.UTF8.GetBytes("DE89370400440532013000")))[..32];

        Assert.Equal(expected, Tokens.Of("de89 3704 0044 0532 0130 00"));
        Assert.NotEqual(Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes("DE89370400440532013000")))[..32], Tokens.Of("DE89370400440532013000"));
        Assert.NotEqual(Tokens.Of("DE89370400440532013000"), new IbanToken(Convert.ToBase64String(new byte[32])).Of("DE89370400440532013000"));
    }

    // --- 11. text of a file

    [Fact]
    public void Imported_text_is_cut_to_the_limits_of_the_api_and_loses_its_control_characters()
    {
        var table = CsvReader.Table(Utf8($"Datum;Betrag;Name;Zweck\n01.10.2026;-1,00;\"{new string('n', 300)}\";\"{new string('p', 450)}\u0007\u0000 und\nZeile\ttab {new string('q', 100)}\"\n")).Value;
        var row = CsvReader.Rows(table, CsvReader.Propose(table.Headers), "EUR").Candidates.Single();

        Assert.Equal(new string('n', 200), row.Counterparty);
        Assert.Equal(500, row.Purpose.Length);
        Assert.StartsWith(new string('p', 450) + " und Zeile tab ", row.Purpose);
        Assert.DoesNotContain(row.Purpose, c => char.IsControl(c));

        var note = new string('x', 3000);
        var split = FinanzguruReader.Read(FinanzguruWorkbook.Create(
            FinanzguruWorkbook.Row("10.09.2026", -3m, "Versand", "B", "Lifestyle", "Shopping", "fg-1", splitType: "Original"),
            FinanzguruWorkbook.Row("10.09.2026", -1m, "Versand", note, "", "", "fg-1-1", "fg-1", "Teilbuchung"),
            FinanzguruWorkbook.Row("10.09.2026", -2m, "Versand", "B", "", "", "fg-1-2", "fg-1", "Restbetrag")), Today, Tokens).Value.Single();
        Assert.Equal([2000, 1], split.Candidates.Single().Lines!.Select(l => l.Note.Length));
        Assert.Equal(new string('Z', 200).Length, Imports.ImportFile.Clean(new string('Z', 300), 200).Length);
        // never in the middle of a surrogate pair
        Assert.Equal(new string('a', 4), ImportFile.Clean("aaaa😀", 5));
    }

    // --- the kept lists

    [Fact]
    public void The_kept_lists_are_forgotten_after_a_minute_and_never_read_for_another_plan()
    {
        var time = new ManualTime(new DateTimeOffset(2026, 11, 28, 12, 0, 0, TimeSpan.Zero));
        var lists = new DryRunLists(time);
        var user = Guid.NewGuid();
        var upload = Guid.NewGuid();
        var run = new PlannedRun(Guid.NewGuid(), Account, Ingest.Plan(Account, "csv", Source(Row("2026-10-01", -1m)), new([], []), Today), Source(Row("2026-10-01", -1m)), "ab");
        var view = lists.Keep(user, upload, DryRunView.Of([run]));

        Assert.Same(view, lists.Find(user, upload, view.Digest));
        Assert.Null(lists.Find(user, upload, "another digest"));
        Assert.Null(lists.Find(Guid.NewGuid(), upload, view.Digest));
        time.Advance(TimeSpan.FromSeconds(61));
        Assert.Null(lists.Find(user, upload, view.Digest));
    }

    [Fact]
    public void An_upload_that_is_forgotten_is_gone_and_the_others_stay()
    {
        var lists = new DryRunLists(new ManualTime(new DateTimeOffset(2026, 11, 28, 12, 0, 0, TimeSpan.Zero)));
        var (user, first, second) = (Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());
        var run = new PlannedRun(Guid.NewGuid(), Account, Ingest.Plan(Account, "csv", Source(Row("2026-10-01", -1m)), new([], []), Today), Source(Row("2026-10-01", -1m)), "ab");
        var (a, b) = (lists.Keep(user, first, DryRunView.Of([run])), lists.Keep(user, second, DryRunView.Of([run])));

        lists.Forget(user, first);
        lists.Forget(Guid.NewGuid(), second);          // another person's call lets go of nothing of his

        Assert.Null(lists.Find(user, first, a.Digest));
        Assert.Same(b, lists.Find(user, second, b.Digest));
    }

    [Fact]
    public void The_kept_lists_are_counted_per_person_so_a_busy_one_pushes_out_nobody_else()
    {
        var lists = new DryRunLists(new ManualTime(new DateTimeOffset(2026, 11, 28, 12, 0, 0, TimeSpan.Zero)));
        var (busy, quiet, quietUpload) = (Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());
        var run = new PlannedRun(Guid.NewGuid(), Account, Ingest.Plan(Account, "csv", Source(Row("2026-10-01", -1m)), new([], []), Today), Source(Row("2026-10-01", -1m)), "ab");
        var mine = lists.Keep(quiet, quietUpload, DryRunView.Of([run]));
        var first = Guid.NewGuid();
        var firstView = lists.Keep(busy, first, DryRunView.Of([run]));
        for (var i = 0; i < 3; i++) lists.Keep(busy, Guid.NewGuid(), DryRunView.Of([run]));

        Assert.Same(mine, lists.Find(quiet, quietUpload, mine.Digest));
        Assert.Null(lists.Find(busy, first, firstView.Digest));
    }

    // --- 13. nothing of the machine in the repository

    [Fact]
    public void No_file_of_the_repository_names_a_folder_of_a_machine()
    {
        // written so that this file does not find itself
        string[] forbidden = ["/ho" + "me/", "/tmp/" + "claude-"];
        var skip = new[] { "base", ".git", "bin", "obj", "TestResults", "node_modules" }.Select(d => Path.DirectorySeparatorChar + d + Path.DirectorySeparatorChar).ToArray();
        var found = Directory.EnumerateFiles(Repository.Root, "*", SearchOption.AllDirectories)
            .Select(f => f[Repository.Root.Length..] + Path.DirectorySeparatorChar)
            .Where(f => !skip.Any(s => (Path.DirectorySeparatorChar + f).Contains(s)))
            .Select(f => f.TrimEnd(Path.DirectorySeparatorChar))
            .Where(f => new[] { ".png", ".ico", ".woff2", ".dll", ".xlsx", ".zip" }.All(e => !f.EndsWith(e, StringComparison.Ordinal)))
            .Where(f => forbidden.Any(p => File.ReadAllText(Path.Combine(Repository.Root, f.TrimStart(Path.DirectorySeparatorChar))).Contains(p, StringComparison.Ordinal)))
            .ToArray();

        Assert.True(found.Length == 0, $"files that name a folder of a machine (SEC-06): {string.Join(", ", found)}");
    }
}
