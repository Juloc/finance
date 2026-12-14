using Finance.Bookings;

namespace Finance.Contracts;

/// <summary>
/// The order of the contracts a proposal may belong to ("Gehört zu"): the contracts of the same direction come first, and among them those whose provider is the proposal's, then those that share a word with it, then the rest by name.
/// Pure. Contracts of another currency are left out: they could never take the proposal.
/// </summary>
public static class ContractChoice
{
    public static List<ContractRow> Rank(IEnumerable<ContractRow> contracts, string providerKey, string direction, string currency)
    {
        var words = Words(providerKey);
        int Score(ContractRow c)
        {
            var key = Counterparty.ProviderKey(c.MatchText.Length > 0 ? c.MatchText : c.Name);
            if (key.Length > 0 && Counterparty.SameKey(key, providerKey)) return 1000;
            return 10 * Words(key.Length > 0 ? key : c.Name).Count(w => words.Contains(w));
        }
        return [.. contracts.Where(c => c.Currency == currency)
            .OrderBy(c => c.Direction == direction ? 0 : 1).ThenByDescending(Score).ThenBy(c => c.Ended ? 1 : 0).ThenBy(c => c.Name, StringComparer.CurrentCultureIgnoreCase).ThenBy(c => c.Id)];
    }

    private static HashSet<string> Words(string text) =>
        [.. text.ToUpperInvariant().Split([' ', '.', '-', '_', ',', '*'], StringSplitOptions.RemoveEmptyEntries).Where(w => w.Length >= 3)];
}
