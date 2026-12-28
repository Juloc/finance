namespace Finance.Imports;

/// <summary>
/// The rules of the import wizard (Datei, Zuordnen, Doppelte, Prüfen), pure: which accounts of a file Finanzen knows for sure and which the person is asked about, and which step comes next.
/// </summary>
public static class ImportWizard
{
    /// <summary>The steps by their key in the address (<c>step=</c>): "accounts" is Zuordnen (the column step of a CSV), "dups" is Doppelte and "dry" is Prüfen (the name the address has always had).</summary>
    public const string Accounts = "accounts", Dups = "dups", Review = "dry";

    /// <summary>
    /// Whether a file's account goes to its account without asking: it is matched by its IBAN, another id of the file (account or depot number), the e-mail of a wallet or the provider, or the person chose it before; or by
    /// its name when the file and the account both name the same currency. Everything else is asked: an account that would be made from the file, a name that has no currency to be checked, and any account whose
    /// currency is not the file's (the amounts would be wrong), however it was found.
    /// </summary>
    /// <param name="targetCurrency">The currency of the account it goes to; null when it is not known (an account not turned on yet).</param>
    public static bool IsSure(DryAccountDto a, string? targetCurrency)
    {
        if (a.AccountId is null && a.BankAccountId is null) return false;
        var (file, target) = (Currency(a.Currency), Currency(targetCurrency));
        if (file is not null && target is not null && file != target) return false;
        if (a.Card is not null && a.MatchedBy == AccountMatching.ByName) return false;     // the statement's figures would replace those of that account
        return a.MatchedBy != AccountMatching.ByName || file is not null && target is not null;
    }

    /// <summary>Whether the currency of the file's account is not the one of the account it goes to (both known).</summary>
    public static bool CurrencyDiffers(string? fileCurrency, string? targetCurrency) =>
        Currency(fileCurrency) is { } f && Currency(targetCurrency) is { } t && f != t;

    private static string? Currency(string? code) => string.IsNullOrWhiteSpace(code) ? null : code.Trim().ToUpperInvariant();

    /// <summary>The accounts of the dry run the person is asked about (<paramref name="currencyOf"/> is the currency of one of the person's accounts, by id).</summary>
    public static IReadOnlyList<DryAccountDto> Asked(DryRunDto d, Func<Guid, string?> currencyOf) =>
        [.. d.Accounts.Where(a => !IsSure(a, a.AccountId is { } id ? currencyOf(id) : null))];

    /// <summary>
    /// The step a dry run goes on with: Zuordnen while an account is asked (a CSV has chosen its account with its columns), then Doppelte while rows are probably there already, else Prüfen. A step that has nothing to ask
    /// is skipped and counts as done.
    /// </summary>
    public static string Next(DryRunDto d, int asked, bool csv) =>
        !csv && asked > 0 ? Accounts : d.Counts.ProbablySame > 0 ? Dups : Review;

    /// <summary>The rows of a file as the start page says them: every row the reader read (the new, the enriched, the same, the probably same and the refused).</summary>
    public static int Rows(ImportCounts c) => c.New + c.Enriched + c.Same + c.ProbablySame + c.Refused.Values.Sum();
}
