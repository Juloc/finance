using System.Globalization;
using System.Text.RegularExpressions;

namespace Finance.Banks.FinTs;

/// <summary>
/// Liest die Depotaufstellung, die HIWPD als MT535 mitbringt.
///
/// Vorher gab es das nicht. Der Bestand wurde aus den Feldern des Segments GERATEN: die erste Zahl
/// galt als Stueckzahl, die zweite als Kurs, die dritte als Wert, und was uebrig blieb, hiess
/// "Wertpapier". Das ist keine Auslegung eines Formats, sondern eine Vermutung - und sie ist falsch,
/// sobald ein Feld fehlt oder eines dazukommt. Ein Depot mit falscher Stueckzahl sieht aus wie ein
/// Depot; auffallen wuerde es erst am Vermoegen.
///
/// MT535 ist ein SWIFT-Format aus Bloecken. Was hier gebraucht wird, steht in den Feldern eines
/// <c>FIN</c>-Blocks innerhalb von <c>SUBSAFE</c>:
///
/// <code>
/// :35B:ISIN DE0007164600     Kennung und Name (mehrzeilig)
///      SAP SE
/// :93B::AGGR//UNIT/12,5      Stueckzahl (FAMT bei Nominalwerten)
/// :90B::MRKT//ACTU/EUR120,5  Kurs in Waehrung  (90A: in Prozent)
/// :98A::PRIC//20260915       Kursdatum
/// :19A::HOLD//EUR1506,25     Marktwert
/// :94B::SAFE//EXCH/XETR      Handelsplatz
/// </code>
///
/// Gelesen wird nur, was dasteht. Fehlt ein Feld, bleibt der Wert leer - keine Ersatzzahl, kein
/// Ersatzname. Ein Bestand ohne Kennung UND ohne Namen wird verworfen, weil er nichts benennt.
/// </summary>
public static class Mt535Parser
{
    private static readonly Regex BlockStart = new(@"^:16R:(?<name>\w+)\s*$", RegexOptions.Compiled);
    private static readonly Regex BlockEnd = new(@"^:16S:(?<name>\w+)\s*$", RegexOptions.Compiled);
    private static readonly Regex FieldStart = new(@"^:(?<tag>\d{2}[A-Z]?):(?<rest>.*)$", RegexOptions.Compiled);
    private static readonly Regex Isin = new(@"\b(?<isin>[A-Z]{2}[A-Z0-9]{9}\d)\b", RegexOptions.Compiled);
    // Das Dezimalkomma ist in SWIFT PFLICHT, die Stellen dahinter sind es nicht: eine runde Menge
    // steht als "10," da. Deshalb \d* und nicht \d+ - mit \d+ passte der Ausdruck auf "10," nirgends,
    // und aus der gemeldeten Menge wurde nichts.
    // "250,204081+EUR" - Betrag, Vorzeichen, Waehrung, in dieser Reihenfolge.
    private static readonly Regex CostAmount = new(@"^(?<value>\d+(?:[.,]\d*)?)(?<sign>[+-])(?<currency>[A-Z]{3})$", RegexOptions.Compiled);
    private static readonly Regex Amount = new(@"(?<currency>[A-Z]{3})?(?<value>-?\d+(?:[.,]\d*)?)\s*$", RegexOptions.Compiled);

    /// <summary>Wahr, wenn der Text wie eine MT535-Aufstellung aussieht.</summary>
    public static bool LooksLikeStatement(string? text) =>
        !string.IsNullOrWhiteSpace(text) && text.Contains(":16R:", StringComparison.Ordinal) && text.Contains(":35B:", StringComparison.Ordinal);

