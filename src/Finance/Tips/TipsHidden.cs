using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Finance.Tips;

/// <summary>
/// The tips the person said are fine ("Passt so", the setting <c>tips.hidden</c>): the key of each and the day it shows again. At most <see cref="Most"/>. One check for the rule of the setting, the service and a restore.
/// </summary>
public sealed record TipsHidden(IReadOnlyList<(string Key, DateOnly Until)> Items)
{
    public const string Key = "tips.hidden";
    public const int Most = 200, MaxKey = 200, Months = 12;

    public static readonly TipsHidden None = new([]);

    /// <summary>Whether the tip of this key is hidden today.</summary>
    public bool Hides(string key, DateOnly today) => Items.Any(i => i.Key == key && i.Until > today);

    /// <summary>Hidden for twelve months from today. The days that passed leave the list; if it is still full, the one that shows again soonest gives its place.</summary>
    public TipsHidden Hide(string key, DateOnly today)
    {
        var kept = Items.Where(i => i.Key != key && i.Until > today).OrderByDescending(i => i.Until).Take(Most - 1).ToList();
        kept.Add((key, today.AddMonths(Months)));
        return new(kept);
    }

    public TipsHidden Show(string key) => new([.. Items.Where(i => i.Key != key)]);

    public static bool KeyOk(string? key) => key is { Length: > 0 and <= MaxKey } && !key.Any(char.IsControl);

    public string Write() => new JsonObject { ["items"] = new JsonArray([.. Items.Select(i => new JsonObject { ["key"] = i.Key, ["until"] = i.Until.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) })]) }.ToJsonString();

    /// <summary>The rule of the setting: the stored form, or null when it is not valid.</summary>
    public static string? Normalize(JsonElement value) => Check(value)?.Write();

    /// <summary>What is stored; nothing or a text that is not valid hides nothing.</summary>
    public static TipsHidden Read(string? json)
    {
        if (json is null) return None;
        try { using var d = JsonDocument.Parse(json); return Check(d.RootElement) ?? None; }
        catch (JsonException) { return None; }
    }

    private static TipsHidden? Check(JsonElement value)
    {
        if (value.ValueKind != JsonValueKind.Object || value.EnumerateObject().Count() != 1 || !value.TryGetProperty("items", out var items) || items.ValueKind != JsonValueKind.Array || items.GetArrayLength() > Most) return null;
        var list = new List<(string, DateOnly)>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var item in items.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.Object || item.EnumerateObject().Count() != 2) return null;
            if (!item.TryGetProperty("key", out var k) || k.ValueKind != JsonValueKind.String || k.GetString() is not { } key || !KeyOk(key) || !seen.Add(key)) return null;
            if (!item.TryGetProperty("until", out var u) || u.ValueKind != JsonValueKind.String || !DateOnly.TryParseExact(u.GetString(), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var until)) return null;
            list.Add((key, until));
        }
        return new(list);
    }
}
