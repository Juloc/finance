using System.Text;
using System.Text.Json;
using Base.Core;
using Finance.Bookings;

namespace Finance.Imports;

/// <summary>
/// The reader of the account statement the Revolut app exports (.xlsx, or the same columns as CSV), without a package (CODE-02): the sheet is read by
/// <see cref="FinanzguruReader.Rows"/>, a CSV by <see cref="CsvReader"/>. The columns are found by name, in the German app (Art, Produkt, Datum des Beginns, Datum des Abschlusses,
/// Beschreibung, Betrag, Gebühr, Währung, Status, Kontostand) and the English one (Type, Product, Started Date, Completed Date, Description, Amount, Fee, Currency, State, Balance); an
/// umlaut written broken ("GebÃ¼hr", UTF-8 read as Latin-1, as the real file has it) is read as the umlaut.
///
/// One account per (product, currency): its key is <c>revolut:Produkt:Währung</c>, its name "Revolut EUR", and it has no IBAN. The booking day of a row is the day it was started (the bank connection
/// books a card payment on the day it was made) and its value day the day it was completed; a row is put in the order of its completed day, which is the order of the Kontostand. A reverted
/// or declined row is skipped (it never moved money), a pending one is pending and has only its started day. A fee is taken on top of the amount, and the bank books both as one: a row is one
/// booking of amount minus fee, its purpose names the fee; the balance after a row is the Kontostand.
/// </summary>
public static class RevolutReader
{
    /// <summary>The bank an account made from a statement is at, and the prefix of its source keys.</summary>
    public const string Institution = "Revolut", KeyPrefix = "revolut:";

    private const string Type = "type", Product = "product", Started = "started", Completed = "completed", Description = "description", Amount = "amount", Fee = "fee",
        Currency = "currency", State = "state", Balance = "balance";

    /// <summary>The header names of each column (lower case, letters and digits only, umlauts repaired), in both languages and in the spelling of the real file.</summary>
    private static readonly Dictionary<string, string> Names = new(StringComparer.Ordinal)
    {
        ["art"] = Type, ["type"] = Type, ["produkt"] = Product, ["product"] = Product,
        ["datumdesbeginns"] = Started, ["starteddate"] = Started, ["datumdesabschlusses"] = Completed, ["completeddate"] = Completed,
        ["beschreibung"] = Description, ["description"] = Description, ["betrag"] = Amount, ["amount"] = Amount,
        ["gebühr"] = Fee, ["gebuehr"] = Fee, ["fee"] = Fee, ["währung"] = Currency, ["waehrung"] = Currency, ["currency"] = Currency,
        ["status"] = State, ["state"] = State, ["kontostand"] = Balance, ["balance"] = Balance,
    };

    /// <summary>What a statement must have; the type, the product, the fee and the balance may be missing.</summary>
    private static readonly string[] Required = [Started, Completed, Description, Amount, Currency, State];

    private static readonly string[] Reverted = ["STORNIERT", "REVERTED", "ABGELEHNT", "DECLINED", "FEHLGESCHLAGEN", "FAILED"], Pending = ["AUSSTEHEND", "PENDING"], Done = ["ABGESCHLOSSEN", "COMPLETED"];

    /// <summary>Whether a source is one of this reader's (its key says it).</summary>
    public static bool IsRevolut(SourceRows source) => source.Key.StartsWith(KeyPrefix, StringComparison.Ordinal);

    /// <summary>Whether a workbook's first row is a Revolut header. Never throws: a workbook that cannot be read is no statement (the Finanzguru reader then refuses it with its reason).</summary>
    public static bool IsWorkbook(byte[] bytes)
    {
        try
        {
            var opened = FinanzguruReader.Open(bytes);
            if (!opened.Ok) return false;
            using var zip = opened.Value;
            using var rows = FinanzguruReader.Rows(zip).GetEnumerator();
            return rows.MoveNext() && IsHeader(rows.Current.Cells.Values.Select(c => c.Text));
        }
        catch (Exception e) when (e is System.Xml.XmlException or InvalidDataException or FinanzguruReader.SheetRefused) { return false; }
    }

    /// <summary>Whether the first line of a text file is a Revolut header, with any of the separators.</summary>
    public static bool IsCsvHead(string head)
    {
        var line = head.Split('\n', 2)[0].TrimEnd('\r');
        return new[] { ',', ';', '\t' }.Any(s => IsHeader(CsvReader.Cells(line, s)));
    }

    private static bool IsHeader(IEnumerable<string> cells)
    {
        var found = cells.Select(c => Names.GetValueOrDefault(Norm(c))).OfType<string>().ToHashSet();
        return Required.All(found.Contains);
    }

