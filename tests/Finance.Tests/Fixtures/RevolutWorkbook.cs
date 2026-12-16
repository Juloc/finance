using System.Globalization;
using System.IO.Compression;
using System.Text;
using System.Xml.Linq;

namespace Finance.Tests.Fixtures;

/// <summary>
/// A Revolut statement as the app exports it (.xlsx or CSV), every value invented: the headers in the German or English app (the German ones optionally broken as the real file has them), dates as Excel serials
/// and amounts as number cells in the workbook, as text in the CSV.
/// </summary>
internal static class RevolutWorkbook
{
    public static readonly string[] German = ["Art", "Produkt", "Datum des Beginns", "Datum des Abschlusses", "Beschreibung", "Betrag", "Gebühr", "Währung", "Status", "Kontostand"];
    public static readonly string[] Broken = ["Art", "Produkt", "Datum des Beginns", "Datum des Abschlusses", "Beschreibung", "Betrag", "GebÃ¼hr", "WÃ¤hrung", "Status", "Kontostand"];
    public static readonly string[] English = ["Type", "Product", "Started Date", "Completed Date", "Description", "Amount", "Fee", "Currency", "State", "Balance"];

    /// <summary>A row: type, product, started (a day, with a time), completed (empty for none), description, amount, fee, currency, state, balance (empty for none).</summary>
    public static string[] Row(string type, string product, string? started, string? completed, string description, string amount, string fee, string currency, string state, string? balance) =>
        [type, product, started ?? "", completed ?? "", description, amount, fee, currency, state, balance ?? ""];

    /// <summary>The workbook: the cells of the date columns (2, 3) and the number columns (5, 6, 9) are numbers (a day as "2024-12-15 10:23:45" becomes its serial), the others inline strings.</summary>
    public static byte[] Create(string[] headers, params string[][] rows)
    {
        var ns = (XNamespace)"http://schemas.openxmlformats.org/spreadsheetml/2006/main";
        var list = new List<XElement> { Line(ns, 1, headers, false) };
        for (var i = 0; i < rows.Length; i++) list.Add(Line(ns, i + 2, rows[i], true));
        var document = new XDocument(new XElement(ns + "worksheet", new XElement(ns + "sheetData", list)));
        using var output = new MemoryStream();
        using (var archive = new ZipArchive(output, ZipArchiveMode.Create, leaveOpen: true))
        {
            using var stream = archive.CreateEntry("xl/worksheets/sheet1.xml").Open();
            document.Save(stream);
        }
        return output.ToArray();
    }

    public static byte[] Csv(string[] headers, params string[][] rows) =>
        Encoding.UTF8.GetBytes(string.Join('\n', new[] { string.Join(',', headers) }.Concat(rows.Select(r => string.Join(',', r.Select(c => c.Contains(',') ? "\"" + c + "\"" : c))))) + "\n");

    private static XElement Line(XNamespace ns, int number, string[] cells, bool data)
    {
        var elements = new List<XElement>();
        for (var i = 0; i < cells.Length; i++)
        {
            if (cells[i].Length == 0) continue;
            var reference = new XAttribute("r", (char)('A' + i) + number.ToString(CultureInfo.InvariantCulture));
            if (data && (i is 2 or 3))
                elements.Add(new XElement(ns + "c", reference, new XElement(ns + "v", Serial(cells[i]).ToString("R", CultureInfo.InvariantCulture))));
            else if (data && i is 5 or 6 or 9)
                elements.Add(new XElement(ns + "c", reference, new XElement(ns + "v", cells[i])));
            else
                elements.Add(new XElement(ns + "c", reference, new XAttribute("t", "inlineStr"), new XElement(ns + "is", new XElement(ns + "t", cells[i]))));
        }
        return new XElement(ns + "row", new XAttribute("r", number), elements);
    }

    private static double Serial(string text) => (DateTime.ParseExact(text, "yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture) - new DateTime(1899, 12, 30)).TotalDays;
}
