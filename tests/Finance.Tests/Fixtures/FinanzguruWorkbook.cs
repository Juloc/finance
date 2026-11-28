using System.Globalization;
using System.IO.Compression;
using System.Text;
using System.Xml.Linq;

namespace Finance.Tests.Fixtures;

/// <summary>
/// A Finanzguru export as its reader expects it (slice 1d), ported from FullWorth's test builder <c>Import/FinanzguruWorkbook.cs</c>: the columns of
/// the export, one row per booking, written as the first sheet with inline strings. Every value is invented (dev/fixtures/README.md); the default
/// account is the public sample IBAN.
/// </summary>
internal static class FinanzguruWorkbook
{
    public const string SampleIban = "DE89370400440532013000";

    private static readonly string[] Headers =
    [
        "Buchungstag", "Referenzkonto", "Name Referenzkonto", "Betrag", "Waehrung",
        "Beguenstigter/Auftraggeber", "Verwendungszweck", "E-Ref",
        "Analyse-Hauptkategorie", "Analyse-Unterkategorie", "Analyse-Umbuchung",
        "Buchungs-ID", "Referenz-Original-ID", "Split-Typ", "Kontostand"
    ];

    public static Dictionary<string, string?> Row(
        string date,
        decimal amount,
        string counterparty,
        string description,
        string mainCategory,
        string subCategory,
        string bookingId,
        string? originalId = null,
        string? splitType = null,
        bool isTransfer = false,
        string reference = SampleIban,
        string referenceName = "Girokonto",
        decimal? balance = null) => new(StringComparer.Ordinal)
    {
        ["Buchungstag"] = date,
        ["Referenzkonto"] = reference,
        ["Name Referenzkonto"] = referenceName,
        ["Betrag"] = amount.ToString(CultureInfo.InvariantCulture),
        ["Waehrung"] = "EUR",
        ["Beguenstigter/Auftraggeber"] = counterparty,
        ["Verwendungszweck"] = description,
        ["E-Ref"] = null,
        ["Analyse-Hauptkategorie"] = mainCategory,
        ["Analyse-Unterkategorie"] = subCategory,
        ["Analyse-Umbuchung"] = isTransfer ? "ja" : "nein",
        ["Buchungs-ID"] = bookingId,
        ["Referenz-Original-ID"] = originalId,
        ["Split-Typ"] = splitType,
        // The balance after this booking, as the real export carries it; empty where a test does not need it.
        ["Kontostand"] = balance?.ToString(CultureInfo.InvariantCulture)
    };

    /// <summary>
    /// One month of an invented current account, newest first as the export writes it: a transfer out, a salary, a split purchase (the original
    /// and its two parts) and a card payment. The balances add up from 500.00 before the first row, so the balance check of 1d has an anchor.
    /// </summary>
    public static readonly Dictionary<string, string?>[] Sample =
    [
        Row("12.09.2026", -37.80m, "Wochenmarkt Beispielstadt", "Einkauf", "Lebensmittel", "Supermarkt", "fg-0004", balance: 2336.40m),
        Row("10.09.2026", -75.80m, "Versandhandel Muster", "Bestellung 1001", "Lifestyle", "Shopping", "fg-0003", splitType: "Original", balance: 2374.20m),
        Row("10.09.2026", -50.80m, "Versandhandel Muster", "Bestellung 1001", "Lifestyle", "Shopping", "fg-0003-1", "fg-0003", "Teilbuchung"),
        Row("10.09.2026", -25.00m, "Versandhandel Muster", "Bestellung 1001", "Wohnen", "Haushalt", "fg-0003-2", "fg-0003", "Restbetrag"),
        Row("05.09.2026", 2450.00m, "Beispiel Arbeitgeber GmbH", "Gehalt September", "Einnahmen", "Gehalt", "fg-0002", balance: 2450.00m),
        Row("01.09.2026", -500.00m, "Tagesgeld", "Umbuchung", "Sparen", "Umbuchung", "fg-0001", isTransfer: true, balance: 0.00m),
    ];

    public static byte[] Create(params Dictionary<string, string?>[] dataRows)
    {
        var spreadsheet = (XNamespace)"http://schemas.openxmlformats.org/spreadsheetml/2006/main";
        var rowElements = new List<XElement>
        {
            BuildRow(spreadsheet, 1, Headers.ToDictionary(header => header, header => (string?)header, StringComparer.Ordinal))
        };
        for (var index = 0; index < dataRows.Length; index++)
            rowElements.Add(BuildRow(spreadsheet, index + 2, dataRows[index]));

        var document = new XDocument(new XElement(spreadsheet + "worksheet", new XElement(spreadsheet + "sheetData", rowElements)));

        using var output = new MemoryStream();
        using (var archive = new ZipArchive(output, ZipArchiveMode.Create, leaveOpen: true))
        {
            using var stream = archive.CreateEntry("xl/worksheets/sheet1.xml").Open();
            document.Save(stream);
        }
        return output.ToArray();
    }

    /// <summary>A workbook of any parts as they are given (the hardening tests write their own sheet, a DTD, too many parts).</summary>
    public static byte[] Zip(params (string Name, byte[] Content)[] entries)
    {
        using var output = new MemoryStream();
        using (var archive = new ZipArchive(output, ZipArchiveMode.Create, leaveOpen: true))
            foreach (var (name, content) in entries)
            {
                using var stream = archive.CreateEntry(name, CompressionLevel.SmallestSize).Open();
                stream.Write(content);
            }
        return output.ToArray();
    }

    private static XElement BuildRow(XNamespace ns, int rowNumber, IReadOnlyDictionary<string, string?> values)
    {
        var cells = new List<XElement>();
        for (var index = 0; index < Headers.Length; index++)
        {
            var value = values.GetValueOrDefault(Headers[index]);
            if (value is null) continue;
            cells.Add(new XElement(ns + "c",
                new XAttribute("r", $"{ColumnName(index + 1)}{rowNumber}"),
                new XAttribute("t", "inlineStr"),
                new XElement(ns + "is", new XElement(ns + "t", value))));
        }
        return new XElement(ns + "row", new XAttribute("r", rowNumber), cells);
    }

    private static string ColumnName(int column)
    {
        var builder = new StringBuilder();
        while (column > 0)
        {
            column--;
            builder.Insert(0, (char)('A' + column % 26));
            column /= 26;
        }
        return builder.ToString();
    }
}
