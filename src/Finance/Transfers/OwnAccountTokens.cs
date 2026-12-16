namespace Finance.Transfers;

/// <summary>
/// The account references (IBAN tokens, ARCHITECTURE 1.3) of all of a person's accounts in Finanzen, whoever holds them (an account of a partner that the person keeps here counts): a booking whose
/// counterparty is one of them, on another account, is a move between the person's own accounts, an Umbuchung and no spending (ARCHITECTURE 13.2). Compared as tokens, never as IBANs.
/// </summary>
public sealed class OwnAccountTokens
{
    public static readonly OwnAccountTokens Empty = new([]);

    private readonly Dictionary<string, HashSet<Guid>> _accounts;

    private OwnAccountTokens(Dictionary<string, HashSet<Guid>> accounts) => _accounts = accounts;

    /// <summary>From (account, token) pairs: the token of the account itself and the <c>iban</c> ids of <c>account_ids</c>.</summary>
    public static OwnAccountTokens From(IEnumerable<(Guid Account, byte[] Token)> pairs)
    {
        var map = new Dictionary<string, HashSet<Guid>>(StringComparer.Ordinal);
        foreach (var (account, token) in pairs)
        {
            var key = Convert.ToHexString(token);
            if (!map.TryGetValue(key, out var set)) map[key] = set = [];
            set.Add(account);
        }
        return new(map);
    }

    public static async Task<OwnAccountTokens> LoadAsync(Finance.Logic.IWriteDb db, Guid userId, CancellationToken ct) =>
        From(await db.QueryAsync(
            """
            select id, iban_token from accounts where user_id = $1 and iban_token is not null
            union
            select account_id, token from account_ids where user_id = $1 and kind = 'iban'
            """, r => (r.GetGuid(0), r.GetFieldValue<byte[]>(1)), ct, userId));

    /// <summary>Whether <paramref name="counterToken"/> is the reference of an account of the person other than <paramref name="accountId"/> (a booking never moves money to its own account).</summary>
    public bool IsOther(Guid accountId, byte[]? counterToken) =>
        counterToken is { Length: > 0 } && _accounts.Count > 0 && _accounts.TryGetValue(Convert.ToHexString(counterToken), out var owners) && owners.Any(a => a != accountId);
}
