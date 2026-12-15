using Finance.Accounts;

namespace Finance.Imports;

/// <summary>
/// Which account of the person a file's account is (pure). First by what the file names it by, against all the ids of the person's accounts: an IBAN, an e-mail, an account
/// number with its bank code, another id; then by the number alone (a depot's or an account's, the last ten digits). Only a unique account is taken: when two carry the
/// reference the choice is the person's. Failing all that, a name that fits is suggested (never the same account twice), for the person to confirm.
/// </summary>
public static class AccountMatching
{
    public const string ByName = "name";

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

    private static bool Fits(HashSet<string> wanted, HashSet<string> name, HashSet<string> nameAndInstitution) =>
        name.Count > 0 && (name.IsSubsetOf(wanted) || wanted.IsSubsetOf(nameAndInstitution));

    private static readonly HashSet<string> Filler = new(StringComparer.Ordinal) { "konto", "account", "und", "and", "der", "die", "das", "von", "the" };

    private static HashSet<string> Words(string text) =>
        [.. text.ToLowerInvariant().Split([' ', '-', '_', '.', ',', '/', '(', ')', '·', '|', '&', ':', ';'], StringSplitOptions.RemoveEmptyEntries).Where(w => w.Length >= 3 && !Filler.Contains(w))];
}
