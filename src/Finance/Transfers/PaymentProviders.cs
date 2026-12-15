namespace Finance.Transfers;

/// <summary>A payment in a provider's own account (PayPal) that might be what a bank debit paid for: the booking, its day, its amount, its merchant and whether it is a transfer itself.</summary>
public sealed record ProviderPayment(Guid Id, decimal Amount, DateOnly Day, Guid? MerchantId, bool IsTransfer);

/// <summary>
/// Payment providers (ARCHITECTURE 13.2, "A payment provider"), pure. A bank debit to PayPal and the funding row in the person's PayPal account are the two legs of one transfer, and what the debit paid for
/// is the payment in the PayPal account that the funding covers. The one list of providers stands here; a second provider is one more entry.
/// </summary>
public static class PaymentProviders
{
    /// <summary>The words (normalised, whole tokens) a counterparty names a provider by, and the words an account's name or institution names it by (lower case).</summary>
    private static readonly string[] Tokens = ["PAYPAL"];

    /// <summary>
    /// The providers a bank's counterparty can name besides PayPal (Doppelte of an import: a payee behind them is many, so the file's name is for this one booking only): whole tokens, and phrases of several words. Not used for accounts.
    /// </summary>
    private static readonly (string Norm, string Shown)[] Payees =
        [("PAYPAL", "PayPal"), ("KLARNA", "Klarna"), ("SUMUP", "SumUp"), ("SUM UP", "SumUp"), ("STRIPE", "Stripe"), ("ADYEN", "Adyen"), ("AMAZON PAYMENTS", "Amazon Payments")];

    private static (string Norm, string Shown)? FindPayee(string counterparty)
    {
        var norm = " " + Finance.Bookings.Counterparty.Normalise(counterparty) + " ";
        foreach (var p in Payees) if (norm.Contains(" " + p.Norm + " ", StringComparison.Ordinal)) return p;
        return null;
    }

    /// <summary>The bank's counterparty names a payment provider (PayPal, Klarna, SumUp, Stripe, Adyen, Amazon Payments).</summary>
    public static bool IsProviderText(string counterparty) => FindPayee(counterparty) is not null;

    /// <summary>The provider's name as it is written ("PayPal"), or empty.</summary>
    public static string NameOf(string counterparty) => FindPayee(counterparty)?.Shown ?? "";

    public const int PaymentDays = 1;

    /// <summary>The same test in SQL for the account <paramref name="alias"/>: its name or institution says a provider (the import's PayPal account is named so, a PayPal bank connection has it as its institution).</summary>
    public static string AccountSql(string alias) =>
        $"(position('paypal' in lower({alias}.name || ' ' || {alias}.institution)) > 0 or {alias}.name ~ '^[^@[:space:]]+@[^@[:space:]]+\\.[^@[:space:]]+$')";

    /// <summary>The whole value is one e-mail address (x@y.z): the PayPal account of a Finanzguru export is named by its login, with no "paypal" in it.</summary>
    public static bool IsEmail(string? value) => value is { Length: > 0 } v && System.Text.RegularExpressions.Regex.IsMatch(v, @"^[^@\s]+@[^@\s]+\.[^@\s]+$", System.Text.RegularExpressions.RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(100));

    public static bool NamesProvider(string counterpartyNorm) =>
        counterpartyNorm.Length > 0 && counterpartyNorm.Split(' ').Any(t => Tokens.Contains(t, StringComparer.Ordinal));

    public static bool IsProviderAccount(string? name, string? institution) =>
        IsEmail(name) || Tokens.Any(t => ((name ?? "") + " " + (institution ?? "")).Contains(t, StringComparison.OrdinalIgnoreCase));

    /// <summary>
    /// The payment a funding leg covers: in the provider's account, the same amount with the opposite sign of the funding, the same day or one day apart, not a transfer itself, and exactly one. Null when none or several
    /// (two payments of one amount on one day cannot be told apart, so nothing is assigned).
    /// </summary>
    public static ProviderPayment? Covered(decimal fundingAmount, DateOnly fundingDay, IEnumerable<ProviderPayment> payments)
    {
        var found = payments.Where(p => !p.IsTransfer && p.Amount == -fundingAmount && Math.Abs(p.Day.DayNumber - fundingDay.DayNumber) <= PaymentDays).Take(2).ToList();
        return found.Count == 1 ? found[0] : null;
    }

    /// <summary>The merchant to give the bank booking: the covered payment's, unless the bank booking has one already (a person's, or an earlier one of this rule); null: nothing to write.</summary>
    public static Guid? MerchantFor(Guid? current, decimal fundingAmount, DateOnly fundingDay, IEnumerable<ProviderPayment> payments) =>
        current is not null ? null : Covered(fundingAmount, fundingDay, payments)?.MerchantId;
}
