using System.Buffers;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using Base.Core;
using Finance.Jobs;
using Base.Data;
using Base.Web;
using Base.Web.Settings;
using Finance.Rates;
using Npgsql;

namespace Finance.Export;

/// <summary>What an export wrote: the rows of every file and how many bytes the ZIP has (the audit names these, never an amount or a name).</summary>
public sealed record ExportResult(IReadOnlyDictionary<string, long> Rows, long Bytes);

/// <summary>
/// Writes the export of one person (ARCHITECTURE 18.1, 18.3): <b>a ZIP as a stream, never kept</b>, of one NDJSON file per kind, the merchants' pictures, two CSVs for people, a README and, <b>last</b>, the manifest
/// with every file's rows and SHA-256, so a ZIP that was cut short has no manifest and no reader takes it for complete. The whole export reads in one <c>repeatable read, read only</c> transaction, so the file is
/// one consistent picture even while a sync writes, and the transaction stays open for <see cref="ExportLimits.MaxExport"/> at most. Every statement names the person (DATA-03); nothing of a share is in it.
/// </summary>
public sealed class ExportWriter(NpgsqlDataSource db, TimeProvider time, SettingsStore settings, ReportCurrency report, AppInfo app, ExportLimits limits)
{
    public const string Format = "finanzen-export";
    /// <summary>The version of the format (docs/EXPORT-FORMAT.md): 2 since the kind <c>savings_goals</c>, 3 since <c>savings_goal_steps</c>, 4 since <c>hint_answers</c>, 5 since <c>planned_payments</c> and <c>contract_changes_ahead</c>, 6 since <c>card_statements</c> and <c>card_statement_rows</c>, 10 since <c>transfer_plans</c> and <c>transfer_plan_parts</c>, 11 since <c>booking_ratings</c>, 12 since <c>keep_contracts</c> of a planned transfer; a build that reads less refuses such a file as too new, never half reads it.</summary>
    public const int Version = 12;

    private static readonly JsonWriterOptions Pretty = new() { Indented = true, Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    public async Task<Result<ExportResult>> WriteAsync(Guid userId, Stream output, CancellationToken ct, JobProgress? progress = null)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(limits.MaxExport);
        var counting = new CountingStream(output);
        var written = new List<FileFact>();
        var rows = new Dictionary<string, long>();
        try
        {
            var language = await LanguageAsync(userId, ct);
            var currency = await report.ResolveAsync(userId, null, ct);
            await using var conn = await db.OpenConnectionAsync(timeout.Token);
            await using var tx = await conn.BeginTransactionAsync(System.Data.IsolationLevel.RepeatableRead, timeout.Token);
            await conn.ExecAsync(tx, "set transaction read only", timeout.Token);
            using (var zip = new ZipArchive(counting, ZipArchiveMode.Create, leaveOpen: true))
            {
                var buffer = new ArrayBufferWriter<byte>(4096);
                var kinds = ExportKinds.Everything.ToList();
                foreach (var kind in kinds)
                {
                    progress?.Step("kinds", rows.Count + 1, kinds.Count);
                    var count = await WriteKindAsync(zip, conn, tx, userId, kind, buffer, written, timeout.Token);
                    rows[kind.Name] = count;
                }
                await WritePicturesAsync(zip, conn, tx, userId, written, timeout.Token);
                await WriteCsvAsync(zip, conn, tx, userId, language, written, timeout.Token);
                Text(zip, "README.txt", Readme(language), "readme", written);
                WriteManifest(zip, written, language, currency);
            }
            await tx.RollbackAsync(CancellationToken.None);
            return new ExportResult(rows, counting.Count);
        }
        catch (OperationCanceledException) when (timeout.IsCancellationRequested && !ct.IsCancellationRequested)
        {
            return Error.Conflict("export.too_slow", "The export took too long and was cut.");
        }
    }

    private async Task<string> LanguageAsync(Guid userId, CancellationToken ct) =>
        (await settings.GetAllAsync(userId, ct)).TryGetValue("lang", out var json) && JsonSerializer.Deserialize<string>(json) == "en" ? "en" : "de";

    private sealed record FileFact(string Name, string Kind, long Rows, string Sha256);

    /// <summary>One data file: the rows of the kind as NDJSON, sorted, with the count and the hash of exactly the bytes that were written.</summary>
    private static async Task<long> WriteKindAsync(ZipArchive zip, NpgsqlConnection conn, NpgsqlTransaction tx, Guid userId, Kind kind, ArrayBufferWriter<byte> buffer, List<FileFact> written, CancellationToken ct)
    {
        var entry = zip.CreateEntry(kind.File, CompressionLevel.Fastest);
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        long count = 0;
        await using (var stream = entry.Open())
        {
            await using var cmd = conn.Cmd(tx, ExportRows.Select(kind) + ExportRows.OrderBy(kind), userId);
            await using var r = await cmd.ExecuteReaderAsync(ct);
            while (await r.ReadAsync(ct))
            {
                ExportRows.Write(kind, ExportRows.Read(kind, r), buffer);
                var span = buffer.WrittenSpan;
                hash.AppendData(span);
                stream.Write(span);
                count++;
            }
        }
        written.Add(new(kind.File, kind.Name, count, Convert.ToHexStringLower(hash.GetHashAndReset())));
        return count;
    }

