using Base.Core;
using Base.Data;
using Finance.Audit;
using Finance.Bookings;
using Finance.Categories;
using Finance.Transfers;
using Npgsql;

namespace Finance.Shares;

/// <summary>What the four writes through a share answer with: the owner the stores were called with, whether the person is the owner, and the value.</summary>
public sealed record Written<T>(Resolved Who, T Value);

/// <summary>
/// <b>The four things a person who may change can do on a shared account</b> (ARCHITECTURE 17.2): book, split, categorise, note. Each is one transaction in which
/// <see cref="Access"/> resolves the owner first (the share row read <c>for share</c>), then the existing store runs with <i>the owner's</i> id, never one the request supplied; a person who is not
/// the owner leaves <c>booking.shared_changed</c> in the owner's history. Lock order: the share row, then what the store takes. The stores take the account lock and, where they take it, the owner's
/// person lock; the guest's own person lock is never taken, because nothing of the guest's is written (decided in 17.9).
/// </summary>
public sealed class SharedWrites(NpgsqlDataSource db, AppAuditStore audit, BookingStore bookings, SplitStore splits, BookingCategories categories, TransferService transfers, TimeProvider time)
{
    /// <summary>
    /// What a change through a share leaves: in the owner's history <c>booking.shared_changed</c> (which booking, which field, by whom) and in the guest's own <c>shared.changed</c>
    /// (the kind of change, the account's name and the day; no amount and no text, ARCHITECTURE 17.9), so each of them can see what was done on someone else's account.
    /// </summary>
    private async Task AuditAsync(NpgsqlConnection conn, NpgsqlTransaction tx, Guid me, Resolved who, Guid subject, string field, CancellationToken ct)
    {
        if (who.IsOwner) return;
        await audit.AddAsync(conn, tx, who.OwnerId, "booking.shared_changed", subject, new Dictionary<string, string> { ["field"] = field, ["by"] = me.ToString() }, ct);
        var name = (string)(await conn.Cmd(tx, "select name from accounts where id = $1", who.AccountId).ExecuteScalarAsync(ct))!;
        await audit.AddAsync(conn, tx, me, "shared.changed", who.AccountId, new Dictionary<string, string> { ["field"] = field, ["account"] = name, ["day"] = time.GetUtcNow().ToString("yyyy-MM-dd") }, ct);
    }

    /// <summary>A person who is not the owner must say which version of the booking they read: without it a concurrent change could be overwritten unseen.</summary>
    private static Error? NeedsVersion(Resolved who, DateTimeOffset? expected) =>
        !who.IsOwner && expected is null ? Error.Invalid("booking.version_needed", "Say which version of the booking was read.") : null;

    /// <summary>
    /// A booking by hand, and the booking as the person may see it (the owner's whole row, or the shared view's columns for a guest), all in ONE transaction: the answer is read where the row was written.
    /// </summary>
    public async Task<Result<Written<BookingDto>>> BookAsync(Guid me, Guid accountId, DateOnly day, Money money, string counterparty, string purpose, string note, CancellationToken ct)
    {
        var result = await db.InTransactionAsync<Result<Written<BookingDto>>>(async (conn, tx) =>
        {
            var who = await Access.ForAccountAsync(conn, tx, me, accountId, SharedAction.Book, ct);
            if (!who.Ok) return who.Error!;
            var made = await bookings.AddManualInAsync(conn, tx, who.Value.OwnerId, accountId, day, money, counterparty, purpose, note, me, ct);
            if (!made.Ok) return made.Error!;
            await AuditAsync(conn, tx, me, who.Value, made.Value.Id, "created", ct);
            if (who.Value.IsOwner) return new Written<BookingDto>(who.Value, BookingDto.Of(made.Value));
            await using var seen = conn.Cmd(tx, $"select {SharedReadStore.BookingColumns} from shared_bookings where person_id = $1 and id = $2", me, made.Value.Id);
            await using var r = await seen.ExecuteReaderAsync(ct);
            return await r.ReadAsync(ct) ? new Written<BookingDto>(who.Value, SharedReadStore.ReadBooking(r)) : Error.NotFound();
        }, ct);
        // a guest's row is looked at by nothing that links by itself: the owner sees a transfer with it as an offer
        if (result is { Ok: true, Value.Who.IsOwner: true }) await transfers.DetectAfterAsync(me, [accountId]);
        return result;
    }

    public async Task<Result<Resolved>> SplitAsync(Guid me, Guid bookingId, IReadOnlyList<SplitLine> lines, DateTimeOffset? expected, CancellationToken ct)
    {
        try
        {
            return await db.InTransactionAsync<Result<Resolved>>(async (conn, tx) =>
            {
                var who = await Access.ForBookingAsync(conn, tx, me, bookingId, SharedAction.Split, ct);
                if (!who.Ok) return who.Error!;
                if (NeedsVersion(who.Value, expected) is { } needed) return needed;
                var done = await splits.SetInAsync(conn, tx, who.Value.OwnerId, bookingId, lines, expected, ct, activeOnly: !who.Value.IsOwner);
                if (!done.Ok) return done.Error!;
                await AuditAsync(conn, tx, me, who.Value, bookingId, "lines", ct);
                return who.Value;
            }, ct);
        }
        catch (PostgresException e) when (e.SqlState == PostgresErrorCodes.ForeignKeyViolation) { return Error.NotFound(); }      // a category that is not the owner's
    }

    public async Task<Result<Written<SetOutcome>>> CategoriseAsync(Guid me, Guid bookingId, Guid? categoryId, bool learn, DateTimeOffset? expected, CancellationToken ct)
    {
        try
        {
            return await db.InTransactionAsync<Result<Written<SetOutcome>>>(async (conn, tx) =>
            {
                var who = await Access.ForBookingAsync(conn, tx, me, bookingId, SharedAction.Categorise, ct);
                if (!who.Ok) return who.Error!;
                if (learn && !who.Value.IsOwner) return Access.NotAllowed;                           // "Immer so zuordnen" makes a rule, and a rule is the owner's
                if (NeedsVersion(who.Value, expected) is { } needed) return needed;
                var done = await categories.SetInAsync(conn, tx, who.Value.OwnerId, bookingId, categoryId, learn, expected, ct, activeOnly: !who.Value.IsOwner);
                if (!done.Ok) return done.Error!;
                await AuditAsync(conn, tx, me, who.Value, bookingId, "category", ct);
                return new Written<SetOutcome>(who.Value, done.Value);
            }, ct);
        }
        catch (PostgresException e) when (e.SqlState == PostgresErrorCodes.ForeignKeyViolation) { return Error.NotFound(); }
    }

    public Task<Result<Resolved>> NoteAsync(Guid me, Guid bookingId, string note, DateTimeOffset? expected, CancellationToken ct) =>
        db.InTransactionAsync<Result<Resolved>>(async (conn, tx) =>
        {
            var who = await Access.ForBookingAsync(conn, tx, me, bookingId, SharedAction.Note, ct);
            if (!who.Ok) return who.Error!;
            if (NeedsVersion(who.Value, expected) is { } needed) return needed;
            var done = await bookings.SetNoteInAsync(conn, tx, who.Value.OwnerId, bookingId, note, expected, ct);
            if (!done.Ok) return done.Error!;
            await AuditAsync(conn, tx, me, who.Value, bookingId, "note", ct);
            return who.Value;
        }, ct);
}
