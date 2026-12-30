using System.Globalization;

namespace Finance;

/// <summary>
/// The one number parser for imported files, ported from FullWorth's <c>Validation/ImportNumber.cs</c> with its behaviour unchanged (ARCHITECTURE 2).
///
/// It exists because of a defect (FullWorth P0-1): two importers parsed with a German culture and <see cref="NumberStyles.Number"/>, which allows
/// thousands, and .NET does not check group sizes, so "1234.56" became 123456. An .xlsx was misread every time, because OOXML stores cells invariant.
///
/// So the separators in the text decide, never a culture:
/// <list type="bullet">
///   <item>Both separators present: the LAST one is the decimal mark ("1.234,56", "1,234.56").</item>
///   <item>One separator, repeated: grouping ("1.234.567").</item>
///   <item>One separator once with 1 or 2 digits after it: decimal, because a group always has three ("1234.5", "0,99").</item>
///   <item>One separator once with more than 3 digits after it: decimal ("12.3456789").</item>
///   <item>One separator once after a leading zero ("0,500"): decimal, whatever follows, because a group never follows a zero.</item>
///   <item>One separator once with exactly 3 digits after it: ambiguous ("1.234" is 1234 in a German export and 1.234 in an English one). The caller
///         decides with <see cref="ThreeDigitTail"/>, because the answer depends on the field: money has two decimals, a price or a quantity may have more.</item>
/// </list>
/// </summary>
public static class ImportNumber
{
    /// <summary>The digits a <see cref="decimal"/> keeps exactly.</summary>
    private const int MaxDigits = 28;

    /// <summary>How to read a single separator followed by exactly three digits.</summary>
    public enum ThreeDigitTail
    {
        /// <summary>"1.234" is 1234. Right for amounts of money, which carry two decimals.</summary>
        Grouping,

        /// <summary>"1.234" is 1.234. Right for unit prices and quantities.</summary>
        Decimal
    }

    /// <summary>How an amount of money in this currency is read: with three decimals (KWD) "1,500" is one and a half, otherwise fifteen hundred. A field of the app and a cell of a CSV follow the same rule.</summary>
    public static ThreeDigitTail TailFor(string currency) => Money.Digits(currency.Trim().ToUpperInvariant()) == 3 ? ThreeDigitTail.Decimal : ThreeDigitTail.Grouping;

    /// <summary>The number, or a <see cref="FormatException"/> that names the original text (also for blank text).</summary>
    public static decimal Parse(string? value, ThreeDigitTail tail)
    {
        if (string.IsNullOrWhiteSpace(value)) throw new FormatException("Amount is missing.");
        return Read(value, tail) ?? throw new FormatException($"Invalid amount '{value}'.");
    }

    /// <summary>
    /// The number when the text is one, else false: blank text (an empty cell is absent, never 0) and text that is not a number alike. A Try method never throws; a caller that must tell an empty field from a wrong
    /// one looks at the text first.
    /// </summary>
    public static bool TryParse(string? value, ThreeDigitTail tail, out decimal amount)
    {
        amount = 0;
        try
        {
            if (Read(value, tail) is not { } read) return false;
            amount = read;
            return true;
        }
        catch (FormatException) { return false; }
    }

    /// <summary>Null for blank text; a <see cref="FormatException"/> for text that is not a number (the two public readers above make of it what they promise).</summary>
    private static decimal? Read(string? value, ThreeDigitTail tail)
    {
        if (string.IsNullOrWhiteSpace(value)) return null;

        // Currency symbols and every space a bank export groups with; char.IsWhiteSpace includes the non-breaking and the narrow no-break space
        // of German and French exports.
        var text = new string(value
            .Where(character => character is not ('€' or '$' or '£' or '\'' or '_') && !char.IsWhiteSpace(character))
            .ToArray());
        if (text.Length == 0) return null;

        // A trailing sign ("1.234,56-") is how some exports derived from MT940 mark a debit.
        var negative = false;
        if (text.EndsWith('-') || text.EndsWith('+'))
        {
            negative = text.EndsWith('-');
            text = text[..^1];
        }
        else if (text.StartsWith('-') || text.StartsWith('+'))
        {
            negative = text.StartsWith('-');
            text = text[1..];
        }
        if (text.Length == 0) return null;

        var commas = text.Count(character => character == ',');
        var dots = text.Count(character => character == '.');
        string normalized;

        if (commas > 0 && dots > 0)
        {
            var decimalSeparator = text.LastIndexOf(',') > text.LastIndexOf('.') ? ',' : '.';
            var withoutGrouping = text.Replace(decimalSeparator == ',' ? "." : ",", "");
            normalized = decimalSeparator == ',' ? withoutGrouping.Replace(',', '.') : withoutGrouping;
        }
        else if (commas + dots == 0)
        {
            normalized = text;
        }
        else
        {
            var separator = commas > 0 ? ',' : '.';
            var parts = text.Split(separator);

            // Every segment must be digits. Checking the segments, not the joined text, is what refuses "1..2", which would otherwise become 1.2.
            if (parts.Any(part => part.Length == 0 || !part.All(char.IsAsciiDigit)))
                throw new FormatException($"Invalid amount '{value}'.");

            // a group of thousands never follows a leading zero: "0,500" is a half and "0.125" an eighth, never 500 or 125 (IMP-8, AI-7)
            var leadingLooksGrouped = parts[0].Length is >= 1 and <= 3 && parts[0][0] != '0';
            var middleAreGroups = parts[1..^1].All(part => part.Length == 3);
            var tailIsGroup = parts[^1].Length == 3;

            if (parts.Length > 2)
            {
                // A repeated separator groups, except in the rare but clear "1.234.567.89": a last segment too short for a group is the decimal part.
                if (!leadingLooksGrouped || !middleAreGroups)
                    throw new FormatException($"Invalid amount '{value}'.");
                normalized = tailIsGroup
                    ? string.Concat(parts)
                    : string.Concat(parts[..^1]) + "." + parts[^1];
            }
            else if (tailIsGroup && tail == ThreeDigitTail.Grouping && leadingLooksGrouped)
            {
                normalized = string.Concat(parts);
            }
            else
            {
                normalized = parts[0] + "." + parts[1];
            }
        }

        // decimal keeps 28 digits and rounds the rest away silently: "1.000000000000000000000000000001" would read as 1, a wrong number that looks right
        if (normalized.Where(char.IsAsciiDigit).SkipWhile(digit => digit == '0').Count() > MaxDigits) throw new FormatException($"Invalid amount '{value}'.");
        if (!decimal.TryParse(normalized, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var amount))
            throw new FormatException($"Invalid amount '{value}'.");
        return negative ? -amount : amount;
    }
}
