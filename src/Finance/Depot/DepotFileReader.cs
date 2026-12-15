using System.Globalization;
using System.IO.Compression;
using System.Text.RegularExpressions;
using System.Xml;
using Base.Core;
using Finance.Imports;

namespace Finance.Depot;

/// <summary>
/// A trade as a file says it (before the ledger has seen it): amounts unsigned, the direction in the type, <see cref="Amount"/> the value of the trade without fees and taxes (as the ledger keeps it).
/// The security is named by ISIN and/or WKN and/or name; which one is the ledger's business (<see cref="DepotImport"/>).
/// </summary>
public sealed record FileTrade(int Row, string Type, DateOnly Day, string? Isin, string? Wkn, string? Name, decimal? Quantity, decimal? Price, decimal? Amount, decimal Fees, decimal Taxes, string Currency, string? Broker = null);

/// <summary>A row of the file that was not read, and why (<c>depot_import.reason.&lt;code&gt;</c>); the text is the row as a page shows it.</summary>
public sealed record RefusedTrade(int Row, string Reason, string Text);

/// <summary>What a file held: its format, the trades it said and the rows it could not read or that are no trade.</summary>
public sealed record FileTrades(string Format, IReadOnlyList<FileTrade> Trades, IReadOnlyList<RefusedTrade> Refused);

/// <summary>
/// The reader of a depot file (CSV or XLSX), ported from FullWorth's <c>InvestmentImportFile</c> and <c>InvestmentImportCandidates</c> (old paths: Modules/Portfolio/Investments/) on the readers Finanzen has: <see cref="CsvReader"/> splits a
/// CSV and <see cref="FinanzguruReader"/> reads the first sheet of a workbook, so no package is added. Pure: bytes in, trades out.
///
/// What it knew from FullWorth: the columns are found by the names of their headers (German and English, plus the presets of Trade Republic's, Parqet's and Finanzfluss' exports; a Trade Republic <c>symbol</c> that has
/// the shape of an ISIN is the ISIN), a date cell may be a full timestamp, the words of the type are normalised (<c>kauf</c>, <c>CUSTOMER_INBOUND</c>, ...), all amounts are unsigned (brokers disagree on signs; the type says
/// the direction), a quantity or a price reads <c>1.234</c> as 1.234 and a sum of money reads it as 1234 (the field says what it reads, as in FullWorth). What changed: a row that cannot be read is refused with a reason, never
/// guessed; a withholding tax is added to the taxes (the ledger has no column of its own); a cancelled buy is a sale of the same pieces (the ledger has no cancellation); a type the ledger has no word for
/// (card payments, "other") is refused as "not a trade".
/// </summary>
public static partial class DepotFileReader
{
    public const string Csv = "csv", Xlsx = "xlsx", Pdf = "pdf";

    public static class Reason
    {
        public const string DayUnreadable = "day_unreadable", TypeUnknown = "type_unknown", NotATrade = "not_a_trade", NumberUnreadable = "number_unreadable", ColumnsShort = "columns_short", SecurityMissing = "security_missing", AmountMissing = "amount_missing";
        public static readonly string[] All = [DayUnreadable, TypeUnknown, NotATrade, NumberUnreadable, ColumnsShort, SecurityMissing, AmountMissing, "invalid", "out_of_range", "required", "not_valid"];
    }

    /// <summary>The format of the bytes by their content: a ZIP is a workbook, <c>%PDF</c> a PDF, anything else is read as CSV.</summary>
    public static string Detect(byte[] bytes) =>
        bytes.AsSpan().StartsWith("PK\u0003\u0004"u8) ? Xlsx : bytes.AsSpan().StartsWith("%PDF"u8) ? Pdf : Csv;

    /// <summary>At most this many trades in a file: the ledger checks every position after every trade it takes, so a file is bounded.</summary>
    public const int MaxTrades = 2000;

