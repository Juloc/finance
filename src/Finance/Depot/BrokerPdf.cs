using Base.Ocr;
using Finance.Imports;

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

    /// <summary>The text of the lines, row by row (<see cref="PdfText.Join"/>), with an empty line after a page.</summary>
    public static string Join(IEnumerable<OcrLine> lines) => PdfText.Join(lines);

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
