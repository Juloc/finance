using Finance.Categories;

namespace Finance.Tests;

/// <summary>
/// The shop recognition of ARCHITECTURE 13.2 against counterparties as banks write them: at least 95 % of the shops are recognised and not one answer is wrong
/// (a person, a company and an unclear name stay open). All names beside public chain names are made up (SEC-06). Each line is <c>key|counterparty</c>; <c>-</c>
/// is "stays open"; a third field <c>iban</c> says the other side has an account number and <c>elv</c> that a card paid it.
/// </summary>
public class ShopRecognitionTests(ITestOutputHelper output)
{
    private const string Table = """
        # bakeries
        food.bakery|BAECKEREI MUELLER//BERLIN/DE
        food.bakery|Bäckerei Schmidt GmbH
        food.bakery|Landbaeckerei Huber
        food.bakery|BACKHAUS MEYER FIL. 12
        food.bakery|Stadtbäckerei Junge
        food.bakery|Backstube Wagner
        food.bakery|BACKSHOP HBF
        food.bakery|Konditorei Lang
        food.bakery|KAMPS FIL 1234
        food.bakery|Baeckerei Steinecke
        food.bakery|Bäcker Eifler
        food.bakery|BACKERWERK BAECKEREI BEISPIEL
        food.bakery|Dorfbäckerei Beispiel eK
        food.bakery|BAECKEREI U. CAFE SONNE
        food.bakery|Café Bäckerei Beispiel
        food.bakery|SumUp *Baeckerei Beispiel
        food.bakery|ZETTLE *Backhaus Beispiel
        food.bakery|LS Baeckerei Beispiel
        food.bakery|BACKWERK 4711 BERLIN
        food.bakery|DITSCH SAGT DANKE
        food.bakery|Baecker Goertz
        food.bakery|Hofpfisterei
        food.bakery|Merzenich Filiale 3
        food.bakery|IHLE 0815
        food.bakery|Stadtbaeckerei Beispiel GmbH & Co KG
        food.bakery|Conditorei Beispiel
        food.bakery|Kamps Bäckerei Hannover
        food.bakery|Baeckerei Fuchs
        food.bakery|Zeit fuer Brot
        food.bakery|VOLLKORNBAECKEREI BEISPIEL
        # butchers, groceries
        food.groceries|METZGEREI WEBER
        food.groceries|Fleischerei Krause
        food.groceries|Hofmetzgerei Beispiel
        food.groceries|Metzger Beispiel GmbH
        food.groceries|Landschlachterei Beispiel
        food.groceries|Vinzenzmurr Filiale 9
        food.groceries|REWE SAGT DANKE 4321
        food.groceries|EDEKA MUELLER
        food.groceries|Lidl Dienstleistung
        food.groceries|ALDI SUED
        food.groceries|NETTO MARKEN-DISCOUNT
        food.groceries|PENNY 123
        food.groceries|Netto 4711 Berlin
        food.groceries|KAUFLAND HANNOVER
        food.groceries|NORMA 0815
        food.groceries|ALNATURA SAGT DANKE
        food.groceries|denn's biomarkt
        food.groceries|TEGUT 123
        food.groceries|HIT HANDELSGRUPPE
        food.groceries|NAHKAUF BEISPIEL
        food.groceries|Getränke Hoffmann 12
        food.groceries|Getraenkemarkt Beispiel
        food.groceries|Fristo 22
        food.groceries|Edeka aktiv markt
        food.groceries|Hofladen Beispiel
        food.groceries|Supermarkt Beispiel
        food.groceries|COMBI 99
        food.groceries|MARKTKAUF SAGT DANKE
        food.groceries|Nahkauf
        food.groceries|SELGROS
        food.groceries|WASGAU 5
        food.groceries|Feneberg 7
        food.groceries|nah und gut Beispiel
        food.groceries|Jacques' Wein-Depot
        # restaurants, cafés
        food.restaurants|RESTAURANT ADLER
        food.restaurants|Gasthaus Krone
        food.restaurants|Pizzeria Roma
        food.restaurants|DOENER KING
        food.restaurants|Eiscafe Venezia
        food.restaurants|Cafe Mokka
        food.restaurants|Café Sonnenschein
        food.restaurants|Gasthof zur Post
        food.restaurants|Imbiss am Bahnhof
        food.restaurants|Schnellimbiss Beispiel
        food.restaurants|Ristorante Da Beispiel
        food.restaurants|Trattoria Beispiel
        food.restaurants|Beispiel Kebab Haus
        food.restaurants|Biergarten Beispielsee
        food.restaurants|Bistro Beispiel
        food.restaurants|Burger King
        food.restaurants|SUBWAY 1234
        food.restaurants|MCDONALDS 0815
        food.restaurants|KFC BERLIN
        food.restaurants|NORDSEE FIL 55
        food.restaurants|Starbucks Coffee 12
        food.restaurants|VAPIANO SE
        food.restaurants|Coffee Fellows Hbf
        food.restaurants|SumUp *Cafe Beispiel
        food.restaurants|PayPal *Pizzeria Beispiel
        food.restaurants|SQ *Beispiel Kebap
        food.restaurants|Dean & David
        food.restaurants|HANS IM GLUECK
        food.restaurants|Block House 3
        food.restaurants|Wirtshaus Beispiel
        food.delivery|LIEFERANDO.DE
        food.delivery|Wolt 123
        food.delivery|PAYPAL *LIEFERANDO
        food.delivery|Uber Eats
        # drugstores, beauty
        shopping.drugstore|DM DROGERIEMARKT
        shopping.drugstore|dm-drogerie markt
        shopping.drugstore|DM-Drogerie Markt 123 Berlin
        shopping.drugstore|ROSSMANN 1234
        shopping.drugstore|Dirk Rossmann GmbH
        shopping.drugstore|DM 1234 BERLIN
        shopping.drugstore|Budni 7
        shopping.drugstore|Drogerie Beispiel
        shopping.drugstore|Müller Drogerie
        shopping.beauty|DOUGLAS 44
        shopping.beauty|Friseur Hairlich
        shopping.beauty|FRISEUR HAARSCHARF
        shopping.beauty|Frisör Beispiel
        shopping.beauty|Salon Beispiel Friseur
        shopping.beauty|Barbershop Beispiel
        shopping.beauty|Haarstudio Beispiel
        shopping.beauty|Kosmetikstudio Beispiel
        shopping.beauty|Parfümerie Pieper
        shopping.beauty|Klier 12
        shopping.beauty|SumUp *Friseur Beispiel
        # pharmacies, doctors, optical
        health.pharmacy|APOTHEKE AM MARKT
        health.pharmacy|Loewen-Apotheke
        health.pharmacy|Stadtapotheke Beispiel
        health.pharmacy|Bahnhofs-Apotheke 2
        health.pharmacy|Sonnenapotheke
        health.pharmacy|SHOP APOTHEKE
        health.pharmacy|DocMorris
        health.pharmacy|easyApotheke
        health.dental|Zahnarztpraxis Dr. Beispiel
        health.dental|Zahnarzt Dr Beispiel
        health.dental|ALLDENT ZAHNKLINIK
        health.doctor|Arztpraxis Beispiel
        health.doctor|Hausarztpraxis Dr. Beispiel
        health.doctor|Augenarztpraxis Beispiel
        health.doctor|Physiotherapie Beispiel
        health.optical|FIELMANN 123
        health.optical|Apollo-Optik
        health.optical|Optiker Beispiel
        health.optical|Augenoptik Beispiel
        health.optical|Mister Spex
        health.optical|pro optik 7
        pets.vet|TIERARZT BEISPIEL
        pets.vet|Tierarztpraxis Beispiel
        pets.vet|Tierklinik Beispiel
        pets.food|FRESSNAPF 4711
        pets.food|Zooplus SE
        pets.food|Das Futterhaus 3
        # clothing and shoes, the owner's H&M
        shopping.clothing|HUNDM
        shopping.clothing|C&A Mode GmbH & Co. KG
        shopping.clothing|C+A MODE
        shopping.clothing|KIK TEXTILIEN
        shopping.clothing|TAKKO MODE MARKT
        shopping.clothing|Ernstings Family
        shopping.clothing|Only Stores Germany
        shopping.hardware|OBI BAU- UND HEIMWERKERMARKT
        shopping.furniture|Poco Einrichtungsmaerkte
        food.groceries|GLOBUS SB WARENHAUS
        food.groceries|trinkgut Getränkemarkt
        food.bakery|Backfactory 211
        food.restaurants|Gelateria Dolce
        food.restaurants|SUMUP *KAFFEEROESTEREI ROT
        shopping.clothing|H+M 123 KOELN
        shopping.clothing|H & M Hennes & Mauritz
        shopping.clothing|HM DE0123
        shopping.clothing|H&M Online
        shopping.clothing|hm.com
        shopping.clothing|H UND M HUNDM 0815
        shopping.clothing|PayPal *H&M
        shopping.clothing|C&A 1234
        shopping.clothing|ZALANDO SE
        shopping.clothing|ZARA 44
        shopping.clothing|DEICHMANN
        shopping.clothing|Deichmann SE 99 Berlin
        shopping.clothing|TK MAXX
        shopping.clothing|TK Maxx 456 Bremen
        shopping.clothing|PRIMARK
        shopping.clothing|New Yorker
        shopping.clothing|KiK 123
        shopping.clothing|Ernsting's family
        shopping.clothing|Takko Fashion
        shopping.clothing|Uniqlo
        shopping.clothing|Esprit
        shopping.clothing|Tom Tailor Store 12
        shopping.clothing|Modehaus Beispiel
        shopping.clothing|Schuhhaus Beispiel
        shopping.clothing|Görtz 17
        shopping.clothing|Bonprix
        shopping.clothing|SumUp *Modehaus Beispiel
        # shops of all kinds
        shopping|ACTION 1234
        shopping|WOOLWORTH
        shopping|TEDI
        shopping|TCHIBO GMBH
        shopping|AMAZON EU SARL
        shopping|Galeria 22
        shopping|NKD
        shopping|Blumen Rose
        shopping|Blumenladen Beispiel
        shopping|Florist Beispiel
        shopping|Kiosk am Markt
        shopping|Gärtnerei Beispiel
        shopping|Nanu-Nana
        shopping.furniture|IKEA DEUTSCHLAND
        shopping.furniture|JYSK 123
        shopping.furniture|Möbelhaus Beispiel
        shopping.furniture|XXXLutz 3
        shopping.electronics|MEDIAMARKT
        shopping.electronics|Media Markt 55
        shopping.electronics|SATURN 77
        shopping.electronics|Cyberport
        shopping.electronics|expert 12
        shopping.hardware|OBI BAUMARKT 4711
        shopping.hardware|HORNBACH 99
        shopping.hardware|toom Baumarkt
        shopping.hardware|BAUHAUS 1
        shopping.hardware|Baumarkt Beispiel
        shopping.hardware|hagebaumarkt
        shopping.books|Thalia 5
        shopping.books|Hugendubel
        shopping.books|Buchhandlung Beispiel
        # leisure, travel
        leisure.sports|DECATHLON
        leisure.sports|McFit GmbH
        leisure.sports|FitX
        leisure.sports|clever fit Beispielstadt
        leisure.sports|Fitnessstudio Beispiel
        leisure.sports|Hallenbad Beispiel
        leisure.sports|Freibad Beispielsee
        leisure.sports|SportScheck
        leisure|Beispiel Therme
        leisure.events|Kino Beispiel
        leisure.events|CineStar 12
        leisure.events|CinemaxX Hamburg
        leisure.events|Lichtspiele Beispiel
        travel.accommodation|Hotel Beispielhof
        travel.accommodation|Parkhotel Beispiel
        travel.accommodation|Motel One
        travel.accommodation|BOOKING.COM
        travel.accommodation|Hostel Beispiel
        travel.flights|LUFTHANSA
        travel.flights|Ryanair 123
        # fuel, cars, transport
        vehicle.fuel|TANKSTELLE SCHULZE
        vehicle.fuel|Shell 1234
        vehicle.fuel|ARAL AG
        vehicle.fuel|STAR TANKSTELLE
        vehicle.fuel|Aral Station 123456
        vehicle.fuel|ESSO TANKSTELLE 12
        vehicle.fuel|JET Tankstelle Berlin
        vehicle.fuel|HEM 123
        vehicle.fuel|AVIA 88
        vehicle.fuel|OMV Tankstelle
        vehicle.fuel|TOTALENERGIES 5
        vehicle.fuel|Freie Tankstelle Beispiel
        vehicle.parking|PARKHAUS CITY
        vehicle.parking|Tiefgarage Beispiel
        vehicle.parking|APCOA PARKING
        vehicle.parking|EasyPark
        vehicle.carwash|Mr. Wash
        vehicle.carwash|Waschanlage Beispiel
        vehicle.maintenance|ATU 0815
        vehicle.maintenance|Carglass
        vehicle.maintenance|Euromaster 5
        vehicle.maintenance|Autowerkstatt Beispiel
        transport.public|DB VERTRIEB GMBH
        transport.public|FLIXBUS
        transport.public|BVG Berlin
        transport.taxi|UBER BV
        subscriptions.streaming|NETFLIX.COM
        subscriptions.streaming|PayPal *Spotify
        housing.internet|Vodafone GmbH
        insurance.health|AOK Bayern
        insurance.health|TECHNIKER KRANKENKASSE
        education|Duolingo
        # traps: persons
        -|Max Mustermann
        -|Erika Mustermann|iban
        -|Hans Bäcker
        -|Bäcker, Hans
        -|Peter Metzger
        -|Metzger Peter
        -|Sabine Fleischer
        -|Thomas Backhaus
        -|Bäcker Thomas
        -|Herr Bäcker
        -|Frau Metzger
        -|Anna Rossmann
        -|Michael Deichmann
        -|Julia Douglas
        -|Klaus Thalia
        -|Peter Hahn|iban
        -|Otto Beispiel
        -|Otto|iban
        -|Müller|iban
        -|Backhaus|iban
        -|Metzger|iban
        -|Bäcker|iban
        -|Stefan Saturn
        -|Maria Hotel Beispielfrau Bank
        -|Paul Roller
        -|Lena Action
        # traps: companies that sell to a trade, or only sound like a shop
        -|Bäckereitechnik Beispiel GmbH
        -|Bäckerei Technik Beispiel
        -|Hotelbedarf Beispiel GmbH
        -|Hotel Bedarf Beispiel
        -|Apothekenbedarf Beispiel
        -|Restaurant Einrichtungen Beispiel
        -|Metzgerei Maschinen Beispiel
        -|Friseurbedarf Beispiel
        -|Kino Verlag Beispiel
        -|Beispiel Fitness Software
        -|Hotel Software Beispiel AG
        -|Tankstellen Service Beispiel
        -|Apotheker und Aerztebank
        -|Bäckerinnung Beispielstadt
        -|Hotel Restaurant Beispiel
        -|Kiosk Restaurant Beispiel
        -|Beispiel Immobilien GmbH
        -|Muster GmbH
        -|Beispiel AG
        -|Stadtkasse Beispielstadt
        -|Aldiana Club
        -|Amazonas Reisen
        -|Starkstrom Beispiel
        -|Dmitri Beispiel
        -|Müller Bau GmbH
        -|Junge Union Beispielstadt
        -|Action Medeor Beispiel
        -|Stadt Beispiel Hallenbau
        -|Sportverein Beispiel
        -|PayPal Europe S.a.r.l. et Cie
        -|Klarna Bank AB
        -|SumUp *Beispiel
        -|PayPal *Hans Beispiel
        -|Dauerauftrag Miete Beispiel
        -|Ueberweisung an Beispiel
        -|Kita Beispiel
        -|Backup Service Beispiel
        -|Optikerverband Beispiel
        -|Zara Beispiel|iban
        -|Max Shell
        -|Deutsche Beispiel Holding
        -|Beispiel Consulting
        # cards that pay from an account number stay shops
        food.bakery|Bäcker Beispiel|iban|elv
        shopping.clothing|DEICHMANN SE|iban
        food.groceries|REWE Markt GmbH|iban
        """;

