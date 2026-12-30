using Base.Core;
using Base.Data;
using Base.Service;
using Finance.Accounts;
using Finance.Audit;
using Finance.Bookings;
using Finance.Categories;
using Finance.Shares;
using Finance.Transfers;
using Npgsql;

namespace Finance.Logic;

/// <summary>What the four writes through a share answer with: the owner the stores were called with, whether the person is the owner, and the value.</summary>
public sealed record Written<T>(Resolved Who, T Value);

/// <summary>
/// <b>The four things a person who may change can do on a shared account</b> (ARCHITECTURE 17.2): book, split, categorise, note. Each runs in the transaction of the calling write service (<see cref="SqlTx"/>) in which
/// <see cref="Access"/> resolves the owner first (the share row read <c>for share</c>), then the existing store body runs with <i>the owner's</i> id, never one the request supplied; a person who is not
/// the owner leaves <c>booking.shared_changed</c> in the owner's history. Lock order: the share row, then what the store takes. The stores take the account lock and, where they take it, the owner's
/// person lock; the guest's own person lock is never taken, because nothing of the guest's is written (decided in 17.9). Logic since M7 (docs/MOVE-1.0.md): no connection of its own, no second transaction.
/// </summary>
public sealed class SharedWrites(ToolReach reach, AppAuditStore audit, BookingStore bookings, SplitStore splits, BookingCategories categories, TimeProvider time)
{
    /// <summary>
    /// What a change through a share leaves: in the owner's history <c>booking.shared_changed</c> (which booking, which field, by whom) and in the guest's own <c>shared.changed</c>
    /// (the kind of change, the account's name and the day; no amount and no text, ARCHITECTURE 17.9), so each of them can see what was done on someone else's account.
    /// </summary>
    private async ValueTask AuditAsync(IWriteDb db, Guid me, Resolved who, Guid subject, string field, CancellationToken ct)
    {
        if (who.IsOwner) return;
        await audit.AddAsync(db, who.OwnerId, "booking.shared_changed", subject, new Dictionary<string, string> { ["field"] = field, ["by"] = me.ToString() }, ct);
        var name = (await db.QueryAsync("select name from accounts where id = $1", r => r.GetString(0), ct, who.AccountId))[0];
        await audit.AddAsync(db, me, "shared.changed", who.AccountId, new Dictionary<string, string> { ["field"] = field, ["account"] = name, ["day"] = time.GetUtcNow().ToString("yyyy-MM-dd") }, ct);
    }

    /// <summary>A person who is not the owner must say which version of the booking they read: without it a concurrent change could be overwritten unseen.</summary>
    private static Error? NeedsVersion(Resolved who, DateTimeOffset? expected) =>
        !who.IsOwner && expected is null ? Error.Invalid("booking.version_needed", "Say which version of the booking was read.") : null;

    /// <summary>
    /// A booking by hand, and the booking as the person may see it (the owner's whole row, or the shared view's columns for a guest), all in ONE transaction: the answer is read where the row was written. For the owner the
    /// pairs that link by themselves (a transfer with another account) are linked in the same transaction, under the locks of all her accounts taken first in the order of their ids (before M7 this was a separate step after the commit).
    /// </summary>
    public async ValueTask<Result<Written<BookingDto>>> BookAsync(SqlTx tx, Caller caller, Guid accountId, DateOnly day, Money money, string counterparty, string purpose, string note, CancellationToken ct)
    {
        var db = new TxDb(tx);
        var me = caller.UserId;
        var who = await Access.ForAccountAsync(db, me, accountId, SharedAction.Book, ct, await reach.HiddenOwnersAsync(caller, ct));
        if (!who.Ok) return who.Error!;
        if (who.Value.IsOwner)
        {
            await PersonLock.TakeAsync(db, me, ct);      // before the accounts' (the order every writer keeps): a planned payment may be met
            await AccountLock.TakeAllAsync(db, me, ct);
        }
        var made = await bookings.AddManualInAsync(db, who.Value.OwnerId, accountId, day, money, counterparty, purpose, note, me, ct);
        if (!made.Ok) return made.Error!;
        await AuditAsync(db, me, who.Value, made.Value.Id, "created", ct);
        if (who.Value.IsOwner)
        {
            await TransfersLogic.LinkAutoAsync(tx, time, me, [accountId], ct);
            await Finance.Planned.PlannedStore.MatchAsync(db, time, me, ct);
            return new Written<BookingDto>(who.Value, BookingDto.Of(made.Value));
        }
        var seen = await db.QueryAsync($"select {SharedReadStore.BookingColumns} from shared_bookings where person_id = $1 and id = $2", SharedReadStore.ReadBooking, ct, me, made.Value.Id);
        return seen.Count > 0 ? new Written<BookingDto>(who.Value, seen[0]) : Error.NotFound();
    }

