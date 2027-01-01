namespace Finance.Categories;

/// <summary>
/// The chains known by name (ARCHITECTURE 13.2), pure: the hand list of <see cref="Catalog"/> first, then the German chains of <c>Data/chains.tsv</c> (made from the
/// Name Suggestion Index of OpenStreetMap). A strong name counts wherever it stands as whole words. A weak one (an everyday word, a surname, at most three letters,
/// one word of the data file) counts only when it is the whole name, apart from numbers, town, legal form and the word of its own trade.
/// </summary>
public static class Chains
{
    private sealed record Chain(int Order, string Key, bool Weak);

    /// <summary>The phrases, and per first word how many words the longest phrase that starts with it has: a name is asked only where a chain can begin.</summary>
    private sealed record Index(Dictionary<string, Chain> Phrases, Dictionary<string, int> Starts);

    // names of the hand list that anybody or anything could be
    private static readonly HashSet<string> WeakHand = new(StringComparer.Ordinal)
    {
        "ACTION", "ALTERNATE", "BAUHAUS", "BOLT", "C A", "CITYWATT", "COMBI", "CONDOR", "ACCOR", "DEPOT", "DOUGLAS", "ELECTRA", "ESPRIT", "EXPERT", "FLINK", "GLOBUS", "H M", "IBIS", "MANGO", "NETTO", "NORMA", "OBI",
        "OTTO", "PENNY", "PICNIC", "POCO", "ROLLER", "SATURN", "SEHNE", "STEAM", "THALIA", "VALVE", "WISH", "ZARA", "BUTLERS", "JYSK",
    };

    private static readonly HashSet<string> Noise = [.. ShopText.Tokens(
        """
        Filiale Fil Nr Store Shop Markt Center Centre City Bahnhof Hbf Deutschland Germany Europe Online Sagt Danke Discount Supermarkt Station SB Co Und Com De At DEU Sued Nord West Ost Nordwest Nordost Südost Südwest Plus
        Aachen Augsburg Bamberg Bayern Berlin Bielefeld Bochum Bonn Bottrop Braunschweig Bremen Bremerhaven Chemnitz Coburg Cottbus Darmstadt Dessau Dortmund Dresden Duisburg Düsseldorf Erfurt Erlangen Essen Esslingen
        Flensburg Frankfurt Freiburg Fürth Gelsenkirchen Gera Giessen Göttingen Gütersloh Hagen Halle Hamburg Hamm Hanau Hannover Heidelberg Heilbronn Herne Hessen Hildesheim Ingolstadt Iserlohn Jena Kaiserslautern
        Karlsruhe Kassel Kempten Kiel Koblenz Köln Konstanz Krefeld Landshut Leipzig Leverkusen Lippstadt Lübeck Ludwigsburg Ludwigshafen Lüneburg Magdeburg Mainz Mannheim Marburg Minden Moers Mönchengladbach Mülheim
        München Münster Neuss Nürnberg Oberhausen Offenbach Oldenburg Osnabrück Paderborn Passau Pforzheim Potsdam Ratingen Ravensburg Recklinghausen Regensburg Remscheid Reutlingen Rheine Rheinland Rosenheim Rostock
        Saarbrücken Sachsen Salzgitter Schwerin Siegen Solingen Stuttgart Trier Tübingen Ulm Velbert Viersen Villingen Wiesbaden Wilhelmshaven Witten Wolfsburg Worms Wuppertal Würzburg Zwickau
        """.Replace('\n', ' ').Replace('\r', ' '))];

    // what a chain of a trade writes beside its name ("KiK Textilien", "OBI Bau- und Heimwerkermarkt"): only together with the chain, never a category by itself
    private static readonly Dictionary<string, HashSet<string>> Beside = new(StringComparer.Ordinal)
    {
        ["shopping.clothing"] = [.. ShopText.Tokens("Mode Moden Modemarkt Fashion Textil Textilien Textildiscount Bekleidung Family Schuhe")],
        ["shopping.hardware"] = [.. ShopText.Tokens("Bau Baumarkt Heimwerker Heimwerkermarkt Garten Gartencenter Fachcentren")],
        ["shopping.furniture"] = [.. ShopText.Tokens("Einrichtungsmarkt Einrichtungsmärkte Einrichtungshaus Möbel Wohnen Küchen")],
        ["shopping.electronics"] = [.. ShopText.Tokens("Elektro Technikmarkt Elektromarkt")],
        ["food.groceries"] = [.. ShopText.Tokens("Warenhaus Frischemarkt Verbrauchermarkt Getränke Getränkemarkt Lebensmittel Dienstleistung")],
    };

    private static readonly Lazy<Index> All = new(Build);

    private static Index Build()
    {
        var phrases = new Dictionary<string, Chain>(StringComparer.Ordinal);
        var starts = new Dictionary<string, int>(StringComparer.Ordinal);
        void Add(string alias, int order, string key, bool weak)
        {
            var tokens = ShopText.Tokens(alias);
            if (tokens.Length == 0) return;
            starts[tokens[0]] = Math.Max(starts.GetValueOrDefault(tokens[0]), tokens.Length);
            phrases.TryAdd(string.Join(' ', tokens), new(order, key, weak));
        }

        var hand = Catalog.HandList;
        for (var e = 0; e < hand.Count; e++)
            foreach (var alias in hand[e].Aliases)
            {
                var phrase = string.Join(' ', ShopText.Tokens(alias));
                Add(alias, e, hand[e].Key, WeakHand.Contains(phrase) || phrase.Length <= 3);
            }
        using var data = typeof(Chains).Assembly.GetManifestResourceStream("chains.tsv")!;
        using var reader = new StreamReader(data);
        while (reader.ReadLine() is { } line)
        {
            if (line.StartsWith('#')) continue;
            var parts = line.Split('\t');
            foreach (var alias in parts[0].Split('|'))
                Add(alias, hand.Count, parts[1], parts.Length > 2 || alias.Length <= 3);
        }
        return new(phrases, starts);
    }

    /// <summary>The key of the chain in a name, or null. The hand list's order first, then the longest name of the data file.</summary>
    public static string? Find(string[] tokens, bool fromAccount)
    {
        var index = All.Value;
        (int Order, int Length, string Key)? best = null;
        for (var start = 0; start < tokens.Length; start++)
        {
            if (!index.Starts.TryGetValue(tokens[start], out var longest)) continue;
            for (var length = 1; length <= longest && start + length <= tokens.Length; length++)
            {
                if (!index.Phrases.TryGetValue(string.Join(' ', tokens, start, length), out var chain)) continue;
                if (best is { } b && (chain.Order > b.Order || chain.Order == b.Order && length <= b.Length)) continue;
                if (chain.Weak && (!IsWhole(tokens, start, length, chain.Key) || fromAccount && !tokens.Any(ShopText.IsLegalForm))) continue;
                if (length == 1 && ShopText.ReadsAsPerson(tokens, start, length)) continue;
                best = (chain.Order, length, chain.Key);
            }
        }
        return best?.Key;
    }

    private static bool IsWhole(string[] tokens, int start, int length, string key)
    {
        for (var i = 0; i < tokens.Length; i++)
        {
            if (i >= start && i < start + length) continue;
            var t = tokens[i];
            if (t.Length < 2 || t.Any(char.IsDigit) || ShopText.IsLegalForm(t) || Noise.Contains(t)) continue;
            if (Beside.TryGetValue(key, out var words) && words.Contains(t)) continue;
            if (ShopWords.KeyOf(t) is { } trade && (trade == key || key.StartsWith(trade + ".", StringComparison.Ordinal))) continue;
            return false;
        }
        return true;
    }
}
