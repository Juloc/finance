using System.Text.RegularExpressions;

namespace Finance.Depot;

/// <summary>How a security's name is shown. The name is stored as the bank sends it (a name is the bank's word and the key of its positions); a name in capitals only is shown in readable case.</summary>
public static class SecurityName
{
    private static readonly HashSet<string> Acronyms = new(StringComparer.Ordinal) { "MSCI", "ETF", "ETC", "UCITS", "ACC", "DIST", "SICAV", "ADR", "USD", "EUR", "EM", "WORLD" };

    /// <summary>"ISHSIII-MSCI EM USD(ACC)" is "Ishsiii-MSCI EM USD(ACC)": each run of letters is capitalised, short words and the usual fund acronyms stay as they are. A name with any lower case letter is left alone.</summary>
    public static string Readable(string name)
    {
        // a bank may put its own number in front of the name ("/DE/A0ABCD Fonds"): the number is shown on its own, so the name is shown without it
        name = Regex.Replace(name, @"^\s*/DE/[A-Z0-9]{6}\s+(?=\S)", "");
        if (name.Any(char.IsLower) || !name.Any(char.IsLetter)) return name;
        return Regex.Replace(name, "[A-Z]+", m => m.Length <= 3 || Acronyms.Contains(m.Value) ? m.Value : m.Value[0] + m.Value[1..].ToLowerInvariant());
    }
}
