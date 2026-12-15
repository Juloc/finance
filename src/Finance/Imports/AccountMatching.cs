using Finance.Accounts;
using Finance.Banks;

namespace Finance.Imports;

/// <summary>
/// Which account of the person a file's account is (pure). First by what the file names it by, against all the ids of the person's accounts: an IBAN, an e-mail, an account
/// number with its bank code, another id; then by the number alone (a depot's or an account's, the last ten digits). Only a unique account is taken: when two carry the
/// reference the choice is the person's. Failing all that, a name that fits is suggested (never the same account twice), for the person to confirm.
/// </summary>
public static class AccountMatching
{
    public const string ByName = "name", ByProvider = "provider", ByBank = "bank";

    /// <summary>Whether a source's match was only a suggestion the person has to confirm (by name, or by the provider of an e-mail).</summary>
    public static bool IsSuggestion(string? matchedBy) => matchedBy is ByName or ByProvider or ByBank;

    /// <summary>The kind of account made from a file's account, by its name (or because its reference is an e-mail, a PayPal-like wallet).</summary>
    public static string KindOf(string name, bool isEmail)
    {
        var n = name.ToLowerInvariant();
        if (isEmail || n.Contains('@') || n.Contains("paypal")) return "wallet";
        if (n.Contains("bargeld")) return "cash";
        if (n.Contains("kreditkarte") || n.Contains("credit card")) return "credit_card";
        if (new[] { "tagesgeld", "sparen", "sparkonto", "extra-konto", "pocketzins", "festgeld" }.Any(n.Contains)) return "savings";
        return "current";
    }

    /// <summary>
    /// The bank an account made from <paramref name="source"/> is at: the institution of an account of the person that goes with another account of the file with the same bank code (the codes are public, an IBAN is never
    /// kept in the clear). Empty when none says it, or when the accounts with that code disagree.
    /// </summary>
    public static string InstitutionOf(SourceRows source, IEnumerable<(string? BankCode, string? Institution)> others)
    {
        if (RevolutReader.IsRevolut(source)) return RevolutReader.Institution;
        // an account named by an e-mail address is a PayPal account (Finanzguru names it by its login), see Transfers.PaymentProviders
        if (Finance.Transfers.PaymentProviders.IsEmail(source.Name)) return "PayPal";
        if (source.BankCode is null) return "";
        var names = others.Where(o => o.BankCode == source.BankCode && !string.IsNullOrWhiteSpace(o.Institution)).Select(o => o.Institution!).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        return names.Count == 1 ? names[0] : "";
    }

    /// <summary>
    /// The bank account a source with an e-mail as its reference is suggested to: the one bank account of a PayPal connection (its provider or institution says PayPal), whether the person turned it on or not. None when there is
    /// none or more than one.
    /// </summary>
    public static BankAccountOffer? ByProviderOf(IReadOnlyList<BankAccountOffer> offers, ISet<Guid> takenAccounts, ISet<Guid> takenBank)
    {
        var fits = offers.Where(o => (o.Provider + " " + o.Institution).Contains("paypal", StringComparison.OrdinalIgnoreCase)
            && !takenBank.Contains(o.BankAccountId) && (o.AccountId is not { } a || !takenAccounts.Contains(a))).ToList();
        return fits.Count == 1 ? fits[0] : null;
    }

    /// <summary>
    /// The accounts for the sources of a bank the file names without a reference (a Revolut statement): the one account of the person at that bank (its institution says it) that keeps the source's currency.
    /// Only a unique one is taken, and each account once; a source whose bank or currency is not named is left alone.
    /// </summary>
    public static Dictionary<string, Guid> ByBanks(IReadOnlyList<SourceRows> sources, IReadOnlyDictionary<string, Guid?> targets, IReadOnlyList<NamedAccount> accounts)
    {
        var result = new Dictionary<string, Guid>(StringComparer.Ordinal);
        var taken = targets.Values.Where(t => t is not null).Select(t => t!.Value).ToHashSet();
        foreach (var s in sources.Where(s => targets[s.Key] is null && RevolutReader.IsRevolut(s) && s.Currency is not null))
        {
            var fits = accounts.Where(a => !taken.Contains(a.Id) && string.Equals(a.Currency, s.Currency, StringComparison.OrdinalIgnoreCase)
                && a.Institution.Contains(RevolutReader.Institution, StringComparison.OrdinalIgnoreCase)).ToList();
            if (fits.Count == 1) { result[s.Key] = fits[0].Id; taken.Add(fits[0].Id); }
        }
        return result;
    }