    /// <summary>
    /// Welche Felder in jedem FIN-Block standen - die KENNUNGEN, nicht ihr Inhalt.
    ///
    /// "3 von 4 gelesen" ist eine andere Frage als "null Bestaende": ein Block ist da und faellt trotzdem
    /// heraus. Zwei Stellen koennen das tun, und beide taten es stumm - ein Bestand ohne :35B: wird
    /// verworfen, und einer ohne lesbare Menge wird bei der Uebernahme uebersprungen.
    ///
    /// Die Tags sagen, welcher Fall es ist: fehlt dem vierten Block das Mengenfeld, steht seine Menge
    /// in einem Feld, das hier nicht gelesen wird, oder fehlt die Kennung. Namen, Kennnummern und
    /// Betraege bleiben drin, wo sie hingehoeren.
    /// </summary>
    public static IReadOnlyList<string> FieldShape(string statement) =>
        Blocks(statement).Select(block => string.Join("+", block.Keys.Order(StringComparer.Ordinal))).ToArray();

    /// <summary>
    /// Der Aufbau des Fliesstexts der Bloecke (:70E:) - mit MASKIERTEN Ziffern UND Buchstaben.
    ///
    /// :70E: ist das Feld, in dem die deutsche Auspraegung von MT535 zusaetzliche Angaben unterbringt, und die
    /// Bank schickt es in JEDEM Block mit. Es kann Wertpapiernamen, Kennnummern und Betraege enthalten; ein
    /// Depotbestand gehoert seinem Eigentuemer und hat in keinem Log etwas verloren (Pruefung der Phase B: auch
    /// die Woerter koennen Namen sein). Uebrig bleiben nur Laenge, Zeilenumbrueche und Zeichenarten:
    /// "Xxxxxxxxxxxxx XXX ###,##". Die Zeile geht ausserdem nur auf die Stufe Debug ins Log, nie darueber.
    /// </summary>
    public static IReadOnlyList<string> NarrativeShape(string statement) =>
        Blocks(statement)
            .Select(block => block.TryGetValue("70E", out var values) ? string.Join(" ¦ ", values) : string.Empty)
            .Select(Masked)
            .ToArray();

    /// <summary>Jede Ziffer wird '#', jeder Buchstabe 'x' oder 'X', jeder Zeilenumbruch '·'. Der Aufbau bleibt, der Inhalt geht.</summary>
    private static string Masked(string text) =>
        text.Length == 0 ? "-" : string.Concat(text.Select(c => char.IsDigit(c) ? '#' : char.IsUpper(c) ? 'X' : char.IsLetter(c) ? 'x' : c == '\n' ? '·' : c));
    private static readonly Regex NoHoldingsFlag = new(@"^:17B::ACTI//N\s*$", RegexOptions.Compiled | RegexOptions.Multiline);

    /// <summary>
    /// Wahr, wenn die Aufstellung selbst sagt, dass das Depot nichts haelt (<c>:17B::ACTI//N</c>, das Kennzeichen "Bestaende vorhanden: nein"). Das ist ein leeres Depot, kein unlesbarer Bericht.
    /// Fehlt das Kennzeichen oder steht <c>Y</c> da, ohne dass ein Bestand zu lesen ist, bleibt der Bericht, was er war: ein Bericht, aus dem nichts wurde.
    /// </summary>
    public static bool StatesNoHoldings(string statement) => NoHoldingsFlag.IsMatch(statement) && !Blocks(statement).Any();

    /// <summary>Die Bestaende der Aufstellung, in der Reihenfolge, in der sie dastehen.</summary>
    public static IReadOnlyList<FinTsHolding> Parse(string statement) =>
        Blocks(statement).Select(Build).OfType<FinTsHolding>().ToArray();