    private static IEnumerable<(string? Key, string Name, bool Iban, string Purpose)> Cases() =>
        Table.Split('\n').Select(l => l.Trim()).Where(l => l.Length > 0 && l[0] != '#').Select(l => l.Split('|'))
            .Select(p => ((string?)(p[0] == "-" ? null : p[0]), p[1], p.Contains("iban"), p.Contains("elv") ? "ELV Kartenzahlung" : ""));

    [Fact]
    public void Shops_are_recognised_and_nothing_is_ever_guessed_wrong()
    {
        var cases = Cases().ToList();
        var wrong = new List<string>();
        var open = new List<string>();
        int shops = 0, right = 0;
        foreach (var (key, name, iban, purpose) in cases)
        {
            var got = Catalog.Explain(-9.90m, name, purpose, null, iban)?.Key;
            if (key is not null) shops++;
            if (got is not null && got != key) wrong.Add($"{name}: {got}, expected {key ?? "open"}");
            else if (got is null && key is not null) open.Add(name);
            else if (key is not null) right++;
        }
        output.WriteLine($"{cases.Count} counterparties, {shops} shops: right {right}, open {open.Count}, wrong {wrong.Count}");
        foreach (var x in open) output.WriteLine("open  " + x);
        foreach (var x in wrong) output.WriteLine("wrong " + x);

        Assert.True(cases.Count >= 300, $"only {cases.Count}");
        Assert.Empty(wrong);
        Assert.True(right * 100 >= shops * 95, $"{right} of {shops}: {string.Join("; ", open)}");
    }
}
