using System.Text;

namespace Finance.Categories;

/// <summary>One own category a file made that the catalogue has already: what it is, how many bookings it holds, and the catalogue category it would be merged into (<see cref="TargetPath"/>: "Einkaufen › Kleidung").</summary>
public sealed record TidyProposal(Guid SourceId, string SourceName, long Bookings, Guid TargetId, string TargetPath)
{
    /// <summary>The key of the answer "keep both" (<see cref="FileCategoryMap.ApartKey"/>), and the root the target stands under (null for a main category): for the page only.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public string Apart { get; init; } = "";
}

/// <summary>A category row as the tidy needs it (<see cref="CategoryStore.TidySql"/>); the booking count is read for the person's own <c>custom.</c> categories only.</summary>
public sealed record TidyRow(Guid Id, string Key, Guid? ParentId, string Name, bool Archived, long Bookings, IReadOnlyList<string>? KeptApartFrom = null);

/// <summary>
/// The names Finanzguru gives its categories and the catalogue category each one is (ARCHITECTURE 13.2): a fixed list, then the names of the catalogue itself in both languages. Names are compared without case, with the umlauts
/// written out (ue = ü, oe = ö, ae = ä, ß = ss) and with the spaces collapsed. Pure: the import and the tidy page both use it.
/// </summary>
public static class FileCategoryMap
{
    private static readonly (string Name, string Key)[] Fixed =
    [
        ("Sparen", "savings"), ("Bekleidung", "shopping.clothing"), ("Shopping", "shopping"), ("Mobilfunk", "housing.internet"), ("Lieferservice", "food.delivery"),
        ("Cloud-Dienste", "subscriptions.software"), ("Sonstiger Lifestyle", "leisure"), ("Kredit", "debt"), ("Prime-Mitgliedschaft", "subscriptions"), ("Geschenke", "shopping"),
        ("Auto", "vehicle"), ("Bankgebühren", "fees"), ("Tanken", "vehicle.fuel"), ("Bus & Bahn", "transport.public"), ("Elektrohandel", "shopping.electronics"),
        ("Sonstige Finanzausgaben", "fees"), ("Schule & Förderung", "education"), ("Friseur", "shopping.beauty"),
    ];

    private static readonly Dictionary<string, string> Names = Build();

    private static Dictionary<string, string> Build()
    {
        var map = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var (name, key) in Fixed) map[Normalize(name)] = key;
        foreach (var e in CategoryDefaults.All) { map.TryAdd(Normalize(e.De), e.Key); map.TryAdd(Normalize(e.En), e.Key); }
        return map;
    }

    /// <summary>Lower case, umlauts written out, spaces collapsed: what two names are compared by.</summary>
    public static string Normalize(string name)
    {
        var sb = new StringBuilder(name.Length + 4);
        var space = false;
        foreach (var ch in name.Trim().ToLowerInvariant())
        {
            if (char.IsWhiteSpace(ch)) { space = true; continue; }
            if (space && sb.Length > 0) sb.Append(' ');
            space = false;
            sb.Append(ch switch { 'ä' => "ae", 'ö' => "oe", 'ü' => "ue", 'ß' => "ss", _ => ch.ToString() });
        }
        return sb.ToString();
    }

    /// <summary>The key of the catalogue category a file's category name is, or null.</summary>
    public static string? KeyOf(string? name) => string.IsNullOrWhiteSpace(name) ? null : Names.GetValueOrDefault(Normalize(name));

    /// <summary>
    /// The proposals of a person: own categories (<c>custom.</c> keys) that are not archived and whose name is a catalogue category the person has and has not archived. A name that normalises like its own target's is left alone (nothing to tidy
    /// when a person renamed a catalogue category to a name of the map). Largest first.
    /// </summary>
    /// <summary>The start of the key in <c>hint_answers</c> that says two categories stay two.</summary>
    public const string ApartPrefix = "tidy:";

    /// <summary>The answer names both categories by their keys, not their ids: a restore keeps the keys, so the answer comes back with them.</summary>
    public static string ApartKey(string source, string target) => ApartPrefix + source + ":" + target;

    public static List<TidyProposal> Propose(IReadOnlyList<TidyRow> rows)
    {
        var byId = rows.ToDictionary(r => r.Id);
        var byKey = rows.Where(r => !r.Archived && !r.Key.StartsWith("custom.", StringComparison.Ordinal)).GroupBy(r => r.Key).ToDictionary(g => g.Key, g => g.First());
        string Path(TidyRow row)
        {
            var names = new List<string> { row.Name };
            for (var up = row; up.ParentId is { } p && byId.TryGetValue(p, out var parent) && names.Count < 8; up = parent) names.Insert(0, parent.Name);
            return string.Join(" › ", names);
        }
        var found = new List<TidyProposal>();
        foreach (var r in rows.Where(r => !r.Archived && r.Key.StartsWith("custom.", StringComparison.Ordinal)))
            if (KeyOf(r.Name) is { } key && byKey.TryGetValue(key, out var target) && r.KeptApartFrom?.Contains(target.Key) != true)
                found.Add(new(r.Id, r.Name, r.Bookings, target.Id, Path(target)) { Apart = ApartKey(r.Key, target.Key) });
        return [.. found.OrderByDescending(p => p.Bookings).ThenBy(p => p.SourceName, StringComparer.CurrentCultureIgnoreCase).ThenBy(p => p.SourceId)];
    }
}