    /// <summary>
    /// Die FIN-Bloecke der Aufstellung, jeder als seine Felder. Nur die Zerlegung, keine Deutung.
    ///
    /// Der Bestand ist der FIN-Block. Nur er.
    ///
    /// Hier wurde vorher ein umschliessendes :16R:SUBSAFE VERLANGT, und ohne das wurde keine
    /// einzige Zeile gelesen. Die Bank schickt keines - ihre FIN-Bloecke stehen direkt nach GENL.
    /// Das Ergebnis war ein Depot mit null Bestaenden, waehrend die Bank ein MT535 geliefert hatte:
    ///
    ///   HIWPD=1, v6:MT535:<Laenge>-Zeichen, Bestaende=0
    ///
    /// SUBSAFE ist eine Klammer, kein Inhalt, und in MT535 nicht garantiert. Was zaehlt, ist FIN:
    /// alles zwischen :16R:FIN und dem zugehoerigen :16S:FIN gehoert zu EINEM Bestand, auch die
    /// Felder seiner Unterbloecke (FINSUB, SUBBAL). Alles ausserhalb - GENL, ADDINFO - ist keiner.
    /// </summary>
    private static IEnumerable<Dictionary<string, List<string>>> Blocks(string statement)
    {
        if (string.IsNullOrWhiteSpace(statement)) yield break;

        // Ein Feld darf ueber mehrere Zeilen gehen (der Name in :35B: tut es fast immer).
        var depth = 0;
        Dictionary<string, List<string>>? current = null;
        string? openTag = null;

        foreach (var raw in statement.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n'))
        {
            var line = raw.TrimEnd();
            if (line.Length == 0) continue;

            var start = BlockStart.Match(line);
            if (start.Success)
            {
                openTag = null;
                if (current is null)
                {
                    // Ausserhalb eines Bestands zaehlt nur der Anfang eines neuen.
                    if (start.Groups["name"].Value == "FIN") { current = []; depth = 1; }
                    continue;
                }
                depth++;
                continue;
            }

            var end = BlockEnd.Match(line);
            if (end.Success)
            {
                openTag = null;
                if (current is null) continue;
                if (--depth > 0) continue;
                yield return current;
                current = null;
                depth = 0;
                continue;
            }

            if (current is null) continue;

            var field = FieldStart.Match(line);
            if (field.Success)
            {
                openTag = field.Groups["tag"].Value;
                if (!current.TryGetValue(openTag, out var values)) current[openTag] = values = [];
                values.Add(field.Groups["rest"].Value.Trim());
                continue;
            }

            // Fortsetzungszeile des zuletzt begonnenen Feldes.
            if (openTag is not null && current.TryGetValue(openTag, out var open) && open.Count > 0)
                open[^1] = (open[^1] + "\n" + line.Trim()).Trim();
        }

        // Eine Aufstellung, der das letzte :16S:FIN fehlt, ist trotzdem eine Aufstellung.
        if (current is not null) yield return current;
    }

    private static readonly Regex WknPrefix = new(@"^/[A-Z]{2}/(?<wkn>[A-Z0-9]{6})(?![A-Z0-9])", RegexOptions.Compiled | RegexOptions.CultureInvariant);
    private static readonly HashSet<string> Acronyms = new(StringComparer.Ordinal) { "MSCI", "ETF", "ETC", "UCITS", "ACC", "DIST", "SICAV", "ADR", "USD", "EUR", "EM", "WORLD" };

    /// <summary>A name a bank writes in capitals only is shown in readable case ("ISHSIII-MSCI EM USD(ACC)" is "Ishsiii-MSCI EM USD(ACC)"): each run of letters is capitalised, short words and the usual fund acronyms stay as they are. A name with any lower case letter is left alone.</summary>
    internal static string ReadableCase(string name)
    {
        if (name.Any(char.IsLower) || !name.Any(char.IsLetter)) return name;
        return Regex.Replace(name, @"[A-Z]+", m => m.Length <= 3 || Acronyms.Contains(m.Value) ? m.Value : m.Value[0] + m.Value[1..].ToLowerInvariant());
    }

    private static FinTsHolding? Build(Dictionary<string, List<string>> fields)
    {
        var identification = First(fields, "35B");
        if (identification is null) return null;

        string? isin = null, wknInName = null;
        var nameParts = new List<string>();
        foreach (var part in identification.Split('\n'))
        {
            var text = part.Trim();
            // a bank writes the country and the WKN as "/DE/A0RPWJ" in front of the name, sometimes on a line of its own and sometimes a lone "/" above it: the WKN is the WKN, the rest of that is no name
            if (WknPrefix.Match(text) is { Success: true } prefixed) { wknInName ??= prefixed.Groups["wkn"].Value; text = text[prefixed.Length..].Trim(); }
            text = text.Trim('/', ' ');
            if (text.Length == 0) continue;
            var match = Isin.Match(text);
            if (isin is null && match.Success && text.StartsWith("ISIN", StringComparison.OrdinalIgnoreCase))
            {
                isin = match.Groups["isin"].Value;
                var rest = text[(text.IndexOf(isin, StringComparison.Ordinal) + isin.Length)..].Trim();
                if (rest.Length > 0) nameParts.Add(rest);
                continue;
            }
            nameParts.Add(text);
        }

        // Die WKN steht, wo sie ueberhaupt steht, im Zusatzblock - sechs Stellen, keine ISIN.
        var wkn = First(fields, "94B") is { } place && place.Length == 6 && place.All(char.IsLetterOrDigit) ? place : wknInName;
        var name = ReadableCase(string.Join(" ", nameParts).Trim());
        if (name.Length == 0 && isin is null) return null;

        var (quantity, _) = ReadAmount(First(fields, "93B") ?? First(fields, "93C") ?? First(fields, "93A"));
        // 90B is an amount in a currency; 90A is a percentage of the nominal (PRCT) or a discount, premium or yield, which is no price at all: a percentage is marked, the others are not read
        var (price, priceCurrency, pricePercent) = ReadPrice(First(fields, "90B"), First(fields, "90A"));
        var (market, marketCurrency) = ReadAmount(First(fields, "19A"));
        var priceDate = ReadDate(First(fields, "98A") ?? First(fields, "98C"));
        var exchange = ReadExchange(First(fields, "94B"));
        var (costPrice, costCurrency) = ReadCostPrice(First(fields, "70E"));

        return new FinTsHolding(
            isin,
            wkn,
            name.Length > 0 ? name : isin!,
            quantity ?? 0m,
            price,
            priceCurrency,
            priceDate,
            market,
            marketCurrency ?? priceCurrency,
            exchange,
            costPrice,
            costCurrency,
            pricePercent);
    }

    /// <summary>
    /// The price of a holding: the amount of <c>90B</c> in its currency, else the percentage of <c>90A::…//PRCT/</c> (no currency, marked: a bond is priced in percent of its nominal, and the quantity is the nominal).
    /// Any other <c>90A</c> qualifier (discount, premium, yield) is not a price and is left empty.
    /// </summary>
    private static (decimal? Price, string? Currency, bool Percent) ReadPrice(string? amountField, string? percentField)
    {
        if (!string.IsNullOrWhiteSpace(amountField))
        {
            var (price, currency) = ReadAmount(amountField);
            return (price, currency, false);
        }
        if (string.IsNullOrWhiteSpace(percentField) || !percentField.Split('/', StringSplitOptions.RemoveEmptyEntries).Contains("PRCT")) return (null, null, false);
        var (percent, _) = ReadAmount(percentField);
        return (percent, null, percent is not null);
    }

    /// <summary>
    /// Der Einstandskurs JE STUECK aus dem Fliesstext - der einzige Weg, ohne eingetippte Kaeufe
    /// einen Gewinn zu rechnen.
    ///
    /// Die Bank schickt ihn in jedem Block:
    ///
    /// <code>
    /// :70E::HOLD//1STK
    /// 250,204081+EUR
    /// </code>
    ///
    /// Jede Zeile dieses Feldes beginnt mit ihrer ZEILENNUMMER, unmittelbar gefolgt vom Inhalt
    /// (DK-Spezifikation MT535, "Strukturierte Belegung des Feldes :70E:"). Zeile 1 nennt die
    /// Wertpapierart - <c>1STK</c> ist Zeile 1, Art STK, NICHT "je 1 Stueck". Zeile 2 ist der
    /// Einstandskurs: <c>250,204081+EUR</c> ist Zeile 2, Kurs 50,204081 EUR. Die fuehrende 2 gehoert
    /// nicht zum Betrag. Wer das nicht trennt, liest aus 50 Euro 250 und zeigt einen Verlust, wo ein Gewinn ist.
    ///
    /// Belegt ist es an den Daten, nicht nur am Text: Stueckzahl * Kurs ergibt den Einstand der Position
    /// (<c>Mt535CostPriceTests</c> rechnet es mit erfundenen Positionen nach).
    ///
    /// Dass es der Kurs je Stueck ist und nicht der Einstandswert, sagt die Spezifikation ("Einstandspreis
    /// bzw. Einstandskurs", Zeile 2) und bestaetigen die Nachkommastellen: drei von vier Positionen
    /// tragen SECHS, und ausgerechnet die mit glatt 10 Stueck traegt zwei.
    ///
    /// Der Einstandswert ist deshalb <c>Stueckzahl * Einstandskurs</c> und wird hier NICHT gebildet:
    /// die Stueckzahl steht in einem anderen Feld, und zwei Felder zu verrechnen ist Auslegung, nicht
    /// Lesen. Nennt die Bank keine Zeile 2, bleibt es leer - kein Ersatzwert, und keine andere Zeile
    /// wird dafuer gehalten.
    /// </summary>
    private static (decimal? Price, string? Currency) ReadCostPrice(string? field)
    {
        if (string.IsNullOrWhiteSpace(field)) return (null, null);

        // Zeile 2 ist der Einstandskurs; ihre Nummer steht vor dem Betrag und gehoert nicht dazu.
        var line = field.Split('\n', StringSplitOptions.RemoveEmptyEntries)
            .Select(text => text.Trim())
            .FirstOrDefault(text => text.Length > 1 && text[0] == '2');
        if (line is null) return (null, null);

        var match = CostAmount.Match(line[1..]);
        if (!match.Success) return (null, null);

        if (!FinTsNumber.TryParse(match.Groups["value"].Value, out var value))
            return (null, null);

        var sign = match.Groups["sign"].Value == "-" ? -1m : 1m;
        return (sign * value, match.Groups["currency"].Value);
    }

    private static string? First(Dictionary<string, List<string>> fields, string tag) =>
        fields.TryGetValue(tag, out var values) && values.Count > 0 ? values[0] : null;

    /// <summary>
    /// Der Zahlenwert am Ende eines Qualifier-Feldes, samt Waehrung, wenn eine davorsteht.
    /// <c>::AGGR//UNIT/12,5</c> ergibt 12,5 ohne Waehrung, <c>::HOLD//EUR1506,25</c> ergibt 1506,25 in EUR.
    /// </summary>
    private static (decimal? Value, string? Currency) ReadAmount(string? field)
    {
        if (string.IsNullOrWhiteSpace(field)) return (null, null);
        var tail = field.Split('/', StringSplitOptions.RemoveEmptyEntries)[^1].Trim();
        var match = Amount.Match(tail);
        if (!match.Success) return (null, null);
        // MT535 schreibt Dezimalstellen mit Komma und gruppiert nie; "10," ist zehn (FinTsNumber).
        if (!FinTsNumber.TryParse(match.Groups["value"].Value, out var value))
            return (null, null);
        var currency = match.Groups["currency"].Success ? match.Groups["currency"].Value : null;
        return (value, currency);
    }

    private static DateOnly? ReadDate(string? field)
    {
        if (string.IsNullOrWhiteSpace(field)) return null;
        var tail = field.Split('/', StringSplitOptions.RemoveEmptyEntries)[^1].Trim();
        var digits = new string(tail.TakeWhile(char.IsDigit).ToArray());
        return digits.Length >= 8
            && DateOnly.TryParseExact(digits[..8], "yyyyMMdd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date)
            ? date
            : null;
    }

    /// <summary>Der Handelsplatz aus <c>::SAFE//EXCH/XETR</c>. Ohne EXCH-Kennzeichnung ist es keiner.</summary>
    private static string? ReadExchange(string? field)
    {
        if (string.IsNullOrWhiteSpace(field) || !field.Contains("EXCH", StringComparison.Ordinal)) return null;
        var parts = field.Split('/', StringSplitOptions.RemoveEmptyEntries);
        var value = parts[^1].Trim();
        return value.Length is > 0 and <= 10 ? value : null;
    }
}
