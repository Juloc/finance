using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using Base.Core;

namespace Finance.Wealth;

/// <summary>
/// What only one kind of asset has (ARCHITECTURE 15.4): a fixed list of labelled keys per kind, each a text, a number or a day, at most 2 KB together. A key that the kind does not have is refused, so
/// <c>facts</c> never becomes a second schema nobody checks.
/// </summary>
public enum FactType { Text, Number, Day }

public static class AssetFacts
{
    public const int MaxBytes = 2048, MaxText = 100;

    private static readonly Dictionary<string, Dictionary<string, FactType>> Keys = new()
    {
        ["real_estate"] = new() { ["areaM2"] = FactType.Number, ["plotM2"] = FactType.Number, ["rooms"] = FactType.Number, ["builtYear"] = FactType.Number, ["usage"] = FactType.Text, ["purchaseCosts"] = FactType.Number },
        ["vehicle"] = new() { ["make"] = FactType.Text, ["year"] = FactType.Number, ["plate"] = FactType.Text },
        ["precious_metal"] = new() { ["metal"] = FactType.Text, ["weightGrams"] = FactType.Number },
        ["collectible"] = new() { ["item"] = FactType.Text, ["year"] = FactType.Number },
        ["receivable"] = new() { ["debtor"] = FactType.Text, ["dueOn"] = FactType.Day },
        ["business_interest"] = new() { ["company"] = FactType.Text },
        ["insurance_pension"] = new() { ["provider"] = FactType.Text, ["payoutOn"] = FactType.Day },
        ["other"] = [],
    };

    public static readonly string[] Kinds = [.. Keys.Keys];

    /// <summary>What a property's <c>usage</c> is chosen from. The fact stays a text: what was written before the choice is kept as it is.</summary>
    public static readonly string[] Usages = ["own", "let", "both", "empty"];

    /// <summary>The keys a kind has, in the order a form shows them, each with the kind of value it takes.</summary>
    public static IReadOnlyList<(string Key, FactType Type)> Of(string kind) => Keys.TryGetValue(kind, out var keys) ? [.. keys.Select(k => (k.Key, k.Value))] : [];

    /// <summary>The facts as they are stored (a JSON object), or a refusal naming the field. Empty values are left out.</summary>
    public static Result<string> Check(string kind, JsonElement? facts)
    {
        if (facts is null || facts.Value.ValueKind is JsonValueKind.Null or JsonValueKind.Undefined) return "{}";
        if (facts.Value.ValueKind != JsonValueKind.Object || !Keys.TryGetValue(kind, out var allowed)) return Error.Invalid("asset.facts_invalid", "The facts are not valid.");
        var kept = new JsonObject();
        foreach (var p in facts.Value.EnumerateObject())
        {
            if (!allowed.TryGetValue(p.Name, out var type)) return Error.Invalid("asset.facts_invalid", "The facts are not valid.");
            switch (type)
            {
                case FactType.Text when p.Value.ValueKind == JsonValueKind.String:
                    if (p.Value.GetString()!.Trim() is { Length: > 0 } text) { if (text.Length > MaxText || text.Any(char.IsControl)) return Error.Invalid("asset.facts_invalid", "The facts are not valid."); kept[p.Name] = text; }
                    break;
                case FactType.Number when p.Value.ValueKind == JsonValueKind.Number:
                    if (!p.Value.TryGetDecimal(out var n) || n < 0 || n > 1_000_000_000) return Error.Invalid("asset.facts_invalid", "The facts are not valid.");
                    kept[p.Name] = n;
                    break;
                case FactType.Day when p.Value.ValueKind == JsonValueKind.String:
                    if (p.Value.GetString() is { Length: > 0 } day) { if (!DateOnly.TryParseExact(day, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out _)) return Error.Invalid("asset.facts_invalid", "The facts are not valid."); kept[p.Name] = day; }
                    break;
                case var _ when p.Value.ValueKind == JsonValueKind.Null: break;
                default: return Error.Invalid("asset.facts_invalid", "The facts are not valid.");
            }
        }
        var text2 = kept.ToJsonString();
        return System.Text.Encoding.UTF8.GetByteCount(text2) > MaxBytes ? Error.Invalid("asset.facts_invalid", "The facts are not valid.") : text2;
    }
}
