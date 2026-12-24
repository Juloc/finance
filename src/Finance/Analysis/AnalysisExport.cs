using System.Text;
using Finance.Export;

namespace Finance.Analysis;

/// <summary>One booking (a line of a split one) as the analysis counts it: who, what for, its category, the account, and the amount that counts.</summary>
public sealed record CountedRow(DateOnly Day, string Who, string Purpose, Guid? Category, decimal Amount, string Currency, string Account, bool Refund);

/// <summary>
/// The file of the period Auswertung shows, pure: the booked rows its figures are made of, for a spreadsheet as the tax export is (<c>;</c>, UTF-8 with a mark, a decimal comma, every text cell through <see cref="CsvCell.Safe"/>
/// so a counterparty cannot become a formula).
/// </summary>
public static class AnalysisExport
{
    public static readonly string[] Header = ["Datum", "Empfänger", "Verwendungszweck", "Kategorie", "Art", "Betrag", "Währung", "Konto"];

    public static byte[] Csv(IEnumerable<CountedRow> rows, IReadOnlyDictionary<Guid, string> categories, IReadOnlySet<Guid> savings)
    {
        var text = new StringBuilder(CsvCell.Line(Header.Select(CsvCell.Safe)));
        foreach (var r in rows)
        {
            var kind = r.Refund ? "Erstattung" : r.Amount > 0 ? "Einnahme" : r.Category is { } s && savings.Contains(s) ? "Zurückgelegt" : "Ausgabe";
            var category = r.Category is { } id && categories.TryGetValue(id, out var name) ? name : "";
            text.Append(CsvCell.Line([r.Day.ToString("yyyy-MM-dd"), CsvCell.Safe(r.Who), CsvCell.Safe(r.Purpose), CsvCell.Safe(category), kind, CsvCell.Number(r.Amount).Replace('.', ','), CsvCell.Safe(r.Currency), CsvCell.Safe(r.Account)]));
        }
        return [.. CsvCell.Mark, .. Encoding.UTF8.GetBytes(text.ToString())];
    }
}
