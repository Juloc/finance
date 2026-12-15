using System.IO.Compression;
using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using Base.Data;
using Finance.Depot;
using Finance.Tests.Fixtures;

namespace Finance.Tests;

/// <summary>
/// The depot file (docs/DECISIONS.md, "Depot aus Datei"): the pure reader of a broker's CSV or workbook, the reader of a broker's document text, the plan against the ledger (new and already there, never doubled), and the whole way on a real
/// PostgreSQL from a file to a performance figure. Every security, ISIN and amount is invented (SEC-06).
/// </summary>
public partial class DepotImportTests(FinanceApp app) : IClassFixture<FinanceApp>
{
    private static readonly CancellationToken None = CancellationToken.None;
    private const string Etf = "XS0000000017", Stock = "XS0000000025";
    private static DateOnly D(string s) => DateOnly.Parse(s);
    private static FileTrades Read(string csv) => DepotFileReader.Read(Encoding.UTF8.GetBytes(csv), "EUR").Value;

    // ---- the reader

    [Fact]
    public void A_german_csv_is_read_by_its_headers_with_the_separators_the_field_asks_for()
    {
        var file = Read("Datum;Art;ISIN;Name;Stück;Kurs;Betrag;Gebühren;Steuern;Währung\n" +
                        "02.03.2026;Kauf;XS0000000017;Beispiel-ETF;1.234;12,50;15.425,00;4,90;0;EUR\n" +
                        "15.06.2026;Dividende;XS0000000017;Beispiel-ETF;;;18,40;0;4,60;EUR\n" +
                        "20.06.2026;Verkauf;XS0000000017;Beispiel-ETF;100;13,10;1.310,00;1,00;0;EUR\n");
        var buy = file.Trades[0];
        // "1.234" is 1.234 pieces and "12,50" the price; the sum "15.425,00" is the amount, a buy's amount includes its fees: the gross is the pieces times the price
        Assert.Equal(("buy", D("2026-03-02"), 1.234m, 12.50m, 15.425m, 4.90m), (buy.Type, buy.Day, buy.Quantity, buy.Price, buy.Amount, buy.Fees));
        // a dividend's amount is what came in: the tax withheld is added back, the value is the gross
        Assert.Equal((23.00m, 4.60m), (file.Trades[1].Amount, file.Trades[1].Taxes));
        Assert.Equal(("sell", 100m, 1310.00m), (file.Trades[2].Type, file.Trades[2].Quantity, file.Trades[2].Amount));
        Assert.Empty(file.Refused);
    }

    [Fact]
    public void A_trade_republic_export_names_the_isin_symbol_and_signs_its_amounts_and_the_type_decides_the_direction()
    {
        var file = Read("datetime,date,account_type,category,type,asset_class,name,symbol,shares,price,amount,fee,tax,currency,transaction_id\n" +
                        "2026-03-02T09:30:00.000Z,2026-03-02,DEFAULT,TRADING,BUY,FUND,Beispiel-ETF,XS0000000017,10.5,100.00,-1050.00,-1.00,0,EUR,t1\n" +
                        "2026-03-09T09:30:00.000Z,2026-03-09,DEFAULT,CASH,CUSTOMER_INBOUND,,,,,,500.00,,,EUR,t2\n" +
                        "2026-03-10T09:30:00.000Z,2026-03-10,DEFAULT,CASH,CARD_TRANSACTION,,,,,,-12.00,,,EUR,t3\n" +
                        "2026-03-11T09:30:00.000Z,2026-03-11,DEFAULT,CASH,INTEREST_PAYMENT,,,,,,1.25,,,EUR,t4\n" +
                        "2026-03-12T09:30:00.000Z,2026-03-12,DEFAULT,CASH,SOMETHING_NEW,,,,,,1.00,,,EUR,t5\n");
        Assert.Equal(["buy", "deposit", "interest"], file.Trades.Select(t => t.Type));
        Assert.Equal((XsId(0), 10.5m, 100.00m, 1050.00m, 1.00m), (file.Trades[0].Isin, file.Trades[0].Quantity, file.Trades[0].Price, file.Trades[0].Amount, file.Trades[0].Fees));
        Assert.Equal(500.00m, file.Trades[1].Amount);
        Assert.Equal([DepotFileReader.Reason.NotATrade, DepotFileReader.Reason.TypeUnknown], file.Refused.Select(r => r.Reason));
    }

