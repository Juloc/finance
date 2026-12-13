using System.Globalization;

namespace Finance;

/// <summary>
/// The reader for a number that is no amount of money: a rate or a percent, a count, a fact about an asset. <see cref="ImportNumber"/> has to guess for a single separator followed by
/// three digits ("1.234": a group or a decimal part?), and for a currency with two decimals it guesses "group", so "3,125" percent became 3125 (review 2026-12-13, PW-3). Here nothing is guessed:
/// <list type="bullet">
///   <item><see cref="Rate"/>: a comma or a point is the decimal mark, and there is no grouping ("3,125" and "3.125" are both 3.125).</item>
///   <item><see cref="Quantity"/>: the German rule. The comma is the decimal mark; a point groups thousands and only in groups of three ("1.250" is 1250, "1.250,5" is 1250.5, "1.25" is refused).</item>
/// </list>
/// Blank text is absent (null, never 0); text that is no number, or is malformed, is <c>wrong</c> and null, never an exception and never 0.
/// </summary>
public static class PlainNumber
{
    /// <summary>The most digits a <see cref="decimal"/> keeps exactly.</summary>
    private const int MaxDigits = 28;

    public static decimal? Rate(string? text, out bool wrong)
    {
        wrong = false;
        if (Prepare(text) is not { } s) return null;
        var (negative, body) = s;
        var parts = body.Split(',', '.');
        if (parts.Length > 2 || parts.Any(p => p.Length == 0 || !p.All(char.IsAsciiDigit))) return Refuse(out wrong);
        return Finish(negative, parts.Length == 1 ? parts[0] : parts[0] + "." + parts[1], out wrong);
    }

    public static decimal? Quantity(string? text, out bool wrong)
    {
        wrong = false;
        if (Prepare(text) is not { } s) return null;
        var (negative, body) = s;
        var comma = body.Split(',');
        if (comma.Length > 2) return Refuse(out wrong);
        var whole = comma[0];
        var fraction = comma.Length == 2 ? comma[1] : null;
        if (fraction is not null && (fraction.Length == 0 || !fraction.All(char.IsAsciiDigit))) return Refuse(out wrong);
        var groups = whole.Split('.');
        if (groups.Length > 1)
        {
            // a group has three digits; the first one has one to three and never starts with 0 ("0.500" is no way to write 500)
            if (groups[0].Length is < 1 or > 3 || groups[0][0] == '0' || groups[1..].Any(g => g.Length != 3)) return Refuse(out wrong);
        }
        if (groups.Any(g => g.Length == 0 || !g.All(char.IsAsciiDigit))) return Refuse(out wrong);
        return Finish(negative, string.Concat(groups) + (fraction is null ? "" : "." + fraction), out wrong);
    }

    private static (bool Negative, string Body)? Prepare(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        var s = new string([.. text.Where(c => !char.IsWhiteSpace(c))]);
        var negative = false;
        if (s.StartsWith('-') || s.StartsWith('+')) { negative = s[0] == '-'; s = s[1..]; }
        // "-" alone, or a second sign, is no number: the empty or signed body is handed on and refused by its parts
        return (negative, s);
    }

    private static decimal? Finish(bool negative, string normalized, out bool wrong)
    {
        wrong = false;
        if (normalized.Where(char.IsAsciiDigit).SkipWhile(d => d == '0').Count() > MaxDigits) return Refuse(out wrong);
        if (!decimal.TryParse(normalized, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var value)) return Refuse(out wrong);
        return negative ? -value : value;
    }

    private static decimal? Refuse(out bool wrong) { wrong = true; return null; }
}