    /// <summary>The accounts of the statement, each with its rows oldest first.</summary>
    public static Result<IReadOnlyList<SourceRows>> Read(byte[] bytes, DateOnly today)
    {
        try
        {
            if (bytes.AsSpan().StartsWith("PK\u0003\u0004"u8))
            {
                var opened = FinanzguruReader.Open(bytes);
                if (!opened.Ok) return opened.Error!;
                using var zip = opened.Value;
                return ReadRows(FinanzguruReader.Rows(zip), today);
            }
            var table = CsvReader.Table(bytes);
            if (!table.Ok) return table.Error!;
            var csv = table.Value;
            var header = new FinanzguruReader.SheetRow(1, Cells(CsvReader.Cells(string.Join(csv.Separator, csv.Headers.Select(h => Quote(h, csv.Separator))), csv.Separator)));
            return ReadRows(Enumerable.Repeat(header, 1).Concat(csv.Records.Select(r => new FinanzguruReader.SheetRow(r.Line, Cells(CsvReader.Cells(r.Text, csv.Separator))))), today);
        }
        catch (System.Xml.XmlException) { return Error.Invalid("import.xml_refused", "A part of the workbook cannot be read, or it holds a DTD."); }
        catch (InvalidDataException) { return Error.Invalid("import.xlsx_invalid", "The file is not a readable workbook."); }
        catch (FinanzguruReader.SheetRefused refused) { return refused.Error; }
    }

    private static string Quote(string cell, char separator) => cell.Contains(separator) || cell.Contains('"') ? "\"" + cell.Replace("\"", "\"\"") + "\"" : cell;

    private static Dictionary<int, (string Text, bool Number)> Cells(List<string> cells) => cells.Select((c, i) => (c, i)).ToDictionary(x => x.i, x => (x.c, false));

