using System.Text;

namespace Finance.Bookings;

/// <summary>The one normalisation of a counterparty (inv. data 2.6). A booking stores it beside the name, and the ingest compares and keys with it.</summary>
public static class Counterparty
{
    /// <summary>Upper case, every run of characters that are not letters or digits as one space, none at either end: what rules and matching compare.</summary>
    public static string Normalise(string counterparty)
    {
        var s = new StringBuilder(counterparty.Length);
        foreach (var c in counterparty.ToUpperInvariant())
        {
            if (char.IsLetterOrDigit(c)) s.Append(c);
            else if (s.Length > 0 && s[^1] != ' ') s.Append(' ');
        }
        return s.ToString().TrimEnd();
    }

    private static readonly HashSet<string> LegalSuffixes = new(StringComparer.Ordinal) { "AG", "GMBH", "KG", "OHG", "SE", "SA", "SAS", "BV", "NV", "INC", "LTD", "LLC", "PLC", "AB" };

    /// <summary>
    /// Who a counterparty is as a provider (ported from FullWorth's <c>ContractIdentity</c>, which contracts use too, ARCHITECTURE 13.2 and 14): upper case with the
    /// German umlauts folded, every run of other characters one space, the legal suffixes (<c>GMBH AG KG …</c>) dropped from the end.
    /// </summary>
    public static string ProviderKey(string? counterparty)
    {
        var folded = (counterparty ?? "").Trim().ToUpperInvariant().Replace("Ä", "AE", StringComparison.Ordinal).Replace("Ö", "OE", StringComparison.Ordinal)
            .Replace("Ü", "UE", StringComparison.Ordinal).Replace("ẞ", "SS", StringComparison.Ordinal).Replace("ß", "SS", StringComparison.Ordinal);
        var tokens = Normalise(folded).Split(' ', StringSplitOptions.RemoveEmptyEntries).ToList();
        while (tokens.Count > 1 && LegalSuffixes.Contains(tokens[^1])) tokens.RemoveAt(tokens.Count - 1);
        return string.Join(' ', tokens);
    }

    /// <summary>Whether two texts are the same provider: equal by <see cref="ProviderKey"/>, or one contains the other with the spaces taken out and both have at least six characters.</summary>
    public static bool SameProvider(string? a, string? b) => SameKey(ProviderKey(a), ProviderKey(b));

    /// <summary><see cref="SameProvider"/> for two texts that are provider keys already (a caller that compares one booking with many contracts makes each key once).</summary>
    public static bool SameKey(string left, string right)
    {
        if (left.Length == 0 || right.Length == 0) return false;
        if (left == right) return true;
        (left, right) = (left.Replace(" ", "", StringComparison.Ordinal), right.Replace(" ", "", StringComparison.Ordinal));
        return left.Length >= 6 && right.Length >= 6 && (left.Contains(right, StringComparison.Ordinal) || right.Contains(left, StringComparison.Ordinal));
    }
}
