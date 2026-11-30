using System.Buffers.Binary;
using System.Globalization;
using System.IO.Compression;
using System.Text;
using System.Text.Json;
using System.Xml;
using Base.Core;
using Finance.Bookings;

namespace Finance.Imports;

/// <summary>
/// The reader of Finanzguru's export "Alle Buchungen" (.xlsx), ported from FullWorth's <c>FinanzguruWorkbookReader</c> and the split rules of its
/// <c>FinanzguruImportService</c>, without a package (CODE-02): <see cref="ZipArchive"/> and a streaming <see cref="XmlReader"/>. Only the first sheet
/// is read, its columns by name and never by position, so a reordered export cannot put an amount into the wrong field.
///
/// What changed from FullWorth: a row it cannot read refuses that row with a reason instead of the whole file; the day is read by
/// <see cref="ImportDate"/> and not by the culture of the server (inv. bank 8); a number cell is read as the invariant number OOXML stores, so "1.234"
/// there is 1.234 and not 1234 (P0-1); the ZIP is limited before anything in it is unpacked.
/// </summary>
public static class FinanzguruReader
{
    /// <summary>ZIP limits (ARCHITECTURE 5): an export has a handful of parts, so more, larger or far more compressed ones are an attack, not a file.</summary>
    private const int MaxEntries = 64, MaxRatio = 100;
    private const long MaxUnpacked = 100L * 1024 * 1024;

    /// <summary>The end record of the ZIP names the size of its directory; an export of a handful of parts has a few kilobytes of it, never more than this.</summary>
    private const int MaxDirectory = 64 * 1024;

    /// <summary>
    /// What one upload may make the reader hold: shared strings (a workbook of 100 000 rows has a few hundred thousand), their characters together,
    /// the cells of one row, and the characters of one cell. An export has about twenty columns and cells of a few hundred characters.
    /// </summary>
    private const int MaxSharedStrings = 600_000, MaxCellsPerRow = 200, MaxCellChars = 32_768;
    private const long MaxSharedChars = 24L * 1024 * 1024;

    private const string Main = "http://schemas.openxmlformats.org/spreadsheetml/2006/main";

    /// <summary>The columns every export has; a missing one refuses the file, because a row could not be read completely without it.</summary>
    private static readonly string[] Required =
    [
        "Buchungstag", "Betrag", "Waehrung", "Buchungs-ID", "Referenzkonto", "Name Referenzkonto", "Beguenstigter/Auftraggeber", "Verwendungszweck",
        "E-Ref", "Analyse-Hauptkategorie", "Analyse-Unterkategorie", "Analyse-Umbuchung", "Referenz-Original-ID", "Split-Typ",
    ];

    private const string Original = "Original";

    /// <summary>A part of a split: <c>Teilbuchung</c> or <c>Restbetrag</c>.</summary>
    private static bool IsPart(string? splitType) => splitType is "Teilbuchung" or "Restbetrag";

    /// <summary>A row of the sheet: its number and its cells by column, each with whether it is a number cell.</summary>
    private sealed record SheetRow(int Line, Dictionary<int, (string Text, bool Number)> Cells);

    /// <summary>
/// A row that was read: the account it belongs to and what a candidate needs. <see cref="Raw"/> (its cells by header name) and <see cref="Text"/> (how a
/// refusal shows it) are kept only for the parts and originals of a split, which are refused later; every other row is kept as its serialised
/// <see cref="RawJson"/> alone, so that its cells are not held until the end of the file.
/// </summary>
    private sealed record Booking(int Line, string Key, string Name, string? Last4, string? Id, DateOnly Day, Money Money, string Counterparty, string Purpose,
        string Category, string? SplitType, string? OriginalId, ReportedBalance? Balance, Dictionary<string, string?>? Raw, byte[]? RawJson, string? Text, string? Main, string? Sub, bool Transfer);

    /// <summary>A row refused, with the account it belongs to when it names one and the original it is a part of.</summary>
    private sealed record Refused(string? Key, string? OriginalId, RefusedRow Row);

