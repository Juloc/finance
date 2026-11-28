using System.Buffers.Binary;
using System.Globalization;
using System.IO.Compression;
using System.Text;
using System.Text.Json;
using System.Xml;
using System.Xml.Linq;
using Base.Core;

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

    private static readonly XNamespace Main = "http://schemas.openxmlformats.org/spreadsheetml/2006/main";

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

    /// <summary>A row that was read: the account it belongs to and what a candidate needs; <see cref="Raw"/> is its cells by header name.</summary>
    private sealed record Booking(int Line, string Key, string Name, string? Last4, string? Id, DateOnly Day, Money Money, string Counterparty, string Purpose,
        string Category, string? SplitType, string? OriginalId, ReportedBalance? Balance, Dictionary<string, string?> Raw, string Text);

    /// <summary>A row refused, with the account it belongs to when it names one and the original it is a part of.</summary>
    private sealed record Refused(string? Key, string? OriginalId, RefusedRow Row);

    /// <summary>
    /// The accounts of the export with their rows, oldest first (the export is newest first). <paramref name="today"/> keeps the balance of a booking
    /// dated later (Finanzguru already shows announced debits) out of the balance check: the account does not have that balance yet.
    /// </summary>
    public static Result<IReadOnlyList<SourceRows>> Read(byte[] bytes, DateOnly today)
    {
        var sheet = Sheet(bytes);
        if (!sheet.Ok) return sheet.Error!;
        var rows = sheet.Value;
        if (rows.Count == 0) return Error.Invalid("import.empty", "The workbook is empty.");
        var headers = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var (column, (text, _)) in rows[0].Cells.Where(c => c.Value.Text.Trim().Length > 0))
            if (!headers.TryAdd(text.Trim(), column)) return Error.Invalid("import.columns_duplicate", $"The column '{text.Trim()}' stands twice.");
        if (Required.FirstOrDefault(h => !headers.ContainsKey(h)) is { } missing) return Error.Invalid("import.columns_missing", $"The Finanzguru column '{missing}' is missing.");

        var bookings = new List<Booking>();
        var refused = new List<Refused>();
        foreach (var row in rows.Skip(1))
        {
            string? Get(string header) => headers.TryGetValue(header, out var c) && row.Cells.TryGetValue(c, out var cell) && cell.Text.Trim() is { Length: > 0 } t ? t : null;
            bool IsNumber(string header) => headers.TryGetValue(header, out var c) && row.Cells.TryGetValue(c, out var cell) && cell.Number;
            var raw = headers.Keys.ToDictionary(h => h, Get, StringComparer.Ordinal);
            // a row that is blank where every booking has something is the end of the sheet, not a booking; a partly filled row is never skipped
            if (Get("Buchungs-ID") is null && Get("Betrag") is null && Get("Buchungstag") is null && Get("Waehrung") is null) continue;

            var (reference, name, currency) = (Get("Referenzkonto"), Get("Name Referenzkonto"), Get("Waehrung")?.ToUpperInvariant());
            // the account as FullWorth keyed it: the reference (an IBAN, spaces ignored), else the name with the currency
            var key = reference is not null ? ImportFile.SourceKey(reference) : name is not null ? ImportFile.SourceKey($"NAME:{name.ToUpperInvariant()}:{currency}") : null;
            var text = ImportFile.Clip(string.Join("; ", raw.Values.OfType<string>()));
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
                    string.Join(" / ", new[] { Get("Analyse-Hauptkategorie"), Get("Analyse-Unterkategorie") }.OfType<string>()),
                    split, Get("Referenz-Original-ID"), day <= today ? Balance(Get("Kontostand"), IsNumber("Kontostand"), money.Currency, day) : null, raw, text));
            }
            catch (ImportFile.Refusal r) { refused.Add(new(key, Get("Referenz-Original-ID"), new(row.Line, r.Reason, text))); }
        }

        var candidates = Splits(bookings, refused);
        // the accounts in the order the file names them; a row that names none is shown with the first one, since it belongs to no other
        var keys = bookings.Select(b => b.Key).Concat(refused.Select(r => r.Key).OfType<string>()).Distinct().ToArray();
        if (keys.Length == 0) return Error.Invalid("import.empty", "The workbook holds no booking.");
        return keys.Select(key =>
        {
            var first = bookings.FirstOrDefault(b => b.Key == key);
            return new SourceRows(key, first?.Name ?? "Finanzguru", first?.Money.Currency, first?.Last4,
                // oldest first: the export is newest first, and a stable sort by day keeps the file's order within a day reversed with it
                [.. candidates.Where(c => c.Booking.Key == key).Reverse().OrderBy(c => c.Booking.Day).Select(c => c.Candidate)], null,
                [.. refused.Where(r => r.Key == key || r.Key is null && key == keys[0]).Select(r => r.Row).OrderBy(r => r.Line)]);
        }).ToArray();
    }

    /// <summary>
    /// The split rules (inv. data 2.7): the parts (<c>Teilbuchung</c>, <c>Restbetrag</c>) of an <c>Original</c> become its split lines, never
    /// bookings of their own, and the ingest refuses the original when they do not add up to it. A part without its original, of another account
    /// or currency, is refused; an original is refused when it has no parts or one of them was refused, because its lines would be incomplete.
    /// </summary>
    private static List<(Booking Booking, Candidate Candidate)> Splits(List<Booking> bookings, List<Refused> refused)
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
            else refused.Add(new(part.Key, part.OriginalId, new(part.Line, reason, part.Text)));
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
                    refused.Add(new(b.Key, null, new(b.Line, lost ? Ingest.SplitMismatch : ImportFile.SplitNoParts, b.Text)));
                    continue;
                }
                lines = [.. own.Select(p => new CandidateLine(p.Money.Amount, p.Category.Length > 0 ? p.Category : p.Purpose))];
                rawParts.AddRange(own.Select(p => p.Raw));
            }
            var raw = JsonSerializer.SerializeToUtf8Bytes(new { row = b.Raw, parts = rawParts });
            candidates.Add((b, new Candidate(b.Key, b.Id, b.Day, null, b.Money, b.Counterparty, b.Purpose, Candidate.Booked, lines, b.Balance, raw)));
        }
        return candidates;
    }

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

    /// <summary>
    /// The rows of the first sheet with their cells, the shared strings filled in. The ZIP is checked before it is opened (the count of its entries
    /// in its end record) and every part while it is unpacked: never more than it declares, never more than 100 MB together, never compressed more
    /// than 100:1.
    /// </summary>
    private static Result<List<SheetRow>> Sheet(byte[] bytes)
    {
        try
        {
            var entries = Entries(bytes);
            if (entries == 0) return Error.Invalid("import.xlsx_invalid", "The file is not a readable workbook.");
            if (entries > MaxEntries) return Error.Invalid("import.zip_refused", $"The workbook has more than {MaxEntries} parts.");
            using var zip = new ZipArchive(new MemoryStream(bytes), ZipArchiveMode.Read);
            if (zip.Entries.Count > MaxEntries || zip.Entries.Sum(e => e.Length) > MaxUnpacked || zip.Entries.Any(e => e.Length > MaxRatio * e.CompressedLength))
                return Error.Invalid("import.zip_refused", "The workbook unpacks to more than it may.");
            // the first sheet as FullWorth found it: the first worksheet part by name (sheet1.xml); an export has one
            var sheet = zip.Entries.Where(e => e.FullName.StartsWith("xl/worksheets/", StringComparison.OrdinalIgnoreCase) && e.FullName.EndsWith(".xml", StringComparison.OrdinalIgnoreCase))
                .OrderBy(e => e.FullName.Length).ThenBy(e => e.FullName, StringComparer.OrdinalIgnoreCase).FirstOrDefault();
            if (sheet is null) return Error.Invalid("import.xlsx_invalid", "The file holds no worksheet.");

            var shared = new List<string>();
            if (zip.GetEntry("xl/sharedStrings.xml") is { } strings)
                foreach (var si in Elements(strings, "si"))
                    shared.Add(string.Concat(si.Descendants(Main + "t").Where(t => t.Parent?.Name != Main + "rPh").Select(t => t.Value)));

            var rows = new List<SheetRow>();
            foreach (var row in Elements(sheet, "row"))
            {
                if (rows.Count > ImportFile.MaxRows) return Error.Invalid("import.too_many_rows", $"The workbook has more than {ImportFile.MaxRows} rows.");
                var cells = new Dictionary<int, (string, bool)>();
                var column = 0;
                foreach (var c in row.Elements(Main + "c"))
                {
                    column = Column((string?)c.Attribute("r")) ?? column + 1;
                    var type = (string?)c.Attribute("t");
                    var value = c.Element(Main + "v")?.Value;
                    cells[column] = type switch
                    {
                        "inlineStr" => (string.Concat(c.Descendants(Main + "t").Select(t => t.Value)), false),
                        "s" => (int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var i) && i < shared.Count ? shared[i]
                            : throw new InvalidDataException("A cell names a shared string that does not exist."), false),
                        null or "n" => (value ?? "", true),
                        _ => (value ?? "", false),
                    };
                }
                rows.Add(new(int.TryParse((string?)row.Attribute("r"), NumberStyles.None, CultureInfo.InvariantCulture, out var n) ? n : rows.Count + 1, cells));
            }
            return rows;
        }
        catch (XmlException) { return Error.Invalid("import.xml_refused", "A part of the workbook cannot be read, or it holds a DTD."); }
        catch (InvalidDataException) { return Error.Invalid("import.xlsx_invalid", "The file is not a readable workbook."); }
    }

    /// <summary>
    /// The number of entries a ZIP says it has, read from its end record before <see cref="ZipArchive"/> reads the whole directory into memory;
    /// 0 when there is no end record, and the ZIP64 marker (an export never needs it) counts as too many.
    /// </summary>
    private static int Entries(byte[] bytes)
    {
        // the end record is 22 bytes plus a comment of at most 65 535, at the very end
        for (var i = bytes.Length - 22; i >= Math.Max(0, bytes.Length - 22 - ushort.MaxValue); i--)
            if (BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(i)) == 0x06054b50)
                return BinaryPrimitives.ReadUInt16LittleEndian(bytes.AsSpan(i + 10));
        return 0;
    }

    /// <summary>The elements of that name in a part, one at a time: a sheet of 100 000 rows is never one document in memory.</summary>
    private static IEnumerable<XElement> Elements(ZipArchiveEntry entry, string name)
    {
        using var xml = XmlReader.Create(new CappedStream(entry.Open(), entry.Length), ImportFile.Xml);
        while (!xml.EOF)
        {
            // ReadFrom moves past the element, onto whatever follows: reading on after it would skip a row that follows directly
            if (xml.NodeType == XmlNodeType.Element && xml.LocalName == name && xml.NamespaceURI == Main.NamespaceName) yield return (XElement)XNode.ReadFrom(xml);
            else xml.Read();
        }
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
