using System.Globalization;
using System.Text;
using Base.Ocr;

namespace Finance.Tests;

/// <summary>
/// An invented credit card statement as text, and that text as the lines with positions the reader gets, or as a PDF with a text layer for a test of the whole way. In the text two spaces part the pieces of a row (a label and its
/// value, an amount and its sign), and a line with only "#" begins a new page.
/// </summary>
internal static class CardSample
{
    public const string Contract = "0000000000000000001", Iban = "DE89370400440532013000";

    /// <summary>The example of a statement with everything: a payment, the bank's own corrections, a purchase turned into instalments, one through Klarna, a refund, and two instalments.</summary>
    public const string Full =
        """
        Ikano Bank AB (publ), Zweigniederlassung Deutschland
        Hallo Anna Beispiel, hier ist deine Abrechnung.
        Abrechnung vom 24.03.2031 bis 23.04.2031
        Kreditkartennummer: 4000 00XX XXXX 0002  IBAN: DE89370400440532013000
        Vertrags-ID:  0000000000000000001  Kreditrahmen:  5.000 EUR
        Datum: 23.04.2031  Verfügbarer Betrag: 3.609,00 EUR
        Abrechnungsmonat: April 2031
        Gesamtsaldo alt:  1.200,00  -
        01.04.31  Lastschrifteinzug  50,00  +
        Umsätze
        Belegdatum Buchungsdatum Buchungsdetails  Währung Betrag Kurs  Betrag in EUR
        Saldo alt:  0,00
        01.04.31  01.04.31  Automatische Saldenkorrektur  20,00  -
        22.04.31  23.04.31  UMBUCHUNG IN RATENKAUF - MOEBELHAUS BEISP  240,00  +
        23.04.31  23.04.31  Automatische Saldenkorrektur  20,00  +
        Visa 4000 00XX XXXX 0002
        19.04.31  21.04.31  MOEBELHAUS BEISPIEL MUSTERSTADT DE  240,00  -
        20.04.31  21.04.31  Klarna*Lampenladen Berlin DE  21,00  -
        30.03.31  01.04.31  WWW.BUCHLADEN.EXAMPLE LUXEMBOURG LU  20,00  +
        Saldo neu:  1,00  -
        Seite 1 von 2
        #
        Buchungen 0,00% Finanzierung
        Belegdatum Buchungsdatum Buchungsdetails  Betrag in EUR
        Saldo alt:  1.200,00  -
        22.04.31  23.04.31  RATENKAUF, 003 MONATE - MOEBELHAUS BEISPI  240,00  -
        23.04.31  23.04.31  RATE KUECHENSTUDIO BEISPIEL (015/048)  50,00
        23.04.31  23.04.31  RATE MOEBELHAUS BEISPIEL M (001/003)  80,00
        Saldo neu:  1.390,00  -
        Saldo gesamt:  1.391,00  -
        Vertraglich vereinbarte Monatsrate:  151,00  -
        Monatsrate Kreditkarte:  21,00  -
        Monatsrate Finanzierung:  130,00  -
        Abbuchungsbetrag:  151,00
        Wie vereinbart ziehen wir den Betrag von 151,00 Euro am 02.05.2031 von Deinem
        Konto IBAN DE89370400440532013000 ein. Bitte sorge für genug Geld auf dem Konto.
        Bonuspunkte: 1.234  Telefon 040 123 45 67
        Seite 2 von 2
        """;

    public static string Eur(decimal amount) => Math.Abs(amount).ToString("#,##0.00", CultureInfo.InvariantCulture).Replace(',', '_').Replace('.', ',').Replace('_', '.');

    /// <summary>A total or an amount as a statement writes it: the sign behind it.</summary>
    public static string Signed(decimal amount) => Eur(amount) + (amount < 0 ? "  -" : amount > 0 ? "  +" : "");

    /// <summary>A small statement for the days <paramref name="from"/> to <paramref name="to"/>: <paramref name="payments"/>, <paramref name="sales"/> and <paramref name="financed"/> are rows as they stand in the blocks.</summary>
    public static string Of(DateOnly from, DateOnly to, decimal before, decimal after, string[]? payments = null, string[]? sales = null, string[]? financed = null, (DateOnly Day, decimal Amount)? debit = null, string contract = Contract, string iban = Iban)
    {
        var s = new StringBuilder();
        s.Append("Ikano Bank\nAbrechnung vom ").Append(Long(from)).Append(" bis ").Append(Long(to)).Append("\nVertrags-ID: ").Append(contract).Append("  Kreditrahmen: 5.000 EUR\nGesamtsaldo alt:  ").Append(Signed(before)).Append('\n');
        foreach (var row in payments ?? []) s.Append(row).Append('\n');
        if (sales is not null)
        {
            s.Append("Umsätze\nSaldo alt:  0,00\nVisa 4000 00XX XXXX 0002\n");
            foreach (var row in sales) s.Append(row).Append('\n');
            s.Append("Saldo neu:  0,00\n");
        }
        if (financed is not null)
        {
            s.Append("Buchungen 0,00% Finanzierung\nSaldo alt:  0,00\n");
            foreach (var row in financed) s.Append(row).Append('\n');
            s.Append("Saldo neu:  0,00\n");
        }
        s.Append("Saldo gesamt:  ").Append(Signed(after)).Append('\n');
        if (debit is { } d) s.Append("Wie vereinbart ziehen wir den Betrag von ").Append(Eur(d.Amount)).Append(" Euro am ").Append(Long(d.Day)).Append(" von Deinem Konto IBAN ").Append(iban).Append(" ein.\n");
        return s.ToString();
    }