    /// <summary>
    /// A transfer by hand between two of the person's OWN accounts, in the call's transaction. A manual account gets its leg; between two manual ones both legs are made and linked. The leg of an account a bank or a file fills is
    /// never made here, it would stand twice when the bank reports it: the manual leg is marked as a transfer to that account, and its partner is linked or offered as any other pair is (a purchase of the same amount could be meant, so nothing is linked on the amount alone). Between two such accounts there is
    /// nothing to book by hand. <paramref name="money"/> leaves the first account in its currency; with another currency on the second one <paramref name="arrived"/> is what reaches it (the person says both, no rate is guessed).
    /// </summary>
    public async ValueTask<Result<BookingDto>> TransferAsync(SqlTx tx, Guid me, Guid fromId, Guid toId, DateOnly day, Money money, decimal? arrived, string purpose, string note, CancellationToken ct)
    {
        var db = new TxDb(tx);
        await PersonLock.TakeAsync(db, me, ct);
        await AccountLock.TakeAllAsync(db, me, ct);
        var rows = await tx.QueryAsync($"select id, name, {Finance.Accounts.AccountStore.ByHand}, currency from accounts where user_id = $1 and id = any($2)", r => (Id: r.GetGuid(0), Name: r.GetString(1), Manual: r.GetBoolean(2), Currency: r.GetString(3)), ct, me, new[] { fromId, toId });
        if (rows.Count != 2) return Error.NotFound();
        var (from, to) = (rows.Single(a => a.Id == fromId), rows.Single(a => a.Id == toId));
        var v = new Validator();
        if (!from.Manual && !to.Manual) v.Fail("toId", "booking.transfer_by_bank");
        var reached = money;
        if (!string.Equals(from.Currency, to.Currency, StringComparison.OrdinalIgnoreCase)) reached = MoneyJson.Read(v, arrived, to.Currency, "arrived") ?? money;
        else if (arrived is { } same && same != money.Amount) v.Fail("arrived", Validator.NotValid);
        if (v.Error is { } wrong) return wrong;

        Booking? sent = null, got = null;
        if (from.Manual)
        {
            var made = await bookings.AddManualInAsync(db, me, from.Id, day, Money.Of(-money.Amount, money.Currency).Value, to.Name, purpose, note, null, ct);
            if (!made.Ok) return made.Error!;
            sent = made.Value;
        }
        if (to.Manual)
        {
            var made = await bookings.AddManualInAsync(db, me, to.Id, day, reached, from.Name, purpose, note, null, ct);
            if (!made.Ok) return made.Error!;
            got = made.Value;
        }
        // money between the person's own accounts has no category, also when a rule or a known name would give it one
        await tx.ExecAsync("update bookings set category_id = null, category_source = null where user_id = $1 and id = any($2) and category_id is not null", ct, me, new[] { sent, got }.OfType<Booking>().Select(b => b.Id).ToArray());
        if (sent is not null && got is not null)
        {
            var linked = await TransfersLogic.LinkAsync(tx, time, me, sent.Id, got.Id, "manual", ct, exchange: true);
            if (!linked.Ok) return linked.Error!;
        }
        else
        {
            var marked = await TransfersLogic.MarkAsync(tx, time, me, (sent ?? got)!.Id, true, sent is not null ? to.Id : from.Id, ct);
            if (!marked.Ok) return marked.Error!;
            await TransfersLogic.LinkAutoAsync(tx, time, me, [fromId, toId], ct);
        }
        return await SeenAsync(db, me, (sent ?? got)!.Id, ct) is { } seen ? seen : Error.NotFound();
    }

