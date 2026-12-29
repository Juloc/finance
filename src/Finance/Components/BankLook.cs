using System.Globalization;
using Base.Ui;

namespace Finance.Pages;

/// <summary>
/// How a bank looks in the app: one colour per bank, the same on every one of its accounts, and its short name as a sign in that colour. The colours of the banks people here mostly have stand in AccountCards.css (<c>bank-…</c>); any other bank
/// gets one of the ten picture colours from its name, so two accounts of one bank never differ. The repository holds no logos: they are the banks' trademarks and do not belong in a public repository; the running app may fetch the picture of a bank from its own website and keeps it in its database (<see cref="Finance.Banks.BankPictures"/>).
/// </summary>
internal static class BankLook
{
    // the first line that fits wins: the part of the name as banks and people write it, the class, the short name on the plate (null: as it was given)
    private static readonly (string Part, string Key, string? Sign)[] Known =
    [
        ("sparkasse", "sparkasse", "Sparkasse"), ("deutsche kreditbank", "dkb", "DKB"), ("dkb", "dkb", "DKB"), ("ing-diba", "ing", "ING"), ("ing diba", "ing", "ING"), ("n26", "n26", "N26"),
        ("trade republic", "trade", "TRADE REPUBLIC"), ("volksbank", "vr", null), ("raiffeisen", "vr", null), ("vr bank", "vr", null), ("vr-bank", "vr", null), ("comdirect", "comdirect", "comdirect"),
        ("commerzbank", "commerzbank", "Commerzbank"), ("postbank", "postbank", "Postbank"), ("deutsche bank", "deutsche", "Deutsche Bank"), ("hypovereinsbank", "hvb", "HypoVereinsbank"), ("santander", "santander", "Santander"), ("paypal", "paypal", "PayPal"),
        ("revolut", "revolut", "Revolut"), ("consorsbank", "consors", "Consorsbank"), ("targobank", "targo", "TARGOBANK"), ("american express", "amex", "AMEX"), ("klarna", "klarna", "Klarna"), ("c24", "c24", "C24"),
        ("wise", "wise", "Wise"), ("scalable", "scalable", "Scalable"),
    ];

    // where the app icon of a bank's website lies: constants, the only addresses the app ever asks for a bank's picture (BankPictures), never one from a bank's data, an account or a form.
    // A bank whose icon is only its name in small letters (DKB, C24, Amex, Consorsbank) or that offers none has no line: its sign says more. An address that is gone brings no picture, and the sign stays
    private static readonly Dictionary<string, string> Icons = new(StringComparer.Ordinal)
    {
        ["sparkasse"] = "https://www.sparkasse.de/apple-touch-icon.png",
        ["ing"] = "https://cdn.ing.de/ing-cms-ui/157.0.2/assets/favicons/apple-touch-icon.png",
        ["n26"] = "https://n26.com/_build/logo-256x256.png",
        ["commerzbank"] = "https://www.commerzbank.de/ms/media/favicons/apple-touch-icon-152x152_A.png",
        ["postbank"] = "https://www.postbank.de/etc/designs/pb-eccs-pb/icons/pb-favicon-192x192.png",
        ["deutsche"] = "https://www.deutsche-bank.de/etc/designs/db-eccs-pws-pwcc/assets/db-favicon-192x192.png",
        ["hvb"] = "https://www.hypovereinsbank.de/etc/designs/hypovereinsbank/img/favicon/apple-touch-icon.png",
        ["santander"] = "https://www.santander.com/apple-touch-icon.png",
        ["paypal"] = "https://www.paypalobjects.com/webstatic/icon/pp258.png",
        ["revolut"] = "https://assets.revolut.com/assets/favicons/apple-touch-icon.png",
        ["targo"] = "https://www.targobank.de/apple-touch-icon.png",
        ["klarna"] = "https://owp.klarna.com/public/klarna/appIcon.png",
        ["wise"] = "https://wise.com/public-resources/assets/icons/wise-personal/android_chrome_192x192.png",
        ["scalable"] = "https://de.scalable.capital/apple-icon.png",
    };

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

    /// <summary>For a sign without a picture: the class of a bank the app knows (its colour) and its short name where that has up to three letters.</summary>
    public static (string? Own, string? Letters) Short(string institution) => Find(institution) is { } k ? ("bank-" + k.Key, k.Sign is { Length: <= 3 } sign ? sign : null) : default;

    /// <summary>The bank's key when the app knows where its picture lies, else null: what the picture is kept under.</summary>
    public static string? PictureKey(string institution) => Find(institution) is { } k && Icons.ContainsKey(k.Key) ? k.Key : null;

    /// <summary>Where the picture of a key of the table lies.</summary>
    public static Uri Icon(string key) => new(Icons[key]);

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
