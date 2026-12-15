using System.Text;
using Base.Ocr;

namespace Finance.Depot;

/// <summary>
/// A broker's PDF statement as the depot import reads it: the lines of <see cref="IOcr"/> (the text layer of a digital PDF, OCR for a picture page) joined to the plain text <see cref="BrokerText"/> reads, and that text read as a trade.
/// Pure: lines in, trades out. A PDF whose text names no known broker, or holds no trade, is refused with a reason that says which brokers Finanzen knows.
/// </summary>
public static class BrokerPdf
{
    /// <summary>The brokers <see cref="BrokerText"/> recognises (the refusal text names them).</summary>
    public const string KnownBrokers = "Trade Republic, Scalable Capital, ING, DKB, comdirect, flatex";

    public static class Reason
    {
        public const string BrokerUnknown = "broker_unknown", NoText = "pdf_no_text";
    }

    /// <summary>
    /// The text of the lines: page by page, from the top; the pieces that stand on one row (a label and its value are often two lines of the engine) side by side in order of X, separated by two spaces.
    /// Two pieces are on one row when their tops differ by less than half the smaller piece's height (at least 2 units).
    /// </summary>
    public static string Join(IEnumerable<OcrLine> lines)
    {
        var text = new StringBuilder();
        foreach (var page in lines.Where(l => !string.IsNullOrWhiteSpace(l.Text)).GroupBy(l => l.Page).OrderBy(g => g.Key))
        {
            var rows = new List<List<OcrLine>>();
            foreach (var line in page.OrderBy(l => l.Y0).ThenBy(l => l.X0))
            {
                var row = rows.Count == 0 ? null : rows[^1];
                if (row is not null && Math.Abs(line.Y0 - row[0].Y0) < Math.Max(2f, Math.Min(Height(line), Height(row[0])) / 2f)) row.Add(line);
                else rows.Add([line]);
            }
            foreach (var row in rows) text.Append(string.Join("  ", row.OrderBy(l => l.X0).Select(l => l.Text.Trim()))).Append('\n');
            text.Append('\n');
        }
        return text.ToString();
    }

    private static float Height(OcrLine l) => Math.Max(0f, l.Y1 - l.Y0);

    /// <summary>The trade of a statement, or the refusal of its one row (row 1).</summary>
    public static FileTrades Read(IEnumerable<OcrLine> lines, string defaultCurrency)
    {
        var text = Join(lines);
        if (string.IsNullOrWhiteSpace(text)) return Refuse(Reason.NoText);
        var read = BrokerText.Parse(text, defaultCurrency);
        if (read.Broker == "unknown") return Refuse(Reason.BrokerUnknown);
        if (read.Trade is null)
        {
            var why = read.Warnings.Contains("type_unknown") ? DepotFileReader.Reason.TypeUnknown : read.Warnings.Contains("day_missing") ? DepotFileReader.Reason.DayUnreadable : DepotFileReader.Reason.AmountMissing;
            return Refuse(why);
        }
        return new(DepotFileReader.Pdf, [read.Trade with { Row = 1 }], []);
    }

    private static FileTrades Refuse(string reason) => new(DepotFileReader.Pdf, [], [new(1, reason, "")]);
}