    /// <summary>The unique account for each source key; <c>Via</c> is the kind of id that matched (<c>iban</c>, <c>email</c>, <c>acct</c>, <c>depot</c>, <c>account</c>, <c>other</c>).</summary>
    public static Dictionary<string, AccountMatch> ByIds(IReadOnlyList<SourceRows> sources, IReadOnlyList<(string Token, Guid AccountId, string Kind)> found)
    {
        var result = new Dictionary<string, AccountMatch>(StringComparer.Ordinal);
        foreach (var source in sources)
        {
            var keys = source.Matches ?? [new MatchKey(AccountIds.Iban, source.Key)];
            // two tiers: the whole reference, then the bare number (which a bank code does not back up)
            foreach (var tier in new[] { keys.Where(k => k.Via != AccountIds.Account), keys.Where(k => k.Via == AccountIds.Account) })
            {
                var tokens = tier.Select(k => k.Token).ToHashSet(StringComparer.Ordinal);
                var hits = found.Where(f => tokens.Contains(f.Token)).ToList();
                if (hits.Count == 0) continue;
                // two accounts under one reference are a guess: left to the person, and no weaker tier is tried after it
                if (hits.Select(h => h.AccountId).Distinct().Count() == 1) result[source.Key] = new(hits[0].AccountId, hits[0].Kind);
                break;
            }
        }
        return result;
    }

    /// <summary>
    /// The one account whose name and institution say what the file's account name says: the words of the shorter are all among the words of the other (case ignored, short words and
    /// filler left out). Null when none, or more than one, fits, or when the name is none (an account only known by its last four characters).
    /// </summary>
    public static Guid? ByNameOf(string fileName, IReadOnlyList<NamedAccount> accounts, ISet<Guid> taken)
    {
        if (fileName.StartsWith('…') || fileName == "Finanzguru") return null;
        var wanted = Words(fileName);
        if (wanted.Count == 0) return null;
        var fits = accounts.Where(a => !taken.Contains(a.Id) && Fits(wanted, Words(a.Name), Words(a.Name + " " + a.Institution))).Select(a => a.Id).ToList();
        return fits.Count == 1 ? fits[0] : null;
    }

