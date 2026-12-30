using Base.Core;
using Base.Data;
using Finance.Accounts;
using Finance.Categories;
using Npgsql;

namespace Finance.Bookings;

/// <summary>A split line as it is written: an amount in the booking's currency, a category of the person (or none: the booking's own), a note.</summary>
public sealed record SplitLine(decimal Amount, Guid? CategoryId, string Note);

/// <summary>A split line as it is read.</summary>
public sealed record StoredLine(Guid Id, string Amount, Guid? CategoryId, string Note);

/// <summary>
/// Split lines (ARCHITECTURE 13.2). When a booking has lines every sum reads the lines and never the booking (<c>counted_rows</c>). The lines add up to the
/// booking's amount to the cent, in its currency; at most 50, at least two (one line would be a category), none of amount 0, none on a refund. A line of the opposite
/// sign is allowed (a deposit inside a purchase). <see cref="SetAsync"/> sets all lines at once under the account's lock (a line keeps its id, so a tax case on it stays; a change in the number of lines is refused while a decided tax case is there); no lines gives the booking's own
/// category back. A line is always the person's: no automatic step writes a line's category. Every statement names the owner (DATA-03).
/// </summary>
public sealed class SplitStore(NpgsqlDataSource db, TimeProvider time)
{
    public const int MaxLines = 50, MaxNote = 2000;

    public async Task<List<StoredLine>> LinesAsync(Guid userId, Guid bookingId, CancellationToken ct = default) =>
        await db.QueryAsync("select id, amount, category_id, note from booking_lines where user_id = $1 and booking_id = $2 order by sort, id",
            r => new StoredLine(r.GetGuid(0), MoneyJson.Text(r.GetDecimal(1)), r.IsDBNull(2) ? null : r.GetGuid(2), r.GetString(3)), ct, userId, bookingId);

    private static async Task<List<Guid>> LinesAsync(Finance.Logic.IWriteDb db, Guid userId, Guid bookingId, CancellationToken ct) =>
        await db.QueryAsync("select id from booking_lines where user_id = $1 and booking_id = $2 order by sort, id", r => r.GetGuid(0), ct, userId, bookingId);

    public async Task<Result> SetAsync(Guid userId, Guid bookingId, IReadOnlyList<SplitLine> lines, CancellationToken ct = default)
    {
        try { return await db.InTransactionAsync(async (conn, tx) => await SetInAsync(conn, tx, userId, bookingId, lines, null, ct), ct); }
        catch (PostgresException e) when (e.SqlState == PostgresErrorCodes.ForeignKeyViolation) { return Error.NotFound(); }
    }

