using System.Security.Cryptography;
using System.Text;
using Base.Core;
using Finance.Bookings;

namespace Finance.Imports;

/// <summary>A CSV file split into its records: how it was decoded and separated, the header, and every record after it with its number in the file.</summary>
/// <param name="Fingerprint">The bank's layout: a hash of the header cells, the source key under which the roles and the account are remembered.</param>
public sealed record CsvTable(string Encoding, char Separator, IReadOnlyList<string> Headers, IReadOnlyList<(int Line, string Text)> Records, string Fingerprint);

/// <summary>
/// The reader of a bank's CSV export (ARCHITECTURE 5), ported from FullWorth's <c>ImportTabularFile</c> with cp1252 added. A CSV has no fixed columns:
/// the person says what each one is (<see cref="Roles"/>), proposed from the header names, and the choice is remembered for that layout.
/// </summary>
public static class CsvReader
{
    public const string BookingDay = "booking_day", ValueDay = "value_day", Counterparty = "counterparty", Purpose = "purpose", Amount = "amount",
        Currency = "currency", Ignore = "ignore";

    /// <summary>The roles a column can have; every role but the purpose (which may be several columns) and "not used" stands at most once.</summary>
    public static readonly string[] Roles = [BookingDay, ValueDay, Counterparty, Purpose, Amount, Currency, Ignore];

    /// <summary>The header names a role is proposed for, lower case with letters and digits only (FullWorth's aliases, inv. bank 8, plus the value day).</summary>
    private static readonly (string Role, string[] Names)[] Aliases =
    [
        (BookingDay, ["buchungstag", "buchungsdatum", "datum", "bookingdate", "date"]),
        (ValueDay, ["valuta", "valutadatum", "wertstellung", "valuedate"]),
        (Counterparty, ["empfänger", "empfaenger", "zahlungsempfänger", "beguenstigterauftraggeber", "begünstigterauftraggeber", "auftraggeber", "name", "counterparty", "payee", "merchant", "gegenpartei"]),
        (Purpose, ["verwendungszweck", "zweck", "text", "purpose", "description", "memo"]),
        (Amount, ["betrag", "umsatz", "amount", "value"]),
        (Currency, ["währung", "waehrung", "currency"]),
    ];

    /// <summary>
    /// A header (and a record the column step shows) has at most this many cells (IMP-2: the page writes a select per header, and a file of separators would be
    /// millions of them). The same as a row of a workbook.
    /// </summary>
    public const int MaxColumns = 200;

    /// <summary>A cell of the header or of a record the column step shows is at most this long (IMP-2); the same as a cell of a workbook.</summary>
    public const int MaxCellChars = 32_768;

    /// <summary>How many records the column step shows besides the header; each is checked against the two limits above.</summary>
    public const int PreviewRows = 10;

