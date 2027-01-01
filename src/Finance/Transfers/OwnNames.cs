using Finance.Bookings;

namespace Finance.Transfers;

/// <summary>
/// The person's own name as the other side of a booking (ARCHITECTURE 13.2), pure. Names come from the bank (the holder of their accounts), from the app and from what the bank wrote on moves between their own accounts.
/// Compared normalised (umlauts folded), in both orders, with or without middle names, never by a part alone: a surname is shared with family.
/// </summary>
public sealed class OwnNames
{
    public static readonly OwnNames None = new([]);
    private static readonly HashSet<string> Titles = new(StringComparer.Ordinal) { "HERR", "FRAU", "DR", "PROF", "MR", "MRS", "MS" };
    private readonly List<string[]> _names;

    private OwnNames(List<string[]> names) => _names = names;

    public static OwnNames From(IEnumerable<string?> names) =>
        new([.. names.Select(Tokens).Where(t => t.Length >= 2).DistinctBy(t => string.Join(' ', t))]);

    /// <summary>The words of a name, without titles; "Muster, Erika Maria" is turned into "Erika Maria Muster".</summary>
    private static string[] Tokens(string? name)
    {
        var text = name ?? "";
        var comma = text.IndexOf(',', StringComparison.Ordinal);
        if (comma > 0) text = text[(comma + 1)..] + " " + text[..comma];
        return [.. Counterparty.ProviderKey(text).Split(' ', StringSplitOptions.RemoveEmptyEntries).Where(t => !Titles.Contains(t))];
    }

    public bool Is(string? counterparty)
    {
        var other = Tokens(counterparty);
        return other.Length >= 2 && _names.Any(own => Same(own, other));
    }

    // the same words in any order; or the shorter one is the longer one's first and last name (its middle names left out), in either order
    private static bool Same(string[] a, string[] b)
    {
        var (full, part) = a.Length >= b.Length ? (a, b) : (b, a);
        var have = full.ToList();
        foreach (var word in part) if (!have.Remove(word)) return false;
        return have.Count == 0 || (part.Contains(full[0]) && part.Contains(full[^1]) && full[0] != full[^1]);
    }
}
