using System.Text;
using System.Xml;

namespace Finance.Imports;

/// <summary>
/// What every reader of a file shares (ARCHITECTURE 5): which format a file is, how its text is decoded, how an account it names becomes a key,
/// and how a cell becomes an amount or a day. A cell that cannot be read refuses its row with a reason the page translates
/// (<c>import.reason.&lt;code&gt;</c>), never with a guess: the readers throw <see cref="Refusal"/> and catch it in one place per row.
/// </summary>
public static class ImportFile
{
    public const string Csv = "csv", Mt940 = "mt940", Camt = "camt", Revolut = "revolut", Pdf = "pdf";

    /// <summary>Why a reader refused a row.</summary>
    public const string AmountUnreadable = "amount_unreadable", AmountTooPrecise = "amount_too_precise", CurrencyMissing = "currency_missing",
        CurrencyUnknown = "currency_unknown", DateMissing = "date_missing", DateUnreadable = "date_unreadable", ColumnsMismatch = "columns_mismatch",
        LineUnreadable = "line_unreadable", NoAccount = "no_account", SplitTypeUnknown = "split_type_unknown", SplitNoOriginal = "split_no_original",
        SplitNoParts = "split_no_parts", AmountTooLarge = "amount_too_large";

    public static readonly string[] Reasons =
    [
        AmountUnreadable, AmountTooPrecise, CurrencyMissing, CurrencyUnknown, DateMissing, DateUnreadable, ColumnsMismatch, LineUnreadable, NoAccount,
        SplitTypeUnknown, SplitNoOriginal, SplitNoParts, AmountTooLarge,
    ];

    /// <summary>At most this many rows in a file (ARCHITECTURE 5): more is refused as a whole, never cut off.</summary>
    public const int MaxRows = 100_000;

    /// <summary>At most this many accounts in a file: every account is a run of its own with a plan, so a file naming thousands would be thousands of runs.</summary>
    public const int MaxAccounts = 20;

    /// <summary>The text of a refused row the page shows is cut here: a file without line breaks would otherwise keep all of itself as one row.</summary>
    private const int MaxText = 300;

    /// <summary>
    /// How every XML of a file is read (CAMT, the parts of an XLSX): a DTD is refused, not ignored, and nothing outside the file is ever resolved, so
    /// neither an entity bomb nor an external entity can reach the reader (ARCHITECTURE 5).
    /// </summary>
    public static readonly XmlReaderSettings Xml = new()
    {
        DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null, IgnoreComments = true, IgnoreProcessingInstructions = true,
    };

    /// <summary>The refusal of one row, thrown by the cell parsers below and caught by the reader where the row is read.</summary>
    public sealed class Refusal(string reason) : Exception(reason)
    {
        public string Reason { get; } = reason;
    }

    /// <summary>
    /// The format of a file from its content, never from its name: banks call MT940 files .txt, .sta or .940, and CAMT comes as .xml or .camt.
    /// A PDF is a credit card statement (its reader checks the bank). A ZIP is an XLSX: Revolut's statement when its header says so, else Finanzguru's export (the only other XLSX read here); a CSV whose header is Revolut's is that statement too; text that starts with markup is CAMT (its reader checks the namespace);
    /// a line that starts with an MT940 tag is MT940; everything else is read as CSV.
    /// </summary>
    public static string Detect(byte[] bytes)
    {
        if (bytes.AsSpan().StartsWith("%PDF-"u8)) return Pdf;
        if (bytes.AsSpan().StartsWith("PK\u0003\u0004"u8)) return RevolutReader.IsWorkbook(bytes) ? Revolut : Ingest.Finanzguru;
        var head = Decode(bytes.Length > 4096 ? bytes[..4096] : bytes).Text.TrimStart('﻿', ' ', '\t', '\r', '\n');
        if (head.StartsWith('<')) return Camt;
        return head.Split('\n').Any(line => line.StartsWith(":20:", StringComparison.Ordinal) || line.StartsWith(":61:", StringComparison.Ordinal)) ? Mt940 : RevolutReader.IsCsvHead(head) ? Revolut : Csv;
    }