    public async ValueTask<Result<Resolved>> SplitAsync(SqlTx tx, Caller caller, Guid bookingId, IReadOnlyList<SplitLine> lines, DateTimeOffset? expected, CancellationToken ct)
    {
        var db = new TxDb(tx);
        var me = caller.UserId;
        var who = await Access.ForBookingAsync(db, me, bookingId, SharedAction.Split, ct, await reach.HiddenOwnersAsync(caller, ct));
        if (!who.Ok) return who.Error!;
        if (NeedsVersion(who.Value, expected) is { } needed) return needed;
        var done = await Foreign(() => splits.SetInAsync(db, who.Value.OwnerId, bookingId, lines, expected, ct, activeOnly: !who.Value.IsOwner));
        if (!done.Ok) return done.Error!;
        await AuditAsync(db, me, who.Value, bookingId, "lines", ct);
        return who.Value;
    }

    public async ValueTask<Result<Written<SetOutcome>>> CategoriseAsync(SqlTx tx, Caller caller, Guid bookingId, Guid? categoryId, bool learn, DateTimeOffset? expected, CancellationToken ct)
    {
        var db = new TxDb(tx);
        var me = caller.UserId;
        var who = await Access.ForBookingAsync(db, me, bookingId, SharedAction.Categorise, ct, await reach.HiddenOwnersAsync(caller, ct));
        if (!who.Ok) return who.Error!;
        if (learn && !who.Value.IsOwner) return Access.NotAllowed;                           // "Immer so zuordnen" makes a rule, and a rule is the owner's
        if (NeedsVersion(who.Value, expected) is { } needed) return needed;
        var done = await Foreign(() => categories.SetInAsync(db, who.Value.OwnerId, bookingId, categoryId, learn, expected, ct, activeOnly: !who.Value.IsOwner, byGuest: !who.Value.IsOwner));
        if (!done.Ok) return done.Error!;
        await AuditAsync(db, me, who.Value, bookingId, "category", ct);
        return new Written<SetOutcome>(who.Value, done.Value);
    }

    public async ValueTask<Result<Resolved>> NoteAsync(SqlTx tx, Caller caller, Guid bookingId, string note, DateTimeOffset? expected, CancellationToken ct)
    {
        var db = new TxDb(tx);
        var me = caller.UserId;
        var who = await Access.ForBookingAsync(db, me, bookingId, SharedAction.Note, ct, await reach.HiddenOwnersAsync(caller, ct));
        if (!who.Ok) return who.Error!;
        if (NeedsVersion(who.Value, expected) is { } needed) return needed;
        var done = await bookings.SetNoteInAsync(db, who.Value.OwnerId, bookingId, note, expected, ct);
        if (!done.Ok) return done.Error!;
        await AuditAsync(db, me, who.Value, bookingId, "note", ct);
        return who.Value;
    }

    /// <summary>The booking as the person may see it, read in the same transaction (the owner's whole row, or the shared view's columns for a guest): what the services answer with after their write.</summary>
    public static async ValueTask<BookingDto?> SeenAsync(IWriteDb db, Guid me, Guid bookingId, CancellationToken ct)
    {
        var own = await db.QueryAsync($"select {BookingStore.Columns} from bookings where user_id = $1 and id = $2", BookingStore.Read, ct, me, bookingId);
        if (own.Count > 0) return BookingDto.Of(own[0]);
        return (await db.QueryAsync($"select {SharedReadStore.BookingColumns} from shared_bookings where person_id = $1 and id = $2", SharedReadStore.ReadBooking, ct, me, bookingId)).FirstOrDefault();
    }

    /// <summary>A category that is not the owner's breaks the foreign key of the line or the booking: that is "not found", as a category that is not there. The framework undoes the transaction on any failure.</summary>
    private static async ValueTask<Result<T>> Foreign<T>(Func<Task<Result<T>>> work)
    {
        try { return await work(); }
        catch (PostgresException e) when (e.SqlState == PostgresErrorCodes.ForeignKeyViolation) { return Error.NotFound(); }
    }

    private static async ValueTask<Result> Foreign(Func<Task<Result>> work)
    {
        try { return await work(); }
        catch (PostgresException e) when (e.SqlState == PostgresErrorCodes.ForeignKeyViolation) { return Error.NotFound(); }
    }
}
