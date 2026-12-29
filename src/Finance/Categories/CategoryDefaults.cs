namespace Finance.Categories;

/// <summary>
/// The default categories (ARCHITECTURE 13.2): FullWorth's 22 roots and their second level, without the grocery sub-tree (that belongs to Belege). The
/// <b>keys</b> are the stable identity, the names are the person's to change. Colour and symbol are the base's: <c>--cat-0</c> to <c>--cat-9</c> and the
/// symbols of <c>icons.js</c>; a child without its own shows its parent's.
/// </summary>
public static class CategoryDefaults
{
    public sealed record Entry(string Key, string? ParentKey, string En, string De, int Sort, int? Color = null, string? Icon = null);

    public static readonly IReadOnlyList<Entry> All =
    [
        new("income", null, "Income", "Einnahmen", 10, 2, "coins"),
        new("income.salary", "income", "Salary", "Gehalt", 11),
        new("income.benefits", "income", "Benefits", "Sozialleistungen", 12),
        new("income.refunds", "income", "Refunds & cashback", "Erstattungen & Cashback", 13, Icon: "refund"),
        new("income.interest", "income", "Interest", "Zinsen", 14),
        new("income.other", "income", "Other income", "Sonstige Einnahmen", 19),

        new("housing", null, "Housing", "Wohnen", 20, 5, "home"),
        new("housing.rent", "housing", "Rent", "Miete", 21),
        new("housing.mortgage", "housing", "Mortgage", "Hypothek", 22, Icon: "house-loan"),
        new("housing.electricity", "housing", "Electricity", "Strom", 23, Icon: "plug"),
        new("housing.heating", "housing", "Heating & gas", "Heizung & Gas", 24, Icon: "flame"),
        new("housing.water", "housing", "Water & wastewater", "Wasser & Abwasser", 25, Icon: "drop"),
        new("housing.internet", "housing", "Internet & phone", "Internet & Telefon", 26, Icon: "wifi"),
        new("housing.utilities", "housing", "Other utilities", "Weitere Nebenkosten", 27),

        new("food", null, "Food", "Essen", 30, 1, "cart"),
        new("food.groceries", "food", "Groceries", "Lebensmittel", 31),
        new("food.bakery", "food", "Bakery", "Bäckerei", 32, Icon: "coffee"),
        new("food.restaurants", "food", "Restaurants", "Restaurants", 33, Icon: "fork"),
        new("food.delivery", "food", "Delivery", "Lieferdienste", 34, Icon: "bag"),

        new("transport", null, "Transport", "Verkehr", 40, 6, "bus"),
        new("transport.public", "transport", "Public transport", "Öffentliche Verkehrsmittel", 41),
        new("transport.taxi", "transport", "Taxi & rideshare", "Taxi & Fahrdienste", 42, Icon: "car"),

        new("vehicle", null, "Vehicle", "Fahrzeug", 50, 0, "car"),
        new("vehicle.fuel", "vehicle", "Fuel", "Kraftstoff", 51, Icon: "fuel"),
        new("vehicle.charging", "vehicle", "EV charging", "Laden", 52, Icon: "plug"),
        new("vehicle.maintenance", "vehicle", "Maintenance", "Wartung", 53),
        new("vehicle.carwash", "vehicle", "Car wash", "Autowäsche", 54, Icon: "drop"),
        new("vehicle.parking", "vehicle", "Parking & tolls", "Parken & Maut", 55, Icon: "parking"),

        new("shopping", null, "Shopping", "Einkaufen", 60, 3, "bag"),
        new("shopping.household", "shopping", "Household", "Haushalt", 61, Icon: "home"),
        new("shopping.drugstore", "shopping", "Drugstore", "Drogerie", 62, Icon: "pill"),
        new("shopping.electronics", "shopping", "Electronics", "Elektronik", 63, Icon: "plug"),
        new("shopping.clothing", "shopping", "Clothing", "Kleidung", 64, Icon: "shirt"),
        new("shopping.furniture", "shopping", "Furniture", "Möbel", 65),
        new("shopping.hardware", "shopping", "DIY & hardware", "Baumarkt", 66),
        new("shopping.books", "shopping", "Books", "Bücher", 67, Icon: "bookmark"),
        new("shopping.beauty", "shopping", "Beauty", "Beauty", 68, Icon: "heart"),

        new("health", null, "Health", "Gesundheit", 70, 7, "pill"),
        new("health.pharmacy", "health", "Pharmacy", "Apotheke", 71),
        new("health.doctor", "health", "Doctor", "Arzt", 72, Icon: "heart"),
        new("health.dental", "health", "Dental", "Zahnarzt", 73),
        new("health.optical", "health", "Optical", "Optiker", 74, Icon: "eye"),

        new("insurance", null, "Insurance", "Versicherungen", 80, 8, "shield"),
        new("insurance.health", "insurance", "Health insurance", "Krankenversicherung", 81, Icon: "heart"),

        new("subscriptions", null, "Subscriptions", "Abonnements", 90, 9, "refresh"),
        new("subscriptions.streaming", "subscriptions", "Streaming", "Streaming", 91, Icon: "play"),
        new("subscriptions.software", "subscriptions", "Software & cloud", "Software & Cloud", 92, Icon: "cloud"),

        new("leisure", null, "Leisure", "Freizeit", 100, 4, "ticket"),
        new("leisure.sports", "leisure", "Sports & fitness", "Sport & Fitness", 101, Icon: "activity"),
        new("leisure.gaming", "leisure", "Gaming", "Gaming", 102, Icon: "play"),
        new("leisure.events", "leisure", "Cinema & events", "Kino & Veranstaltungen", 103),
        new("leisure.gambling", "leisure", "Gambling", "Glücksspiel", 104, Icon: "star"),

        new("travel", null, "Travel", "Reisen", 110, 5, "plane"),
        new("travel.flights", "travel", "Flights", "Flüge", 111),
        new("travel.accommodation", "travel", "Hotels & accommodation", "Hotels & Unterkünfte", 112, Icon: "home"),
        new("travel.packages", "travel", "Package travel & cruises", "Pauschalreisen & Kreuzfahrten", 113, Icon: "globe"),

        new("education", null, "Education", "Bildung", 120, 6, "school"),

        new("family", null, "Family", "Familie", 130, 3, "child"),
        new("family.childcare", "family", "Childcare", "Kinderbetreuung", 131),

        new("pets", null, "Pets", "Haustiere", 140, 1, "paw"),
        new("pets.food", "pets", "Pet food", "Tierfutter", 141),
        new("pets.vet", "pets", "Veterinary", "Tierarzt", 142, Icon: "heart"),

        new("cash", null, "Cash", "Bargeld", 150, 9, "wallet"),
        new("fees", null, "Fees & charges", "Gebühren", 160, 0, "receipt"),
        new("taxes", null, "Taxes", "Steuern", 170, 8, "bank"),
        new("donations", null, "Donations", "Spenden", 175, 7, "gift"),
        new("savings", null, "Savings & investments", "Sparen & Anlegen", 180, 2, "piggy"),
        new("debt", null, "Loan & credit payments", "Kredite & Darlehen", 190, 0, "debt"),
        new("transfers", null, "Transfers", "Umbuchungen", 200, 4, "arrows"),
        new("other", null, "Other", "Sonstiges", 999, 9, "tag"),
    ];

