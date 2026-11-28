namespace Finance.Banks.FinTs;

/// <summary>
/// Every number of a FinTS message goes through <see cref="ImportNumber"/> (ARCHITECTURE 2, "no number in the app may skip it"): SWIFT writes a decimal
/// comma and no grouping, so a lone separator is always the decimal mark, whatever follows it. A round number is written with a comma and nothing
/// behind it (<c>10,</c>), and a separator without digits behind it separates nothing.
/// </summary>
internal static class FinTsNumber
{
    public static bool TryParse(string? text, out decimal value)
    {
        value = 0;
        var plain = (text ?? "").Trim().TrimEnd(',');
        if (plain.Length == 0) return false;
        try { value = ImportNumber.Parse(plain, ImportNumber.ThreeDigitTail.Decimal); return true; }
        catch (FormatException) { return false; }
    }
}
