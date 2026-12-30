using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;
using Base.Core;
using Finance.Imports;

namespace Finance.Export;

/// <summary>One file of the manifest: what it is called in the ZIP, what kind it holds, how many rows, and the SHA-256 of its bytes.</summary>
public sealed record ManifestFile(string Name, string Kind, long Rows, string Sha256);

/// <summary>What a manifest says (ARCHITECTURE 18.1).</summary>
public sealed record Manifest(int Version, string App, string AppVersion, string CreatedAt, IReadOnlyList<ManifestFile> Files);

/// <summary>
/// An uploaded export, opened for reading (ARCHITECTURE 18.4). <b>Nothing of it is trusted before it is checked</b>: the body goes to a temporary file under a cap (the server keeps no copy: the file is deleted
/// when this is disposed), the ZIP's end record is read before its directory, the entries are limited in number, size and ratio, no name leaves its place, only the names the manifest lists may be there, the
/// manifest is read first and must be of this format and not of a newer version, and <b>every file's SHA-256 is checked against the manifest before a line of it is read</b>: a file that was changed in the
/// middle fails here, not halfway into the database.
/// </summary>
public sealed class ExportFile : IDisposable
{
    private static readonly Regex PictureName = new(@"^pictures/[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}\.(png|jpg|webp)$", RegexOptions.Compiled);
    private static readonly HashSet<string> Fixed = ["manifest.json", "README.txt", "csv/bookings.csv", "csv/balances.csv"];
    private const int MaxDirectory = 2 * 1024 * 1024;

    private readonly FileStream _stream;
    private readonly ZipArchive _zip;
    private readonly ExportLimits _limits;

    private ExportFile(FileStream stream, ZipArchive zip, Manifest manifest, string sha256, ExportLimits limits)
    {
        (_stream, _zip, Manifest, Sha256, _limits) = (stream, zip, manifest, sha256, limits);
    }

    public Manifest Manifest { get; }

    /// <summary>The SHA-256 of the whole upload: the same file is the same digest, whatever the database says.</summary>
    public string Sha256 { get; }

    public static async Task<Result<ExportFile>> OpenAsync(Stream body, ExportLimits limits, CancellationToken ct)
    {
        var path = Path.Combine(Path.GetTempPath(), "finanzen-import-" + Guid.NewGuid().ToString("N") + ".zip");
        FileStream? stream = null;
        try
        {
            var options = new FileStreamOptions { Mode = FileMode.CreateNew, Access = FileAccess.ReadWrite, Share = FileShare.None, Options = FileOptions.DeleteOnClose, BufferSize = 64 * 1024 };
            if (!OperatingSystem.IsWindows()) options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
            stream = new FileStream(path, options);
            using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            var buffer = new byte[64 * 1024];
            long total = 0;
            for (int n; (n = await body.ReadAsync(buffer, ct)) > 0;)
            {
                if ((total += n) > limits.MaxUpload) throw new TooLarge();
                hash.AppendData(buffer, 0, n);
                await stream.WriteAsync(buffer.AsMemory(0, n), ct);
            }
            await stream.FlushAsync(ct);
            var sha = Convert.ToHexStringLower(hash.GetHashAndReset());
            var opened = Check(stream, total, sha, limits);
            if (!opened.Ok) stream.Dispose();
            return opened;
        }
        catch (TooLarge)
        {
            stream?.Dispose();
            return new Error(ErrorKind.TooLarge, "export.too_large", "The file is larger than an export may be.");
        }
        catch
        {
            stream?.Dispose();
            throw;
        }
    }

    private sealed class TooLarge : Exception;