    /// <summary>
    /// Text as UTF-8, and as Windows-1252 when the bytes are not valid UTF-8: German banks write their exports in it, and read as UTF-8 every umlaut
    /// would become a replacement character. The two cannot be confused: cp1252 umlauts are single bytes that UTF-8 never allows alone.
    /// </summary>
    public static (string Text, string Encoding) Decode(byte[] bytes)
    {
        try { return (new UTF8Encoding(false, throwOnInvalidBytes: true).GetString(bytes).TrimStart('﻿'), "utf-8"); }
        catch (DecoderFallbackException) { return (CodePagesEncodingProvider.Instance.GetEncoding(1252)!.GetString(bytes), "windows-1252"); }
    }

    /// <summary>The last four characters of an account reference, as the page shows an account ("…3000"); null when it is not that long.</summary>
    public static string? Last4(string reference)
    {
        var normal = IbanToken.Normalise(reference);
        return normal.Length >= 4 && normal[^4..].All(char.IsAsciiLetterOrDigit) ? normal[^4..] : null;
    }

    /// <summary>
    /// An amount and its currency from two cells. <paramref name="tail"/> says how "1.234" reads (ARCHITECTURE 2): an amount a person's bank writes as
    /// text is money (grouping), a statement or a number cell of a workbook writes the decimal mark only.
    /// </summary>
    public static Money Money(string? amount, ImportNumber.ThreeDigitTail tail, string? currency)
    {
        decimal value;
        try { value = ImportNumber.Parse(amount, tail); }
        catch (FormatException) { throw new Refusal(AmountUnreadable); }
        if (string.IsNullOrWhiteSpace(currency)) throw new Refusal(CurrencyMissing);
        var money = Finance.Money.Of(value, currency.Trim().ToUpperInvariant());
        return money.Ok ? money.Value : throw new Refusal(money.Error!.Code switch
        {
            "money.too_many_digits" => AmountTooPrecise,
            "money.too_large" => AmountTooLarge,
            _ => CurrencyUnknown,
        });
    }

    /// <summary>
    /// The text of a number cell of a workbook as an amount: OOXML stores a number as a double, in the shortest form that reads back, so 19.99 can stand as <c>19.989999999999998</c> and 0.001 as <c>1E-3</c> (IMP-10).
    /// A double holds 15 digits exactly, so the cell is read to 15 significant digits and written out in plain digits; text that is no number is returned as it is, for the amount parser to refuse.
    /// </summary>
    public static string? NumberCell(string? text)
    {
        if (text is null || !double.TryParse(text, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var d) || !double.IsFinite(d)) return text;
        // the conversion of a double to a decimal rounds to 15 significant digits, which is what a double holds exactly
        try { return ((decimal)d).ToString(System.Globalization.CultureInfo.InvariantCulture); }
        catch (OverflowException) { return text; }
    }

    /// <summary>A day from a cell; null for an empty one, a refusal for text that is not a date (O-1: never today instead).</summary>
    public static DateOnly? Day(string? text, bool allowExcelSerial = false)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        try { return ImportDate.Parse(text, allowExcelSerial); }
        catch (FormatException) { throw new Refusal(DateUnreadable); }
    }

    /// <summary>
    /// A text of a file as a booking keeps it: line breaks and tabs as one space, every other control character gone, cut to <paramref name="max"/>
    /// (the limits the API puts on what a person types, <see cref="BookingLimits"/>), never in the middle of a surrogate pair.
    /// </summary>
    public static string Clean(string text, int max)
    {
        var plain = new StringBuilder(Math.Min(text.Length, max));
        foreach (var c in text)
        {
            if (plain.Length == max) break;
            if (c is '\r' or '\n' or '\t') plain.Append(' ');
            else if (!char.IsControl(c)) plain.Append(c);
        }
        if (plain.Length > 0 && char.IsHighSurrogate(plain[^1])) plain.Length--;
        return plain.ToString().Trim();
    }

    /// <summary>The text of a row as a refusal shows it, cut to a length a page can show.</summary>
    public static string Clip(string text) => text.Length <= MaxText ? text : text[..MaxText] + "…";
}
