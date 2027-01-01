using Base.Core;
using Base.Data;
using Finance.Accounts;
using Finance.Audit;
using Finance.Categories;

namespace Finance.Bookings;

/// <summary>
/// What a person changes on bookings, inside the transaction of a write service: the note and the ignore mark, and deleting. Every statement names the owner (DATA-03); an id that is not the person's is counted as not found, never named.
/// What an import or a sync writes is <see cref="BookingWriter"/>, which takes the lock of the account first, as the deletion here does.
/// </summary>
public static class BookingsWrite
{
    /// <summary>
    /// The note and the ignore mark of any booking, and the amount of one made by hand (<paramref name="amount"/>, null: not asked). A sync or an import never writes these. A new amount takes the lock of the account first (an import
    /// holds it and then touches rows, as in <see cref="DeleteAsync"/>), reads the row for update and refuses what cannot keep its meaning: a booking of the bank (the next read would write the bank's amount again) and one with split lines
    /// (the lines must keep summing to the amount; the person takes the split back first). The amount is checked with the currency of the booking, as a new booking is. An amount equal to the stored one is no change and does no extra work.
    /// </summary>
    public static async ValueTask<Result<Booking>> UpdateAsync(SqlTx tx, TimeProvider time, Guid userId, Guid id, string note, bool isIgnored, decimal? amount, CancellationToken ct)
    {
        var now = time.GetUtcNow();
        var setAmount = false;
        if (amount is { } wanted)
        {
            var seen = (await tx.QueryAsync("select account_id, amount from bookings where user_id = $1 and id = $2", r => (Account: r.GetGuid(0), Amount: r.GetDecimal(1)), ct, userId, id)).FirstOrDefault();
            if (seen.Account == Guid.Empty) return Error.NotFound();
            if (seen.Amount != wanted)
            {
                await tx.ExecAsync(AccountLock.Sql, ct, seen.Account);
                var row = (await tx.QueryAsync("select key, amount, currency, exists (select 1 from booking_lines l where l.booking_id = b.id and l.user_id = b.user_id), b.refund_of_id is not null or exists (select 1 from bookings r where r.user_id = b.user_id and r.refund_of_id = b.id) from bookings b where b.user_id = $1 and b.id = $2 for update",
                    r => (Key: r.GetString(0), Amount: r.GetDecimal(1), Currency: r.GetString(2), Split: r.GetBoolean(3), Refund: r.GetBoolean(4)), ct, userId, id)).FirstOrDefault();
                if (row.Key is null) return Error.NotFound();
                if (!row.Key.StartsWith(BookingStore.ManualPrefix, StringComparison.Ordinal))
                    return Error.Conflict("booking.amount_bank", "The amount of a booking from the bank cannot be changed.");
                if (row.Split)
                    return Error.Conflict("booking.amount_split", "Take the split back first, then change the amount.");
                // a refund is money back on a spending (RefundsLogic): its sign and the spending's sign stay as they are, or the pair would no longer mean money back
                if (row.Refund && Math.Sign(wanted) != Math.Sign(row.Amount))
                    return Error.Conflict("booking.amount_refund", "A refund and the booking it refunds keep their sign; take the link back first.");
                var v = new Validator();
                MoneyJson.Read(v, wanted, row.Currency);
                if (v.Error is { } refused) return refused;
                setAmount = row.Amount != wanted;
            }
        }
        var booking = (await tx.QueryAsync(
            "update bookings set note = $3, is_ignored = $4, updated_at = $5" + (setAmount ? ", amount = $6" : "") + $" where user_id = $1 and id = $2 returning {BookingStore.Columns}",
            BookingStore.Read, ct, setAmount ? [userId, id, note, isIgnored, now, amount!.Value] : [userId, id, note, isIgnored, now])).FirstOrDefault();
        if (booking is null) return Error.NotFound();
        await Finance.Sources.BookingOrigins.AddAsync(new Finance.Logic.TxDb(tx), userId, [id], Finance.Sources.OriginStamp.Manual, Finance.Sources.BookingOrigins.Edited, now, ct, setAmount ? ["note", "is_ignored", "amount"] : ["note", "is_ignored"]);
        // hiding a purchase (or changing it) lets the debit that paid it count again
        await Finance.Transfers.PayLaterStore.ApplyAsync(tx, time, userId, ct);
        return booking;
    }