    private static readonly Dictionary<string, string> KeyByName = All.SelectMany(e => new[] { (Name: e.De, e.Key), (Name: e.En, e.Key) }).GroupBy(x => x.Name, StringComparer.OrdinalIgnoreCase)
        .ToDictionary(g => g.Key, g => g.First().Key, StringComparer.OrdinalIgnoreCase);
    private static readonly HashSet<string> Keys = [.. All.Select(e => e.Key)];

    /// <summary>Which default category this one is for a rule: by its key, else (one the person made or an import brought) by a name that is a default's, in either language; null when it is none.</summary>
    public static string? KeyOf(string? key, string name) => key is not null && Keys.Contains(key) ? key : KeyByName.GetValueOrDefault(name.Trim());

    /// <summary>
    /// The symbols a category, a merchant or a collection may carry: names of the base's <c>icons.js</c> (a test compares the two, so a renamed
    /// symbol turns red instead of drawing nothing).
    /// </summary>
    public static readonly IReadOnlySet<string> Symbols = new HashSet<string>(StringComparer.Ordinal)
    {
        "cart", "fork", "coffee", "flame", "drop", "wifi", "car", "fuel", "plug", "parking", "bus", "plane", "bag", "shirt", "pill", "heart", "paw", "child",
        "school", "ticket", "bank", "receipt", "gift", "piggy", "coins", "debt", "briefcase", "arrows", "refund", "tag", "home", "shield", "refresh", "play",
        "cloud", "activity", "globe", "eye", "bookmark", "wallet", "card", "safe", "chart", "house-loan", "star", "bolt", "folder", "bell", "key", "sun", "moon",
    };

    /// <summary>The same symbols in the order a form shows them.</summary>
    public static readonly IReadOnlyList<string> Marks = [.. Symbols.Order(StringComparer.Ordinal)];
}