    /// <summary>The merchants' pictures the person chose or fetched are their content (DECISIONS.md): each is a file of its own, named by its merchant, as it was kept.</summary>
    private static async Task WritePicturesAsync(ZipArchive zip, NpgsqlConnection conn, NpgsqlTransaction tx, Guid userId, List<FileFact> written, CancellationToken ct)
    {
        await using var cmd = conn.Cmd(tx, "select merchant_id, content_type, bytes from merchant_pictures where user_id = $1 order by merchant_id", userId);
        await using var r = await cmd.ExecuteReaderAsync(ct);
        while (await r.ReadAsync(ct))
        {
            var bytes = r.GetFieldValue<byte[]>(2);
            var name = $"pictures/{r.GetGuid(0):D}.{Extension(r.GetString(1))}";
            var entry = zip.CreateEntry(name, CompressionLevel.NoCompression);
            await using (var stream = entry.Open()) stream.Write(bytes);
            written.Add(new(name, "picture", 1, Convert.ToHexStringLower(SHA256.HashData(bytes))));
        }
    }

    public static string Extension(string contentType) => contentType switch { "image/png" => "png", "image/jpeg" => "jpg", _ => "webp" };

    /// <summary>The two files for people (ARCHITECTURE 18.5): a spreadsheet opens them. Nothing reads them back; the restore reads <c>data/</c> only.</summary>
    private static async Task WriteCsvAsync(ZipArchive zip, NpgsqlConnection conn, NpgsqlTransaction tx, Guid userId, string language, List<FileFact> written, CancellationToken ct)
    {
        var de = language == "de";
        await Csv(zip, "csv/bookings.csv", "csv_bookings", de ? ["Tag", "Konto", "Gegenpartei", "Zweck", "Betrag", "Währung", "Kategorie", "Händler", "Notiz", "Status", "Ignoriert", "Kennung"]
                : ["Day", "Account", "Counterparty", "Purpose", "Amount", "Currency", "Category", "Merchant", "Note", "Status", "Ignored", "Id"],
            conn.Cmd(tx,
                """
                select to_char(b.day, 'YYYY-MM-DD'), a.name, b.counterparty, b.purpose, b.amount::text, b.currency, c.name, m.name, b.note, b.status, b.is_ignored::text, b.id::text
                from bookings b join accounts a on a.id = b.account_id and a.user_id = b.user_id
                left join categories c on c.id = b.category_id and c.user_id = b.user_id left join merchants m on m.id = b.merchant_id and m.user_id = b.user_id
                where b.user_id = $1 order by b.id
                """, userId), [4], written, ct);
        await Csv(zip, "csv/balances.csv", "csv_balances", de ? ["Tag", "Konto", "Betrag", "Währung", "Art", "Quelle", "Notiz", "Kennung"] : ["Day", "Account", "Amount", "Currency", "Type", "Source", "Note", "Id"],
            conn.Cmd(tx,
                """
                select to_char(x.as_of, 'YYYY-MM-DD'), a.name, x.amount::text, x.currency, x.type, x.source, x.note, x.id::text
                from balances x join accounts a on a.id = x.account_id and a.user_id = x.user_id where x.user_id = $1 order by x.id
                """, userId), [2], written, ct);
    }

    /// <summary>One CSV: the header, then every row of the command; <paramref name="numbers"/> are the columns that are written as numbers (from a <see cref="decimal"/>), every other as text through <see cref="CsvCell.Safe"/>.</summary>
    private static async Task Csv(ZipArchive zip, string name, string kind, string[] header, NpgsqlCommand cmd, int[] numbers, List<FileFact> written, CancellationToken ct)
    {
        var entry = zip.CreateEntry(name, CompressionLevel.Fastest);
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        long count = 0;
        void Put(Stream s, ReadOnlySpan<byte> bytes) { hash.AppendData(bytes); s.Write(bytes); }
        await using (var stream = entry.Open())
        {
            Put(stream, CsvCell.Mark);
            Put(stream, Encoding.UTF8.GetBytes(CsvCell.Line(header.Select(CsvCell.Safe))));
            await using (cmd)
            await using (var r = await cmd.ExecuteReaderAsync(ct))
                while (await r.ReadAsync(ct))
                {
                    var cells = new string[r.FieldCount];
                    for (var i = 0; i < cells.Length; i++) cells[i] = numbers.Contains(i) ? CsvCell.Number(r.IsDBNull(i) ? null : r.GetString(i)) : CsvCell.Safe(r.IsDBNull(i) ? null : r.GetString(i));
                    Put(stream, Encoding.UTF8.GetBytes(CsvCell.Line(cells)));
                    count++;
                }
        }
        written.Add(new(name, kind, count, Convert.ToHexStringLower(hash.GetHashAndReset())));
    }

    private static void Text(ZipArchive zip, string name, string text, string kind, List<FileFact> written)
    {
        var bytes = Encoding.UTF8.GetBytes(text);
        using (var stream = zip.CreateEntry(name, CompressionLevel.Fastest).Open()) stream.Write(bytes);
        written.Add(new(name, kind, 1, Convert.ToHexStringLower(SHA256.HashData(bytes))));
    }

