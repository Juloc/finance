using Finance.Bookings;

namespace Finance.Merchants;

/// <summary>
/// Every spelling of a person's merchants (ARCHITECTURE 13.2). A counterparty is cut into tokens and every run of at most 12 consecutive tokens is looked up;
/// the longest match (by characters) wins, then the older spelling. FullWorth looked for a plain substring, so <c>ALDI</c> matched <c>ALDIANA</c>; a run
/// of whole tokens does not. A counterparty with no spelling has no merchant.
/// </summary>
public sealed class MerchantIndex
{
    public const int MaxTokens = 12;
    private readonly Dictionary<string, (Guid Merchant, DateTimeOffset Created)> _spellings;
    private readonly int _longest;

    public MerchantIndex(IEnumerable<(string Spelling, Guid Merchant, DateTimeOffset Created)> spellings)
    {
        _spellings = new(StringComparer.Ordinal);
        foreach (var (spelling, merchant, created) in spellings)
            if (!_spellings.TryGetValue(spelling, out var kept) || created < kept.Created) _spellings[spelling] = (merchant, created);
        _longest = Math.Min(MaxTokens, _spellings.Keys.Select(s => s.Count(c => c == ' ') + 1).DefaultIfEmpty(0).Max());
    }

    public static readonly MerchantIndex Empty = new([]);

    /// <summary>The merchant of a normalised counterparty, or null.</summary>
    public Guid? Find(string counterpartyNorm)
    {
        if (_spellings.Count == 0 || counterpartyNorm.Length == 0) return null;
        var tokens = counterpartyNorm.Split(' ');
        (Guid Merchant, int Length, DateTimeOffset Created)? best = null;
        for (var start = 0; start < tokens.Length; start++)
            for (var length = 1; length <= _longest && start + length <= tokens.Length; length++)
            {
                var phrase = string.Join(' ', tokens, start, length);
                if (!_spellings.TryGetValue(phrase, out var hit)) continue;
                if (best is null || phrase.Length > best.Value.Length || phrase.Length == best.Value.Length && hit.Created < best.Value.Created) best = (hit.Merchant, phrase.Length, hit.Created);
            }
        return best?.Merchant;
    }

    /// <summary>The spelling a text can be asked for: the same normalisation as the counterparty of a booking.</summary>
    public static string Spelling(string text) => Counterparty.Normalise(text);
}
