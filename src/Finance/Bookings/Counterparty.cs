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
}
