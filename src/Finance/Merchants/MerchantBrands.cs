using Finance.Bookings;

namespace Finance.Merchants;

/// <summary>
/// The built-in brands (ARCHITECTURE 13.2, "Brands"), pure: bank texts that all mean one merchant whatever follows (<c>AMZN Mktp DE*2X3Y4Z</c>, <c>Amazon Payments Europe S.C.A.</c>). A rule is a run of whole
/// tokens of the normalised counterparty the text must START with, so <c>Amazonas Apotheke</c> is not Amazon. The brand only names the merchant: whether the same text is also a payment provider
/// (<see cref="Finance.Transfers.PaymentProviders"/>) matters for transfer evidence alone. One more brand is one more entry.
/// </summary>
public static class MerchantBrands
{
    private static readonly (string Name, string[] Prefixes)[] All =
        [("Amazon", ["AMZN", "AMAZON"])];

    /// <summary>The names of the brands (the merchants the Assigner finds or creates).</summary>
    public static IEnumerable<string> Names => All.Select(b => b.Name);

    /// <summary>The brand a normalised counterparty belongs to, or null.</summary>
    public static string? Find(string counterpartyNorm)
    {
        if (counterpartyNorm.Length == 0) return null;
        foreach (var (name, prefixes) in All)
            foreach (var prefix in prefixes)
            {
                var tokens = prefix.Split(' ');
                var given = counterpartyNorm.Split(' ');
                if (given.Length >= tokens.Length && given.Take(tokens.Length).SequenceEqual(tokens, StringComparer.Ordinal)) return name;
            }
        return null;
    }

    /// <summary>The same for a text as the bank writes it.</summary>
    public static string? FindText(string counterparty) => Find(Counterparty.Normalise(counterparty));
}