    public static Result<FileTrades> Read(byte[] bytes, string defaultCurrency)
    {
        switch (Detect(bytes))
        {
            case Pdf:
                return Error.Invalid("depot_import.pdf_unavailable", "A PDF cannot be read here yet.");
            case Xlsx:
                return ReadWorkbook(bytes, defaultCurrency);
            default:
                var table = CsvReader.Table(bytes);
                if (!table.Ok) return table.Error!;
                var t = table.Value;
                var rows = t.Records.Select(r => (r.Line, Cells: (IReadOnlyList<(string Text, bool Number)>)[.. CsvReader.Cells(r.Text, t.Separator).Select(c => (c, false))], r.Text)).ToList();
                return Rows(Csv, [.. t.Headers], rows, defaultCurrency);
        }
    }

    private static Result<FileTrades> ReadWorkbook(byte[] bytes, string defaultCurrency)
    {
        var opened = FinanzguruReader.Open(bytes);
        if (!opened.Ok) return opened.Error!;
        using var zip = opened.Value;
        try
        {
            using var sheet = FinanzguruReader.Rows(zip).GetEnumerator();
            if (!sheet.MoveNext()) return Error.Invalid("import.empty", "The workbook is empty.");
            var width = sheet.Current.Cells.Count == 0 ? 0 : sheet.Current.Cells.Keys.Max();
            var headers = Enumerable.Range(1, width).Select(i => sheet.Current.Cells.TryGetValue(i, out var c) ? c.Text.Trim() : "").ToList();
            var rows = new List<(int Line, IReadOnlyList<(string Text, bool Number)> Cells, string Text)>();
            while (sheet.MoveNext())
            {
                var cells = Enumerable.Range(1, width).Select(i => sheet.Current.Cells.TryGetValue(i, out var c) ? (c.Text.Trim(), c.Number) : ("", false)).ToList();
                if (cells.All(c => c.Item1.Length == 0)) continue;
                rows.Add((sheet.Current.Line, cells, string.Join("; ", cells.Select(c => c.Item1))));
            }
            return rows.Count == 0 ? Error.Invalid("import.empty", "The file holds no trade.") : Rows(Xlsx, headers, rows, defaultCurrency);
        }
        catch (XmlException) { return Error.Invalid("import.xml_refused", "A part of the workbook cannot be read, or it holds a DTD."); }
        catch (InvalidDataException) { return Error.Invalid("import.xlsx_invalid", "The file is not a readable workbook."); }
        catch (FinanzguruReader.SheetRefused refused) { return refused.Error; }
    }

    // ---- the columns, by the names of the headers

    private static readonly string[] DayNames = ["date", "tradedate", "handelsdatum", "datum", "transaktionsdatum", "handelstag", "ausführungstag", "ausfuehrungstag", "buchungstag", "datetime"];
    private static readonly string[] TypeNames = ["type", "typ", "transactiontype", "transaktionstyp", "transaktionsart", "art", "transaktion", "buchungsart"];
    private static readonly string[] NameNames = ["name", "security", "securityname", "wertpapier", "wertpapierbezeichnung", "vermögenswert", "vermoegenswert", "bezeichnung"];
    private static readonly string[] IsinNames = ["isin"];
    private static readonly string[] WknNames = ["wkn"];
    private static readonly string[] SymbolNames = ["symbol", "ticker", "identifier"];
    private static readonly string[] QuantityNames = ["shares", "quantity", "stück", "stueck", "stückzahl", "stueckzahl", "anzahl", "anteile", "nominale"];
    private static readonly string[] PriceNames = ["price", "kurs", "preis"];
    private static readonly string[] GrossNames = ["gross", "grossamount", "brutto", "bruttobetrag", "kurswert"];
    private static readonly string[] AmountNames = ["amount", "betrag", "gesamtbetrag", "net", "netto", "umsatz"];
    private static readonly string[] CurrencyNames = ["currency", "währung", "waehrung"];
    private static readonly string[] FeeNames = ["fee", "fees", "gebühr", "gebuehr", "gebühren", "gebuehren", "provision"];
    private static readonly string[] TaxNames = ["tax", "taxes", "steuer", "steuern"];
    private static readonly string[] WithholdingNames = ["withholdingtax", "quellensteuer"];

    private static string Norm(string header) => string.Concat(header.Trim().ToLowerInvariant().Where(char.IsLetterOrDigit));