    /// <summary>
    /// Deletes bookings a person may delete: one made by hand, and a pending row of a bank that the bank no longer reports or that a booking replaced (its mark <c>ended_at</c>; owner question 8). Any other stays, because the next
    /// import or sync would only bring it back; it can be ignored. The ids are remembered as gone (<see cref="BookingStore.ResolveAsync"/>). The locks of the accounts the rows are on come first, in the order of their ids (an import holds
    /// the lock and then touches rows, so the other order could make two wait for each other), then the rows, then the deletion in one statement. What cannot be deleted is counted as kept, what is not the person's as not found.
    /// </summary>
    public static async ValueTask<BulkOutcome> DeleteAsync(SqlTx tx, AppAuditStore audit, TimeProvider time, Guid userId, Guid[] ids, CancellationToken ct)
    {
        await Finance.Transfers.PayLaterStore.LockAsync(new Finance.Logic.TxDb(tx), userId, ct);
        var accounts = await tx.QueryAsync("select distinct account_id from bookings where user_id = $1 and id = any($2) order by 1", r => r.GetGuid(0), ct, userId, ids);
        foreach (var account in accounts) await tx.ExecAsync(AccountLock.Sql, ct, account);
        var rows = await tx.QueryAsync("select id, account_id, key, status, ended_at is not null from bookings where user_id = $1 and id = any($2) order by id for update",
            r => (Id: r.GetGuid(0), Account: r.GetGuid(1), Key: r.GetString(2), Status: r.GetString(3), Ended: r.GetBoolean(4)), ct, userId, ids);
        var deletable = rows.Where(x => x.Key.StartsWith(BookingStore.ManualPrefix, StringComparison.Ordinal) || (x.Status == "pending" && x.Ended)).ToList();
        if (deletable.Count > 0)
        {
            var now = time.GetUtcNow();
            // the other leg of a deleted transfer is a booking like any other again: its money must not vanish from the sums
            var leaving = deletable.Select(x => x.Id).ToArray();
            var paired = await tx.QueryAsync("select distinct transfer_id from bookings where user_id = $1 and id = any($2) and transfer_id is not null", r => r.GetGuid(0), ct, userId, leaving);
            if (paired.Count > 0) await Finance.Transfers.TransfersLogic.TakeApartAsync(tx, userId, [.. paired], time.GetUtcNow(), ct);
            await tx.ExecAsync("delete from bookings where user_id = $1 and id = any($2)", ct, userId, deletable.Select(x => x.Id).ToArray());
            await tx.ExecAsync(
                """
                insert into booking_successors (user_id, old_id, new_id, account_id, old_key, at)
                select $1, x.id, null, x.account, case when x.status = 'pending' then x.key end, $2 from unnest($3::uuid[], $4::uuid[], $5::text[], $6::text[]) as x(id, account, key, status)
                on conflict (user_id, old_id) do nothing
                """, ct, userId, now, deletable.Select(x => x.Id).ToArray(), deletable.Select(x => x.Account).ToArray(), deletable.Select(x => x.Key).ToArray(), deletable.Select(x => x.Status).ToArray());
            foreach (var gone in deletable) await audit.AddAsync(tx, userId, "booking.deleted", gone.Id, new Dictionary<string, string> { ["account"] = gone.Account.ToString() }, ct);
            await Finance.Transfers.PayLaterStore.ApplyAsync(tx, time, userId, ct);
        }
        return new BulkOutcome(deletable.Count, rows.Count - deletable.Count, ids.Length - rows.Count);
    }

    /// <summary>One note for several bookings in one statement, under the locks of their accounts: the rows that already say it are left as they are.</summary>
    public static async ValueTask<BulkOutcome> SetNotesAsync(SqlTx tx, TimeProvider time, Guid userId, Guid[] ids, string note, CancellationToken ct)
    {
        var found = await tx.QueryAsync("select id, account_id from bookings where user_id = $1 and id = any($2)", r => (Id: r.GetGuid(0), Account: r.GetGuid(1)), ct, userId, ids);
        foreach (var account in found.Select(f => f.Account).Distinct().Order()) await tx.ExecAsync(AccountLock.Sql, ct, account);
        var changed = await tx.ExecAsync("update bookings set note = $3, updated_at = $4 where user_id = $1 and id = any($2) and note <> $3", ct, userId, found.Select(f => f.Id).ToArray(), note, time.GetUtcNow());
        if (changed > 0) await Finance.Sources.BookingOrigins.AddAsync(new Finance.Logic.TxDb(tx), userId, [.. found.Select(f => f.Id)], Finance.Sources.OriginStamp.Manual, Finance.Sources.BookingOrigins.Edited, time.GetUtcNow(), ct, ["note"]);
        return new BulkOutcome(changed, found.Count - changed, ids.Length - found.Count);
    }
}
