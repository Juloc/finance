namespace Finance.Categories;

/// <summary>
/// The trade words of a German shop's own name (ARCHITECTURE 13.2), pure: <c>Landbäckerei Huber</c> is a bakery whatever the chain list says. One row per word: the
/// category key, whether it may stand at the end of a longer word (<c>Stadtapotheke</c>, never <c>Bäckereitechnik</c>) and whether it is a surname too.
/// A word of another trade in the same name, or a person's name beside a surname word, decides nothing.
/// </summary>
public static class ShopWords
{
    private sealed record Word(string Stem, string Key, bool Inside = true, bool Surname = false);

    private static Word W(string stem, string key, bool inside = true, bool surname = false) => new(ShopText.Fold(stem), key, inside, surname);

    private static readonly Word[] All =
    [
        W("Bäckerei", "food.bakery"), W("Backerei", "food.bakery"), W("Bäcker", "food.bakery", surname: true), W("Backhaus", "food.bakery", surname: true), W("Backstube", "food.bakery"), W("Backshop", "food.bakery"),
        W("Konditorei", "food.bakery"), W("Conditorei", "food.bakery"), W("Brotzeit", "food.bakery", inside: false),
        W("Metzgerei", "food.groceries"), W("Fleischerei", "food.groceries"), W("Schlachterei", "food.groceries"), W("Metzger", "food.groceries", surname: true), W("Fleischer", "food.groceries", inside: false, surname: true),
        W("Supermarkt", "food.groceries"), W("Getränkemarkt", "food.groceries"), W("Getränke", "food.groceries"), W("Hofladen", "food.groceries"), W("Lebensmittel", "food.groceries", inside: false),
        W("Apotheke", "health.pharmacy"), W("Zahnarzt", "health.dental"), W("Zahnarztpraxis", "health.dental"), W("Zahnklinik", "health.dental"), W("Arztpraxis", "health.doctor"), W("Hausarzt", "health.doctor"),
        W("Facharzt", "health.doctor"), W("Hautarzt", "health.doctor"), W("Kinderarzt", "health.doctor"), W("Frauenarzt", "health.doctor"), W("Augenarzt", "health.doctor"), W("Physiotherapie", "health.doctor"),
        W("Tierarzt", "pets.vet"), W("Tierarztpraxis", "pets.vet"), W("Tierklinik", "pets.vet"), W("Optiker", "health.optical"), W("Augenoptik", "health.optical"), W("Optik", "health.optical", inside: false),
        W("Friseur", "shopping.beauty"), W("Frisör", "shopping.beauty"), W("Frisoer", "shopping.beauty"), W("Coiffeur", "shopping.beauty"), W("Barbier", "shopping.beauty"), W("Barbershop", "shopping.beauty"), W("Haarstudio", "shopping.beauty"), W("Kosmetikstudio", "shopping.beauty"), W("Parfümerie", "shopping.beauty"),
        W("Restaurant", "food.restaurants"), W("Ristorante", "food.restaurants"), W("Gasthaus", "food.restaurants"), W("Gasthof", "food.restaurants"), W("Gaststätte", "food.restaurants"), W("Wirtshaus", "food.restaurants"),
        W("Pizzeria", "food.restaurants"), W("Trattoria", "food.restaurants"), W("Osteria", "food.restaurants"), W("Döner", "food.restaurants"), W("Kebab", "food.restaurants"), W("Kebap", "food.restaurants"),
        W("Imbiss", "food.restaurants"), W("Café", "food.restaurants"), W("Eisdiele", "food.restaurants"), W("Gelateria", "food.restaurants"), W("Kaffeerösterei", "food.restaurants"), W("Bistro", "food.restaurants"), W("Steakhouse", "food.restaurants"), W("Sushi", "food.restaurants", inside: false), W("Biergarten", "food.restaurants"),
        W("Tankstelle", "vehicle.fuel"), W("Tankstation", "vehicle.fuel"), W("Parkhaus", "vehicle.parking"), W("Tiefgarage", "vehicle.parking"), W("Waschstraße", "vehicle.carwash"), W("Waschanlage", "vehicle.carwash"), W("Autowerkstatt", "vehicle.maintenance"),
        W("Blumen", "shopping", inside: false), W("Blumenhaus", "shopping"), W("Blumenladen", "shopping"), W("Florist", "shopping"), W("Gärtnerei", "shopping"), W("Kiosk", "shopping"),
        W("Drogerie", "shopping.drugstore"), W("Drogeriemarkt", "shopping.drugstore"), W("Baumarkt", "shopping.hardware"), W("Möbelhaus", "shopping.furniture"), W("Modehaus", "shopping.clothing"), W("Schuhhaus", "shopping.clothing"),
        W("Buchhandlung", "shopping.books"), W("Bücherstube", "shopping.books"), W("Kino", "leisure.events"), W("Filmtheater", "leisure.events"), W("Lichtspiele", "leisure.events"),
        W("Schwimmbad", "leisure.sports"), W("Freibad", "leisure.sports"), W("Hallenbad", "leisure.sports"), W("Fitness", "leisure.sports", inside: false), W("Fitnessstudio", "leisure.sports"), W("Therme", "leisure"),
        W("Hotel", "travel.accommodation"), W("Hostel", "travel.accommodation"),
    ];