    private static Result<ExportFile> Check(FileStream stream, long length, string sha, ExportLimits limits)
    {
        var invalid = Error.Invalid("export.zip_invalid", "The file is not a readable export.");
        try
        {
            if (length < 22 || ZipGuard.EndRecord(stream) is not { } end || end.Entries == 0) return invalid;
            if (end.Entries > limits.MaxEntries || end.Size > MaxDirectory) return Error.Invalid("export.zip_refused", "The file has more parts than an export has.");
            // the directory must end where the end record starts: else it is not where it says
            if (end.Start + end.Size != end.At) return invalid;
            var zip = new ZipArchive(stream, ZipArchiveMode.Read, leaveOpen: true);
            try
            {
                var refused = Error.Invalid("export.zip_refused", "The file unpacks to more than an export may, or holds a part it should not.");
                // two parts of one name would be read as one by a name and as two by a person: refused
                if (zip.Entries.Select(e => e.FullName).Distinct(StringComparer.Ordinal).Count() != zip.Entries.Count) return refused;
                long unpacked = 0;
                foreach (var e in zip.Entries)
                {
                    unpacked += e.Length;
                    if (unpacked > limits.MaxUnpacked || e.Length > limits.MaxRatio * Math.Max(e.CompressedLength, 1) && e.Length > 1024) return refused;
                    if (!Plain(e.FullName)) return refused;
                }
                if (zip.GetEntry("manifest.json") is not { } entry || entry.Length > limits.MaxManifest) return Error.Invalid("export.manifest_missing", "The file has no manifest.");
                var manifest = ReadManifest(entry);
                if (!manifest.Ok) return manifest.Error!;
                var listed = manifest.Value.Files.Select(f => f.Name).ToHashSet(StringComparer.Ordinal);
                if (listed.Count != manifest.Value.Files.Count || zip.Entries.Any(e => e.FullName != "manifest.json" && !listed.Contains(e.FullName)) || manifest.Value.Files.Any(f => zip.GetEntry(f.Name) is null || !Known(f.Name)))
                    return refused;
                // every file against its hash, before any of them is read for its content
                foreach (var f in manifest.Value.Files)
                {
                    var part = zip.GetEntry(f.Name)!;
                    using var h = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
                    using var s = new ZipGuard.CappedStream(part.Open(), part.Length);
                    var buffer = new byte[64 * 1024];
                    long read = 0;
                    for (int n; (n = s.Read(buffer, 0, buffer.Length)) > 0;) { h.AppendData(buffer, 0, n); read += n; }
                    if (read != part.Length || Convert.ToHexStringLower(h.GetHashAndReset()) != f.Sha256)
                        return new Error(ErrorKind.Invalid, "export.file_changed", "A part of the file was changed after it was made.", new Dictionary<string, string> { ["file"] = f.Name });
                }
                return new ExportFile(stream, zip, manifest.Value, sha, limits);
            }
            catch
            {
                zip.Dispose();
                throw;
            }
        }
        catch (InvalidDataException) { return invalid; }
    }

    /// <summary>A name that stays inside the archive: no directory step up, no drive, no backslash, no nested archive.</summary>
    private static bool Plain(string name) =>
        name.Length is > 0 and <= 200 && !name.StartsWith('/') && !name.Contains('\\') && !name.Contains(':') && !name.Split('/').Any(p => p is ".." or "." or "") && !Regex.IsMatch(name, @"\.(zip|gz|tgz|tar|7z|rar|jar)$", RegexOptions.IgnoreCase);

    private static bool Known(string name) =>
        Fixed.Contains(name) || PictureName.IsMatch(name) || ExportKinds.Everything.Any(k => k.File == name);

    private static Result<Manifest> ReadManifest(ZipArchiveEntry entry)
    {
        try
        {
            using var s = new ZipGuard.CappedStream(entry.Open(), entry.Length);
            using var doc = JsonDocument.Parse(s, new JsonDocumentOptions { MaxDepth = 8 });
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("format", out var format) || format.ValueKind != JsonValueKind.String || format.GetString() != ExportWriter.Format
                || !root.TryGetProperty("version", out var version) || !version.TryGetInt32(out var v) || v < 1)
                return Error.Invalid("export.not_an_export", "The file is not an export of Finanzen.");
            if (!ExportMigrations.Reads(v))
                return new Error(ErrorKind.Invalid, "export.too_new", "The file is of a newer version than this Finanzen reads.", new Dictionary<string, string> { ["version"] = v.ToString() });
            var files = new List<ManifestFile>();
            if (!root.TryGetProperty("files", out var list) || list.ValueKind != JsonValueKind.Array) return Error.Invalid("export.not_an_export", "The file is not an export of Finanzen.");
            foreach (var f in list.EnumerateArray())
            {
                if (f.ValueKind != JsonValueKind.Object || Text(f, "name") is not { } name || Text(f, "sha256") is not { Length: 64 } sha || !f.TryGetProperty("rows", out var rows) || !rows.TryGetInt64(out var count))
                    return Error.Invalid("export.not_an_export", "The file is not an export of Finanzen.");
                files.Add(new(name, Text(f, "kind") ?? "", count, sha));
            }
            return new Manifest(v, Text(root, "app") ?? "", Text(root, "appVersion") ?? "", Text(root, "createdAt") ?? "", files);
        }
        catch (JsonException) { return Error.Invalid("export.not_an_export", "The file is not an export of Finanzen."); }
    }

    private static string? Text(JsonElement o, string name) => o.TryGetProperty(name, out var e) && e.ValueKind == JsonValueKind.String ? e.GetString() : null;

    public bool Has(string name) => _zip.GetEntry(name) is not null;

    public long Rows(string name) => Manifest.Files.FirstOrDefault(f => f.Name == name)?.Rows ?? 0;

    /// <summary>The lines of a data file, one at a time (<see cref="ExportLimits.MaxLine"/> at most): the file is never held, so 100 000 bookings need no more memory than one.</summary>
    public IEnumerable<byte[]> Lines(string name)
    {
        var entry = _zip.GetEntry(name) ?? throw new FileNotFoundException(name);
        using var s = new ZipGuard.CappedStream(entry.Open(), entry.Length);
        var buffer = new byte[64 * 1024];
        var line = new MemoryStream();
        for (int n; (n = s.Read(buffer, 0, buffer.Length)) > 0;)
        {
            var from = 0;
            for (var i = 0; i < n; i++)
            {
                if (buffer[i] != (byte)'\n') continue;
                line.Write(buffer, from, i - from);
                from = i + 1;
                if (line.Length > 0) yield return line.ToArray();
                line.SetLength(0);
            }
            line.Write(buffer, from, n - from);
            if (line.Length > _limits.MaxLine) throw new InvalidDataException("A line of the file is longer than a line may be.");
        }
        if (line.Length > 0) yield return line.ToArray();
    }

    /// <summary>A picture of the file, as it was kept; null when it is not there or larger than a picture may be.</summary>
    public byte[]? Picture(Guid merchantId)
    {
        foreach (var ext in new[] { "png", "jpg", "webp" })
            if (_zip.GetEntry($"pictures/{merchantId:D}.{ext}") is { } e)
            {
                if (e.Length > Merchants.PictureCheck.MaxBytes) return null;
                using var s = new ZipGuard.CappedStream(e.Open(), e.Length);
                var bytes = new byte[e.Length];
                s.ReadExactly(bytes);
                return bytes;
            }
        return null;
    }

    public void Dispose()
    {
        _zip.Dispose();
        _stream.Dispose();
    }
}