    private static int Find(IReadOnlyList<string> normalised, params string[] names)
    {
        foreach (var name in names)
        {
            var i = normalised.ToList().IndexOf(name);
            if (i >= 0) return i;
        }
        return -1;
    }

    private static Result<FileTrades> Rows(string format, IReadOnlyList<string> headers, IReadOnlyList<(int Line, IReadOnlyList<(string Text, bool Number)> Cells, string Text)> rows, string defaultCurrency)
    {
        var n = headers.Select(Norm).ToList();
        int day = Find(n, DayNames), type = Find(n, TypeNames);
        if (day < 0 || type < 0) return Error.Invalid("depot_import.columns_missing", "The file needs a date column and a column for the type.");
        int name = Find(n, NameNames), isin = Find(n, IsinNames), wkn = Find(n, WknNames), symbol = Find(n, SymbolNames), quantity = Find(n, QuantityNames), price = Find(n, PriceNames);
        int gross = Find(n, GrossNames), amount = Find(n, AmountNames), currency = Find(n, CurrencyNames), fee = Find(n, FeeNames), tax = Find(n, TaxNames), withholding = Find(n, WithholdingNames);
        if (rows.Count > MaxTrades) return Error.Invalid("depot_import.too_many", $"The file has more than {MaxTrades} rows.");

        var trades = new List<FileTrade>();
        var refused = new List<RefusedTrade>();
        foreach (var (line, cells, text) in rows)
        {
            (string Text, bool Number) Cell(int i) => i >= 0 && i < cells.Count ? cells[i] : ("", false);
            string? Plain(int i) => Cell(i).Text is { Length: > 0 } s ? s : null;
            try
            {
                if (cells.Count > headers.Count && format == Csv) throw new ImportFile.Refusal(Reason.ColumnsShort);
                var kind = TypeOf(Plain(type)) ?? throw new ImportFile.Refusal(Reason.TypeUnknown);
                if (kind == "other") throw new ImportFile.Refusal(Reason.NotATrade);
                var d = Day(Plain(day));
                // a Trade Republic export names the ISIN "symbol"; anything that is no ISIN there is a ticker, which the ledger cannot use
                var isinText = Upper(Plain(isin)) ?? (Upper(Plain(symbol)) is { } s && Isin.HasShape(s) ? s : null);
                var quantityValue = Abs(Number(Cell(quantity), ImportNumber.ThreeDigitTail.Decimal));
                var priceValue = Abs(Number(Cell(price), ImportNumber.ThreeDigitTail.Decimal));
                var grossValue = Abs(Number(Cell(gross), ImportNumber.ThreeDigitTail.Grouping));
                var amountValue = Abs(Number(Cell(amount), ImportNumber.ThreeDigitTail.Grouping));
                var fees = Abs(Number(Cell(fee), ImportNumber.ThreeDigitTail.Grouping)) ?? 0m;
                var taxes = (Abs(Number(Cell(tax), ImportNumber.ThreeDigitTail.Grouping)) ?? 0m) + (Abs(Number(Cell(withholding), ImportNumber.ThreeDigitTail.Grouping)) ?? 0m);
                var cur = Upper(Plain(currency)) is { Length: 3 } c && c.All(char.IsAsciiLetterUpper) ? c : defaultCurrency;
                var value = Value(kind, grossValue, amountValue, quantityValue, priceValue, fees, taxes);
                if (value is null && kind is not ("transfer_in" or "transfer_out" or "split")) throw new ImportFile.Refusal(Reason.AmountMissing);
                trades.Add(new(line, kind is "cancellation" ? "sell" : kind, d, isinText, Upper(Plain(wkn)), Plain(name), quantityValue, priceValue, value, fees, taxes, cur));
            }
            catch (ImportFile.Refusal r) { refused.Add(new(line, r.Reason, ImportFile.Clip(text))); }
        }
        return new FileTrades(format, trades, refused);
    }