    /// <summary>
    /// The accounts by name for all the sources still without one, in one pass (pure): a name that fits exactly one account is suggested, as <see cref="ByNameOf"/>. When several accounts fit (two "C24 PocketZINS Smart" of two
    /// connections), the sources that are already matched are looked at: the file's "C24 Smartkonto Beispiel" is a sibling of "C24 PocketZINS Smart Beispiel" when both leave the same suffix (" Beispiel", or none) after their
    /// account's name, and the fitting account in the bank connection the most siblings went to is taken, when that is one account alone. Each account is suggested once.
    /// </summary>
    public static Dictionary<string, Guid> ByNames(IReadOnlyList<SourceRows> sources, IReadOnlyDictionary<string, Guid?> targets, IReadOnlyList<NamedAccount> accounts)
    {
        var result = new Dictionary<string, Guid>(StringComparer.Ordinal);
        var taken = targets.Values.Where(t => t is not null).Select(t => t!.Value).ToHashSet();
        var open = sources.Where(s => targets[s.Key] is null && !s.Name.StartsWith('…') && s.Name != "Finanzguru").ToList();
        var fitsOf = open.ToDictionary(s => s.Key, s => Fitting(s.Name, accounts), StringComparer.Ordinal);
        // the clear cases first: one account fits
        foreach (var s in open)
        {
            var fits = fitsOf[s.Key].Where(a => !taken.Contains(a.Id)).ToList();
            if (fits.Count == 1) { result[s.Key] = fits[0].Id; taken.Add(fits[0].Id); }
        }
        var byId = accounts.ToDictionary(a => a.Id);
        foreach (var s in open.Where(s => !result.ContainsKey(s.Key)))
        {
            var all = fitsOf[s.Key];
            var fits = all.Where(a => !taken.Contains(a.Id)).ToList();
            // only a name several accounts share is decided here (one that fits one account was taken above); an account another source took is not given again
            if (all.Count < 2 || fits.Count == 0) continue;
            // per candidate: the file's name leaves a suffix after the account's name (" Partner", or none); the siblings are the other sources, matched already, that leave the same suffix after the name of the account they went to,
            // in the same bank connection as the candidate. An account without a connection (made by an earlier import, by hand) has no sibling evidence, so it is never picked, and it does not block the others.
            var scored = new List<(NamedAccount Account, int Score)>();
            foreach (var f in fits)
            {
                var suffix = Difference(s.Name, f.Name);
                var score = 0;
                if (f.Connection is { } connection)
                    foreach (var o in sources.Where(o => o.Key != s.Key))
                    {
                        var went = targets[o.Key] ?? (result.TryGetValue(o.Key, out var made) ? made : (Guid?)null);
                        if (went is { } t && byId.TryGetValue(t, out var acct) && acct.Connection == connection && Difference(o.Name, acct.Name) is { } other
                            && string.Equals(other, suffix, StringComparison.OrdinalIgnoreCase)) score++;
                    }
                scored.Add((f, score));
            }
            scored = [.. scored.OrderByDescending(x => x.Score)];
            if (scored[0].Score > 0 && (scored.Count == 1 || scored[0].Score > scored[1].Score)) { result[s.Key] = scored[0].Account.Id; taken.Add(scored[0].Account.Id); }
        }
        return result;
    }

    /// <summary>What a file's name leaves after the account's name when it starts with it (case ignored), trimmed ("" for none); null when it does not start with it.</summary>
    /// <summary>
    /// How the file's name differs from the account's, in words and in any order: the words only the file has, and those only the account has. A bank may put the
    /// person's name elsewhere than the file does ("C24 Partner PocketZINS Smart" at the bank, "C24 PocketZINS Smart Partner" in the file, seen live 15 Dec), so a prefix
    /// test missed it. Siblings that differ the same way from their accounts are the evidence.
    /// </summary>
    private static string Difference(string fileName, string accountName)
    {
        var (file, account) = (Words(fileName), Words(accountName));
        return string.Join(' ', file.Except(account).Order(StringComparer.Ordinal)) + "|" + string.Join(' ', account.Except(file).Order(StringComparer.Ordinal));
    }

    private static List<NamedAccount> Fitting(string fileName, IReadOnlyList<NamedAccount> accounts)
    {
        var wanted = Words(fileName);
        return wanted.Count == 0 ? [] : [.. accounts.Where(a => Fits(wanted, Words(a.Name), Words(a.Name + " " + a.Institution)))];
    }

    private static bool Fits(HashSet<string> wanted, HashSet<string> name, HashSet<string> nameAndInstitution) =>
        name.Count > 0 && (name.IsSubsetOf(wanted) || wanted.IsSubsetOf(nameAndInstitution));

    private static readonly HashSet<string> Filler = new(StringComparer.Ordinal) { "konto", "account", "und", "and", "der", "die", "das", "von", "the" };

    private static HashSet<string> Words(string text) =>
        [.. text.ToLowerInvariant().Split([' ', '-', '_', '.', ',', '/', '(', ')', '·', '|', '&', ':', ';'], StringSplitOptions.RemoveEmptyEntries).Where(w => w.Length >= 3 && !Filler.Contains(w))];
}