/// <summary>
/// What an older file needs to be read by this build (ARCHITECTURE 18.4): one pure step per version, in order, so the old files still come in through a step with its own test, and a file of a newer version is
/// refused, not guessed at. Version 2 added the kind <c>savings_goals</c>, version 3 <c>savings_goal_steps</c>, version 4 <c>hint_answers</c>, version 5 <c>planned_payments</c> and <c>contract_changes_ahead</c>, version 6 <c>card_statements</c> and <c>card_statement_rows</c>, version 7 <c>budget_rests</c>, version 9 <c>asset_contracts</c> (8 was never released), version 10 <c>transfer_plans</c> and <c>transfer_plan_parts</c>, version 11 <c>booking_ratings</c>: an older file has no such file, so those steps change no line. Version 12 added the column <c>keep_contracts</c> of a planned transfer, which reads as false where a file has none.
/// </summary>
public static class ExportMigrations
{
    /// <summary>Whether this build reads a file of this version: the ones it knows how to bring to <see cref="ExportWriter.Version"/>.</summary>
    public static bool Reads(int version) => version >= 1 && version <= ExportWriter.Version;

    /// <summary>The steps from a version to the next, the key being the version they start from. 1 to 2 and 2 to 3 added kinds and changed no column of an old one.</summary>
    public static readonly IReadOnlyDictionary<int, Func<System.Text.Json.Nodes.JsonObject, string, System.Text.Json.Nodes.JsonObject>> Steps = new Dictionary<int, Func<System.Text.Json.Nodes.JsonObject, string, System.Text.Json.Nodes.JsonObject>>
    {
        [1] = (line, _) => line,
        [2] = (line, _) => line,
        [3] = (line, _) => line,
        [4] = (line, _) => line,
        [5] = (line, _) => line,
        [6] = (line, _) => line,
        [7] = (line, _) => line,
        [8] = (line, _) => line,
        [9] = (line, _) => line,
        [10] = (line, _) => line,
        [11] = (line, _) => line,
    };

    /// <summary>A line of a kind as the current version has it, brought up through every step from <paramref name="version"/>.</summary>
    public static System.Text.Json.Nodes.JsonObject ToCurrent(System.Text.Json.Nodes.JsonObject line, string kind, int version,
        IReadOnlyDictionary<int, Func<System.Text.Json.Nodes.JsonObject, string, System.Text.Json.Nodes.JsonObject>>? steps = null, int current = ExportWriter.Version)
    {
        for (var v = version; v < current; v++) line = (steps ?? Steps)[v](line, kind);
        return line;
    }

    /// <summary>The bytes of a line of a file as the current version has them: the line itself when the file is of this version, else through the steps (the restore reads every line through here).</summary>
    public static byte[] Line(byte[] line, string kind, int version)
    {
        if (version >= ExportWriter.Version) return line;
        // a line that is no JSON (or whose text cannot be written again) is handed on as it is: the restore counts it as line_invalid
        try
        {
            var node = System.Text.Json.Nodes.JsonNode.Parse(line) as System.Text.Json.Nodes.JsonObject;
            return node is null ? line : System.Text.Encoding.UTF8.GetBytes(ToCurrent(node, kind, version).ToJsonString());
        }
        catch (Exception e) when (e is System.Text.Json.JsonException or InvalidOperationException) { return line; }
    }
}
