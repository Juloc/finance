using System.Text.Json;
using System.Text.Json.Nodes;
using Base.Core;
using Finance.Start;

namespace Finance.Analysis;

/// <summary>One chart a person keeps: the choice of an own card (<see cref="OwnCard"/>) under a name; without one it is called after what it shows.</summary>
public sealed record OwnChart(string Id, string? Title, IReadOnlyDictionary<string, string> Settings);

/// <summary>
/// The person's own charts of Analyse › Eigene (<c>analysis.own</c>): an ordered list of at most <see cref="Most"/>, and the one that was deleted last, so that "Rückgängig" can put it back (any other change forgets it).
/// One place checks it (<see cref="Check"/>): the rule of the setting, the service and a restore use it.
/// </summary>
public sealed record OwnCharts(IReadOnlyList<OwnChart> Charts, (int At, OwnChart Chart)? Removed = null)
{
    public const string Key = "analysis.own";
    public const int Most = 20, MaxId = 32;

    public static readonly OwnCharts None = new([]);

    /// <summary>The error of a chart or a list that is not valid, naming the field.</summary>
    public static Error Invalid(string field) =>
        new(ErrorKind.Invalid, "analysis.own_invalid", "The chart is not valid.", new Dictionary<string, string> { [field] = Validator.NotValid });

    public OwnChart? Find(string id) => Charts.FirstOrDefault(c => c.Id == id);

    /// <summary>A chart in place of the one with the same id, else at the end. Null: the list is full.</summary>
    public OwnCharts? Put(OwnChart chart) =>
        Find(chart.Id) is not null ? new([.. Charts.Select(c => c.Id == chart.Id ? chart : c)]) : Charts.Count >= Most ? null : new([.. Charts, chart]);

    public OwnCharts Remove(string id)
    {
        var at = Charts.ToList().FindIndex(c => c.Id == id);
        return at < 0 ? this : new([.. Charts.Where(c => c.Id != id)], (at, Charts[at]));
    }

    /// <summary>One place up (<paramref name="by"/> -1) or down (1); at an end it stays.</summary>
    public OwnCharts Move(string id, int by)
    {
        var list = Charts.ToList();
        var at = list.FindIndex(c => c.Id == id);
        if (at < 0 || at + by < 0 || at + by >= list.Count) return this;
        (list[at], list[at + by]) = (list[at + by], list[at]);
        return new(list);
    }

    /// <summary>The deleted chart back at its place; without one nothing changes.</summary>
    public OwnCharts Restore()
    {
        if (Removed is not { } r || Charts.Count >= Most || Find(r.Chart.Id) is not null) return this;
        var list = Charts.ToList();
        list.Insert(Math.Min(r.At, list.Count), r.Chart);
        return new(list);
    }

    /// <summary>The first thing wrong with a chart, or null.</summary>
    public static string? Why(OwnChart c) =>
        c.Id.Length is < 1 or > MaxId || !c.Id.All(x => char.IsAsciiLetterOrDigit(x) || x == '-') ? "id"
        : c.Title is { } t && (t.Length > OwnCard.MaxName || t.Any(char.IsControl)) ? "title"
        : OwnCard.Why(c.Settings) is { } bad ? "settings." + bad : null;

    /// <summary>The rule of the setting: the charts in their stored form, or null when they are not valid.</summary>
    public static string? Normalize(JsonElement value) => Check(value)?.Write();

    /// <summary>What is stored; nothing or a text that is not valid is no chart, never half a list.</summary>
    public static OwnCharts Read(string? json)
    {
        if (json is null) return None;
        try { using var d = JsonDocument.Parse(json); return Check(d.RootElement) ?? None; }
        catch (JsonException) { return None; }
    }

    private static OwnCharts? Check(JsonElement value)
    {
        if (value.ValueKind != JsonValueKind.Object) return null;
        List<OwnChart>? charts = null;
        (int, OwnChart)? removed = null;
        foreach (var p in value.EnumerateObject())
        {
            switch (p.Name)
            {
                case "charts" when p.Value.ValueKind == JsonValueKind.Array && p.Value.GetArrayLength() <= Most:
                    charts = [];
                    foreach (var item in p.Value.EnumerateArray())
                    {
                        if (Chart(item) is not { } c || charts.Any(x => x.Id == c.Id)) return null;
                        charts.Add(c);
                    }
                    break;
                case "removed" when p.Value.ValueKind == JsonValueKind.Object && p.Value.TryGetProperty("at", out var at) && at.ValueKind == JsonValueKind.Number && at.TryGetInt32(out var n) && n is >= 0 and < Most
                    && p.Value.TryGetProperty("chart", out var old) && Chart(old) is { } kept:
                    removed = (n, kept);
                    break;
                default: return null;
            }
        }
        return charts is null ? null : new(charts, removed);
    }

    private static OwnChart? Chart(JsonElement item)
    {
        if (item.ValueKind != JsonValueKind.Object) return null;
        string? id = null, title = null;
        Dictionary<string, string>? settings = null;
        foreach (var p in item.EnumerateObject())
        {
            switch (p.Name)
            {
                case "id" when p.Value.ValueKind == JsonValueKind.String: id = p.Value.GetString(); break;
                case "title" when p.Value.ValueKind is JsonValueKind.String or JsonValueKind.Null: title = p.Value.GetString(); break;
                case "settings" when p.Value.ValueKind == JsonValueKind.Object:
                    settings = [];
                    foreach (var s in p.Value.EnumerateObject())
                    {
                        if (s.Value.ValueKind != JsonValueKind.String) return null;
                        settings[s.Name] = s.Value.GetString()!;
                    }
                    break;
                default: return null;
            }
        }
        var chart = new OwnChart(id ?? "", string.IsNullOrWhiteSpace(title) ? null : title.Trim(), settings ?? []);
        return Why(chart) is null ? chart : null;
    }

    private static JsonObject Json(OwnChart c)
    {
        var o = new JsonObject { ["id"] = c.Id };
        if (c.Title is not null) o["title"] = c.Title;
        o["settings"] = new JsonObject(c.Settings.OrderBy(s => s.Key, StringComparer.Ordinal).Select(s => KeyValuePair.Create(s.Key, (JsonNode?)s.Value)));
        return o;
    }

    /// <summary>The stored form.</summary>
    public string Write()
    {
        var o = new JsonObject { ["charts"] = new JsonArray([.. Charts.Select(c => (JsonNode)Json(c))]) };
        if (Removed is { } r) o["removed"] = new JsonObject { ["at"] = r.At, ["chart"] = Json(r.Chart) };
        return o.ToJsonString();
    }
}