    private static string XsId(int _) => Etf;

    [Fact]
    public void A_row_that_cannot_be_read_is_refused_with_its_reason_and_never_guessed()
    {
        var file = Read("Datum;Art;ISIN;Stück;Kurs;Betrag\n" +
                        "gestern;Kauf;XS0000000017;1;10;10\n" +
                        "02.03.2026;Kauf;XS0000000017;zehn;10;10\n" +
                        "02.03.2026;Kauf;XS0000000017;1;;\n" +
                        "02.03.2026;Kauf;XS0000000017;1;10;10;extra\n");
        Assert.Empty(file.Trades);
        Assert.Equal([DepotFileReader.Reason.DayUnreadable, DepotFileReader.Reason.NumberUnreadable, DepotFileReader.Reason.AmountMissing, DepotFileReader.Reason.ColumnsShort], file.Refused.Select(r => r.Reason));
        Assert.Equal(DepotFileReader.Pdf, DepotFileReader.Detect("%PDF-1.7"u8.ToArray()));
        Assert.Equal("depot_import.pdf_unavailable", DepotFileReader.Read("%PDF-1.7 x"u8.ToArray(), "EUR").Error!.Code);
        Assert.Equal("depot_import.columns_missing", DepotFileReader.Read("Name;Betrag\nx;1"u8.ToArray(), "EUR").Error!.Code);
    }

    private static byte[] Workbook(string[] header, params string?[][] rows)
    {
        XNamespace ns = "http://schemas.openxmlformats.org/spreadsheetml/2006/main";
        string Col(int i) => ((char)('A' + i)).ToString();
        XElement Row(int n, string?[] cells) => new(ns + "row", new XAttribute("r", n), cells.Select((v, i) => v is null ? null :
            decimal.TryParse(v, System.Globalization.CultureInfo.InvariantCulture, out _) && i >= 4
                ? new XElement(ns + "c", new XAttribute("r", Col(i) + n), new XElement(ns + "v", v))
                : new XElement(ns + "c", new XAttribute("r", Col(i) + n), new XAttribute("t", "inlineStr"), new XElement(ns + "is", new XElement(ns + "t", v)))));
        var sheet = new XDocument(new XElement(ns + "worksheet", new XElement(ns + "sheetData", new[] { Row(1, header) }.Concat(rows.Select((r, i) => Row(i + 2, r))))));
        return FinanzguruWorkbook.Zip(("xl/worksheets/sheet1.xml", Encoding.UTF8.GetBytes(sheet.ToString())));
    }

    [Fact]
    public void A_workbook_is_read_the_same_way_and_a_number_cell_keeps_its_decimal_point()
    {
        var bytes = Workbook(["Datum", "Art", "ISIN", "Name", "Stück", "Kurs", "Betrag"], ["2026-03-02", "Kauf", Etf, "Beispiel-ETF", "1.234", "12.5", "15.425"]);
        var t = DepotFileReader.Read(bytes, "EUR").Value.Trades.Single();
        // in a number cell "1.234" is what OOXML stores: 1.234, never 1234
        Assert.Equal((1.234m, 12.5m, 15.425m), (t.Quantity, t.Price, t.Amount));
        Assert.Equal(DepotFileReader.Xlsx, DepotFileReader.Read(bytes, "EUR").Value.Format);
    }

    // ---- a broker's document text

