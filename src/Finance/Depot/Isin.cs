using System.Text;

namespace Finance.Depot;

/// <summary>An ISIN: two letters, nine letters or digits and a check digit (Luhn over the letters expanded to 10 to 35).</summary>
public static class Isin
{
    /// <summary>The shape only (what a bank's report is trusted with: the bank is the authority on what it holds).</summary>
    public static bool HasShape(string? text) =>
        text is { Length: 12 } && char.IsAsciiLetterUpper(text[0]) && char.IsAsciiLetterUpper(text[1]) && text[2..11].All(c => char.IsAsciiLetterUpper(c) || char.IsAsciiDigit(c)) && char.IsAsciiDigit(text[11]);

    /// <summary>The shape and the check digit: what a person's entry is held to.</summary>
    public static bool IsValid(string? text)
    {
        if (!HasShape(text)) return false;
        var expanded = new StringBuilder(24);
        foreach (var c in text!) expanded.Append(char.IsAsciiDigit(c) ? c.ToString() : (c - 'A' + 10).ToString());
        var (sum, digits) = (0, expanded.ToString());
        for (var i = 0; i < digits.Length; i++)
        {
            var d = digits[i] - '0';
            if ((digits.Length - 1 - i) % 2 == 1) { d *= 2; if (d > 9) d -= 9; }
            sum += d;
        }
        return sum % 10 == 0;
    }

    public static bool IsWkn(string? text) => text is { Length: 6 } && text.All(c => char.IsAsciiLetterUpper(c) || char.IsAsciiDigit(c));
}
