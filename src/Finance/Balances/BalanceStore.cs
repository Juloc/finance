using Base.Core;
using Base.Data;
using Npgsql;

namespace Finance.Balances;

/// <summary>The balances of a person: only appended, never changed (ARCHITECTURE 4). Every statement names the owner (DATA-03).</summary>
public sealed class BalanceStore(NpgsqlDataSource db)
{
    internal const string Columns = "id, account_id, amount, currency, type, source, as_of, captured_at";

    internal static Balance Read(NpgsqlDataReader r) =>
        new(r.GetGuid(0), r.GetGuid(1), r.GetDecimal(2), r.GetString(3), r.GetString(4), r.GetString(5), r.GetFieldValue<DateOnly>(6), r.Time(7));

    /// <summary>
    /// The balances of every (account, currency) of the given accounts on its latest day: what <see cref="CurrentBalance.Choose"/> picks from. Only
    /// the latest day is read because it is the rule's first key, so the history that grows with every sync stays in the database.
    /// </summary>
    public Task<List<Balance>> LatestDayAsync(Guid userId, Guid[] accountIds, CancellationToken ct = default) =>
        db.QueryAsync(
            $"""
             select {Columns} from balances b
             where b.user_id = $1 and b.account_id = any($2)
               and (b.account_id, b.currency, b.as_of) in (select account_id, currency, max(as_of) from balances where user_id = $1 and account_id = any($2) group by account_id, currency)
             """, Read, ct, userId, accountIds);

    /// <summary><see cref="LatestDayAsync"/> for every account of the person, as a statement of a page's batch.</summary>
    public static SqlBatch.Rows<Balance> AddLatest(SqlBatch batch, Guid userId) => batch.Add(
        $"select {Columns} from balances b where b.user_id = $1 and (b.account_id, b.currency, b.as_of) in (select account_id, currency, max(as_of) from balances where user_id = $1 group by account_id, currency)",
        Read, userId);

    /// <summary>The figures of the booked family (<c>CLBD</c>, <c>ITBD</c>, <c>OPBD</c>, <c>PRCD</c>, entered) of the accounts, one per account, currency and day (the one <see cref="CurrentBalance.Choose"/> would pick among them): what a net-worth history anchors on. Never <c>ITAV</c>, <c>CLAV</c> or <c>XPCD</c>: pending money would shift every past day by the pending amount.</summary>
    public static readonly string[] BookedTypes = ["CLBD", "ITBD", "OPBD", "PRCD", CurrentBalance.Entered];

    public async Task<List<Balance>> BookedAnchorsAsync(Guid userId, Guid[] accountIds, CancellationToken ct = default)
    {
        var all = await db.QueryAsync($"select {Columns} from balances where user_id = $1 and account_id = any($2) and type = any($3)", Read, ct, userId, accountIds, BookedTypes);
        return Anchors(all);
    }

    /// <summary>One figure per account, currency and day of the booked figures a caller has read.</summary>
    public static List<Balance> Anchors(IEnumerable<Balance> booked) =>
        [.. booked.GroupBy(b => (b.AccountId, b.Currency, b.AsOf)).Select(g => CurrentBalance.Choose(g, g.Key.Currency).Headline!)];
}