    /// <summary>
    /// The value of the trade without fees and taxes, as the ledger keeps it. A gross column wins; else the price times the pieces; else the amount, which a broker states as the sum that was paid or received (a buy's
    /// amount includes its fees and taxes, a sale's has them taken off), so they are taken out of it. For a dividend or interest the amount is what came in: the taxes withheld are added back, the value being the gross.
    /// </summary>
    private static decimal? Value(string kind, decimal? gross, decimal? amount, decimal? quantity, decimal? price, decimal fees, decimal taxes)
    {
        if (kind is "buy" or "sell" or "cancellation")
        {
            if (gross is > 0m) return gross;
            if (quantity is > 0m && price is > 0m) return Math.Round(quantity.Value * price.Value, 6);
            return amount is > 0m ? (kind == "buy" ? amount - fees - taxes : amount + fees + taxes) is > 0m and var v ? v : null : null;
        }
        if (kind is "dividend" or "interest") return gross is > 0m ? gross : amount is > 0m ? amount + taxes : null;
        return amount is > 0m ? amount : gross is > 0m ? gross : null;
    }

    private static string? Upper(string? s) => s?.Trim().ToUpperInvariant() is { Length: > 0 } t ? t : null;
    private static decimal? Abs(decimal? v) => v is { } x ? Math.Abs(x) : null;

    /// <summary>A number cell of a workbook is the invariant number OOXML stores; a text cell is read by the separators in it, the field saying what an ambiguous <c>1.234</c> is.</summary>
    private static decimal? Number((string Text, bool Number) cell, ImportNumber.ThreeDigitTail tail)
    {
        if (cell.Text.Length == 0) return null;
        var text = cell.Number ? ImportFile.NumberCell(cell.Text) : cell.Text;
        return ImportNumber.TryParse(text, cell.Number ? ImportNumber.ThreeDigitTail.Decimal : tail, out var value) ? value : throw new ImportFile.Refusal(Reason.NumberUnreadable);
    }

    /// <summary>The day of a cell. A full timestamp (Trade Republic's <c>datetime</c>) is its calendar day; a workbook's serial number is read as a date.</summary>
    private static DateOnly Day(string? text)
    {
        if (text is null) throw new ImportFile.Refusal(Reason.DayUnreadable);
        if (ImportDate.TryParse(text, allowExcelSerial: true) is { } day) return day;
        if (DateTimeOffset.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.AllowWhiteSpaces | DateTimeStyles.AssumeUniversal, out var stamp)) return DateOnly.FromDateTime(stamp.UtcDateTime);
        throw new ImportFile.Refusal(Reason.DayUnreadable);
    }

    /// <summary>The ledger's word for a broker's word, or null when there is none to guess; "other" is a row that is no trade.</summary>
    public static string? TypeOf(string? word) => (word is null ? "" : string.Concat(word.Trim().ToLowerInvariant().Where(char.IsLetterOrDigit))) switch
    {
        "buy" or "kauf" or "kaufen" or "sparplan" or "sparplanausführung" or "sparplanausfuehrung" => "buy",
        "sell" or "verkauf" or "verkaufen" or "redemption" => "sell",
        "dividend" or "dividende" or "ausschüttung" or "ausschuettung" or "ertrag" => "dividend",
        "interest" or "zins" or "zinsen" or "interestpayment" => "interest",
        "fee" or "fees" or "gebühr" or "gebuehr" or "gebühren" or "gebuehren" => "fee",
        "tax" or "taxes" or "steuer" or "steuern" or "taxoptimization" or "secaccount" => "tax",
        "deposit" or "einzahlung" or "customerinbound" or "customerinpayment" or "transferinbound" or "transferinstantinbound" => "deposit",
        "withdrawal" or "auszahlung" or "customeroutboundrequest" or "transferoutbound" or "transferinstantoutbound" => "withdrawal",
        "securitytransferin" or "transferin" or "eingang" or "einlieferung" => "transfer_in",
        "securitytransferout" or "transferout" or "ausgang" or "auslieferung" => "transfer_out",
        "buycancelled" or "buycanceled" or "kaufstorno" or "stornokauf" => "cancellation",
        "split" or "aktiensplit" => "split",
        "other" or "sonstiges" or "compensation" or "cardtransaction" => "other",
        _ => null,
    };
}
