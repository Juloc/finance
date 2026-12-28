using System.Buffers;
using System.Globalization;
using System.Text;
using System.Text.Json;
using Finance.Forecast;

namespace Finance.Free;

/// <summary>
/// What a person decides about "Frei" (<c>free.choice</c>): how far it looks (<see cref="Until"/>), what is not taken off (<see cref="Off"/>: a kind of <see cref="FreeMoney.Kinds"/>
/// or the id of one line) and an amount that always stays untouched, in the report currency. Which accounts count is on the account (<see cref="Accounts.AccountCounting"/>). One place reads and writes it: the page, the service and a restore.
/// </summary>
public sealed record FreeChoice(string Until = FreeChoice.Salary, int Day = 1, IReadOnlyList<string>? Off = null, decimal Keep = 0)
{
    public const string Key = "free.choice";
    public const string Salary = "salary", Month = "month", OwnDay = "day";
    public static readonly string[] Ends = [Salary, Month, OwnDay];
    public const int MostOff = 500;

    public static readonly FreeChoice Usual = new();

    public bool Takes(string kind) => Off is null || !Off.Contains(kind);

    /// <summary>The rule of the setting: the choice in its stored form, or null when it is not valid.</summary>
    public static string? Normalize(JsonElement value) => Check(value)?.Write();

    /// <summary>A stored choice; one that is not there or not valid is the usual one.</summary>
    public static FreeChoice Read(string? json)
    {
        if (json is null) return Usual;
        try { using var d = JsonDocument.Parse(json); return Check(d.RootElement) ?? Usual; }
        catch (JsonException) { return Usual; }
    }

    private static FreeChoice? Check(JsonElement value)
    {
        if (value.ValueKind != JsonValueKind.Object) return null;
        var c = Usual;
        foreach (var p in value.EnumerateObject())
        {
            switch (p.Name)
            {
                case "accounts": break;       // a file from before migration 075: it is on the account now
                case "until":
                    if (p.Value.ValueKind != JsonValueKind.String || !Ends.Contains(p.Value.GetString())) return null;
                    c = c with { Until = p.Value.GetString()! };
                    break;
                case "day":
                    if (p.Value.ValueKind != JsonValueKind.Number || !p.Value.TryGetInt32(out var day) || day is < 1 or > 31) return null;
                    c = c with { Day = day };
                    break;
                case "off":
                    if (Texts(p.Value, MostOff) is not { } off || off.Any(x => !FreeMoney.Kinds.Contains(x) && !Guid.TryParseExact(x, "D", out _))) return null;
                    c = c with { Off = off.Count == 0 ? null : [.. off.Distinct(StringComparer.Ordinal)] };
                    break;
                case "keep":
                    if (p.Value.ValueKind != JsonValueKind.String || ForecastPlay.Figure(p.Value.GetString()!) is not { } keep || keep < 0) return null;
                    c = c with { Keep = keep };
                    break;
                default: return null;
            }
        }
        return c;
    }

    private static List<string>? Texts(JsonElement value, int most)
    {
        if (value.ValueKind != JsonValueKind.Array || value.GetArrayLength() > most) return null;
        var texts = new List<string>();
        foreach (var x in value.EnumerateArray()) { if (x.ValueKind != JsonValueKind.String) return null; texts.Add(x.GetString()!); }
        return texts;
    }

    public string Write()
    {
        var buffer = new ArrayBufferWriter<byte>();
        using (var w = new Utf8JsonWriter(buffer))
        {
            w.WriteStartObject();
            w.WriteString("until", Until);
            if (Until == OwnDay) w.WriteNumber("day", Day);
            if (Off is { } off) { w.WriteStartArray("off"); foreach (var x in off) w.WriteStringValue(x); w.WriteEndArray(); }
            if (Keep != 0) w.WriteString("keep", MoneyJson.Text(Keep));
            w.WriteEndObject();
        }
        return Encoding.UTF8.GetString(buffer.WrittenSpan);
    }
}
