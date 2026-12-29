using System.Buffers;
using System.Text;
using System.Text.Json;

namespace Finance.Goals;

/// <summary>
/// What a person decides about the "Notgroschen" (<c>reserve.choice</c>): how many months it shall last, what a month costs (<see cref="All"/> spending or the <see cref="Fixed"/> costs) and the savings accounts that do not count.
/// One place reads and writes it: the page, the service and a restore.
/// </summary>
public sealed record ReserveChoice(int Months = ReserveChoice.UsualMonths, string Basis = ReserveChoice.All, IReadOnlyList<Guid>? Off = null)
{
    public const string Key = "reserve.choice";
    public const string All = "all", Fixed = "fixed";
    public static readonly string[] Bases = [All, Fixed];
    public const int UsualMonths = 3, LeastMonths = 1, MostMonths = 12, MostOff = 500;

    public static readonly ReserveChoice Usual = new();

    /// <summary>The rule of the setting: the choice in its stored form, or null when it is not valid.</summary>
    public static string? Normalize(JsonElement value) => Check(value)?.Write();

    /// <summary>A stored choice; one that is not there or not valid is the usual one.</summary>
    public static ReserveChoice Read(string? json)
    {
        if (json is null) return Usual;
        try { using var d = JsonDocument.Parse(json); return Check(d.RootElement) ?? Usual; }
        catch (JsonException) { return Usual; }
    }

    private static ReserveChoice? Check(JsonElement value)
    {
        if (value.ValueKind != JsonValueKind.Object) return null;
        var c = Usual;
        foreach (var p in value.EnumerateObject())
        {
            switch (p.Name)
            {
                case "months":
                    if (p.Value.ValueKind != JsonValueKind.Number || !p.Value.TryGetInt32(out var months) || months is < LeastMonths or > MostMonths) return null;
                    c = c with { Months = months };
                    break;
                case "basis":
                    if (p.Value.ValueKind != JsonValueKind.String || !Bases.Contains(p.Value.GetString())) return null;
                    c = c with { Basis = p.Value.GetString()! };
                    break;
                case "off":
                    if (p.Value.ValueKind != JsonValueKind.Array || p.Value.GetArrayLength() > MostOff) return null;
                    var off = new List<Guid>();
                    foreach (var x in p.Value.EnumerateArray())
                    {
                        if (x.ValueKind != JsonValueKind.String || !Guid.TryParseExact(x.GetString(), "D", out var id)) return null;
                        off.Add(id);
                    }
                    c = c with { Off = off.Count == 0 ? null : [.. off.Distinct()] };
                    break;
                default: return null;
            }
        }
        return c;
    }

    public string Write()
    {
        var buffer = new ArrayBufferWriter<byte>();
        using (var w = new Utf8JsonWriter(buffer))
        {
            w.WriteStartObject();
            w.WriteNumber("months", Months);
            w.WriteString("basis", Basis);
            if (Off is { } off) { w.WriteStartArray("off"); foreach (var x in off) w.WriteStringValue(x.ToString("D")); w.WriteEndArray(); }
            w.WriteEndObject();
        }
        return Encoding.UTF8.GetString(buffer.WrittenSpan);
    }
}
