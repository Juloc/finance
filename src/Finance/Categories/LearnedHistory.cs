using Base.Data;

namespace Finance.Categories;

/// <summary>
/// What a person's own history decides (ARCHITECTURE 13.2): a merchant (else the normalised counterparty), per direction, that has at least <see cref="MinBookings"/> bookings
/// whose category the person set or a file brought (not what a person with a write share set, <see cref="Owners"/>), all of them the <b>same</b> category, has that category for its new bookings. Only protected sources count
/// (<see cref="Categorizer.IsProtected"/>), so what the app itself decided never teaches the app again. Pure once the groups are read (<see cref="From"/>).
/// </summary>
public sealed class LearnedHistory
{
    public const int MinBookings = 3;

    public static readonly LearnedHistory Empty = new(new Dictionary<(Guid, bool), Guid>(), new Dictionary<(string, bool), Guid>());

    public IReadOnlyDictionary<(Guid Merchant, bool Income), Guid> ByMerchant { get; }
    public IReadOnlyDictionary<(string Counterparty, bool Income), Guid> ByText { get; }

    private LearnedHistory(IReadOnlyDictionary<(Guid, bool), Guid> byMerchant, IReadOnlyDictionary<(string, bool), Guid> byText) => (ByMerchant, ByText) = (byMerchant, byText);

    /// <summary>One group of the person's decided bookings: who (a merchant, or else the normalised counterparty), the direction, how many bookings, how many different categories, and the category (of the first).</summary>
    public readonly record struct Group(Guid? Merchant, string Counterparty, bool Income, long Bookings, long Categories, Guid Category);

    public static LearnedHistory From(IEnumerable<Group> groups)
    {
        var (byMerchant, byText) = (new Dictionary<(Guid, bool), Guid>(), new Dictionary<(string, bool), Guid>());
        foreach (var g in groups.Where(g => g.Bookings >= MinBookings && g.Categories == 1))
        {
            if (g.Merchant is { } m) byMerchant[(m, g.Income)] = g.Category;
            else if (g.Counterparty.Length > 0) byText[(g.Counterparty, g.Income)] = g.Category;
        }
        return new(byMerchant, byText);
    }

    /// <summary>
    /// What may teach the owner, of a row <c>bookings</c> under <paramref name="b"/>: not a booking a guest made, and not a category a guest set (<c>category_by_guest</c>; null: nobody said, so the owner's, unless
    /// it came over from a pending row a guest had categorised).
    /// </summary>
    public static string Owners(string b) =>
        $"{b}.made_by is null and {b}.category_by_guest is not true and ({b}.category_by_guest is not null or not exists (select 1 from bookings p where p.user_id = {b}.user_id and p.ended_by_id = {b}.id and p.category_by_guest and p.category_id = {b}.category_id))";

    /// <summary>Reads the groups of the person: their own and files' categories on bookings that are no transfer and not ignored, the small groups cut off in the database.</summary>
    public static async Task<LearnedHistory> LoadAsync(Finance.Logic.IWriteDb db, Guid userId, CancellationToken ct) =>
        From(await db.QueryAsync(
            $"""
            select merchant_id, case when merchant_id is null then counterparty_norm else '' end, amount > 0, count(*), count(distinct category_id), (array_agg(category_id))[1]
            from bookings b
            where user_id = $1 and category_id is not null and category_source in ('manual', 'import') and amount <> 0 and not is_transfer and not is_ignored
              and (merchant_id is not null or counterparty_norm <> '') and {Owners("b")}
            group by 1, 2, 3 having count(*) >= $2 and count(distinct category_id) = 1
            """, r => new Group(r.IsDBNull(0) ? null : r.GetGuid(0), r.GetString(1), r.GetBoolean(2), r.GetInt64(3), r.GetInt64(4), r.GetGuid(5)), ct, userId, MinBookings));
}
