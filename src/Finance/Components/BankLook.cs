using System.Globalization;
using Base.Ui;

namespace Finance.Pages;

/// <summary>
/// How a bank looks in the app: one colour per bank, the same on every one of its accounts, and its short name as a sign in that colour. The colours of the banks people here mostly have stand in AccountCards.css (<c>bank-…</c>); any other bank
/// gets one of the ten picture colours from its name, so two accounts of one bank never differ. The repository holds no logos: they are the banks' trademarks and do not belong in a public repository; the running app may fetch the picture of a bank from its own website and keeps it in its database (<see cref="Finance.Banks.BankPictures"/>).
/// </summary>
internal static class BankLook
{
    // the first line that fits wins: the part of the name as banks and people write it, the class, the short name on the plate (null: as it was given), the bank's public website (null: no picture).
    // The website is the only thing the app ever asks for a bank's picture (BankPictures): a constant here, never a host from a bank's data, an account or a form
    private static readonly (string Part, string Key, string? Sign, string? Host)[] Known =
    [
        ("sparkasse", "sparkasse", "Sparkasse", "sparkasse.de"), ("deutsche kreditbank", "dkb", "DKB", "dkb.de"), ("dkb", "dkb", "DKB", "dkb.de"), ("ing-diba", "ing", "ING", "ing.de"), ("ing diba", "ing", "ING", "ing.de"), ("n26", "n26", "N26", "n26.com"), ("trade republic", "trade", "TRADE REPUBLIC", "traderepublic.com"),
        ("volksbank", "vr", null, "vr.de"), ("raiffeisen", "vr", null, "vr.de"), ("vr bank", "vr", null, "vr.de"), ("vr-bank", "vr", null, "vr.de"), ("comdirect", "comdirect", "comdirect", "comdirect.de"), ("commerzbank", "commerzbank", "Commerzbank", "commerzbank.de"), ("postbank", "postbank", "Postbank", "postbank.de"),
        ("deutsche bank", "deutsche", "Deutsche Bank", "deutsche-bank.de"), ("hypovereinsbank", "hvb", "HypoVereinsbank", "hypovereinsbank.de"), ("santander", "santander", "Santander", "santander.de"), ("paypal", "paypal", "PayPal", "paypal.com"), ("revolut", "revolut", "Revolut", "revolut.com"), ("consorsbank", "consors", "Consorsbank", "consorsbank.de"),
        ("targobank", "targo", "TARGOBANK", "targobank.de"), ("american express", "amex", "AMEX", "americanexpress.com"), ("klarna", "klarna", "Klarna", "klarna.com"), ("c24", "c24", "C24", "c24.de"), ("wise", "wise", "Wise", "wise.com"), ("scalable", "scalable", "Scalable", "scalable.capital"),
    ];

    private static (string Part, string Key, string? Sign, string? Host)? Find(string name)
    {
        var n = name.Trim();
        if (n.Equals("ING", StringComparison.OrdinalIgnoreCase) || n.StartsWith("ING ", StringComparison.OrdinalIgnoreCase)) return ("ing", "ing", "ING", "ing.de");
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

    /// <summary>The bank's key when the app knows it and knows its website, else null: what its picture is kept under.</summary>
    public static string? PictureKey(string institution) => Find(institution) is { Host: not null } k ? k.Key : null;

    /// <summary>The website of a key of the table, else null.</summary>
    public static string? Host(string key) => Known.FirstOrDefault(k => k.Key == key).Host;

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
