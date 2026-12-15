using System.Globalization;
using System.Net;
using System.Text;
using Base.Data;
using Base.Ocr;
using Finance.Depot;
using Finance.Tests.Fixtures;

namespace Finance.Tests;

/// <summary>
/// A broker's PDF statement in the depot import: the lines of the PDF reader joined in reading order, read by <see cref="BrokerText"/>, and a .pdf upload on the import page (a tiny generated PDF with a text layer, read by the
/// real PdfPig path of Base.Ocr). Every name, ISIN and number is invented (SEC-06); no real statement was available.
/// </summary>
public class DepotPdfTests(FinanceApp app) : IClassFixture<FinanceApp>
{
    private static readonly CancellationToken None = CancellationToken.None;

    private static OcrLine L(string text, float x, float y, int page = 1) => new(text, x, y, x + 100f, y + 10f, 1f, page);

    // an ING buy statement as a PDF reader gives it: labels and values are separate lines, handed over out of order, with a second page
    private static readonly OcrLine[] IngBuy =
    [
        L("1.050,00 EUR", 300, 300), L("Kurswert", 50, 300),
        L("Wertpapierabrechnung Kauf", 50, 100),
        L("ING Beispielbank", 50, 40),
        L("Ausführungstag", 50, 140), L("02.03.2026", 300, 140),
        L("Beispiel-ETF XS0000000017 WKN: A1B2C3", 50, 180),
        L("Stück", 50, 220), L("10,5", 300, 221),
        L("Kurs", 50, 260), L("100,000 EUR", 300, 259),
        L("Provision", 50, 340), L("1,00 EUR", 300, 340),
        L("Ausmachender Betrag", 50, 380), L("1.051,00 EUR", 300, 380),
        L("Seite 2: Hinweise", 50, 40, page: 2),
    ];

    [Fact]
    public void Lines_are_joined_by_page_then_row_then_x_and_pieces_on_one_row_stand_side_by_side()
    {
        var text = BrokerPdf.Join(IngBuy);
        var rows = text.Split('\n');
        Assert.Equal("ING Beispielbank", rows[0]);
        Assert.Equal("Wertpapierabrechnung Kauf", rows[1]);
        Assert.Equal("Ausführungstag  02.03.2026", rows[2]);
        Assert.Equal("Beispiel-ETF XS0000000017 WKN: A1B2C3", rows[3]);
        Assert.Equal("Stück  10,5", rows[4]);          // 220 and 221 are one row
        Assert.Equal("Kurs  100,000 EUR", rows[5]);    // the value stands 1 unit above the label, still the same row
        Assert.Equal("Kurswert  1.050,00 EUR", rows[6]);
        Assert.True(text.IndexOf("Seite 2", StringComparison.Ordinal) > text.IndexOf("Ausmachender", StringComparison.Ordinal));   // the next page comes after the first
        Assert.Equal("", BrokerPdf.Join([L("  ", 1, 1)]));
    }

    [Fact]
    public void An_ing_buy_statement_gives_the_trade_with_fees_and_gross()
    {
        var file = BrokerPdf.Read(IngBuy, "EUR");
        var t = file.Trades.Single();
        Assert.Equal(DepotFileReader.Pdf, file.Format);
        Assert.Equal(("buy", new DateOnly(2026, 3, 2), "XS0000000017", "A1B2C3", "ing"), (t.Type, t.Day, t.Isin, t.Wkn, t.Broker));
        Assert.Equal((10.5m, 100.000m, 1050.00m, 1.00m, "EUR"), (t.Quantity, t.Price, t.Amount, t.Fees, t.Currency));
        Assert.Empty(file.Refused);
    }

    [Fact]
    public void A_pdf_of_no_known_broker_or_without_text_or_trade_is_refused_with_a_reason()
    {
        Assert.Equal(BrokerPdf.Reason.BrokerUnknown, BrokerPdf.Read([L("Ein Brief der Beispielbank", 1, 1), L("Wertpapierabrechnung Kauf", 1, 20)], "EUR").Refused.Single().Reason);
        Assert.Equal(BrokerPdf.Reason.NoText, BrokerPdf.Read([], "EUR").Refused.Single().Reason);
        Assert.Equal(DepotFileReader.Reason.TypeUnknown, BrokerPdf.Read([L("ING Beispielbank, ein Gruss", 1, 1)], "EUR").Refused.Single().Reason);
    }