    /// <summary>
    /// The accounts of the export with their rows, oldest first (the export is newest first). <paramref name="today"/> keeps the balance of a booking
    /// dated later (Finanzguru already shows announced debits) out of the balance check: the account does not have that balance yet.
    /// </summary>
    public static Result<IReadOnlyList<SourceRows>> Read(byte[] bytes, DateOnly today, IbanToken tokens)
    {
        var opened = Open(bytes);
        if (!opened.Ok) return opened.Error!;
        using var zip = opened.Value;
        try { return ReadRows(zip, today, tokens); }
        catch (XmlException) { return Error.Invalid("import.xml_refused", "A part of the workbook cannot be read, or it holds a DTD."); }
        catch (InvalidDataException) { return Error.Invalid("import.xlsx_invalid", "The file is not a readable workbook."); }
        catch (SheetRefused refused) { return refused.Error; }
    }

    /// <summary>
    /// Reads the sheet one row at a time and keeps only what a booking needs: a sheet of 100 000 rows held as cell tables, as it was, did not fit
    /// the heap the image allows (192 MB) and ended as an out-of-memory error.
    /// </summary>
    private static Result<IReadOnlyList<SourceRows>> ReadRows(ZipArchive zip, DateOnly today, IbanToken tokens)
    {
        using var rows = Rows(zip).GetEnumerator();
        if (!rows.MoveNext()) return Error.Invalid("import.empty", "The workbook is empty.");
        var headers = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var (column, (text, _)) in rows.Current.Cells.Where(c => c.Value.Text.Trim().Length > 0))
            if (!headers.TryAdd(text.Trim(), column)) return Error.Invalid("import.columns_duplicate", $"The column '{text.Trim()}' stands twice.");
        if (Required.FirstOrDefault(h => !headers.ContainsKey(h)) is { } missing) return Error.Invalid("import.columns_missing", $"The Finanzguru column '{missing}' is missing.");

        var bookings = new List<Booking>();
        // a file names a handful of categories over and over: one string each, not one per row (a row's text is held until the apply, and a file has 100 000)
        var pool = new Dictionary<string, string>(StringComparer.Ordinal);
        string? Pooled(string? text) => text is null ? null : pool.TryGetValue(text, out var one) ? one : pool[text] = text;
        var refused = new List<Refused>();
        var accounts = new List<string>();
        var known = new HashSet<string>(StringComparer.Ordinal);
        while (rows.MoveNext())
        {
            var row = rows.Current;
            string? Get(string header) => headers.TryGetValue(header, out var c) && row.Cells.TryGetValue(c, out var cell) && cell.Text.Trim() is { Length: > 0 } t ? t : null;
            bool IsNumber(string header) => headers.TryGetValue(header, out var c) && row.Cells.TryGetValue(c, out var cell) && cell.Number;
            var raw = headers.Keys.ToDictionary(h => h, Get, StringComparer.Ordinal);
            // a row that is blank where every booking has something is the end of the sheet, not a booking; a partly filled row is never skipped
            if (Get("Buchungs-ID") is null && Get("Betrag") is null && Get("Buchungstag") is null && Get("Waehrung") is null) continue;

            var (reference, name, currency) = (Get("Referenzkonto"), Get("Name Referenzkonto"), Get("Waehrung")?.ToUpperInvariant());
            // the account as FullWorth keyed it: the reference (an IBAN, spaces ignored), else the name with the currency
            var key = reference is not null ? tokens.Of(reference) : name is not null ? tokens.Of($"NAME:{name.ToUpperInvariant()}:{currency}") : null;
            if (key is not null && known.Add(key))
            {
                if (accounts.Count == ImportFile.MaxAccounts) return Error.Invalid("import.too_many_accounts", $"The file holds more than {ImportFile.MaxAccounts} accounts.");
                accounts.Add(key);
            }
            string Text() => ImportFile.Clip(string.Join("; ", raw.Values.OfType<string>()));
            try
            {
                if (key is null) throw new ImportFile.Refusal(ImportFile.NoAccount);
                // the export writes amounts as text in German (money: grouping) or as number cells, which OOXML stores invariant (a decimal mark only)
                var money = ImportFile.Money(Get("Betrag"), IsNumber("Betrag") ? ImportNumber.ThreeDigitTail.Decimal : ImportNumber.ThreeDigitTail.Grouping, currency);
                var day = ImportFile.Day(Get("Buchungstag"), allowExcelSerial: true) ?? throw new ImportFile.Refusal(ImportFile.DateMissing);
                var split = Get("Split-Typ");
                if (split is not null && split != Original && !IsPart(split)) throw new ImportFile.Refusal(ImportFile.SplitTypeUnknown);
                if (IsPart(split) && Get("Referenz-Original-ID") is null) throw new ImportFile.Refusal(ImportFile.SplitNoOriginal);
                bookings.Add(new(row.Line, key, name ?? (ImportFile.Last4(reference!) is { } l ? "…" + l : "Finanzguru"), reference is null ? null : ImportFile.Last4(reference),
                    Get("Buchungs-ID"), day, money, Get("Beguenstigter/Auftraggeber") ?? "", Get("Verwendungszweck") ?? "",
                    Pooled(string.Join(" / ", new[] { Get("Analyse-Hauptkategorie"), Get("Analyse-Unterkategorie") }.OfType<string>()))!,
                    split, Get("Referenz-Original-ID"), day <= today ? Balance(Get("Kontostand"), IsNumber("Kontostand"), money.Currency, day) : null,
                    split is null ? null : raw, split is null ? RawJson(raw, []) : null, split is null ? null : Text(),
                    Pooled(Get("Analyse-Hauptkategorie")), Pooled(Get("Analyse-Unterkategorie")), string.Equals(Get("Analyse-Umbuchung"), "ja", StringComparison.OrdinalIgnoreCase)));
            }
            catch (ImportFile.Refusal r) { refused.Add(new(key, Get("Referenz-Original-ID"), new(row.Line, r.Reason, Text()))); }
        }

