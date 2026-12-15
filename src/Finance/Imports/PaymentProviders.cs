namespace Finance.Imports;

/// <summary>
/// The payment providers whose name stands in a bank's counterparty for many different payees (PayPal for every shop behind it). The one list: what Doppelte offers as "only for this booking" and what the apply refuses to remember as a spelling.
/// </summary>
public static class PaymentProviders
{
    /// <summary>The normalised name (<see cref="Bookings.Counterparty.Normalise"/>) and the name as it is written; a counterparty that contains the first is the provider's.</summary>
    private static readonly (string Norm, string Shown)[] Names =
    [("PAYPAL", "PayPal"), ("KLARNA", "Klarna"), ("SUMUP", "SumUp"), ("SUM UP", "SumUp"), ("STRIPE", "Stripe"), ("ADYEN", "Adyen"), ("AMAZON PAYMENTS", "Amazon Payments")];

    private static (string Norm, string Shown)? Find(string counterparty)
    {
        var norm = " " + Bookings.Counterparty.Normalise(counterparty) + " ";
        foreach (var n in Names) if (norm.Contains(" " + n.Norm, StringComparison.Ordinal)) return n;
        return null;
    }

    public static bool Is(string counterparty) => Find(counterparty) is not null;

    /// <summary>The provider's name as it is written ("PayPal"), or empty.</summary>
    public static string NameOf(string counterparty) => Find(counterparty)?.Shown ?? "";
}