    [Fact]
    public void The_text_of_a_confirmation_gives_the_trade_with_its_fees_and_the_gross_and_a_dividend_the_gross_with_the_tax()
    {
        const string buy = """
            Trade Republic Bank GmbH
            Wertpapierabrechnung Kauf
            Ausführungstag: 02.03.2026
            Wertpapierbezeichnung Beispiel-ETF XS0000000017 WKN: A1B2C3
            Stückzahl 10,5
            Ausführungskurs 100,000 EUR
            Kurswert 1.050,00 EUR
            Provision 1,00 EUR
            Ausmachender Betrag 1.051,00 EUR
            """;
        var read = BrokerText.Parse(buy);
        var t = read.Trade!;
        Assert.Equal(("trade-republic", "buy", D("2026-03-02"), Etf, "A1B2C3"), (read.Broker, t.Type, t.Day, t.Isin, t.Wkn));
        Assert.Equal((10.5m, 100.000m, 1050.00m, 1.00m, "EUR"), (t.Quantity, t.Price, t.Amount, t.Fees, t.Currency));
        Assert.Empty(read.Warnings);

        // without a Kurswert the gross is the final amount with the fees taken out
        var derived = BrokerText.Parse("Scalable Capital\nWertpapierabrechnung Verkauf\nHandelstag 05.04.2026\nXS0000000025\nStück 2\nKurs 50,00 EUR\nAusmachender Betrag 98,50 EUR\nProvision 1,50 EUR\n");
        Assert.Equal(("scalable-capital", "sell", 100.00m, 1.50m), (derived.Broker, derived.Trade!.Type, derived.Trade.Amount ?? 0m, derived.Trade.Fees));

        var dividend = BrokerText.Parse("comdirect\nDividendengutschrift\nZahltag 15.06.2026\nWertpapier Beispiel-Aktie XS0000000025\nBruttobetrag 20,00 EUR\nQuellensteuer 3,00 EUR\nGutschrift 17,00 EUR\n");
        Assert.Equal(("comdirect", "dividend", Stock, 20.00m, 3.00m), (dividend.Broker, dividend.Trade!.Type, dividend.Trade.Isin, dividend.Trade.Amount, dividend.Trade.Taxes));
        // the first date of the document stands in when no label names it, and says so
        Assert.Contains("day_inferred", dividend.Warnings);
        Assert.Null(BrokerText.Parse("nothing about a trade").Trade);
        Assert.Null(BrokerText.Parse("").Trade);
    }

    // ---- the plan against the ledger

    private static readonly Guid Account = Guid.NewGuid(), Known = Guid.NewGuid();
    private static readonly Security KnownSecurity = new(Known, Etf, null, "Beispiel-ETF", null, null, null);
    private static readonly DateOnly Today = D("2026-12-15");

    private static Trade Ledger(string type, string day, decimal q, decimal? amount, string source = "manual") =>
        new(Guid.NewGuid(), Account, Known, type, D(day), q, null, amount, 0m, 0m, "EUR", null, source, null, "", DateTimeOffset.UnixEpoch);

    [Fact]
    public void A_trade_the_ledger_has_is_known_each_one_explains_one_row_and_a_booking_may_stand_a_few_days_off()
    {
        var file = Read("Datum;Art;ISIN;Stück;Betrag\n02.03.2026;Kauf;XS0000000017;10;1000\n02.03.2026;Kauf;XS0000000017;10;1000\n02.03.2026;Kauf;XS0000000017;10;1000\n05.03.2026;Kauf;XS0000000017;3;300\n");
        var ledger = new[] { Ledger("buy", "2026-03-02", 10m, 1000m), Ledger("buy", "2026-03-02", 10m, 1000m), Ledger("buy", "2026-03-01", 3m, 303m, "booking") };
        var plan = DepotImport.Plan(file, ledger, [KnownSecurity], [], Today);
        // two equal rows are explained by two equal trades, the third is new; the booking's total (with fees) and day (the weekend before) do not matter, its pieces do
        Assert.Equal([false, false, true, false], plan.Rows.Select(r => r.IsNew));
        Assert.Equal("booking", plan.Rows[3].KnownFrom);
        Assert.Equal((1, 3), (plan.New, plan.Known));
        // the same file against its own result is nothing new
        var again = DepotImport.Plan(file, [.. ledger, Ledger("buy", "2026-03-02", 10m, 1000m)], [KnownSecurity], [], Today);
        Assert.Equal(0, again.New);
    }