        var candidates = Splits(bookings, refused, Pooled);
        // the accounts in the order the file names them; a row that names none is shown with the first one, since it belongs to no other
        if (accounts.Count == 0) return Error.Invalid("import.empty", "The workbook holds no booking.");
        var candidatesOf = candidates.GroupBy(c => c.Booking.Key, StringComparer.Ordinal).ToDictionary(g => g.Key, g => g.ToList(), StringComparer.Ordinal);
        var refusedOf = refused.GroupBy(r => r.Key ?? accounts[0], StringComparer.Ordinal).ToDictionary(g => g.Key, g => g.Select(r => r.Row).OrderBy(r => r.Line).ToArray(), StringComparer.Ordinal);
        var first = new Dictionary<string, Booking>(StringComparer.Ordinal);
        foreach (var booking in bookings) first.TryAdd(booking.Key, booking);
        return accounts.Select(key =>
        {
            var named = first.GetValueOrDefault(key);
            // oldest first: the export is newest first, and a stable sort by day keeps the file's order within a day reversed with it
            var rows = candidatesOf.GetValueOrDefault(key) ?? [];
            rows.Reverse();
            return new SourceRows(key, named?.Name ?? "Finanzguru", named?.Money.Currency, named?.Last4, [.. rows.OrderBy(c => c.Booking.Day).Select(c => c.Candidate)], null,
                refusedOf.GetValueOrDefault(key) ?? []);
        }).ToArray();
    }

    /// <summary>
    /// The split rules (inv. data 2.7): the parts (<c>Teilbuchung</c>, <c>Restbetrag</c>) of an <c>Original</c> become its split lines, never
    /// bookings of their own, and the ingest refuses the original when they do not add up to it. A part without its original, of another account
    /// or currency, is refused; an original is refused when it has no parts or one of them was refused, because its lines would be incomplete.
    /// </summary>
    private static List<(Booking Booking, Candidate Candidate)> Splits(List<Booking> bookings, List<Refused> refused, Func<string?, string?> pooled)
    {
        var originals = bookings.Where(b => b.SplitType == Original && b.Id is not null).GroupBy(b => b.Id!, StringComparer.Ordinal)
            .Where(g => g.Count() == 1).ToDictionary(g => g.Key, g => g.Single(), StringComparer.Ordinal);
        var parts = new Dictionary<string, List<Booking>>(StringComparer.Ordinal);
        foreach (var part in bookings.Where(b => IsPart(b.SplitType)))
        {
            var reason = !originals.TryGetValue(part.OriginalId!, out var original) ? ImportFile.SplitNoOriginal
                : part.Key != original.Key || part.Money.Currency != original.Money.Currency ? Ingest.SplitMismatch
                : null;
            if (reason is null) (parts.TryGetValue(part.OriginalId!, out var list) ? list : parts[part.OriginalId!] = []).Add(part);
            else refused.Add(new(part.Key, part.OriginalId, new(part.Line, reason, part.Text!)));
        }

        var candidates = new List<(Booking, Candidate)>();
        foreach (var b in bookings.Where(b => !IsPart(b.SplitType)))
        {
            IReadOnlyList<CandidateLine>? lines = null;
            var rawParts = new List<Dictionary<string, string?>>();
            if (b.SplitType == Original)
            {
                var own = b.Id is null ? [] : parts.GetValueOrDefault(b.Id) ?? [];
                var lost = b.Id is not null && refused.Any(r => r.OriginalId == b.Id);
                if (own.Count == 0 || lost)
                {
                    refused.Add(new(b.Key, null, new(b.Line, lost ? Ingest.SplitMismatch : ImportFile.SplitNoParts, b.Text!)));
                    continue;
                }
                lines = [.. own.Select(p => new CandidateLine(p.Money.Amount, ImportFile.Clean(p.Category.Length > 0 ? p.Category : p.Purpose, BookingLimits.Note), p.Main, p.Sub))];
                rawParts.AddRange(own.Select(p => p.Raw!));
            }
            // a booking without a split was serialised where it was read, so that its cells are not all kept until the end of the file
            var raw = b.RawJson ?? RawJson(b.Raw!, rawParts);
            candidates.Add((b, new Candidate(b.Key, b.Id, b.Day, null, b.Money, pooled(ImportFile.Clean(b.Counterparty, BookingLimits.Counterparty))!, pooled(ImportFile.Clean(b.Purpose, BookingLimits.Purpose))!,
                Candidate.Booked, lines, b.Balance, raw, b.Main, b.Sub, b.Transfer)));
        }
        return candidates;
    }

    /// <summary>The row as it stood in the file, without its empty cells: about a fifth of a row's cells are, and every row of a file of 100 000 is held in memory until it is applied.</summary>
    private static byte[] RawJson(Dictionary<string, string?> row, List<Dictionary<string, string?>> parts) =>
        JsonSerializer.SerializeToUtf8Bytes(new { row = Filled(row), parts = parts.Select(Filled) });

    private static Dictionary<string, string?> Filled(Dictionary<string, string?> row) => row.Where(c => c.Value is not null).ToDictionary(c => c.Key, c => c.Value);

    /// <summary>The <c>Kontostand</c> after a booking; an unreadable one is no figure, which the balance check then has to do without.</summary>
    private static ReportedBalance? Balance(string? text, bool number, string currency, DateOnly day)
    {
        try
        {
            return ImportNumber.TryParse(text, number ? ImportNumber.ThreeDigitTail.Decimal : ImportNumber.ThreeDigitTail.Grouping) is { } amount
                && Money.Of(amount, currency) is { Ok: true } money ? new ReportedBalance(money.Value, day) : null;
        }
        catch (FormatException) { return null; }
    }

    /// <summary>A refusal found while the sheet is read row by row, where a <see cref="Result{T}"/> cannot be returned.</summary>
    private sealed class SheetRefused(Error error) : Exception(error.Message)
    {
        public Error Error { get; } = error;
    }

    /// <summary>
    /// The ZIP, checked before anything in it is unpacked: its end record (the count of its entries, the size of its directory, where that stands),
    /// then never more than it declares, never more than 100 MB together, never compressed more than 100:1. The caller disposes it.
    /// </summary>
    private static Result<ZipArchive> Open(byte[] bytes)
    {
        try
        {
            if (EndRecord(bytes) is not { } end || end.Entries == 0) return Error.Invalid("import.xlsx_invalid", "The file is not a readable workbook.");
            if (end.Entries > MaxEntries || end.Size > MaxDirectory) return Error.Invalid("import.zip_refused", $"The workbook has more than {MaxEntries} parts.");
            // the directory must end where the end record starts: else it is not where it says, and reading it would go by the file's say-so alone
            if (end.Start + end.Size != end.At) return Error.Invalid("import.xlsx_invalid", "The file is not a readable workbook.");
            var zip = new ZipArchive(new MemoryStream(bytes), ZipArchiveMode.Read);
            if (zip.Entries.Count > MaxEntries || zip.Entries.Sum(e => e.Length) > MaxUnpacked || zip.Entries.Any(e => e.Length > MaxRatio * e.CompressedLength))
            {
                zip.Dispose();
                return Error.Invalid("import.zip_refused", "The workbook unpacks to more than it may.");
            }
            return zip;
        }
        catch (InvalidDataException) { return Error.Invalid("import.xlsx_invalid", "The file is not a readable workbook."); }
    }

    /// <summary>
    /// The first sheet's rows with their cells, the shared strings filled in, one row at a time and one cell at a time (no document is ever held). The
    /// columns of a row beyond the last one of the header row are dropped, since a row cannot say more than its header names.
    /// </summary>
    private static IEnumerable<SheetRow> Rows(ZipArchive zip)
    {
        // the first sheet as FullWorth found it: the first worksheet part by name (sheet1.xml); an export has one
        var sheet = zip.Entries.Where(e => e.FullName.StartsWith("xl/worksheets/", StringComparison.OrdinalIgnoreCase) && e.FullName.EndsWith(".xml", StringComparison.OrdinalIgnoreCase))
            .OrderBy(e => e.FullName.Length).ThenBy(e => e.FullName, StringComparer.OrdinalIgnoreCase).FirstOrDefault()
            ?? throw new SheetRefused(Error.Invalid("import.xlsx_invalid", "The file holds no worksheet."));
        var shared = SharedStrings(zip);

        using var xml = Part(sheet);
        var (count, lastColumn) = (0, int.MaxValue);
        while (xml.Read())
        {
            if (xml.NodeType != XmlNodeType.Element || xml.LocalName != "row" || xml.NamespaceURI != Main) continue;
            if (count++ > ImportFile.MaxRows) throw new SheetRefused(Error.Invalid("import.too_many_rows", $"The workbook has more than {ImportFile.MaxRows} rows."));
            var number = int.TryParse(xml.GetAttribute("r"), NumberStyles.None, CultureInfo.InvariantCulture, out var n) ? n : count;
            var cells = new Dictionary<int, (string, bool)>();
            if (!xml.IsEmptyElement)
            {
                var (depth, column, seen) = (xml.Depth, 0, 0);
                while (xml.Read() && xml.Depth > depth)
                {
                    if (xml.NodeType != XmlNodeType.Element || xml.LocalName != "c" || xml.NamespaceURI != Main) continue;
                    if (++seen > MaxCellsPerRow) throw new SheetRefused(Error.Invalid("import.zip_refused", "A row of the workbook has more cells than it may."));
                    column = Column(xml.GetAttribute("r")) ?? column + 1;
                    var type = xml.GetAttribute("t");
                    using var cell = xml.ReadSubtree();
                    var (value, inline) = Cell(cell);
                    if (column > lastColumn) continue;
                    cells[column] = type switch
                    {
                        "inlineStr" => (inline ?? "", false),
                        "s" => (int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var i) && i < shared.Count ? shared[i]
                            : throw new InvalidDataException("A cell names a shared string that does not exist."), false),
                        null or "n" => (value ?? "", true),
                        _ => (value ?? "", false),
                    };
                }
            }
            if (count == 1) lastColumn = cells.Count == 0 ? 0 : cells.Keys.Max();
            yield return new(number, cells);
        }
    }

    /// <summary>The value (<c>v</c>) and the inline text (<c>is</c>) of a cell, read from the sub-reader of that cell.</summary>
    private static (string? Value, string? Inline) Cell(XmlReader cell)
    {
        string? value = null, inline = null;
        while (!cell.EOF)
        {
            if (cell.NodeType == XmlNodeType.Element && cell.NamespaceURI == Main && cell.LocalName == "v") value = Text(cell);
            else if (cell.NodeType == XmlNodeType.Element && cell.NamespaceURI == Main && cell.LocalName == "is") inline = Text(cell);
            else cell.Read();
        }
        return (value, inline);
    }

    /// <summary>
    /// The shared strings, read one at a time. The count and the characters together are limited: a workbook is read for its 100 000
    /// rows, and its table of strings must not be what fills the memory.
    /// </summary>
    private static List<string> SharedStrings(ZipArchive zip)
    {
        if (zip.GetEntry("xl/sharedStrings.xml") is not { } entry) return [];
        var strings = new List<string>();
        long chars = 0;
        using var xml = Part(entry);
        // Text leaves the reader behind the element, on whatever follows: reading on after it would skip a string that follows directly
        while (!xml.EOF)
        {
            if (xml.NodeType != XmlNodeType.Element || xml.LocalName != "si" || xml.NamespaceURI != Main) { xml.Read(); continue; }
            var text = Text(xml);
            chars += text.Length;
            if (strings.Count >= MaxSharedStrings || chars > MaxSharedChars) throw new SheetRefused(Error.Invalid("import.zip_refused", "The workbook holds more text than it may."));
            strings.Add(text);
        }
        return strings;
    }

    /// <summary>
    /// The text of the element the reader stands on: all its <c>t</c> pieces (a rich text has several), without the phonetic ones (<c>rPh</c>) and
    /// without the markup, or the content of a <c>v</c>. At most <see cref="MaxCellChars"/>. Leaves the reader behind the element.
    /// </summary>
    private static string Text(XmlReader xml)
    {
        var text = new StringBuilder();
        var depth = xml.Depth;
        if (xml.IsEmptyElement) { xml.Read(); return ""; }
        var buffer = new char[1024];
        // a v holds its text directly; si and is hold it in t elements, between which only markup and white space stand
        var inText = xml.LocalName == "v";
        xml.Read();
        while (xml.Depth > depth && !xml.EOF)
        {
            if (xml.NodeType == XmlNodeType.Element && xml.LocalName == "rPh") xml.Skip();
            else if (xml.NodeType == XmlNodeType.Element && xml.LocalName == "t") { inText = !xml.IsEmptyElement; xml.Read(); }
            else if (xml.NodeType == XmlNodeType.EndElement && xml.LocalName == "t") { inText = false; xml.Read(); }
            else if (inText && xml.NodeType is XmlNodeType.Text or XmlNodeType.CDATA or XmlNodeType.Whitespace or XmlNodeType.SignificantWhitespace)
            {
                int n;
                while ((n = xml.ReadValueChunk(buffer, 0, buffer.Length)) > 0)
                    if (text.Append(buffer, 0, n).Length > MaxCellChars) throw new SheetRefused(Error.Invalid("import.zip_refused", "A cell of the workbook holds more text than it may."));
                xml.Read();
            }
            else xml.Read();
        }
        // now on the end tag of the element: step past it
        xml.Read();
        return text.ToString();
    }

    private static XmlReader Part(ZipArchiveEntry entry) => XmlReader.Create(new CappedStream(entry.Open(), entry.Length), ImportFile.Xml);

    /// <summary>What the end record of a ZIP says: its entries, the size of its directory and where that starts, and where the end record itself stands.</summary>
    private readonly record struct End(int Entries, long Size, long Start, int At);

    /// <summary>The end record of a ZIP, read before <see cref="ZipArchive"/> reads the whole directory into memory; null when there is none. ZIP64 (which an export never needs) has marker values that no limit lets through.</summary>
    private static End? EndRecord(byte[] bytes)
    {
        // the end record is 22 bytes plus a comment of at most 65 535, at the very end
        for (var i = bytes.Length - 22; i >= Math.Max(0, bytes.Length - 22 - ushort.MaxValue); i--)
            if (BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(i)) == 0x06054b50)
                return new(BinaryPrimitives.ReadUInt16LittleEndian(bytes.AsSpan(i + 10)), BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(i + 12)), BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(i + 16)), i);
        return null;
    }

    /// <summary>The column of a cell reference ("C7" is 3).</summary>
    private static int? Column(string? reference)
    {
        var column = 0;
        foreach (var c in (reference ?? "").TakeWhile(char.IsAsciiLetter)) column = column * 26 + char.ToUpperInvariant(c) - 'A' + 1;
        return column == 0 || column > 16384 ? null : column;
    }

    /// <summary>A part of the ZIP as it is unpacked, refused as soon as it gives more bytes than its entry declares: the declared size is what the limits checked.</summary>
    private sealed class CappedStream(Stream inner, long max) : Stream
    {
        private long _read;

        public override int Read(byte[] buffer, int offset, int count) => Count(inner.Read(buffer, offset, count));
        public override int Read(Span<byte> buffer) => Count(inner.Read(buffer));

        private int Count(int n) => (_read += n) > max ? throw new InvalidDataException("A part of the ZIP is larger than it declares.") : n;

        protected override void Dispose(bool disposing)
        {
            if (disposing) inner.Dispose();
            base.Dispose(disposing);
        }

        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override void Flush() { }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }
}
