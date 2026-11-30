using Base.Core;
using Base.Data;
using Npgsql;

namespace Finance.Balances;

/// <summary>The balances of a person: only appended, never changed (ARCHITECTURE 4). Every statement names the owner (DATA-03).</summary>
public sealed class BalanceStore(NpgsqlDataSource db, TimeProvider time)
{
    private const string Columns = "id, account_id, amount, currency, type, source, as_of, captured_at";

    private static Balance Read(NpgsqlDataReader r) =>
        new(r.GetGuid(0), r.GetGuid(1), r.GetDecimal(2), r.GetString(3), r.GetString(4), r.GetString(5), r.GetFieldValue<DateOnly>(6), r.Time(7));

    /// <summary>A figure the person entered. An account of somebody else is not found: the composite key refuses it, whatever the id.</summary>
    public async Task<Result<Balance>> AddEnteredAsync(Guid userId, Guid accountId, Money money, DateOnly asOf, string note, CancellationToken ct = default)
    {
        try
        {
            return (await db.FirstAsync(
                $"insert into balances (id, user_id, account_id, amount, currency, type, source, as_of, note, captured_at) values ($1, $2, $3, $4, $5, $6, 'manual', $7, $8, $9) returning {Columns}",
                Read, ct, Ids.New(), userId, accountId, money.Amount, money.Currency, CurrentBalance.Entered, asOf, note, time.GetUtcNow()))!;
        }
        catch (PostgresException e) when (e.SqlState == PostgresErrorCodes.ForeignKeyViolation) { return Error.NotFound(); }
    }

    /// <summary>
    /// The balances of every (account, currency) of the given accounts on its latest day: what <see cref="CurrentBalance.Choose"/> picks from. Only
    /// the latest day is read because it is the rule's first key, so the history that grows with every sync stays in the database.
    /// </summary>
    public Task<List<Balance>> LatestDayAsync(Guid userId, Guid[] accountIds, CancellationToken ct = default) =>
        db.QueryAsync(
            $"""
             select {Columns} from balances b
             where b.user_id = $1 and b.account_id = any($2)
               and b.as_of = (select max(m.as_of) from balances m where m.user_id = $1 and m.account_id = b.account_id and m.currency = b.currency)
             """, Read, ct, userId, accountIds);

    /// <summary>
    /// Every figure the accounts have in one currency, one per account and day (the one <see cref="CurrentBalance.Choose"/> would pick on that day): the
    /// points a balance history anchors on. The history that grows with every sync is read whole, which is as long as a person has a few thousand days.
    /// </summary>
    public async Task<List<(Guid AccountId, DateOnly AsOf, decimal Amount)>> MeasuredAsync(Guid userId, Guid[] accountIds, string currency, CancellationToken ct = default)
    {
        var all = await db.QueryAsync($"select {Columns} from balances where user_id = $1 and account_id = any($2) and currency = $3", Read, ct, userId, accountIds, currency);
        // an available figure (ITAV) already holds the pending rows, which the walk adds again: an account that has booked figures is walked from those alone (ARCHITECTURE 16.3, the correction to 14.4)
        var withBooked = all.Where(b => BookedTypes.Contains(b.Type)).Select(b => b.AccountId).ToHashSet();
        all = [.. all.Where(b => !withBooked.Contains(b.AccountId) || BookedTypes.Contains(b.Type))];
        return [.. all.GroupBy(b => (b.AccountId, b.AsOf)).Select(g => (g.Key.AccountId, g.Key.AsOf, CurrentBalance.Choose(g, currency).Headline!.Amount))];
    }

    /// <summary>The figures of the booked family (<c>CLBD</c>, <c>ITBD</c>, <c>OPBD</c>, <c>PRCD</c>, entered) of the accounts, one per account, currency and day (the one <see cref="CurrentBalance.Choose"/> would pick among them): what a net-worth history anchors on. Never <c>ITAV</c>, <c>CLAV</c> or <c>XPCD</c>: pending money would shift every past day by the pending amount.</summary>
    public static readonly string[] BookedTypes = ["CLBD", "ITBD", "OPBD", "PRCD", CurrentBalance.Entered];

    public async Task<List<Balance>> BookedAnchorsAsync(Guid userId, Guid[] accountIds, CancellationToken ct = default)
    {
        var all = await db.QueryAsync($"select {Columns} from balances where user_id = $1 and account_id = any($2) and type = any($3)", Read, ct, userId, accountIds, BookedTypes);
        return [.. all.GroupBy(b => (b.AccountId, b.Currency, b.AsOf)).Select(g => CurrentBalance.Choose(g, g.Key.Currency).Headline!)];
    }
}