    [Fact]
    public void A_trade_on_or_before_the_banks_snapshot_never_doubles_the_holding_and_a_sale_beyond_the_pieces_is_said_before_the_write()
    {
        var snapshot = new Snapshot(Guid.NewGuid(), Account, D("2026-06-30"), [new SnapPosition(Known, 10m, null, null, null, null, null, null, null)]);
        var file = Read("Datum;Art;ISIN;Stück;Betrag\n02.03.2026;Kauf;XS0000000017;10;1000\n");
        var plan = DepotImport.Plan(file, [], [KnownSecurity], [snapshot], Today);
        Assert.Equal(1, plan.New);
        Assert.Null(plan.OversellName);
        var written = plan.Rows.Select(r => Ledger("buy", r.Trade.Day.ToString("yyyy-MM-dd"), r.Trade.Quantity!.Value, r.Trade.Amount)).ToArray();
        Assert.Equal(10m, DepotPositions.QuantityAt(Known, D("2026-12-15"), written, [snapshot]));       // the bank's 10, not 20
        Assert.Equal(0m, DepotPositions.At(Known, D("2026-12-15"), written, [snapshot]).Unexplained);

        var oversell = DepotImport.Plan(Read("Datum;Art;ISIN;Stück;Betrag\n02.03.2026;Verkauf;XS0000000017;4;400\n"), [], [KnownSecurity], [], Today);
        Assert.Equal(("Beispiel-ETF", D("2026-03-02")), (oversell.OversellName, oversell.OversellDay));
        // a row the ledger would refuse is refused with the field's reason, one with no security the person has is asked for
        var refused = DepotImport.Plan(Read("Datum;Art;Name;Stück;Betrag\n02.03.2026;Kauf;Unbekannt;1;10\n"), [], [KnownSecurity], [], Today);
        Assert.Equal([DepotFileReader.Reason.SecurityMissing], refused.Refused.Select(r => r.Reason));
        var byName = DepotImport.Plan(Read("Datum;Art;Name;Stück;Betrag\n02.03.2026;Kauf;beispiel etf;1;10\n"), [], [KnownSecurity], [], Today);
        Assert.Equal(Etf, byName.Rows.Single().Trade.Isin);
    }

    // ---- the whole way

    private static string Ago(int days) => DateOnly.FromDateTime(DateTime.Now).AddDays(-days).ToString("dd.MM.yyyy");
    private static string AgoIso(int days) => DateOnly.FromDateTime(DateTime.Now).AddDays(-days).ToString("yyyy-MM-dd");
    private static string Today_ => DateOnly.FromDateTime(DateTime.Now).ToString("yyyy-MM-dd");

    private static async Task<(HttpStatusCode Status, string Html, string? Location)> FileAsync(Person p, string url, byte[] bytes)
    {
        var request = Person.Request(HttpMethod.Post, url, null, p.Cookie);
        request.Content = new MultipartFormDataContent { { new ByteArrayContent(bytes), "file", "depot.csv" } };
        var r = await p.SendRawAsync(request);
        return (r.StatusCode, await r.Content.ReadAsStringAsync(None), r.Headers.Location?.OriginalString);
    }

    private static async Task<(HttpStatusCode Status, string Html, string? Location)> PostAsync(Person p, string url)
    {
        var request = Person.Request(HttpMethod.Post, url, null, p.Cookie);
        request.Content = new FormUrlEncodedContent([new KeyValuePair<string, string>("_", "1")]);
        var r = await p.SendRawAsync(request);
        return (r.StatusCode, await r.Content.ReadAsStringAsync(None), r.Headers.Location?.OriginalString);
    }

