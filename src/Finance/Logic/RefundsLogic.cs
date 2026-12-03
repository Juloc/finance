using Base.Core;
using Base.Data;
using Finance.Accounts;
using Npgsql;

namespace Finance.Bookings;

/// <summary>
/// Refunds (ARCHITECTURE 13.2): reverse mode only. A refund is a booking with <c>amount &gt; 0</c> and <c>refund_of_id</c> on an outgoing booking of the same currency (never itself, never another refund); it reduces the spending of the
/// category of the original (the view <c>counted_rows</c> gives it that category). Linking is one transaction under both accounts' locks taken in the order of their ids, copies the original's collections to the refund, and is a
/// change of the person's. Every statement names the owner (DATA-03).
/// </summary>
public static class RefundsLogic
{
    public const int LookBackDays = 180, MaxCandidates = 500;

    /// <summary>Outgoing bookings that the positive booking <paramref name="refundId"/> might refund, best first; not found when it is not the person's, an empty list when it is not a refund candidate itself. One trip: the refund's own facts and the originals around its day are asked together.</summary>
    public static async Task<Result<List<RefundCandidate>>> CandidatesAsync(SqlScope sql, Guid userId, Guid refundId, CancellationToken ct)
    {
        var batch = sql.Batch();
        var refunds = batch.Add("select id, day, amount, currency, counterparty_norm, merchant_id, purpose from bookings where user_id = $1 and id = $2",
            r => new RefundFacts(r.GetGuid(0), r.IsDBNull(1) ? default : r.GetFieldValue<DateOnly>(1), r.GetDecimal(2), r.GetString(3), r.GetString(4), r.IsDBNull(5) ? null : r.GetGuid(5), r.GetString(6)), userId, refundId);
        var originals = batch.Add(
            """
            select b.id, b.day, b.amount, b.currency, b.counterparty, b.counterparty_norm, b.merchant_id, b.category_id from bookings b join bookings f on f.user_id = b.user_id
            where f.user_id = $1 and f.id = $2 and f.amount > 0 and f.day is not null
              and b.id <> f.id and b.amount < 0 and b.currency = f.currency and not b.is_ignored and not b.is_transfer and b.refund_of_id is null
              and b.day between f.day - $3 and f.day
              and not exists (select 1 from refund_dismissals d where d.user_id = $1 and d.refund_id = $2 and d.original_id = b.id)
            order by b.day desc, b.id limit $4
            """, r => new OriginalFacts(r.GetGuid(0), r.GetFieldValue<DateOnly>(1), r.GetDecimal(2), r.GetString(3), r.GetString(4), r.GetString(5), r.IsDBNull(6) ? null : r.GetGuid(6), r.IsDBNull(7) ? null : r.GetGuid(7)),
            userId, refundId, LookBackDays, MaxCandidates);
        await batch.RunAsync(ct);
        if (refunds.Items.Count == 0) return Error.NotFound();
        var refund = refunds.Items[0];
        if (refund.Amount <= 0 || refund.Day == default) return new List<RefundCandidate>();
        return RefundScoring.Rank(refund, originals.Items).ToList();
    }

    /// <summary>"Nicht diese Ausgabe": the original is not offered for this refund again.</summary>
    public static async Task<Result> DismissAsync(SqlTx tx, Guid userId, Guid refundId, Guid originalId, CancellationToken ct)
    {
        try
        {
            await tx.ExecAsync("insert into refund_dismissals (user_id, refund_id, original_id) values ($1, $2, $3) on conflict do nothing", ct, userId, refundId, originalId);
            return Result.Success;
        }
        catch (PostgresException e) when (e.SqlState == PostgresErrorCodes.ForeignKeyViolation) { return Error.NotFound(); }
    }

    /// <summary>
    /// Makes <paramref name="refundId"/> the refund of <paramref name="originalId"/> (null: no longer a refund). The refund must be positive and without split lines, the original outgoing, of the same currency, not itself and not a
    /// refund. The original's collections go to the refund.
    /// </summary>
    public static async Task<Result> LinkAsync(SqlTx tx, TimeProvider time, Guid userId, Guid refundId, Guid? originalId, CancellationToken ct)
    {
        if (originalId == refundId) { var v = new Validator(); v.Fail("id", Validator.NotValid); return v.Error!; }
        try
        {
            var ids = originalId is { } o ? new[] { refundId, o } : [refundId];
            var rows = await tx.QueryAsync(
                "select id, account_id, amount, currency, refund_of_id, exists (select 1 from booking_lines l where l.user_id = $1 and l.booking_id = bookings.id) from bookings where user_id = $1 and id = any($2)",
                r => (Id: r.GetGuid(0), Account: r.GetGuid(1), Amount: r.GetDecimal(2), Currency: r.GetString(3), RefundOf: r.IsDBNull(4) ? (Guid?)null : r.GetGuid(4), HasLines: r.GetBoolean(5)), ct, userId, ids);
            if (rows.Count != ids.Length) return Error.NotFound();
            foreach (var account in rows.Select(r => r.Account).Distinct().OrderBy(a => a.ToString("N"), StringComparer.Ordinal)) await tx.ExecAsync(AccountLock.Sql, ct, account);
            var refund = rows.Single(r => r.Id == refundId);
            var now = time.GetUtcNow();
            if (originalId is { } original)
            {
                var from = rows.Single(r => r.Id == original);
                if (refund.Amount <= 0 || from.Amount >= 0 || refund.Currency != from.Currency || from.RefundOf is not null) return Error.Conflict("refund.not_possible", "A refund is a positive booking that refunds an outgoing one in the same currency, which is not a refund itself.");
                if (refund.HasLines) return Error.Conflict("split.refund", "A booking with split lines cannot be a refund.");
                await tx.ExecAsync("update bookings set refund_of_id = $3, updated_at = $4 where user_id = $1 and id = $2", ct, userId, refundId, original, now);
                await tx.ExecAsync("insert into booking_collections (user_id, collection_id, booking_id, added_at) select $1, collection_id, $2, $4 from booking_collections where user_id = $1 and booking_id = $3 on conflict do nothing", ct, userId, refundId, original, now);
            }
            else await tx.ExecAsync("update bookings set refund_of_id = null, updated_at = $3 where user_id = $1 and id = $2", ct, userId, refundId, now);
            return Result.Success;
        }
        catch (PostgresException e) when (e.SqlState == PostgresErrorCodes.ForeignKeyViolation) { return Error.NotFound(); }
    }
}