    public static string Short(DateOnly day) => day.ToString("dd.MM.yy", CultureInfo.InvariantCulture);
    private static string Long(DateOnly day) => day.ToString("dd.MM.yyyy", CultureInfo.InvariantCulture);

    /// <summary>A row of a purchase, refund or instalment: both days, the text and the amount with its sign (none for an instalment).</summary>
    public static string Row(DateOnly day, string text, decimal amount, bool sign = true) => $"{Short(day)}  {Short(day.AddDays(2))}  {text}  {(sign ? Signed(amount) : Eur(amount))}";
    public static string Paid(DateOnly day, decimal amount, string text = "Lastschrifteinzug") => $"{Short(day)}  {text}  {Signed(amount)}";

    private static IEnumerable<(int Page, int Row, int X, string Text)> Pieces(string text)
    {
        var (page, y) = (1, 0);
        foreach (var line in text.ReplaceLineEndings("\n").Split('\n'))
        {
            if (line.Trim() == "#") { (page, y) = (page + 1, 0); continue; }
            var x = 40;
            foreach (var piece in line.Split("  ", StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                yield return (page, y, x, piece);
                x += (int)(piece.Length * 6.2) + 14;          // capitals are wide: two pieces never touch
            }
            y++;
        }
    }

    /// <summary>The lines with positions; a sign that is a piece of its own is a small mark in the middle of its row, as in a real text layer.</summary>
    public static OcrLine[] Lines(string text) =>
        [.. Pieces(text).Select(p => p.Text is "-" or "+"
            ? new OcrLine(p.Text, p.X, 40 + p.Row * 16 + 5, p.X + 4, 40 + p.Row * 16 + 6.5f, 1f, p.Page)
            : new OcrLine(p.Text, p.X, 40 + p.Row * 16, p.X + p.Text.Length * 5, 40 + p.Row * 16 + 10, 1f, p.Page))];

    /// <summary>The text as a digital PDF: one text object per piece, in Helvetica.</summary>
    public static byte[] Pdf(string text)
    {
        var latin = Encoding.Latin1;
        var pages = Pieces(text).GroupBy(p => p.Page).Select(g => string.Concat(g.Select(p =>
            $"BT /F1 9 Tf {p.X} {800 - p.Row * 16} Td ({p.Text.Replace("\\", "\\\\").Replace("(", "\\(").Replace(")", "\\)")}) Tj ET\n"))).ToList();
        var objects = new List<string>
        {
            "<< /Type /Catalog /Pages 2 0 R >>",
            $"<< /Type /Pages /Count {pages.Count} /Kids [{string.Join(' ', pages.Select((_, i) => $"{4 + i * 2} 0 R"))}] >>",
            "<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica /Encoding /WinAnsiEncoding >>",
        };
        foreach (var (content, i) in pages.Select((c, i) => (c, i)))
        {
            objects.Add($"<< /Type /Page /Parent 2 0 R /MediaBox [0 0 595 842] /Resources << /Font << /F1 3 0 R >> >> /Contents {5 + i * 2} 0 R >>");
            objects.Add($"<< /Length {latin.GetByteCount(content)} >>\nstream\n{content}endstream");
        }
        using var file = new MemoryStream();
        void Write(string s) => file.Write(latin.GetBytes(s));
        Write("%PDF-1.4\n");
        var at = new List<long>();
        for (var i = 0; i < objects.Count; i++) { at.Add(file.Position); Write($"{i + 1} 0 obj\n{objects[i]}\nendobj\n"); }
        var xref = file.Position;
        Write($"xref\n0 {objects.Count + 1}\n0000000000 65535 f \n" + string.Concat(at.Select(o => $"{o:D10} 00000 n \n")));
        Write($"trailer\n<< /Size {objects.Count + 1} /Root 1 0 R >>\nstartxref\n{xref}\n%%EOF\n");
        return file.ToArray();
    }
}
