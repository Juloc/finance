using System.Buffers;
using System.Globalization;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using Npgsql;

namespace Finance.Export;

/// <summary>
/// A row of a kind as the file has it (ARCHITECTURE 18.1): every column as its canonical text, null as null, in the order of <see cref="Kind.Cols"/>. The database writes the text (a number with its own scale,
/// a day and a time in one form), so the same row is the same bytes whenever it is written; a line of a file is read into the same shape and the two are compared as texts.
/// </summary>
public static class ExportRows
{
    // readable umlauts and plus signs; a line holds no raw line break because the writer escapes the control characters
    private static readonly JsonWriterOptions Plain = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping, SkipValidation = false };

    private static string Quote(string name) => '"' + name + '"';

    private static string Expression(Col c) => c.Sql ?? c.Type switch
    {
        ColType.Day => $"to_char({Quote(c.Name)}, 'YYYY-MM-DD')",
        ColType.Time => $"to_char({Quote(c.Name)} at time zone 'UTC', 'YYYY-MM-DD\"T\"HH24:MI:SS.US\"Z\"')",
        _ => $"{Quote(c.Name)}::text",
    };

    /// <summary>
    /// The statement that reads the rows of a kind of one person ($1), sorted (ARCHITECTURE 18.1: by key, so two exports of the same data are the same bytes). The column names come from the list, never from a request.
    /// </summary>
    public static string Select(Kind kind, string? more = null) =>
        $"select {string.Join(", ", kind.Cols.Select(Expression))} from {Quote(kind.Table)} where \"user_id\" = $1 {more}";

    /// <summary>The order of a file: by key, text keys in the byte order of the "C" collation so the order does not depend on the database's language.</summary>
    public static string OrderBy(Kind kind) =>
        " order by " + (kind.Order ?? string.Join(", ", kind.Key.Select(k => Quote(k) + (kind.Cols[kind.Index(k)].Type == ColType.Text ? " collate \"C\"" : ""))));

    public static string?[] Read(Kind kind, NpgsqlDataReader r)
    {
        var row = new string?[kind.Cols.Length];
        for (var i = 0; i < row.Length; i++) row[i] = r.IsDBNull(i) ? null : r.GetString(i);
        return row;
    }

    /// <summary>One line of the data file: the object with the columns in their fixed order, then a line break.</summary>
    public static void Write(Kind kind, string?[] row, ArrayBufferWriter<byte> buffer)
    {
        buffer.ResetWrittenCount();
        using (var w = new Utf8JsonWriter(buffer, Plain))
        {
            w.WriteStartObject();
            for (var i = 0; i < row.Length; i++)
            {
                var (c, v) = (kind.Cols[i], row[i]);
                if (v is null) { w.WriteNull(c.Name); continue; }
                switch (c.Type)
                {
                    case ColType.Int or ColType.Bool or ColType.Json:
                        w.WritePropertyName(c.Name);
                        w.WriteRawValue(v, skipInputValidation: true);
                        break;
                    default: w.WriteString(c.Name, v); break;
                }
            }
            w.WriteEndObject();
        }
        buffer.GetSpan(1)[0] = (byte)'\n';
        buffer.Advance(1);
    }

    /// <summary>
    /// A line of a file as a row, or the reason it cannot be one (<c>line_invalid</c>): an object with exactly the columns of the kind, each of the type it has. Nothing is guessed: a day that is not a day, an
    /// amount that is not a number, an id that is not one is refused here and never reaches the database.
    /// </summary>
    public static string?[]? Parse(Kind kind, ReadOnlySpan<byte> line, bool[]? notNull = null)
    {
        try
        {
            using var doc = JsonDocument.Parse(line.ToArray(), new JsonDocumentOptions { MaxDepth = 8 });
            if (doc.RootElement.ValueKind != JsonValueKind.Object) return null;
            var row = new string?[kind.Cols.Length];
            var absent = 0;
            for (var i = 0; i < row.Length; i++)
            {
                if (!doc.RootElement.TryGetProperty(kind.Cols[i].Name, out var e))
                {
                    // a file from before the column existed
                    if (kind.Cols[i].Optional) { (row[i], absent) = (null, absent + 1); }
                    else if ((kind.Cols[i].MissingOf?.Invoke(doc.RootElement) ?? kind.Cols[i].Missing) is not { } missing) return null;
                    else (row[i], absent) = (missing, absent + 1);
                }
                else if (!Value(kind.Cols[i], e, out row[i])) return null;
                // IMP-3: a column the table does not take empty (<paramref name="notNull"/>, from the schema) is a bad line, here, and not a null that the restore trips over later
                if (row[i] is null && notNull is not null && notNull[i]) return null;
            }
            return doc.RootElement.EnumerateObject().Count() == row.Length - absent ? row : null;
        }
        // an escape that is half of a surrogate pair parses, and throws when its text is read
        catch (Exception e) when (e is JsonException or InvalidOperationException) { return null; }
    }

    /// <summary>Text the database can hold as UTF-8: no lone surrogate (a half of a pair is no character, and the driver would refuse it halfway through a restore).</summary>
    private static bool WellFormed(string s)
    {
        for (var i = 0; i < s.Length; i++)
        {
            if (char.IsHighSurrogate(s[i]) && i + 1 < s.Length && char.IsLowSurrogate(s[i + 1])) i++;
            else if (char.IsSurrogate(s[i])) return false;
        }
        return true;
    }

    /// <summary>The one shape of a number in the file (docs/EXPORT-FORMAT.md): an optional minus, digits, and a point with digits. No sign of a currency, no grouping, no decimal comma, no exponent, no trailing minus (IMP-4).</summary>
    private static readonly System.Text.RegularExpressions.Regex Plain28 = new(@"^-?[0-9]+(\.[0-9]+)?$", System.Text.RegularExpressions.RegexOptions.CultureInvariant | System.Text.RegularExpressions.RegexOptions.Compiled);

    /// <summary>An amount of the file or of the database as a number: the digits with a decimal point and nothing else, never a culture's grouping or a sign of a currency; null when it is none.</summary>
    internal static decimal? Number(string? text)
    {
        if (text is null || text.Length > 80 || !Plain28.IsMatch(text)) return null;
        // the shape is checked above; the one parser of the app reads it (and refuses more digits than a decimal keeps)
        return ImportNumber.TryParse(text, ImportNumber.ThreeDigitTail.Decimal, out var n) ? n : null;
    }

    /// <summary>The longest text a column takes: what the stores take from a person (a counterparty 200, a purpose 500, a name 200, a key 200) and 2 000 for everything else.</summary>
    internal static int MaxText(Col c) => c.Name switch
    {
        "counterparty" => Bookings.BookingLimits.Counterparty,
        "purpose" => Bookings.BookingLimits.Purpose,
        "name" or "key" or "old_key" or "name_norm" or "spelling_norm" or "provider_key" or "pattern" or "institution" or "file_name" => 200,
        "currency" or "price_currency" or "value_currency" or "cost_currency" or "iban_last4" => 3 + 1,
        _ => 2000,
    };

    private static bool Value(Col col, JsonElement e, out string? text)
    {
        var type = col.Type;
        text = null;
        if (e.ValueKind == JsonValueKind.Null) return true;
        switch (type)
        {
            case ColType.Json:
                text = e.GetRawText();
                return true;
            case ColType.Bool:
                if (e.ValueKind is not (JsonValueKind.True or JsonValueKind.False)) return false;
                text = e.GetBoolean() ? "true" : "false";
                return true;
            case ColType.Int:
                if (e.ValueKind != JsonValueKind.Number || !e.TryGetInt64(out var n)) return false;
                text = n.ToString(CultureInfo.InvariantCulture);
                return true;
        }
        if (type == ColType.Num && e.ValueKind == JsonValueKind.Number) { text = e.GetRawText(); return Number(text) is not null; }
        if (e.ValueKind != JsonValueKind.String) return false;
        var s = e.GetString()!;
        switch (type)
        {
            case ColType.Uuid:
                if (!Guid.TryParseExact(s, "D", out var g)) return false;
                text = g.ToString("D");
                return true;
            case ColType.Day:
                if (!DateOnly.TryParseExact(s, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var d)) return false;
                text = d.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
                return true;
            case ColType.Time:
                if (!DateTimeOffset.TryParseExact(s, "yyyy-MM-dd'T'HH:mm:ss.ffffff'Z'", CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var t)) return false;
                text = t.UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss.ffffff'Z'", CultureInfo.InvariantCulture);
                return true;
            case ColType.Num:
                if (Number(s) is null) return false;
                text = s;
                return true;
            default:
                // a NUL is not text to the database, and a line break in a value is only ever in a CSV's quotes, so a stray one is a damaged file
                if (s.Contains('\0') || s.Length > MaxText(col) || !WellFormed(s)) return false;
                text = s;
                return true;
        }
    }

    /// <summary>Whether a line of a file says what the stored row says: numbers by value (12.3 is 12.30), JSON by content, everything else by its text. <paramref name="skip"/> columns are not compared.</summary>
    public static bool Same(Kind kind, string?[] a, string?[] b, IReadOnlySet<int> skip)
    {
        for (var i = 0; i < a.Length; i++)
        {
            if (skip.Contains(i)) continue;
            if (a[i] == b[i]) continue;
            if (a[i] is null || b[i] is null) return false;
            var same = kind.Cols[i].Type switch
            {
                ColType.Num => Number(a[i]) is { } x && Number(b[i]) is { } y && x == y,
                ColType.Json => Canonical(a[i]!) == Canonical(b[i]!),
                _ => false,
            };
            if (!same) return false;
        }
        return true;
    }

    private static string Canonical(string json)
    {
        try { return System.Text.Json.Nodes.JsonNode.Parse(json)?.ToJsonString() ?? "null"; }
        catch (JsonException) { return json; }
    }

    /// <summary>The rows of a batch as the JSON array the database turns into rows again (<c>jsonb_populate_recordset</c>): only the columns that are written at once, the deferred ones come later.</summary>
    public static string Batch(Kind kind, IReadOnlyList<string?[]> rows)
    {
        var buffer = new ArrayBufferWriter<byte>(rows.Count * 256);
        using (var w = new Utf8JsonWriter(buffer, Plain))
        {
            w.WriteStartArray();
            foreach (var row in rows)
            {
                w.WriteStartObject();
                for (var i = 0; i < row.Length; i++)
                {
                    var c = kind.Cols[i];
                    if (c.Deferred) continue;
                    if (row[i] is not { } v) { w.WriteNull(c.Name); continue; }
                    if (c.Type is ColType.Int or ColType.Bool or ColType.Json) { w.WritePropertyName(c.Name); w.WriteRawValue(v, skipInputValidation: true); }
                    else w.WriteString(c.Name, v);
                }
                w.WriteEndObject();
            }
            w.WriteEndArray();
        }
        return Encoding.UTF8.GetString(buffer.WrittenSpan);
    }
}
