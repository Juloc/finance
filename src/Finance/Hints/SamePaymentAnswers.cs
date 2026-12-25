using Base.Core;
using Base.Data;
using Finance.Accounts;
using Finance.Categories;
using Finance.Collections;

namespace Finance.Hints;

/// <summary>
/// The answers to "is this the same payment?" and taking them back, inside the transaction of a write service. Every statement names the person; a booking that is not theirs, or a pair that is gone, is "not found".
/// "The same payment" hides one of the two as "do not count" does (<see cref="BookingOrder"/>) and deletes nothing. The person's lock comes before the accounts' (the order every writer keeps).
/// </summary>
public static class SamePaymentAnswers
{
    /// <summary>The answer to a hint, in place of an earlier one; the oldest goes past <see cref="HintStore.MaxAnswers"/>.</summary>
    public static async Task StoreAsync(Finance.Logic.IWriteDb db, Guid userId, string key, string answer, DateTimeOffset now, CancellationToken ct)
    {
        await db.ExecAsync("insert into hint_answers (user_id, key, answer, answered_at) values ($1, $2, $3, $4) on conflict (user_id, key) do update set answer = excluded.answer, answered_at = excluded.answered_at", ct, userId, key, answer, now);
        await db.ExecAsync("delete from hint_answers where user_id = $1 and key in (select key from hint_answers where user_id = $1 order by answered_at desc, key offset $2)", ct, userId, HintStore.MaxAnswers);
    }

    public static async Task<Error?> AnswerAsync(SqlTx tx, TimeProvider time, Guid userId, Guid older, Guid younger, string answer, CancellationToken ct)
    {
        var db = new Finance.Logic.TxDb(tx);
        await PersonLock.TakeAsync(db, userId, ct);
        await CollectionsLogic.TakeLocksAsync(tx, userId, [older, younger], ct);
        // looked at again under the locks: both are the person's and they are still a pair
        if (await SamePaymentStore.PairAsync(db, userId, older, younger, ct) is not { } rows
            || SamePayment.Asked(rows.Older, rows.Younger, DateOnly.FromDateTime(time.GetLocalNow().DateTime)) is not { } pair) return Error.NotFound();
        var now = time.GetUtcNow();
        if (answer == HintStore.Done)
        {
            var hide = SamePayment.Keep(pair).Hide.Id;
            await BookingOrder.BulkAsync(tx, time, userId, [hide], "ignore", null, ct);
            await StoreAsync(db, userId, SamePayment.HiddenKey(hide), HintStore.Done, now, ct);
        }
        await StoreAsync(db, userId, SamePayment.Key(older, younger), answer, now, ct);
        return null;
    }

    /// <summary>The answer goes (or the 30 days of being hidden end); after "the same payment" the hidden booking counts again, if it is still hidden.</summary>
    public static async Task<Error?> UndoAsync(SqlTx tx, TimeProvider time, Guid userId, Guid older, Guid younger, CancellationToken ct)
    {
        var db = new Finance.Logic.TxDb(tx);
        await PersonLock.TakeAsync(db, userId, ct);
        await CollectionsLogic.TakeLocksAsync(tx, userId, [older, younger], ct);
        var key = SamePayment.Key(older, younger);
        var answers = await db.QueryAsync("delete from hint_answers where user_id = $1 and key = $2 returning answer", r => r.GetString(0), ct, userId, key);
        var hidden = await db.ExecAsync("delete from hint_dismissals where user_id = $1 and key = $2", ct, userId, key);
        if (answers.Count + hidden == 0) return Error.NotFound();
        if (answers.Contains(HintStore.Done))
        {
            var marks = await db.QueryAsync("delete from hint_answers where user_id = $1 and key = any($2) returning key", r => r.GetString(0), ct, userId, new[] { SamePayment.HiddenKey(older), SamePayment.HiddenKey(younger) });
            var ids = new[] { older, younger }.Where(id => marks.Contains(SamePayment.HiddenKey(id))).ToArray();
            if (ids.Length > 0) await BookingOrder.BulkAsync(tx, time, userId, ids, "unignore", null, ct);
        }
        return null;
    }
}
