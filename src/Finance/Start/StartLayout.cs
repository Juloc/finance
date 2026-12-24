using System.Text.Json;
using Base.Core;

namespace Finance.Start;

/// <summary>One choice of a widget (rows, days ahead): the values it may have, in the order they are offered, and the one it has when nothing is said. The words are texts <c>start.set.{key}</c> and <c>start.set.{key}.{value}</c>.</summary>
public sealed record WidgetSetting(string Key, string[] Values, string Default);

/// <summary>One kind of widget of the catalogue (ARCHITECTURE 16.11): the page part that shows it, the symbol, where a tap leads and its settings. The words are <c>start.w.{kind}</c> (name) and <c>start.w.{kind}.d</c> (one line).</summary>
public sealed record WidgetKind(string Kind, string Icon, string Opens, int DefaultWidth, WidgetSetting[] Settings);

/// <summary>A widget of the person's start page: <see cref="Width"/> is 1 or 2 columns on a wide screen (a phone always has one), <see cref="Title"/> replaces the name of its kind.</summary>
public sealed record StartWidget(string Id, string Kind, int Width, string? Title, IReadOnlyDictionary<string, string> Settings);

/// <summary>
/// The layout of the start page as a person setting (<c>start.layout</c>, ARCHITECTURE 16.11): an ordered list of at most 20 widgets of the catalogue, each with its width, an own title and its small settings. No layout stored means
/// <see cref="Default"/>, the page as it was before it could be changed. One place checks a layout (<see cref="Check"/>): the rule of the setting, the service that edits it and a restore all use it, so nothing else is ever stored.
/// </summary>
public static class StartLayout
{
    public const string Key = "start.layout";
    public const int MaxWidgets = 20, MaxTitle = 60;

    private static readonly string[] Rows = ["3", "5", "7", "10"];

    /// <summary>The cards of the draft "Zahlen zuerst", which are the default, in its order.</summary>
    public static readonly string[] Board = ["tiles", "important", "flow", "budgets", "categories", "wealth"];

    /// <summary>The widgets the page can show: the cards of the draft first, then those of the page before it (the other kinds of 16.11 come with their areas).</summary>
    public static readonly IReadOnlyList<WidgetKind> Catalogue =
    [
        new("tiles", "coins", "/wealth", 2, []),
        new("important", "bell", "/", 1, [new("rows", ["3", "5"], "5")]),
        new("flow", "chart", "/analysis", 1, []),
        new("budgets", "gauge", "/budgets", 1, [new("rows", ["4", "6", "10"], "4")]),
        new("categories", "tag", "/analysis", 1, [new("rows", ["4", "6", "10"], "6")]),
        new("wealth", "coins", "/wealth", 1, []),
        new("available", "wallet", "/forecast", 2, []),
        new("hints", "bell", "/", 2, [new("rows", Rows, "5")]),
        new("month", "calendar", "/analysis", 1, []),
        new("upcoming", "clock", "/bookings", 1, [new("rows", Rows, "5"), new("days", ["7", "30"], "7")]),
        new("recent", "list", "/bookings", 2, [new("rows", ["5", "8", "10", "15"], "5")]),
    ];

    public static WidgetKind? Find(string? kind) => Catalogue.FirstOrDefault(k => k.Kind == kind);

    /// <summary>A new widget of a kind with the settings it has when nothing is said.</summary>
    public static StartWidget Make(WidgetKind kind, string id) =>
        new(id, kind.Kind, kind.DefaultWidth, null, kind.Settings.ToDictionary(s => s.Key, s => s.Default));

    /// <summary>The page of the draft: the four figures, "Wichtig" beside income and spending, the budgets and the categories beside the net worth of twelve months. A person who never changed the page sees it.</summary>
    public static IReadOnlyList<StartWidget> Default() => [.. Board.Select((k, i) => Make(Find(k)!, "w" + (i + 1)))];

    /// <summary>The stored layout, or the default when none is stored (or the stored text is not a layout: it is never shown half).</summary>
    public static IReadOnlyList<StartWidget> Read(string? json)
    {
        if (json is null) return Default();
        try { using var doc = JsonDocument.Parse(json); return Check(doc.RootElement, out var list, out _) ? list : Default(); }
        catch (JsonException) { return Default(); }
    }

    /// <summary>The rule of the setting: the layout in its stored form, or null when it is not valid.</summary>
    public static string? Normalize(JsonElement value) => Check(value, out var list, out _) ? Write(list) : null;

