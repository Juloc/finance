using Base.Data;
using Npgsql;

namespace Finance.Wealth;

/// <summary>A part measured on its own day: what one source was worth in its own currency (null: it could not be valued that day).</summary>
public sealed record MeasuredPart(DateOnly Day, string Kind, Guid SourceId, string Currency, decimal? Amount);

/// <summary>
/// <c>net_worth_parts</c> (ARCHITECTURE 15.3): the only derived thing the app keeps, and a measurement, not a derivation: what the runner saw on its own day, per source, in the original currency. <b>It is
/// written only for today</b> (<see cref="WriteTodayAsync"/> takes no day and no other statement inserts into the table: a source test holds it), so every row is observed by construction and a past day
/// is never touched again. Nothing converted is stored.
/// </summary>
public sealed class WealthStore(NpgsqlDataSource db, TimeProvider time, PersonDay days)
{
    private DateOnly Today => days.Today;

    /// <summary>Replaces today's parts of the person by the sources as they are now, in one transaction (the last capture of a day is the day's measurement).</summary>
    public Task WriteTodayAsync(Guid userId, IReadOnlyList<SourceValue> sources, CancellationToken ct = default) =>
        db.InTransactionAsync(async (conn, tx) =>
        {
            var (day, now) = (Today, time.GetUtcNow());
            await conn.ExecAsync(tx, "delete from net_worth_parts where user_id = $1 and day = $2", ct, userId, day);
            // one row per source and currency: the parts of a key are merged, and a part that could not be valued makes the whole row null (it reads as missing, never as a smaller figure that looks complete)
            foreach (var g in sources.GroupBy(s => (s.Key, s.Currency)))
            {
                var (s, amount) = (g.First(), g.Any(x => x.Amount is null) ? (decimal?)null : g.Sum(x => x.Amount!.Value));
                await conn.ExecAsync(tx,
                    "insert into net_worth_parts (user_id, day, kind, account_id, asset_id, loan_id, currency, amount, captured_at) values ($1, $2, $3, $4, $5, $6, $7, $8, $9)",
                    ct, userId, day, s.Kind, s.AccountId, s.AssetId, s.LoanId, s.Currency, amount, now);
            }
        }, ct);

    internal const string PartsSql = "select day, kind, coalesce(account_id, asset_id, loan_id), currency, amount from net_worth_parts where user_id = $1 and day between $2 and $3";

    internal static MeasuredPart ReadPart(NpgsqlDataReader r) => new(r.GetFieldValue<DateOnly>(0), r.GetString(1), r.GetGuid(2), r.GetString(3), r.IsDBNull(4) ? null : r.GetDecimal(4));

    public Task<List<MeasuredPart>> PartsAsync(Guid userId, DateOnly from, DateOnly to, CancellationToken ct = default) =>
        db.QueryAsync(PartsSql, ReadPart, ct, userId, from, to);

    /// <summary>The people who have anything that could count: the runner captures each in a transaction of its own.</summary>
    public Task<List<Guid>> PeopleAsync(CancellationToken ct = default) =>
        db.QueryAsync("select user_id from (select user_id from accounts union select user_id from assets union select user_id from loans) p where not access_halted(user_id)", r => r.GetGuid(0), ct);

    /// <summary>Two accounts that are one (16.16): what was measured of the one that goes is the other's; a day both have is the other's alone. No day is written, only the account.</summary>
    public static async Task JoinAccountAsync(Base.Data.SqlTx tx, Guid userId, Guid from, Guid to, CancellationToken ct)
    {
        await tx.ExecAsync("delete from net_worth_parts p where p.user_id = $1 and p.account_id = $2 and exists (select 1 from net_worth_parts o where o.user_id = $1 and o.account_id = $3 and o.day = p.day and o.currency = p.currency)", ct, userId, from, to);
        await tx.ExecAsync("update net_worth_parts set account_id = $3 where user_id = $1 and account_id = $2", ct, userId, from, to);
    }
}
