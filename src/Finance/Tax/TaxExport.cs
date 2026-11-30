using System.Text;
using System.Text.Json;
using Finance.Export;
using Finance.Rates;

namespace Finance.Tax;

/// <summary>
/// The two files of the tax export (ARCHITECTURE 20.5), pure. <b>CSV</b> for people: <c>;</c>, UTF-8 with a mark, one header row and no comment line (it would break the parse), every text cell through <see cref="CsvCell.Safe"/> so a counterparty
/// cannot become a formula, every amount written from a <see cref="decimal"/> with a decimal comma (German spreadsheets read a point as a date). <b>JSON</b> for machines: the same rows with exact decimals as strings, the rule version, the year, the disclaimer and the incomplete flags.
/// Not in either: the raw row, an IBAN, a note of a booking.
/// </summary>
public static class TaxExport
{
    /// <summary>The sentence that stands in every file that can carry one, on the print view and under the year on the page (the CSV has no place for it).</summary>
    public const string Disclaimer = "Möglicherweise steuerlich relevant. Keine Steuerberatung: keine Berechnung, keine Prüfung, keine Übermittlung an das Finanzamt.";

    public static readonly string[] Header = ["Datum", "Empfänger", "Verwendungszweck", "Steuercode", "Bezeichnung", "Betrag", "Anteil in %", "Gewählter Anteil (Betrag)", "Währung", "Beleg", "Status"];

    public static byte[] Csv(IEnumerable<TaxService.Line> lines)
    {
        var text = new StringBuilder(CsvCell.Line(Header.Select(CsvCell.Safe)));
        foreach (var l in lines)
            text.Append(CsvCell.Line([l.Day is { } d ? d.ToString("yyyy-MM-dd") : "", CsvCell.Safe(l.Who), CsvCell.Safe(l.Purpose), CsvCell.Safe(l.Code), CsvCell.Safe(l.Name), Comma(l.Cost.Amount), Comma(l.Percent),
                Comma(l.Eligible.Amount), CsvCell.Safe(l.Cost.Currency), CsvCell.Safe(l.Receipt), CsvCell.Safe(l.Status)]));
        return [.. CsvCell.Mark, .. Encoding.UTF8.GetBytes(text.ToString())];
    }

    /// <summary>An amount with a decimal comma: this file is German, and a German spreadsheet reads "12.05" as a date. (The data export of 18.5 keeps the point; it is for machines.)</summary>
    private static string Comma(decimal value) => CsvCell.Number(value).Replace('.', ',');

    public static byte[] Json(int year, IEnumerable<TaxService.Line> lines, TaxFigure confirmed, TaxFigure suggested)
    {
        using var stream = new MemoryStream();
        using (var w = new Utf8JsonWriter(stream, new JsonWriterOptions { Indented = true }))
        {
            w.WriteStartObject();
            w.WriteString("ruleVersion", GermanyTax.RuleVersion(year));
            w.WriteNumber("taxYear", year);
            w.WriteString("disclaimer", Disclaimer);
            w.WriteString("currency", TaxService.Euro);
            Figure(w, "confirmed", confirmed);
            Figure(w, "suggested", suggested);
            w.WriteStartArray("rows");
            foreach (var l in lines)
            {
                w.WriteStartObject();
                w.WriteString("date", l.Day?.ToString("yyyy-MM-dd"));
                w.WriteString("counterparty", l.Who);
                w.WriteString("purpose", l.Purpose);
                w.WriteString("taxCode", l.Code);
                w.WriteString("taxName", l.Name);
                w.WriteString("amount", MoneyJson.Text(l.Cost.Amount));
                w.WriteString("eligiblePercent", MoneyJson.Text(l.Percent));
                w.WriteString("eligibleAmount", MoneyJson.Text(l.Eligible.Amount));
                w.WriteString("currency", l.Cost.Currency);
                w.WriteString("receipt", l.Receipt);
                w.WriteString("status", l.Status);
                w.WriteEndObject();
            }
            w.WriteEndArray();
            w.WriteEndObject();
        }
        return stream.ToArray();
    }

    /// <summary>A sum in euros with its incomplete mark: what is left out is named, so no figure pretends to be whole (ARCHITECTURE 15.2).</summary>
    private static void Figure(Utf8JsonWriter w, string name, TaxFigure f)
    {
        w.WriteStartObject(name);
        w.WriteNumber("count", f.Count);
        w.WriteString("eligibleAmount", f.Total.Amount);
        w.WriteString("currency", f.Total.Currency);
        w.WriteBoolean("complete", f.Total.Complete);
        w.WriteStartObject("missing");
        foreach (var (currency, n) in f.Total.Missing) w.WriteNumber(currency, n);
        w.WriteEndObject();
        w.WriteEndObject();
    }
}