    /// <summary>The body of <see cref="SetAsync"/> inside the caller's transaction (a person who may split on a shared account calls it with the owner's id). <paramref name="expected"/>: the <c>updated_at</c> the person read, see <see cref="BookingStore.SetNoteInAsync"/>. <paramref name="activeOnly"/> (a person who is not the owner) refuses an archived category as "not found". The caller turns a foreign key violation (a category that is not the owner's) into "not found".</summary>
    public async Task<Result> SetInAsync(Finance.Logic.IWriteDb db, Guid userId, Guid bookingId, IReadOnlyList<SplitLine> lines, DateTimeOffset? expected, CancellationToken ct, bool activeOnly = false)
    {
        if (activeOnly && !await CategoryStore.AllActiveAsync(db, userId, [.. lines.Where(l => l.CategoryId is not null).Select(l => l.CategoryId!.Value)], ct)) return Error.NotFound();
        var owner = await db.QueryAsync("select account_id from bookings where user_id = $1 and id = $2", r => r.GetGuid(0), ct, userId, bookingId);
        if (owner.Count == 0) return Error.NotFound();
        await db.ExecAsync(AccountLock.Sql, ct, owner[0]);
        var found = await db.QueryAsync("select amount, currency, refund_of_id is not null, updated_at from bookings where user_id = $1 and id = $2 for update",
            r => (Amount: r.GetDecimal(0), Currency: r.GetString(1), Refund: r.GetBoolean(2), UpdatedAt: r.Time(3)), ct, userId, bookingId);
        if (found.Count == 0) return Error.NotFound();
        if (expected is { } read && found[0].UpdatedAt != read) return BookingStore.Changed;
        var (amount, currency, refund) = (found[0].Amount, found[0].Currency, found[0].Refund);
        if (lines.Count > 0)
        {
            if (refund) return Error.Conflict("split.refund", "A booking with split lines cannot be a refund.");
            if (lines.Count < 2) return Error.Conflict("split.too_few", "A split has at least two lines.");
            if (lines.Any(l => !Money.Of(l.Amount, currency).Ok)) return Error.Invalid("split.amount_invalid", "A line is not an amount in the currency of the booking.");
            if (lines.Any(l => l.Amount == 0)) return Error.Invalid("split.zero", "A line of nothing is not a line.");
            if (lines.Sum(l => l.Amount) != amount) return Error.Conflict("split.sum_mismatch", "The lines do not add up to the amount of the booking.");
        }
        // The lines keep their ids (a tax case hangs on a line and goes with it, ARCHITECTURE 20.9): the first lines are changed in place by their order, more are added, only the ones past the new count go.
        var have = await LinesAsync(db, userId, bookingId, ct);
        if (have.Count != lines.Count)
        {
            // a split that is made, changed in its number of lines or taken back changes what a case is about: a decided one (or a touched suggestion) is the person's, so it is reopened first
            if ((await db.QueryAsync($"select {BookingStore.DecidedCase("b")} from bookings b where b.user_id = $1 and b.id = $2", r => r.GetBoolean(0), ct, userId, bookingId)).FirstOrDefault())
                // activeOnly is a person who is not the owner: the refusal says nothing of her tax case
                return activeOnly ? Error.Conflict("split.owner_only", "Only the owner of the account can change the number of lines of this booking.")
                    : Error.Conflict("tax.decided_case", "A tax case of this booking is decided. Reopen it first.");
            // the booking's own suggestion would count it a second time next to its lines; the next run makes the right ones
            // a guest does not delete what the owner has open; her next tax run does
            if (have.Count == 0 && !activeOnly) await db.ExecAsync("delete from tax_candidates where user_id = $1 and booking_id = $2 and line_id is null", ct, userId, bookingId);
        }
        foreach (var (line, sort) in lines.Select((l, i) => (l, i)))
            if (sort < have.Count) await db.ExecAsync("update booking_lines set amount = $3, note = $4, sort = $5, category_id = $6 where user_id = $1 and id = $2", ct, userId, have[sort], line.Amount, line.Note, sort, line.CategoryId);
            else await db.ExecAsync("insert into booking_lines (id, user_id, booking_id, amount, note, sort, category_id) values ($1, $2, $3, $4, $5, $6, $7)", ct, Ids.New(), userId, bookingId, line.Amount, line.Note, sort, line.CategoryId);
        if (have.Count > lines.Count) await db.ExecAsync("delete from booking_lines where user_id = $1 and id = any($2)", ct, userId, have.Skip(lines.Count).ToArray());
        await db.ExecAsync("update bookings set updated_at = $3 where user_id = $1 and id = $2", ct, userId, bookingId, time.GetUtcNow());
        return Result.Success;
    }

    /// <summary>The same on a connection and transaction a store opened itself.</summary>
    public Task<Result> SetInAsync(NpgsqlConnection conn, NpgsqlTransaction tx, Guid userId, Guid bookingId, IReadOnlyList<SplitLine> lines, DateTimeOffset? expected, CancellationToken ct, bool activeOnly = false) =>
        SetInAsync(new Finance.Logic.ConnDb(conn, tx), userId, bookingId, lines, expected, ct, activeOnly);
}