    [Fact]
    public async Task A_file_is_previewed_written_once_and_the_depot_has_a_performance_from_it()
    {
        FinanceApp.SkipIfMissing();
        await app.Db.ExecAsync("delete from fx_rates", None);
        var p = await app.NewPersonAsync("i" + Guid.NewGuid().ToString("N")[..8]);
        var depot = (await p.OkAsync(p.Post("/api/accounts", new { name = "Depot Datei", kind = "depot", currency = "EUR" }))).GetProperty("id").GetGuid();
        var csv = $"Datum;Art;ISIN;Name;Stück;Kurs;Betrag;Gebühren\n{Ago(60)};Kauf;{Etf};Beispiel-ETF;10;100,00;1000,00;1,00\n{Ago(20)};Kauf;{Etf};Beispiel-ETF;5;110,00;550,00;0\n";
        var address = $"/wealth/depots/{depot}/import";

        var start = await p.RawGetAsync(address, withCookie: true);
        Assert.Equal(HttpStatusCode.OK, start.StatusCode);
        var posted = await FileAsync(p, address, Encoding.UTF8.GetBytes(csv));
        Assert.Equal(HttpStatusCode.SeeOther, posted.Status);
        Assert.Matches($@"^{address}\?p=[0-9a-f-]{{36}}$", posted.Location!);
        var preview = await (await p.RawGetAsync(posted.Location!, withCookie: true)).Content.ReadAsStringAsync(None);
        Assert.Contains("2 neu, 0 schon da", preview);
        Assert.DoesNotContain("autofocus", preview);
        Assert.Equal(0, await app.Db.ScalarAsync<long>("select count(*) from depot_trades where user_id = $1", None, p.Id));      // nothing is written before the yes

        var applied = await PostAsync(p, posted.Location!);
        Assert.Equal(HttpStatusCode.SeeOther, applied.Status);
        Assert.Equal(2, await app.Db.ScalarAsync<long>("select count(*) from depot_trades where user_id = $1 and source = 'file'", None, p.Id));
        // the file, its preview and its write are each one line of counts, nothing of the file in them
        var logged = app.Logs.Lines.Where(l => l.Contains("Depot import: ")).ToArray();
        Assert.Contains(logged, l => l.Contains("read a csv file: 2 trades read, 0 rows skipped (none)"));
        Assert.Contains(logged, l => l.Contains("preview: 2 new, 0 already there, 0 not taken (none)"));
        Assert.Contains(logged, l => l.Contains("applied: 2 written, 0 already there"));
        Assert.DoesNotContain(logged, l => l.Contains(Etf) || l.Contains("Beispiel") || l.Contains("1000") || l.Contains("Depot Datei"));
        // the same file again: everything is there already, and the yes writes nothing
        var again = await FileAsync(p, address, Encoding.UTF8.GetBytes(csv));
        Assert.Contains("0 neu, 2 schon da", await (await p.RawGetAsync(again.Location!, withCookie: true)).Content.ReadAsStringAsync(None));
        await PostAsync(p, again.Location!);
        Assert.Equal(2, await app.Db.ScalarAsync<long>("select count(*) from depot_trades where user_id = $1", None, p.Id));

        // the performance comes from the trades: prices on the day before the window and today make the time-weighted return of the first buy (100 to 120 with 5 more bought at 110 on the way)
        var security = (await p.OkAsync(p.Get("/api/securities"))).GetProperty("items")[0].GetProperty("id").GetGuid();
        await p.DoneAsync(p.Post($"/api/securities/{security}/prices", new { day = AgoIso(41), price = 100m, currency = "EUR" }));
        await p.DoneAsync(p.Post($"/api/securities/{security}/prices", new { day = AgoIso(30), price = 100m, currency = "EUR" }));
        await p.DoneAsync(p.Post($"/api/securities/{security}/prices", new { day = AgoIso(20), price = 110m, currency = "EUR" }));
        await p.DoneAsync(p.Post($"/api/securities/{security}/prices", new { day = Today_, price = 121m, currency = "EUR" }));
        var performance = await p.OkAsync(p.Get($"/api/depots/{depot}/performance?from={AgoIso(40)}&to={Today_}"));
        Assert.True(performance.TryGetProperty("twr", out var twr), performance.ToString());
        // 10 pieces held at 100 (1000), 5 more bought on the day the price is 110 (the value 1550 of the start of the day becomes 1650), then 15 pieces at 121 (1815): 1650/1550 * 1815/1650 - 1
        Assert.StartsWith("0.17096774", twr.GetString());
        Assert.True(performance.TryGetProperty("mwr", out var mwr) && mwr.GetString() is { Length: > 0 });
    }
}
