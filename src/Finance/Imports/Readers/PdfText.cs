using System.Text;
using Base.Ocr;

namespace Finance.Imports;

/// <summary>
/// The lines <see cref="IOcr"/> gives of a PDF as rows of text, for every reader of a PDF (a broker's statement, a credit card's): page by page, from the top, the pieces that stand on one row side by side in order of X.
/// </summary>
public static class PdfText
{
    /// <summary>
    /// The rows with their page. Two pieces are on one row when their tops differ by less than half the smaller piece's height (at least 2 units), or when the middle of the one lies within the height of the other: a minus sign that
    /// is a piece of its own is a few units high and starts far below the top of its amount. A label and its value are two pieces, and so can an amount and its sign be; they are separated by two spaces.
    /// </summary>
    public static List<(int Page, string Text)> Rows(IEnumerable<OcrLine> lines)
    {
        var all = new List<(int, string)>();
        foreach (var page in lines.Where(l => !string.IsNullOrWhiteSpace(l.Text)).GroupBy(l => l.Page).OrderBy(g => g.Key))
        {
            var rows = new List<List<OcrLine>>();
            foreach (var line in page.OrderBy(l => l.Y0).ThenBy(l => l.X0))
            {
                var row = rows.Count == 0 ? null : rows[^1];
                if (row is not null && (Math.Abs(line.Y0 - row[0].Y0) < Math.Max(2f, Math.Min(Height(line), Height(row[0])) / 2f) || Inside(line, row[0]))) row.Add(line);
                else rows.Add([line]);
            }
            all.AddRange(rows.Select(row => (page.Key, string.Join("  ", row.OrderBy(l => l.X0).Select(l => l.Text.Trim())))));
        }
        return all;
    }

    /// <summary>The rows as one text, with an empty line after every page.</summary>
    public static string Join(IEnumerable<OcrLine> lines)
    {
        var text = new StringBuilder();
        foreach (var page in Rows(lines).GroupBy(r => r.Page))
        {
            foreach (var row in page) text.Append(row.Text).Append('\n');
            text.Append('\n');
        }
        return text.ToString();
    }

    private static float Height(OcrLine l) => Math.Max(0f, l.Y1 - l.Y0);

    private static bool Inside(OcrLine small, OcrLine row) => (small.Y0 + small.Y1) / 2 is var middle && middle > row.Y0 && middle < row.Y1 && Height(small) < Height(row);
}
