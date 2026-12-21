using System.Text;
using System.Text.RegularExpressions;
using Finance.Banks.EnableBanking;
using Finance.Bookings;
using Finance.Imports;

namespace Finance.Banks.FinTs;

/// <summary>
/// The rows and the identities of a FinTS read, turned into what the sync of every provider works with (ARCHITECTURE 6.9): the bookings of an MT940 as
/// <see cref="KeyedRow"/>s for <c>BankIngest.Plan</c>, and an account as the identity a <c>bank_accounts</c> row is found by. Pure: no database, no clock.
/// </summary>
public static partial class FinTsRows
{
    [GeneratedRegex(@"^[A-Z]{2}[0-9]{2}[A-Z0-9]{11,30}$", RegexOptions.CultureInvariant | RegexOptions.NonBacktracking)]
    private static partial Regex IbanShape();

    public static bool CanBeKeyed(FinTsAccount a) => !string.IsNullOrWhiteSpace(a.Iban) || !string.IsNullOrWhiteSpace(a.AccountNumber);

    /// <summary>
    /// An account is told apart by the bank's id and its IBAN, or, a depot having none, its number and sub-account (FullWorth inventory 4.2), as an
    /// <see cref="IbanToken"/> over them: the identity is a keyed hash and no account number stands in the database in the clear (ARCHITECTURE 1.3).
    /// </summary>
    public static string Identity(IbanToken tokens, FinTsAccount a) =>
        tokens.Of(FinTsBanks.Default.Id + "|" + (!string.IsNullOrWhiteSpace(a.Iban) ? a.Iban : $"{a.AccountNumber}|{a.SubAccount}"));

    /// <summary>
    /// The transactions of one answer as keyed rows, booked ones before pending ones (identical rows are interchangeable, so only their count matters,
    /// but the count must not depend on the order of two sections). <c>#n</c> counts identical keys across the pages of one read (<paramref name="counter"/>).
    /// A row whose amount or currency is not money is refused with the reason of the file readers, never guessed.
    /// </summary>
    public static (IReadOnlyList<KeyedRow> Rows, IReadOnlyDictionary<string, int> Refused) Read(IReadOnlyList<FinTsTransaction> transactions, string sourceAccount, IbanToken tokens, BankIngest.ReadState counter)
    {
        var rows = new List<KeyedRow>();
        var refused = new Dictionary<string, int>();
        foreach (var t in transactions.OrderBy(t => t.Pending))
        {
            var money = Money.Of(t.Amount, t.Currency);
            if (!money.Ok)
            {
                var reason = money.Error!.Code switch { "money.too_many_digits" => ImportFile.AmountTooPrecise, "money.too_large" => ImportFile.AmountTooLarge, _ => ImportFile.CurrencyUnknown };
                refused[reason] = refused.GetValueOrDefault(reason) + 1;
                continue;
            }
            var counterparty = ImportFile.Clean(t.Counterparty ?? "", BookingLimits.Counterparty);
            var purpose = ImportFile.Clean(TransactionPurpose.Normalize(t.Description, counterparty) ?? t.Description ?? "", BookingLimits.Purpose);
            var candidate = new Candidate(sourceAccount, null, t.BookingDate, t.ValueDate, money.Value, counterparty, purpose, t.Pending ? Candidate.Pending : Candidate.Booked, null, null, Encoding.UTF8.GetBytes(t.RawSource));
            // ?31 holds an IBAN or an account number; only an IBAN is a token (the pairing of two own accounts looks for it)
            var iban = t.CounterpartyAccount is { } account && IbanShape().IsMatch(IbanToken.Normalise(account)) ? IbanToken.Normalise(account) : null;
            var row = new BankRow(candidate, null, null, iban is null ? null : Convert.FromHexString(tokens.Of(iban)), iban?[^4..]);
            rows.Add(new KeyedRow(row, $"{t.ExternalKey}#{counter.Next(t.ExternalKey)}", null));
        }
        return (rows, refused);
    }
}
