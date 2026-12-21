using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace Finance.Bookings;

/// <summary>
/// How a counterparty reads on a page (pure; the stored text is never changed). The name of the merchant when the booking has one, else the bank's text cleaned for people:
/// a status word the bank glued on ("- pending") and a card prefix ("VISA", "Debitkartenumsatz") dropped, a card string cut at its slash (city and reference) and at
/// its double dot (product), country codes and reference numbers at the end dropped, a word that stands twice in a row once, and ALL CAPS in title case.
/// A text that is not all upper case keeps its own spelling. When nothing is left the trimmed bank text stands.
/// Every pattern is <see cref="RegexOptions.NonBacktracking"/> (its time grows only with the length of the text) and has no match timeout: a timeout is real time, so on a busy machine it ends a harmless match and fails the page.
/// </summary>
public static partial class CounterpartyName
{
    [GeneratedRegex(@"\s*(?:[-–—:]\s*|\(\s*)?(?:pending|vorgemerkt|reserved|reserviert)\s*\)?\s*$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.NonBacktracking)]
    private static partial Regex Status();

    private static readonly HashSet<string> CardWords = new(StringComparer.OrdinalIgnoreCase)
    { "VISA", "MASTERCARD", "MAESTRO", "GIROCARD", "DEBITKARTENUMSATZ", "DEBITKARTE", "KARTENZAHLUNG", "KARTENUMSATZ", "KREDITKARTE", "KREDITKARTENUMSATZ", "CARD" };

    private static readonly HashSet<string> Countries = new(StringComparer.Ordinal) { "DE", "AT", "CH", "IE", "LU", "NL", "BE", "FR", "IT", "ES", "PL", "CZ", "DK", "SE", "GB", "UK", "US" };

    // small words inside a name stay small ("Bäckerei am Eck"); a short word that is no such word stays upper case (AG, KG, DM)
    private static readonly HashSet<string> Small = new(StringComparer.Ordinal) { "AM", "AN", "IM", "IN", "ZU", "ZUM", "ZUR", "UND", "DER", "DIE", "DAS", "DEN", "VON", "VOM", "BEI", "AUF", "OF", "THE", "AND" };
    private static readonly Dictionary<string, string> Legal = new(StringComparer.OrdinalIgnoreCase)
    { ["GMBH"] = "GmbH", ["MBH"] = "mbH", ["LTD"] = "Ltd", ["INC"] = "Inc", ["EV"] = "e.V." };

    /// <summary>What a page shows: the merchant's name when there is one, else <see cref="Display"/> of the bank's text.</summary>
    public static string Shown(string? merchant, string? counterparty) => !string.IsNullOrWhiteSpace(merchant) ? merchant.Trim() : Display(counterparty);

    /// <summary>True when a shown name tells nothing: empty, or only reference tokens (a digit in every word, or the pattern "A-1a2b3c4d5e6f").</summary>
    public static bool IsCode(string? shown) => string.IsNullOrWhiteSpace(shown) || !IsName(shown.Trim());

    public static string Display(string? raw)
    {
        var text = Collapse(raw);
        if (text.Length == 0) return "";
        var s = Status().Replace(text, "").Trim();
        // a card string: "MERCHANT..PRODUCT.SUB/CITY.4": what stands before the slash, then before the double dot
        var slash = s.IndexOf('/', StringComparison.Ordinal);
        if (slash > 0) s = s[..slash];
        var dots = s.IndexOf("..", StringComparison.Ordinal);
        if (dots > 0) s = s[..dots];
        // the processor's star: "PAYPAL *SPOTIFY" is Spotify (a short processor before it, a name after it); "Beispielgrab* A-1a2b3c4d5e6f" is Beispielgrab (what follows is the processor's reference, not a name)
        var star = s.IndexOf('*', StringComparison.Ordinal);
        if (star >= 0 && star < s.Length - 1)
        {
            var before = s[..star].Trim();
            var after = s[(star + 1)..].Trim();
            if (after.Length > 0 && before.Length > 0 && !IsName(after)) s = before;
            else if (before.Length <= 6 && after.Length > 0) s = after;
        }
        s = s.Replace('*', ' ');
        var words = Collapse(s).Split(' ', StringSplitOptions.RemoveEmptyEntries).ToList();
        while (words.Count > 1 && CardWords.Contains(words[0])) words.RemoveAt(0);
        while (words.Count > 1 && (IsReference(words[^1]) || Countries.Contains(words[^1]))) words.RemoveAt(words.Count - 1);
        for (var i = words.Count - 1; i > 0; i--)
            if (string.Equals(Key(words[i]), Key(words[i - 1]), StringComparison.OrdinalIgnoreCase)) words.RemoveAt(i);
        if (words.Count == 0) return text;
        var joined = string.Join(' ', words).Trim(',', ';', '-', '.', ' ');
        if (joined.Length == 0) return text;
        return joined.Any(char.IsLower) ? joined : Title(joined);
    }

    [GeneratedRegex(@"KAUFUMSATZ|DEBITKARTENUMSATZ|KARTENEINSATZ|KARTENZAHLUNG|\bARN\d{8,}|\bNR\s+X{3,}\s*\d{3,}|\bVISA\s+CARD\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.NonBacktracking)]
    private static partial Regex CardText();
    [GeneratedRegex(@"(GOOGLE|APPLE)\s*PAY\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.NonBacktracking)]
    private static partial Regex Wallet();

    /// <summary>
    /// How the purpose line reads under a name. A card payment's purpose is the card network's record (card number, date, time, amount, an ARN): it reads as
    /// "card payment" and the wallet that paid (Google Pay, Apple Pay), nothing else. A purpose that only repeats the shown name is left out (empty text). Any
    /// other purpose stands as the bank sent it. The stored text is never changed.
    /// </summary>
    public static (bool Card, string? Wallet, string Text) Purpose(string? purpose, string shown)
    {
        var text = Collapse(purpose);
        if (text.Length == 0) return (false, null, "");
        if (CardText().IsMatch(text))
        {
            var w = Wallet().Match(text);
            return (true, w.Success ? (w.Groups[1].Value.Equals("google", StringComparison.OrdinalIgnoreCase) ? "Google Pay" : "Apple Pay") : null, "");
        }
        return string.Equals(Display(text), shown, StringComparison.OrdinalIgnoreCase) ? (false, null, "") : (false, null, text);
    }

    // "A-1a2b3c4d5e6f": a letter, a dash, a run of letters and digits
    [GeneratedRegex(@"^[A-Za-z]-[A-Za-z0-9]{4,}$", RegexOptions.CultureInvariant | RegexOptions.NonBacktracking)]
    private static partial Regex ReferencePattern();

    /// <summary>The text after a star is a name when at least one of its words is a word: no digit in it and not the pattern of a reference. One reference token ("A-1a2b3c4d5e6f", "2X3Y4Z") is the processor's, not a name.</summary>
    public static bool IsName(string after) =>
        after.Split(' ', StringSplitOptions.RemoveEmptyEntries).Any(t => !t.Any(char.IsDigit) && !ReferencePattern().IsMatch(t));

    private static string Key(string word) => word.Trim(',', ';', '.', '-');

    private static bool IsReference(string word) => (word.Length >= 4 && word.Count(char.IsDigit) >= word.Length - 1) || (word.Length >= 8 && word.Any(char.IsDigit) && word.All(char.IsLetterOrDigit));

    private static string Collapse(string? text)
    {
        var s = new StringBuilder();
        foreach (var c in (text ?? "").Trim()) { if (char.IsWhiteSpace(c)) { if (s.Length > 0 && s[^1] != ' ') s.Append(' '); } else s.Append(c); }
        return s.ToString();
    }

    private static string Title(string upper)
    {
        var words = upper.Split(' ');
        for (var i = 0; i < words.Length; i++) words[i] = i > 0 && Small.Contains(words[i]) ? words[i].ToLowerInvariant() : TitleWord(words[i]);
        return string.Join(' ', words);
    }

    [GeneratedRegex(@"^([A-Z0-9-]{2,})((?:\.[A-Z]{2,6})+)$", RegexOptions.CultureInvariant | RegexOptions.NonBacktracking)]
    private static partial Regex Domain();

    private static string TitleWord(string word)
    {
        if (Legal.TryGetValue(word.Trim('.'), out var legal)) return legal;
        if (word.Length <= 2) return word;
        // a web address keeps its ending small: "Netflix.com"
        if (Domain().Match(word) is { Success: true } domain) return TitleWord(domain.Groups[1].Value) + domain.Groups[2].Value.ToLowerInvariant();
        var sb = new StringBuilder(word.Length);
        var start = true;
        foreach (var c in word)
        {
            sb.Append(start ? char.ToUpper(c, CultureInfo.InvariantCulture) : char.ToLower(c, CultureInfo.InvariantCulture));
            start = c is '-' or '\'' or '.' or '&';
        }
        return sb.ToString();
    }
}