    private static Result<IReadOnlyList<SourceRows>> ReadRows(IEnumerable<FinanzguruReader.SheetRow> sheet, DateOnly today)
    {
        using var rows = sheet.GetEnumerator();
        if (!rows.MoveNext()) return Error.Invalid("import.empty", "The workbook is empty.");
        var columns = new Dictionary<string, int>(StringComparer.Ordinal);
        var titles = new Dictionary<int, string>();
        foreach (var (column, (text, _)) in rows.Current.Cells.Where(c => c.Value.Text.Trim().Length > 0))
        {
            var title = Repair(text.Trim());
            titles[column] = title;
            if (Names.TryGetValue(Norm(title), out var name) && !columns.TryAdd(name, column)) return Error.Invalid("import.columns_duplicate", $"The column '{title}' stands twice.");
        }
        if (Required.FirstOrDefault(n => !columns.ContainsKey(n)) is { } missing) return Error.Invalid("import.columns_missing", $"The Revolut column '{missing}' is missing.");
        var german = titles.Values.Any(t => Norm(t) == "datumdesabschlusses");

        var accounts = new List<string>();
        var read = new Dictionary<string, (string Currency, List<(DateOnly Day, Candidate Candidate)> Rows, List<RefusedRow> Refused)>(StringComparer.Ordinal);
        var unplaced = new List<RefusedRow>();
        while (rows.MoveNext())
        {
            var row = rows.Current;
            string? Get(string name) => columns.TryGetValue(name, out var c) && row.Cells.TryGetValue(c, out var cell) && cell.Text.Trim() is { Length: > 0 } t ? Repair(t) : null;
            var shown = row.Cells.OrderBy(c => c.Key).Select(c => c.Value.Text).Where(t => t.Length > 0);
            string Text() => ImportFile.Clip(string.Join("; ", shown));
            // a row that is blank where every booking has something is the end of the sheet, not a booking
            if (Get(Amount) is null && Get(Started) is null && Get(Completed) is null && Get(Currency) is null) continue;

            var currency = Get(Currency)?.ToUpperInvariant();
            var key = KeyPrefix + (Get(Product) ?? "") + ":" + currency;
            try
            {
                if (currency is null) throw new ImportFile.Refusal(ImportFile.CurrencyMissing);
                if (!read.TryGetValue(key, out var account))
                {
                    if (accounts.Count == ImportFile.MaxAccounts) return Error.Invalid("import.too_many_accounts", $"The file holds more than {ImportFile.MaxAccounts} accounts.");
                    accounts.Add(key);
                    account = read[key] = (currency, [], []);
                }
                var state = (Get(State) ?? "").ToUpperInvariant();
                // a reverted or declined row never moved money; a state this reader does not know is refused, not guessed
                if (Reverted.Contains(state)) continue;
                var pending = Pending.Contains(state);
                if (!pending && !Done.Contains(state)) throw new ImportFile.Refusal(ImportFile.LineUnreadable);
                var started = ImportFile.Day(Get(Started), allowExcelSerial: true);
                var completed = ImportFile.Day(Get(Completed), allowExcelSerial: true);
                // the order of the file (and of the Kontostand) is the completed day
                var day = completed ?? started ?? throw new ImportFile.Refusal(ImportFile.DateMissing);
                var money = ImportFile.Money(ImportFile.NumberCell(Get(Amount)), ImportNumber.ThreeDigitTail.Decimal, currency);
                var fee = Get(Fee) is { } feeText ? ImportFile.Money(ImportFile.NumberCell(feeText), ImportNumber.ThreeDigitTail.Decimal, currency).Amount : 0m;
                var party = ImportFile.Clean(Get(Description) ?? "", BookingLimits.Counterparty);
                var kind = ImportFile.Clean(Get(Type) ?? "", BookingLimits.Purpose);
                var raw = JsonSerializer.SerializeToUtf8Bytes(new { row = titles.OrderBy(t => t.Key).Where(t => row.Cells.TryGetValue(t.Key, out var c) && c.Text.Length > 0).ToDictionary(t => t.Value, t => row.Cells[t.Key].Text), parts = Array.Empty<object>() });
                // the Kontostand is the balance after the row, with its fee taken; a pending row has none yet
                ReportedBalance? Reported(bool last) => last && !pending && day <= today && Get(Balance) is { } text
                    && ImportNumber.TryParse(ImportFile.NumberCell(text), ImportNumber.ThreeDigitTail.Decimal, out var figure) && Finance.Money.Of(figure, currency) is { Ok: true } balance ? new ReportedBalance(balance.Value, day) : null;
                // the bank books an amount and its fee as one booking, the amount minus the fee (the Kontostand steps by exactly that)
                var net = Finance.Money.Of(money.Amount - fee, currency);
                if (!net.Ok) throw new ImportFile.Refusal(ImportFile.AmountUnreadable);
                if (fee != 0) kind = ImportFile.Clean((kind.Length > 0 ? kind + " · " : "") + (german ? "Gebühr " : "fee ") + Finance.Pages.PlanText.Money(german, fee, currency), BookingLimits.Purpose);
                account.Rows.Add((day, new Candidate(key, null, started ?? completed, completed, net.Value, party, kind, pending ? Candidate.Pending : Candidate.Booked, null, Reported(true), raw)));
            }
            catch (ImportFile.Refusal r)
            {
                var refused = new RefusedRow(row.Line, r.Reason, Text());
                if (read.TryGetValue(key, out var account)) account.Refused.Add(refused); else unplaced.Add(refused);
            }
        }
        if (accounts.Count == 0) return unplaced.Count > 0 ? new[] { new SourceRows(KeyPrefix, Institution, null, null, [], null, unplaced) } : Error.Invalid("import.empty", "The statement holds no booking.");
        return accounts.Select(key =>
        {
            var (currency, list, refused) = read[key];
            // oldest first: the app writes the oldest row first, a file in the other order is turned round; a stable sort keeps a day's rows in the file's order
            if (list.Count > 1 && list[0].Day > list[^1].Day) list.Reverse();
            return new SourceRows(key, Institution + " " + currency, currency, null, [.. list.OrderBy(c => c.Day).Select(c => c.Candidate)], null,
                key == accounts[0] ? [.. refused, .. unplaced] : refused);
        }).ToArray();
    }

    /// <summary>A header as a name to look up: lower case, letters and digits only.</summary>
    private static string Norm(string header) => string.Concat(Repair(header).Trim().ToLowerInvariant().Where(char.IsLetterOrDigit));

    /// <summary>
    /// UTF-8 read as Windows-1252 or Latin-1 ("GebÃ¼hr") is turned back into the text it was; text that cannot have come that way, or that is no valid UTF-8 after the turn, stays as it is.
    /// </summary>
    internal static string Repair(string text)
    {
        if (!text.Any(c => c is 'Ã' or 'Â')) return text;
        try
        {
            var latin = CodePagesEncodingProvider.Instance.GetEncoding(1252, EncoderFallback.ExceptionFallback, DecoderFallback.ExceptionFallback)!;
            return new UTF8Encoding(false, throwOnInvalidBytes: true).GetString(latin.GetBytes(text));
        }
        catch (Exception e) when (e is EncoderFallbackException or DecoderFallbackException) { return text; }
    }
}
