using System.Globalization;

namespace Finance.Categories;

/// <summary>What "Aufräumen" asks about: bookings without a category, those whose category only the app's own list guessed, or the payees without a category that something is proposed for.</summary>
public enum TidyWhat { Open, Guessed, Offers }

/// <summary>The bookings "Aufräumen" is about, as the condition of a statement over <c>bookings b</c> with the person as <c>$1</c>.</summary>
public static class TidyWaits
{
    /// <summary>What can have a category of its own: booked, counted, no transfer, no refund, not split.</summary>
    private const string Candidate = "b.user_id = $1 and b.status = 'booked' and not b.is_ignored and not b.is_transfer and b.refund_of_id is null and not exists (select 1 from booking_lines l where l.user_id = $1 and l.booking_id = b.id)";

    public static string Sql(TidyWhat what) => Candidate + (what == TidyWhat.Guessed ? " and b.category_source in ('catalog', 'chain', 'word', 'mcc')" : " and b.category_id is null");

    /// <summary>What the person's ordered bookings say about the payees <c>$2</c> and the first words <c>$3</c>.</summary>
    public static readonly string SeenSql =
        $"""
         select {PayeeKey.Sql}, split_part(b.counterparty_norm, ' ', 1), b.amount > 0, b.category_id, count(*)
         from bookings b where b.user_id = $1 and b.category_id is not null and b.category_source not in ('catalog', 'chain', 'word', 'mcc') and {LearnedHistory.Owners("b")} and ({PayeeKey.Sql} = any($2) or split_part(b.counterparty_norm, ' ', 1) = any($3)) group by 1, 2, 3, 4
         """;

    public static SeenCategory Seen(Npgsql.NpgsqlDataReader r) => new(r.GetString(0), r.GetString(1), r.GetBoolean(2), r.GetGuid(3), r.GetInt64(4));
}

/// <summary>
/// Whom a group of bookings was paid to or came from: the merchant, else the bank's name for the other side, else the one booking (nothing else tells two of them apart). Money in and money out are two groups, as a learned rule
/// is for one direction. The key is what the page's address holds; <see cref="Sql"/> writes the same text.
/// </summary>
public readonly record struct PayeeKey(bool In, Guid? Merchant, string? Norm, Guid? Booking)
{
    /// <summary>The key of a row of <c>bookings b</c>.</summary>
    public const string Sql = "(case when b.amount > 0 then 'i.' else 'o.' end || case when b.merchant_id is not null then 'm.' || b.merchant_id when b.counterparty_norm <> '' then 'n.' || b.counterparty_norm else 'b.' || b.id end)";

    public static PayeeKey? Parse(string? text)
    {
        if (text is not { Length: > 4 and <= 400 } || text[0] is not ('i' or 'o') || text[1] != '.' || text[3] != '.') return null;
        var rest = text[4..];
        return text[2] switch
        {
            'm' => Guid.TryParseExact(rest, "D", out var m) ? new(text[0] == 'i', m, null, null) : null,
            'b' => Guid.TryParseExact(rest, "D", out var b) ? new(text[0] == 'i', null, null, b) : null,
            'n' => new(text[0] == 'i', null, rest, null),
            _ => null,
        };
    }

    public override string ToString() => (In ? "i." : "o.") + (Merchant is { } m ? "m." + m.ToString("D", CultureInfo.InvariantCulture) : Norm is { } n ? "n." + n : "b." + Booking!.Value.ToString("D", CultureInfo.InvariantCulture));
}

/// <summary>How often a category stands on the bookings of a payee, or of others whose name begins with the same word.</summary>
public readonly record struct SeenCategory(string Key, string Word, bool In, Guid Category, long Count);

/// <summary>
/// The category to offer for a payee: the one its own other bookings have most, else the one of the payees whose name begins with the same word ("Markthalle Nord", "Markthalle Süd"). A word of fewer than four letters says
/// nothing ("der", "ing"), and a tie between two categories is no answer: the page then offers what the person uses most.
/// </summary>
public static class TidySuggest
{
    public const int WordLength = 4;

    public static string Word(string norm)
    {
        var end = norm.IndexOf(' ');
        var word = end < 0 ? norm : norm[..end];
        return word.Length >= WordLength && !word.All(char.IsDigit) ? word : "";
    }

    public static Guid? For(string key, string word, bool income, IEnumerable<SeenCategory> seen)
    {
        var all = seen as IReadOnlyList<SeenCategory> ?? [.. seen];
        return Most(all.Where(s => s.Key == key)) ?? (word.Length == 0 ? null : Most(all.Where(s => s.Word == word && s.In == income)));
    }

    private static Guid? Most(IEnumerable<SeenCategory> seen)
    {
        var ranked = seen.GroupBy(s => s.Category).Select(g => (Category: g.Key, Count: g.Sum(s => s.Count))).OrderByDescending(x => x.Count).Take(2).ToList();
        return ranked.Count == 0 || (ranked.Count == 2 && ranked[0].Count == ranked[1].Count) ? null : ranked[0].Category;
    }
}