    // words that speak against every trade word: what a company that sells to the trade, or a body about it, is called
    private static readonly HashSet<string> Against = [.. ShopText.Tokens(
        "Technik Bedarf Großhandel Software Systeme Systems Verwaltung Immobilien Ausstattung Maschinen Verlag Versicherung Versicherungen Beratung Consulting Agentur Einrichtung Einrichtungen Marketing Verband Innung Kammer Zubehör Reinigung Personal Bau Engineering Holding Invest Bank Finanz Akademie Verein Förderverein Stiftung Service Internet")];

    private static readonly Dictionary<string, Word> ByStem = All.GroupBy(w => w.Stem, StringComparer.Ordinal).ToDictionary(g => g.Key, g => g.First(), StringComparer.Ordinal);
    private static readonly int[] Lengths = [.. ByStem.Keys.Select(k => k.Length).Distinct().OrderDescending()];

    /// <summary>The key of the word a token is, or ends with; the longest stem first, so <c>Zahnarztpraxis</c> is not a doctor's.</summary>
    public static string? KeyOf(string token) => Match(token)?.Key;

    private static Word? Match(string token)
    {
        foreach (var length in Lengths)
        {
            if (length > token.Length) continue;
            if (ByStem.TryGetValue(token[^length..], out var word) && (length == token.Length || word.Inside)) return word;
        }
        return null;
    }

    /// <summary>The key the words of a name give, or null: none, two trades that disagree, a word against, or a person.</summary>
    public static string? Find(string[] tokens, bool fromAccount)
    {
        string? key = null;
        var ambiguous = false;
        for (var i = 0; i < tokens.Length; i++)
        {
            if (Against.Contains(tokens[i])) return null;
            if (Match(tokens[i]) is not { } word) continue;
            // "Bäcker", "Metzger", "Backhaus" are surnames too: as a word of their own they count only at the start, not beside a first name, not from somebody's account
            if (word.Surname && tokens[i] == word.Stem && (i > 0 && !ShopText.IsLegalForm(tokens[^1]) || fromAccount || ShopText.ReadsAsPerson(tokens, i, 1))) continue;
            if (key is null || key == word.Key) key = word.Key;
            // a bakery with a café is a bakery
            else if (key == "food.bakery" && word.Key == "food.restaurants") { }
            else if (key == "food.restaurants" && word.Key == "food.bakery") key = word.Key;
            else ambiguous = true;
        }
        return ambiguous ? null : key;
    }
}
