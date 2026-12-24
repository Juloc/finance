using System.Globalization;
using Base.Ui;

namespace Finance.Pages;

/// <summary>
/// How a bank looks in the app: one colour per bank, the same on every one of its accounts, and its short name as a sign in that colour. The colours of the banks people here mostly have stand in AccountCards.css (<c>bank-…</c>); any other bank
/// gets one of the ten picture colours from its name, so two accounts of one bank never differ. The app ships no logos: they are the banks' trademarks and do not belong in a public repository.
/// </summary>
internal static class BankLook
{
    // the first line that fits wins: the part of the name as banks and people write it, the class, the short name on the plate (null: as it was given)
    private static readonly (string Part, string Key, string? Sign)[] Known =
    [
        ("sparkasse", "sparkasse", "Sparkasse"), ("deutsche kreditbank", "dkb", "DKB"), ("dkb", "dkb", "DKB"), ("ing-diba", "ing", "ING"), ("ing diba", "ing", "ING"), ("n26", "n26", "N26"), ("trade republic", "trade", "TRADE REPUBLIC"),
        ("volksbank", "vr", null), ("raiffeisen", "vr", null), ("vr bank", "vr", null), ("vr-bank", "vr", null), ("comdirect", "comdirect", "comdirect"), ("commerzbank", "commerzbank", "Commerzbank"), ("postbank", "postbank", "Postbank"),
        ("deutsche bank", "deutsche", "Deutsche Bank"), ("hypovereinsbank", "hvb", "HypoVereinsbank"), ("santander", "santander", "Santander"), ("paypal", "paypal", "PayPal"), ("revolut", "revolut", "Revolut"), ("consorsbank", "consors", "Consorsbank"),
        ("targobank", "targo", "TARGOBANK"), ("american express", "amex", "AMEX"), ("klarna", "klarna", "Klarna"), ("c24", "c24", "C24"), ("wise", "wise", "Wise"), ("scalable", "scalable", "Scalable"),
    ];

    private static (string Part, string Key, string? Sign)? Find(string name)
    {
        var n = name.Trim();
        if (n.Equals("ING", StringComparison.OrdinalIgnoreCase) || n.StartsWith("ING ", StringComparison.OrdinalIgnoreCase)) return ("ing", "ing", "ING");
        foreach (var k in Known)
        {
            var at = n.IndexOf(k.Part, StringComparison.OrdinalIgnoreCase);
            // a short part is a word of its own ("Wise", never "Likewise"); a bank's kind may end a longer word ("Kreissparkasse")
            if (at >= 0 && (k.Part is "sparkasse" or "volksbank" or "raiffeisen" || at == 0 || !char.IsLetterOrDigit(n[at - 1]))) return k;
        }
        return null;
    }

    /// <summary>The class that gives a card its colour. Without a bank (cash, a wallet) the kind of account stands in for it.</summary>
    public static string Class(string institution, string kind = "") =>
        Find(institution) is { } k ? "bank-" + k.Key : "cat-" + Tone(institution.Trim().Length > 0 ? institution : kind).ToString(CultureInfo.InvariantCulture);

    /// <summary>What stands on the plate.</summary>
    public static string Sign(string institution) => Find(institution) is { Sign: { } sign } ? sign : institution;

    /// <summary>One of the ten picture colours from a name, the same after every start (string.GetHashCode is not).</summary>
    internal static int Tone(string name)
    {
        var sum = 2166136261u;
        foreach (var c in name.Trim().ToUpperInvariant()) sum = unchecked((sum ^ c) * 16777619u);
        return (int)(sum % 10);
    }
}
