using System.Text.RegularExpressions;

namespace Finance.Banks.EnableBanking;

/// <summary>
/// The line under a booking: what a person wants to read of the purpose a bank sends (ARCHITECTURE 6.5.2). Ported from FullWorth's
/// <c>TransactionPurpose</c> with its tests (<c>TransactionPurposeTests</c>); the cut is 500 characters here, not 180: 180 was the width of a list, and a
/// list cuts by itself.
///
/// A bank puts two things into this field: the purpose, and technical references that only the bank cares about, glued together with a separator
/// that differs between banks (<c>|</c>, a line break, <c>;</c>). A piece that starts with a technical identifier (<c>mandatereference:</c>,
/// <c>creditorid:</c>, <c>eref+</c>) is dropped whole: nothing readable stands behind it. A piece that starts with a label
/// (<c>remittanceinformation:</c>, <c>SVWZ+</c>) only loses the label: the purpose itself stands behind it, and dropping the piece would drop what
/// the person wanted to see. The raw text stays in the booking's sealed <c>raw</c>.
/// </summary>
public static partial class TransactionPurpose
{
    public const int MaxLength = 500;
    private static readonly char[] Separators = ['|', ';', '\n', '\r'];

    [GeneratedRegex(@"^(?:EREF|MREF|KREF|CRED|DEBT|ABWA|ABWE|PURP|COAM|ENDTOEND\w*|MANDATE\w*|CREDITOR\w*|DEBTOR\w*|TRANSACTION(?:\s+ID)?|TXID|REFERENCE|REF)\s*[:+=]", RegexOptions.IgnoreCase | RegexOptions.NonBacktracking)]
    private static partial Regex Technical();

    [GeneratedRegex(@"^(?:REMITTANCE(?:INFORMATION)?|SVWZ|VERWENDUNGSZWECK|PURPOSE)\s*[:+=]\s*", RegexOptions.IgnoreCase | RegexOptions.NonBacktracking)]
    private static partial Regex Label();

    // the SEPA purpose runs from "SVWZ+" to the next SEPA tag, a separator or the end; found in two linear steps (a lookahead is not linear)
    [GeneratedRegex(@"(?:^|\s)SVWZ\+", RegexOptions.IgnoreCase | RegexOptions.NonBacktracking)]
    private static partial Regex SepaStart();

    [GeneratedRegex(@"\s+(?:EREF|MREF|KREF|CRED|DEBT|ABWA|ABWE|PURP|COAM)\+|\s*[|;]", RegexOptions.IgnoreCase | RegexOptions.NonBacktracking)]
    private static partial Regex SepaEnd();

    private static string? SepaPurpose(string raw)
    {
        if (SepaStart().Match(raw) is not { Success: true } start) return null;
        var rest = raw[(start.Index + start.Length)..];
        return SepaEnd().Match(rest) is { Success: true } end ? rest[..end.Index] : rest;
    }

    [GeneratedRegex(@"\s+", RegexOptions.NonBacktracking)]
    private static partial Regex White();

    [GeneratedRegex(@"^\d{14,}$", RegexOptions.CultureInvariant | RegexOptions.NonBacktracking)]
    private static partial Regex LongNumber();

    [GeneratedRegex(@"^[0-9A-F]{20,}$", RegexOptions.IgnoreCase | RegexOptions.NonBacktracking)]
    private static partial Regex LongHex();

    // the ISO 20022 transaction code: its domain, alone or with its family and sub-family ("PMNT", "PMNT-CCRD-POSD")
    [GeneratedRegex(@"^(?:PMNT|CAMT|ACMT|DERV|FORX|LDAS|PMET|SECU|TRAD|XTND)(?:\s*[-/.+]\s*[A-Z0-9]{4}){0,2}$", RegexOptions.CultureInvariant | RegexOptions.NonBacktracking)]
    private static partial Regex BankCode();

    /// <summary>What a person reads of a stored purpose: nothing when it is only a bank's transaction code, which rows read before 1.0.5-dev.58 may hold.</summary>
    public static string Readable(string purpose) => BankCode().IsMatch(purpose) ? "" : purpose;

    /// <summary>The readable purpose, or null when nothing readable is left. The counterparty is not repeated beneath itself.</summary>
    public static string? Normalize(string? raw, string? counterparty)
    {
        if (string.IsNullOrWhiteSpace(raw)) return null;
        // SVWZ+ is the explicit SEPA purpose; when it is there, the question is answered
        if (Part(SepaPurpose(raw)) is { Length: > 0 } purpose) return Limit(purpose);

        var kept = new List<string>();
        foreach (var piece in raw.Split(Separators, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var text = Part(Label().Replace(Part(piece) ?? "", ""));
            if (string.IsNullOrWhiteSpace(text) || IsTechnical(text)) continue;
            if (!string.IsNullOrWhiteSpace(counterparty) && string.Equals(text, Part(counterparty), StringComparison.OrdinalIgnoreCase)) continue;
            if (kept.Contains(text, StringComparer.OrdinalIgnoreCase)) continue;
            kept.Add(text);
            if (kept.Count == 2) break;
        }
        return kept.Count == 0 ? null : Limit(string.Join(" · ", kept));
    }

    public static bool IsTechnical(string value)
    {
        var text = value.Trim();
        return Technical().IsMatch(text) || Guid.TryParse(text, out _) || LongNumber().IsMatch(text) || LongHex().IsMatch(text) || BankCode().IsMatch(text);
    }

    private static string? Part(string? value) => string.IsNullOrWhiteSpace(value) ? null : White().Replace(value.Trim(), " ");

    private static string Limit(string value) => value.Length <= MaxLength ? value : value[..(MaxLength - 1)].TrimEnd() + "…";
}