    /// <summary>Checks a layout given as JSON. On failure <paramref name="field"/> names the first wrong place (<c>widgets[2].kind</c>).</summary>
    public static bool Check(JsonElement value, out List<StartWidget> list, out string field)
    {
        list = [];
        field = "";
        if (value.ValueKind != JsonValueKind.Array) { field = "widgets"; return false; }
        if (value.GetArrayLength() > MaxWidgets) { field = "widgets"; return false; }
        var i = 0;
        foreach (var item in value.EnumerateArray())
        {
            var at = $"widgets[{i++}]";
            if (item.ValueKind != JsonValueKind.Object) { field = at; return false; }
            string? id = null, kind = null, title = null;
            var width = 0;
            Dictionary<string, string>? settings = null;
            foreach (var p in item.EnumerateObject())
            {
                switch (p.Name)
                {
                    case "id" when p.Value.ValueKind == JsonValueKind.String: id = p.Value.GetString(); break;
                    case "kind" when p.Value.ValueKind == JsonValueKind.String: kind = p.Value.GetString(); break;
                    case "width" when p.Value.ValueKind == JsonValueKind.Number && p.Value.TryGetInt32(out var w): width = w; break;
                    case "title" when p.Value.ValueKind is JsonValueKind.String or JsonValueKind.Null: title = p.Value.GetString(); break;
                    case "settings" when p.Value.ValueKind == JsonValueKind.Object:
                        settings = [];
                        foreach (var s in p.Value.EnumerateObject())
                        {
                            if (s.Value.ValueKind != JsonValueKind.String) { field = $"{at}.settings.{s.Name}"; return false; }
                            settings[s.Name] = s.Value.GetString()!;
                        }
                        break;
                    default: field = $"{at}.{p.Name}"; return false;
                }
            }
            var widget = new StartWidget(id ?? "", kind ?? "", width, title, settings ?? []);
            if (Why(widget, list) is { } bad) { field = $"{at}.{bad}"; return false; }
            list.Add(widget with { Title = string.IsNullOrWhiteSpace(widget.Title) ? null : widget.Title.Trim() });
        }
        return true;
    }

    /// <summary>The first thing wrong with a widget that is to join <paramref name="before"/>, by field, or null: an id of 1 to 12 letters and digits that is not taken, a kind of the catalogue, a width of 1 or 2, a title of at most 60 characters without control characters, and exactly the settings of its kind with values of their lists.</summary>
    public static string? Why(StartWidget w, IReadOnlyList<StartWidget> before)
    {
        if (w.Id.Length is < 1 or > 12 || !w.Id.All(char.IsAsciiLetterOrDigit) || before.Any(b => b.Id == w.Id)) return "id";
        if (Find(w.Kind) is not { } kind) return "kind";
        if (w.Width is not (1 or 2)) return "width";
        if (w.Title is { } t && (t.Trim().Length > MaxTitle || t.Any(char.IsControl))) return "title";
        foreach (var (key, value) in w.Settings)
            if (kind.Settings.FirstOrDefault(s => s.Key == key) is not { } s || !s.Values.Contains(value)) return "settings." + key;
        foreach (var s in kind.Settings) if (!w.Settings.ContainsKey(s.Key)) return "settings." + s.Key;
        return null;
    }

    /// <summary>The error of a layout that is not valid (<c>start.layout_invalid</c>), naming the field.</summary>
    public static Error Invalid(string field) =>
        new(ErrorKind.Invalid, "start.layout_invalid", "The start page layout is not valid.", new Dictionary<string, string> { [field] = Validator.NotValid });

    /// <summary>A layout in its stored form.</summary>
    public static string Write(IReadOnlyList<StartWidget> list) => JsonSerializer.Serialize(list.Select(w => new
    {
        id = w.Id, kind = w.Kind, width = w.Width, title = w.Title, settings = new SortedDictionary<string, string>(w.Settings.ToDictionary(s => s.Key, s => s.Value), StringComparer.Ordinal),
    }), new JsonSerializerOptions { DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull });

    /// <summary>The setting of a widget, or what its kind has when nothing is said.</summary>
    public static string Setting(StartWidget w, string key) =>
        w.Settings.TryGetValue(key, out var v) ? v : Find(w.Kind)?.Settings.FirstOrDefault(s => s.Key == key)?.Default ?? "";

    /// <summary>The next free id for a new widget ("w1", "w2", ...).</summary>
    public static string NewId(IReadOnlyList<StartWidget> list)
    {
        for (var n = 1; ; n++) if (list.All(w => w.Id != "w" + n)) return "w" + n;
    }
}
