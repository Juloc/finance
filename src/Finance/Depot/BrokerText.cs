using System.Globalization;
using System.Text.RegularExpressions;

namespace Finance.Depot;

/// <summary>What the text of a broker's document said: which broker it looks like, how sure the reading is (0 to 1), the trade, and what the reader had to guess or could not find.</summary>
public sealed record BrokerRead(string Broker, decimal Confidence, FileTrade? Trade, IReadOnlyList<string> Warnings);

/// <summary>
/// A trade confirmation or statement of a broker, read from its <b>text</b>, ported from FullWorth's <c>BrokerPdfTradeParser</c> (Modules/Portfolio/Investments/BrokerPdfTradeParser.cs, #143). Pure: the text of a digital PDF in
/// (from <c>pdftotext -layout</c> in FullWorth), a trade out; getting the text out of a PDF is not done here (see docs/DECISIONS.md, "Depot aus Datei").
///
/// FullWorth had one label-driven reader for every broker, not one per broker: the broker (Trade Republic, Scalable Capital, ING, DKB, comdirect, flatex) is only recognised by its name in the text and sets the confidence. The labels are
/// the German ones of a Wertpapierabrechnung (Ausführungstag, Stück, Kurs, Kurswert, Ausmachender Betrag, Provision, Kapitalertragsteuer ...). A price is read as a unit price and a value as a sum of money: "1.234" is 1,234 in the one and 1234 in the other.
/// Changed from FullWorth: the amount of the trade is the gross (Kurswert, else price times pieces, else the final amount with fees and taxes taken out), because the ledger keeps fees and taxes apart; a withholding tax is added to the taxes.
/// Only the first confirmation of a document is read, and a warning says so.
/// </summary>
public static partial class BrokerText
{
    private static readonly Regex IsinRegex = new(@"\b[A-Z]{2}[A-Z0-9]{9}[0-9]\b", RegexOptions.Compiled | RegexOptions.CultureInvariant);
    private static readonly Regex DateRegex = new(@"(?<!\d)(?<date>\d{1,2}\.\d{1,2}\.\d{4})(?!\d)", RegexOptions.Compiled | RegexOptions.CultureInvariant);
    private static readonly Regex CurrencyRegex = new(@"\b(EUR|USD|GBP|CHF|SEK|NOK|DKK|PLN|CZK|HUF|JPY|CAD|AUD)\b", RegexOptions.Compiled | RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    private const string MoneyNumber = @"[+-]?(?:\d{1,3}(?:\.\d{3})+|\d+)(?:,\d{1,8})?|[+-]?\d+\.\d{1,8}";
    private const RegexOptions Opt = RegexOptions.IgnoreCase | RegexOptions.CultureInvariant;

    public static BrokerRead Parse(string text, string defaultCurrency = "EUR")
    {
        if (string.IsNullOrWhiteSpace(text)) return new("unknown", 0m, null, ["The text is empty."]);
        var t = text.Replace(' ', ' ').Replace("\r\n", "\n").Replace('\r', '\n');
        var broker = DetectBroker(t);
        var warnings = new List<string>();
        var type = DetectType(t);
        if (type is null) { warnings.Add("type_unknown"); return new(broker, 0.2m, null, warnings); }

        var date = FindDate(t, "Ausführungstag", "Ausfuehrungstag", "Ausführungsdatum", "Ausfuehrungsdatum", "Handelstag", "Schlusstag", "Geschäftstag", "Geschaeftstag", "Datum");
        if (date is null && DateRegex.Match(t) is { Success: true } first && TryDate(first.Groups["date"].Value, out var inferred)) { date = inferred; warnings.Add("day_inferred"); }
        if (date is null) { warnings.Add("day_missing"); return new(broker, 0.3m, null, warnings); }

        var isin = IsinRegex.Match(t.ToUpperInvariant()) is { Success: true } m && Isin.IsValid(m.Value) ? m.Value : null;
        var wkn = Regex.Match(t, @"\bWKN\b\s*[:\-]?\s*(?<v>[A-Z0-9]{6})\b", Opt) is { Success: true } w ? w.Groups["v"].Value.ToUpperInvariant() : null;
        var name = FindName(t, isin);
        var quantity = FindNumber(t, "Stückzahl", "Stueckzahl", "Stück", "Stueck", "Anzahl", "Nominale");
        var price = FindMoney(t, ImportNumber.ThreeDigitTail.Decimal, out var priceCurrency, "Ausführungskurs", "Ausfuehrungskurs", "Kurs", "Preis");
        var gross = FindMoney(t, ImportNumber.ThreeDigitTail.Grouping, out var grossCurrency, "Kurswert", "Bruttobetrag", "Brutto");
        var final = FindMoney(t, ImportNumber.ThreeDigitTail.Grouping, out var finalCurrency, "Ausmachender Betrag", "Endbetrag", "Abrechnungsbetrag", "Gesamtbetrag", "Gesamtsumme", "Zu Ihren Lasten", "Zu Ihren Gunsten", "Gutschrift", "Belastung");
        var fees = Sum(t, "Provision", "Orderentgelt", "Transaktionsentgelt", "Transaktionsgebühr", "Transaktionsgebuehr", "Fremde Spesen", "Börsenplatzentgelt", "Boersenplatzentgelt", "Handelsplatzgebühr", "Handelsplatzgebuehr");
        var taxes = Sum(t, "Kapitalertragsteuer", "Solidaritätszuschlag", "Solidaritaetszuschlag", "Kirchensteuer") + Sum(t, "Quellensteuer", "ausländische Quellensteuer", "auslaendische Quellensteuer");

        decimal? value;
        if (type is "buy" or "sell")
        {
            value = gross ?? (price is > 0m && quantity is > 0m ? Math.Round(price.Value * quantity.Value, 6) : null);
            if (value is null && final is > 0m) { value = type == "buy" ? final - fees - taxes : final + fees + taxes; warnings.Add("value_derived"); }
        }
        else value = gross is > 0m ? gross : final is > 0m ? final + taxes : null;
        if (value is not > 0m) { warnings.Add("amount_missing"); return new(broker, 0.45m, null, warnings); }
        if (type is "buy" or "sell")
        {
            if (quantity is not > 0m) warnings.Add("quantity_missing");
            if (isin is null && wkn is null && name is null) warnings.Add("security_missing");
        }
        var anyCurrency = CurrencyRegex.Match(t);
        var currency = (finalCurrency ?? grossCurrency ?? priceCurrency ?? (anyCurrency.Success ? anyCurrency.Value : null))?.ToUpperInvariant() ?? defaultCurrency;
        var confidence = 0.55m + (broker != "unknown" ? 0.08m : 0m) + (isin is not null || wkn is not null ? 0.12m : 0m) + (quantity.HasValue || type is not ("buy" or "sell") ? 0.08m : 0m)
            + (price.HasValue || type is not ("buy" or "sell") ? 0.06m : 0m) + (finalCurrency is not null ? 0.05m : 0m);
        if (Regex.Matches(t, @"Wertpapierabrechnung|Kaufabrechnung|Verkaufsabrechnung", Opt).Count > 1) warnings.Add("several_confirmations");
        var withSecurity = type is "buy" or "sell" or "dividend";
        return new(broker, Math.Min(0.95m, confidence), new FileTrade(0, type, date.Value, withSecurity ? isin : null, withSecurity ? wkn : null, withSecurity ? name : null,
            type is "buy" or "sell" ? quantity : null, type is "buy" or "sell" ? price : null, value, fees, taxes, currency, broker), warnings);
    }

    private static string DetectBroker(string t)
    {
        if (Has(t, "TRADE REPUBLIC")) return "trade-republic";
        if (Has(t, "SCALABLE CAPITAL")) return "scalable-capital";
        if (Has(t, "ING-DIBA") || Regex.IsMatch(t, @"\bING\b", Opt)) return "ing";
        if (Has(t, "DEUTSCHE KREDITBANK") || Regex.IsMatch(t, @"\bDKB\b", Opt)) return "dkb";
        if (Has(t, "COMDIRECT")) return "comdirect";
        if (Has(t, "FLATEX")) return "flatex";
        return "unknown";
    }

    private static string? DetectType(string t)
    {
        var head = t.Length > 5000 ? t[..5000] : t;
        if (Regex.IsMatch(head, @"(?:Wertpapierabrechnung|Abrechnung|Kaufabrechnung)[^\n]{0,30}\bKauf\b|\bSparplanausf(?:ü|ue)hrung\b", Opt)) return "buy";
        if (Regex.IsMatch(head, @"(?:Wertpapierabrechnung|Abrechnung|Verkaufsabrechnung)[^\n]{0,30}\bVerkauf\b", Opt)) return "sell";
        if (Regex.IsMatch(head, @"Dividend(?:e|engutschrift)|Ertragsgutschrift|Ausschüttung|Ausschuettung", Opt)) return "dividend";
        if (Regex.IsMatch(head, @"Zinsgutschrift|\bZinsen\b|\bZins\b", Opt)) return "interest";
        if (Regex.IsMatch(head, @"\bVerkauf\b", Opt)) return "sell";
        if (Regex.IsMatch(head, @"\bKauf\b", Opt)) return "buy";
        return null;
    }

    private static DateOnly? FindDate(string t, params string[] labels)
    {
        foreach (var label in labels)
            if (Regex.Match(t, $@"{Regex.Escape(label)}[^\r\n]{{0,60}}?(?<d>\d{{1,2}}\.\d{{1,2}}\.\d{{4}})", Opt) is { Success: true } m && TryDate(m.Groups["d"].Value, out var d)) return d;
        return null;
    }

    private static bool TryDate(string s, out DateOnly d) => DateOnly.TryParseExact(s, ["d.M.yyyy", "dd.MM.yyyy", "d.MM.yyyy", "dd.M.yyyy"], CultureInfo.InvariantCulture, DateTimeStyles.None, out d);

    private static decimal? FindNumber(string t, params string[] labels)
    {
        foreach (var label in labels)
            if (Regex.Match(t, $@"{Regex.Escape(label)}[^\r\n]{{0,40}}?(?<v>{MoneyNumber})", Opt) is { Success: true } m && ImportNumber.TryParse(m.Groups["v"].Value, ImportNumber.ThreeDigitTail.Decimal, out var v)) return Math.Abs(v);
        return null;
    }

    /// <summary>The caller says whether it reads a sum of money or a unit price: both stand in one confirmation and "1.234" differs by a factor of a thousand.</summary>
    private static decimal? FindMoney(string t, ImportNumber.ThreeDigitTail tail, out string? currency, params string[] labels)
    {
        foreach (var label in labels)
        {
            var m = Regex.Match(t, $@"{Regex.Escape(label)}[^\r\n]{{0,80}}?(?<v>{MoneyNumber})\s*(?<c>EUR|USD|GBP|CHF|SEK|NOK|DKK|PLN|CZK|HUF|JPY|CAD|AUD)?", Opt);
            if (m.Success && ImportNumber.TryParse(m.Groups["v"].Value, tail, out var v))
            {
                currency = m.Groups["c"].Success ? m.Groups["c"].Value.ToUpperInvariant() : null;
                return Math.Abs(v);
            }
        }
        currency = null;
        return null;
    }

    private static decimal Sum(string t, params string[] labels)
    {
        decimal total = 0m;
        foreach (var label in labels)
            foreach (Match m in Regex.Matches(t, $@"{Regex.Escape(label)}[^\r\n]{{0,80}}?(?<v>{MoneyNumber})", Opt))
                if (ImportNumber.TryParse(m.Groups["v"].Value, ImportNumber.ThreeDigitTail.Grouping, out var v)) total += Math.Abs(v);
        return total;
    }

    private static string? FindName(string t, string? isin)
    {
        foreach (var label in new[] { "Wertpapierbezeichnung", "Bezeichnung", "Wertpapier" })
            if (Regex.Match(t, $@"{Regex.Escape(label)}\s*[:\-]?\s*(?<v>[^\r\n]{{3,120}})", Opt) is { Success: true } m && Clean(m.Groups["v"].Value, isin) is { } name) return name;
        if (isin is null) return null;
        var lines = t.Split('\n').Select(l => l.Trim()).Where(l => l.Length > 0).ToArray();
        var i = Array.FindIndex(lines, l => l.Contains(isin, StringComparison.OrdinalIgnoreCase));
        return i > 0 && Clean(lines[i - 1], isin) is { Length: >= 3 } c && !DateRegex.IsMatch(c) ? c : null;
    }

    private static string? Clean(string value, string? isin)
    {
        var r = Regex.Replace(value, @"\s+", " ").Trim(' ', ':', '-', '|');
        if (isin is not null) r = r.Replace(isin, "", StringComparison.OrdinalIgnoreCase).Trim(' ', ':', '-', '|');
        r = Regex.Replace(r, @"\bWKN\b.*$", "", Opt).Trim();
        return r.Length is >= 3 and <= 120 ? r : null;
    }

    private static bool Has(string t, string v) => t.Contains(v, StringComparison.OrdinalIgnoreCase);
}
