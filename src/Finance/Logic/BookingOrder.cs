using Base.Data;
using Finance.Accounts;
using Finance.Categories;

namespace Finance.Categories;

/// <summary>A person's own bulk act on the category, the ignore mark and the collections of bookings: the category becomes <c>manual</c>, which nothing automatic changes afterwards (the gate, ARCHITECTURE 13.2).</summary>
public static class BookingOrder
{
    /// <summary>
    /// A bulk action on at most <see cref="BookingCategories.MaxBulk"/> bookings: <c>category</c> (the person's own, or none), <c>confirm_category</c> (what the app guessed becomes the person's, the category unchanged), <c>ignore</c>,
    /// <c>unignore</c>. An id that is not the person's is counted, never named. Runs under the lock of every account the rows are on, in the order of their ids.
    /// </summary>
    public static async Task<BulkOutcome> BulkAsync(SqlTx tx, TimeProvider time, Guid userId, Guid[] ids, string action, Guid? categoryId, CancellationToken ct)
    {
        var owned = (await tx.QueryAsync("select id from bookings where user_id = $1 and id = any($2)", r => r.GetGuid(0), ct, userId, ids)).ToArray();
        var looks = action is "ignore" or "unignore";
        if (looks) await Finance.Transfers.PayLaterStore.LockAsync(new Finance.Logic.TxDb(tx), userId, ct);
        await Collections.CollectionsLogic.TakeLocksAsync(tx, userId, owned, ct);
        var now = time.GetUtcNow();
        var changed = action switch
        {
            "category" => await tx.ExecAsync(
                "update bookings set category_id = $3, category_source = case when $3::uuid is null then null else 'manual' end, category_by_guest = false, updated_at = $4 where user_id = $1 and id = any($2) and (category_id is distinct from $3 or category_source is distinct from case when $3::uuid is null then null else 'manual' end)",
                ct, userId, owned, categoryId, now),
            "confirm_category" => await tx.ExecAsync("update bookings set category_source = 'manual', category_by_guest = false, updated_at = $3 where user_id = $1 and id = any($2) and category_source in ('rule', 'learned', 'catalog', 'contract', 'chain', 'word', 'mcc', 'ai')", ct, userId, owned, now),
            "ignore" => await tx.ExecAsync("update bookings set is_ignored = true, updated_at = $3 where user_id = $1 and id = any($2) and not is_ignored", ct, userId, owned, now),
            _ => await tx.ExecAsync("update bookings set is_ignored = false, updated_at = $3 where user_id = $1 and id = any($2) and is_ignored", ct, userId, owned, now),
        };
        if (changed > 0)
            await Finance.Sources.BookingOrigins.AddAsync(new Finance.Logic.TxDb(tx), userId, owned, Finance.Sources.OriginStamp.Manual, Finance.Sources.BookingOrigins.Edited, now, ct, action is "ignore" or "unignore" ? ["is_ignored"] : ["category"]);
        if (looks) await Finance.Transfers.PayLaterStore.ApplyAsync(tx, time, userId, ct);
        return new BulkOutcome(changed, owned.Length - changed, ids.Length - owned.Length);
    }
}
