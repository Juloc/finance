using System.Text.RegularExpressions;

namespace Finance.Secrets;

/// <summary>
/// The one way a free text is made safe to show or to write into a file for people (ARCHITECTURE 1.3, 20.5): anything that looks like an IBAN, and ten digits or more in a row (an account number, a card number), becomes "…".
/// A bank's own wording of a purpose or a file's name may hold either, and an IBAN is not kept in the clear anywhere else.
/// </summary>
public static partial class IbanMask
{
    /// <summary>An IBAN, with or without its groups of four.</summary>
    [GeneratedRegex(@"[A-Za-z]{2}\d{2}(?:[ _-]?[A-Za-z0-9]{4}){2,7}(?:[ _-]?[A-Za-z0-9]{1,3})?", RegexOptions.CultureInvariant | RegexOptions.NonBacktracking)]
    private static partial Regex IbanShaped();

    /// <summary>Ten digits or more in a row, also with the spaces or dashes a name puts between them.</summary>
    [GeneratedRegex(@"\d(?:[ _-]?\d){9,}", RegexOptions.CultureInvariant | RegexOptions.NonBacktracking)]
    private static partial Regex LongNumber();

    public static string Mask(string text) => LongNumber().Replace(IbanShaped().Replace(text, "…"), "…");
}