    /// <summary>The records of a file. The first is the header; a file without a record after it, or with more than <see cref="ImportFile.MaxRows"/>, is refused.</summary>
    public static Result<CsvTable> Table(byte[] bytes)
    {
        var (text, encoding) = ImportFile.Decode(bytes);
        if (SplitRecords(text) is not { } records) return Error.Invalid("import.too_many_rows", $"The file has more than {ImportFile.MaxRows} rows.");
        var data = records.Select((record, i) => (Line: i + 1, Text: record)).Skip(1).Where(r => !string.IsNullOrWhiteSpace(r.Text)).ToArray();
        if (data.Length == 0) return Error.Invalid("import.empty", "The file holds no booking.");
        // the separator that the header uses most often, as FullWorth did: a header names its columns and rarely holds one of the others
        var separator = new[] { ';', ',', '\t' }.OrderByDescending(s => records[0].Count(c => c == s)).First();
        // the limits are checked before the cells are built: a header of millions of separators must not become a list of millions of strings
        if (Cells(records[0], separator, MaxColumns, MaxCellChars) is not { } headers) return TooWide();
        foreach (var (_, rowText) in data.Take(PreviewRows))
            if (Cells(rowText, separator, MaxColumns, MaxCellChars) is null) return TooWide();
        var fingerprint = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(string.Join('\n', headers))))[..32];
        return new CsvTable(encoding, separator, headers, data, fingerprint);
    }

    private static Error TooWide() =>
        Error.Invalid("import.too_wide", $"The file has more than {MaxColumns} columns or a cell longer than {MaxCellChars} characters.");

    /// <summary>The roles proposed for the headers: the first column whose name fits a role gets it, every other column is not used.</summary>
    public static string[] Propose(IReadOnlyList<string> headers)
    {
        var roles = headers.Select(_ => Ignore).ToArray();
        foreach (var (role, names) in Aliases)
        {
            var index = Enumerable.Range(0, headers.Count).FirstOrDefault(i => roles[i] == Ignore && names.Contains(Norm(headers[i])), -1);
            if (index >= 0) roles[index] = role;
        }
        return roles;
    }

    private static string Norm(string header) => string.Concat(header.Trim().ToLowerInvariant().Where(char.IsLetterOrDigit));

    /// <summary>
    /// The rows of the table as candidates for one account, by the roles the person chose (checked by the caller: one per column, one amount, a day).
    /// Without a currency column every amount is in <paramref name="accountCurrency"/>; with one, an empty cell refuses its row.
    /// </summary>
    public static SourceRows Rows(CsvTable table, IReadOnlyList<string> roles, string accountCurrency)
    {
        int[] Columns(string role) => [.. Enumerable.Range(0, roles.Count).Where(i => roles[i] == role)];
        var (booking, value, party, purpose, amount, currency) =
            (Columns(BookingDay), Columns(ValueDay), Columns(Counterparty), Columns(Purpose), Columns(Amount)[0], Columns(Currency));
        var candidates = new List<Candidate>();
        var refused = new List<RefusedRow>();
        foreach (var (line, text) in table.Records)
        {
            var cells = Cells(text, table.Separator);
            try
            {
                // more cells than the header names means a separator inside an unquoted cell: which cell is which would be a guess
                if (cells.Count > table.Headers.Count) throw new ImportFile.Refusal(ImportFile.ColumnsMismatch);
                string Cell(int i) => i < cells.Count ? cells[i] : "";
                var bookingDay = booking.Length == 0 ? null : ImportFile.Day(Cell(booking[0]));
                var valueDay = value.Length == 0 ? null : ImportFile.Day(Cell(value[0]));
                if (bookingDay is null && valueDay is null) throw new ImportFile.Refusal(ImportFile.DateMissing);
                var money = ImportFile.Money(Cell(amount), ImportNumber.ThreeDigitTail.Grouping, currency.Length == 0 ? accountCurrency : Cell(currency[0]));
                candidates.Add(new(table.Fingerprint, null, bookingDay, valueDay, money,
                    ImportFile.Clean(party.Length == 0 ? "" : Cell(party[0]), BookingLimits.Counterparty),
                    ImportFile.Clean(string.Join(' ', purpose.Select(Cell).Where(p => p.Length > 0)), BookingLimits.Purpose), Candidate.Booked, null, null, Encoding.UTF8.GetBytes(text)));
            }
            catch (ImportFile.Refusal r) { refused.Add(new(line, r.Reason, ImportFile.Clip(text))); }
        }
        // oldest first, as the ingest expects; a stable sort keeps the file's order within a day
        return new(table.Fingerprint, "CSV", accountCurrency, null, [.. candidates.OrderBy(c => c.Day)], null, refused);
    }

    /// <summary>
    /// Records, not lines: a line break inside a quoted cell belongs to the value. A doubled quote is a quote in the value and must not turn the
    /// quoting off, or the record falls apart exactly there (both happened in FullWorth's second reader).
    /// </summary>
    private static List<string>? SplitRecords(string text)
    {
        var records = new List<string>();
        var filled = 0;
        var builder = new StringBuilder();
        var quoted = false;
        for (var i = 0; i < text.Length; i++)
        {
            var c = text[i];
            if (c == '"')
            {
                if (quoted && i + 1 < text.Length && text[i + 1] == '"') { builder.Append("\"\""); i++; continue; }
                quoted = !quoted;
                builder.Append(c);
            }
            else if (c is ('\n' or '\r') && !quoted)
            {
                if (c == '\r' && i + 1 < text.Length && text[i + 1] == '\n') i++;
                if (!Add(records, builder, ref filled)) return null;
            }
            else builder.Append(c);
        }
        if (builder.Length > 0 && !Add(records, builder, ref filled)) return null;
        return records;
    }

    /// <summary>Takes the record in the builder; false once there are more records than a file may have (the header is the first, blank ones do not count).</summary>
    private static bool Add(List<string> records, StringBuilder builder, ref int filled)
    {
        var record = builder.ToString();
        builder.Clear();
        records.Add(record);
        return records.Count == 1 || string.IsNullOrWhiteSpace(record) || ++filled <= ImportFile.MaxRows;
    }

    /// <summary>The cells of a record, unquoted and trimmed.</summary>
    public static List<string> Cells(string record, char separator) => Cells(record, separator, int.MaxValue, int.MaxValue)!;

    /// <summary>The cells of a record; null once it has more than <paramref name="maxCells"/> cells or one is longer than <paramref name="maxChars"/>, before they are all built.</summary>
    private static List<string>? Cells(string record, char separator, int maxCells, int maxChars)
    {
        var cells = new List<string>();
        var builder = new StringBuilder();
        var quoted = false;
        for (var i = 0; i < record.Length; i++)
        {
            var c = record[i];
            if (c == '"')
            {
                if (quoted && i + 1 < record.Length && record[i + 1] == '"') { builder.Append('"'); i++; }
                else quoted = !quoted;
            }
            else if (c == separator && !quoted)
            {
                if (cells.Count + 1 >= maxCells) return null;
                cells.Add(builder.ToString().Trim());
                builder.Clear();
            }
            else builder.Append(c);
            if (builder.Length > maxChars) return null;
        }
        cells.Add(builder.ToString().Trim());
        return cells;
    }
}