    /// <summary>A one-page PDF with a text layer (Helvetica, one line per row), built by hand: header, objects, cross-reference table.</summary>
    private static byte[] TextPdf(params string[] rows)
    {
        var content = new StringBuilder("BT /F1 12 Tf 14 TL 50 780 Td\n");
        foreach (var r in rows) content.Append('(').Append(r.Replace("\\", "\\\\").Replace("(", "\\(").Replace(")", "\\)")).Append(") Tj T*\n");
        content.Append("ET");
        var objects = new[]
        {
            "<< /Type /Catalog /Pages 2 0 R >>",
            "<< /Type /Pages /Kids [3 0 R] /Count 1 >>",
            "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 595 842] /Resources << /Font << /F1 5 0 R >> >> /Contents 4 0 R >>",
            $"<< /Length {content.Length} >>\nstream\n{content}\nendstream",
            "<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica /Encoding /WinAnsiEncoding >>",
        };
        var pdf = new StringBuilder("%PDF-1.4\n");
        var offsets = new List<int>();
        for (var i = 0; i < objects.Length; i++) { offsets.Add(pdf.Length); pdf.Append(CultureInfo.InvariantCulture, $"{i + 1} 0 obj\n{objects[i]}\nendobj\n"); }
        var xref = pdf.Length;
        pdf.Append(CultureInfo.InvariantCulture, $"xref\n0 {objects.Length + 1}\n0000000000 65535 f \n");
        foreach (var o in offsets) pdf.Append(o.ToString("D10", CultureInfo.InvariantCulture)).Append(" 00000 n \n");
        pdf.Append(CultureInfo.InvariantCulture, $"trailer\n<< /Size {objects.Length + 1} /Root 1 0 R >>\nstartxref\n{xref}\n%%EOF\n");
        return Encoding.Latin1.GetBytes(pdf.ToString());
    }

    private static async Task<(HttpStatusCode Status, string? Location)> Upload(Person p, string url, byte[] bytes, string name)
    {
        var request = Person.Request(HttpMethod.Post, url, null, p.Cookie);
        request.Content = new MultipartFormDataContent { { new ByteArrayContent(bytes), "file", name } };
        var r = await p.SendRawAsync(request);
        return (r.StatusCode, r.Headers.Location?.OriginalString);
    }

    [Fact]
    public async Task A_pdf_upload_is_accepted_and_previewed_and_a_pdf_of_no_known_broker_is_refused_naming_the_brokers()
    {
        FinanceApp.SkipIfMissing();
        var p = await app.NewPersonAsync("p" + Guid.NewGuid().ToString("N")[..8]);
        var depot = (await p.OkAsync(p.Post("/api/accounts", new { name = "Depot PDF", kind = "depot", currency = "EUR" }))).GetProperty("id").GetGuid();
        var address = $"/wealth/depots/{depot}/import";

        var form = await (await p.RawGetAsync(address, withCookie: true)).Content.ReadAsStringAsync(None);
        Assert.Contains(".pdf", form);
        Assert.DoesNotContain("noch nicht lesen", form);

        var statement = TextPdf("ING Beispielbank, Wertpapierabrechnung Kauf", "Ausfuehrungstag 02.03.2026", "Beispiel-ETF XS0000000017 WKN: A1B2C3", "Stueck 10,5", "Kurs 100,000 EUR", "Kurswert 1.050,00 EUR", "Provision 1,00 EUR", "Ausmachender Betrag 1.051,00 EUR");
        var posted = await Upload(p, address, statement, "abrechnung.pdf");
        Assert.Equal(HttpStatusCode.SeeOther, posted.Status);
        var preview = await (await p.RawGetAsync(posted.Location!, withCookie: true)).Content.ReadAsStringAsync(None);
        Assert.Contains("1 neu, 0 schon da", preview);
        Assert.Equal(0, await app.Db.ScalarAsync<long>("select count(*) from depot_trades where user_id = $1", None, p.Id));

        var letter = await Upload(p, address, TextPdf("Ein Brief der Beispielbank an ihre Kundschaft, ganz ohne Geschaefte, nur Text genug zum Lesen."), "brief.pdf");
        var refused = await (await p.RawGetAsync(letter.Location!, withCookie: true)).Content.ReadAsStringAsync(None);
        Assert.Contains("0 neu", refused);
        Assert.Contains("Trade Republic, Scalable Capital, ING, DKB, comdirect, flatex", refused);
    }
}