    /// <summary>The manifest, written last (ARCHITECTURE 18.1): what the file is, who made it, every file with its rows and its hash, and what was left out and why.</summary>
    private void WriteManifest(ZipArchive zip, List<FileFact> files, string language, string currency)
    {
        using var stream = zip.CreateEntry("manifest.json", CompressionLevel.Fastest).Open();
        using var w = new Utf8JsonWriter(stream, Pretty);
        w.WriteStartObject();
        w.WriteString("format", Format);
        w.WriteNumber("version", Version);
        w.WriteString("app", app.Id);
        w.WriteString("appVersion", app.Version);
        w.WriteString("baseVersion", app.BaseVersion);
        w.WriteString("createdAt", time.GetUtcNow().UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", System.Globalization.CultureInfo.InvariantCulture));
        w.WriteString("reportCurrency", currency);
        w.WriteString("language", language);
        w.WriteStartArray("files");
        foreach (var f in files)
        {
            w.WriteStartObject();
            w.WriteString("name", f.Name);
            w.WriteString("kind", f.Kind);
            w.WriteNumber("rows", f.Rows);
            w.WriteString("sha256", f.Sha256);
            w.WriteEndObject();
        }
        w.WriteEndArray();
        w.WriteStartArray("notExported");
        foreach (var (code, what) in ExportKinds.NotExported())
        {
            w.WriteStartObject();
            w.WriteString("code", code);
            w.WriteStartArray("what");
            foreach (var x in what) w.WriteStringValue(x);
            w.WriteEndArray();
            w.WriteEndObject();
        }
        w.WriteEndArray();
        w.WriteEndObject();
    }

    private static string Readme(string language) => language == "en"
        ? """
          Finanzen export
          ===============

          This file holds all your data of Finanzen, written by Finanzen itself. It is one ZIP.

          manifest.json     what the file is: the format and its version, when it was made, and every file with its number of rows and its SHA-256.
          data/*.ndjson     your data, one kind per file (accounts, bookings, categories, ...), one JSON object per line, sorted by id.
                            Amounts are texts with the digits the database holds; days are YYYY-MM-DD; times are UTC with a Z.
          history/*.ndjson  what happened (import runs, your own audit entries). It is a record; a restore does not read it back.
          pictures/         the pictures of your merchants, as they were kept.
          csv/*.csv         bookings and balances for a spreadsheet (separator ;, UTF-8). Nothing reads these back.

          What is not in the file: bank connections and their keys, the bank's raw data, the tokens of IBANs, shares, hints you hid, and the sign-in
          of your account. After a restore you connect your banks again. The list is in manifest.json under notExported.

          To read it back: Settings > Data > Restore in Finanzen. A restore adds what is missing and never changes what is there.
          """
        : """
          Finanzen-Export
          ===============

          Diese Datei enthält alle deine Daten aus Finanzen, geschrieben von Finanzen selbst. Es ist eine ZIP-Datei.

          manifest.json     was die Datei ist: Format und Version, wann sie gemacht wurde, und jede Datei mit der Zahl ihrer Zeilen und ihrem SHA-256.
          data/*.ndjson     deine Daten, eine Art pro Datei (Konten, Buchungen, Kategorien, ...), ein JSON-Objekt pro Zeile, nach Kennung sortiert.
                            Beträge sind Texte mit den Stellen der Datenbank; Tage sind JJJJ-MM-TT; Zeiten sind UTC mit einem Z.
          history/*.ndjson  was geschehen ist (Importläufe, deine eigenen Protokolleinträge). Das ist eine Aufzeichnung; eine Wiederherstellung liest sie nicht zurück.
          pictures/         die Bilder deiner Händler, wie sie gespeichert waren.
          csv/*.csv         Buchungen und Kontostände für eine Tabellenkalkulation (Trenner ;, UTF-8). Nichts liest sie zurück.

          Nicht in der Datei: Bankverbindungen und ihre Schlüssel, die Rohdaten der Bank, die Kennungen von IBANs, Freigaben, Hinweise, die du ausgeblendet hast,
          und die Anmeldung deines Kontos. Nach einer Wiederherstellung verbindest du deine Banken neu. Die Liste steht in manifest.json unter notExported.

          Zum Zurücklesen: Einstellungen > Daten > Wiederherstellen in Finanzen. Eine Wiederherstellung ergänzt, was fehlt, und ändert nie, was da ist.
          """;

    /// <summary>The bytes that went out, counted as they pass.</summary>
    private sealed class CountingStream(Stream inner) : Stream
    {
        public long Count { get; private set; }
        public override void Write(byte[] buffer, int offset, int count) { inner.Write(buffer, offset, count); Count += count; }
        public override void Write(ReadOnlySpan<byte> buffer) { inner.Write(buffer); Count += buffer.Length; }
        public override void Flush() => inner.Flush();
        public override bool CanRead => false;
        public override bool CanSeek => false;
        public override bool CanWrite => true;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
    }
}
