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
    /// A dash inside a sentence is a piece of its own, too, while the words around it are one piece: it is put back between the words it stands at, so it is never taken for the sign at the row's end.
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
            all.AddRange(rows.Select(row => (page.Key, Joined(row))));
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

    private static string Joined(List<OcrLine> row)
    {
        // two dashes of one row can come as one piece "- -", from the one to the other: the first inside the sentence, the last the sign of the amount
        var pieces = row.SelectMany(l => l.Text.Trim() is "- -" or "− −" or "– –" ? [(l.X0, X1: l.X0 + 1, Text: "-"), (l.X1 - 1, l.X1, "-")] : new[] { (l.X0, l.X1, Text: l.Text.Trim()) }).OrderBy(p => p.X0).ToList();
        for (var i = pieces.Count - 1; i > 0; i--)
        {
            var dash = pieces[i];
            if (dash.Text is not ("-" or "−" or "–")) continue;
            var around = pieces.FindIndex(p => p.Text.Length > 1 && p.X0 < dash.X0 && p.X1 > dash.X1);
            if (around < 0) continue;
            var (from, to, text) = pieces[around];
            var near = (int)((dash.X0 - from) / (to - from) * text.Length);
            var at = Enumerable.Range(0, text.Length).Where(n => text[n] == ' ').OrderBy(n => Math.Abs(n - near)).FirstOrDefault(-1);
            if (at < 0) continue;
            pieces[around] = (from, to, text[..at] + " " + dash.Text + text[at..]);
            pieces.RemoveAt(i);
        }
        return string.Join("  ", pieces.Select(p => p.Text));
    }

    private static float Height(OcrLine l) => Math.Max(0f, l.Y1 - l.Y0);

    private static bool Inside(OcrLine small, OcrLine row) => (small.Y0 + small.Y1) / 2 is var middle && middle > row.Y0 && middle < row.Y1 && Height(small) < Height(row);
}
