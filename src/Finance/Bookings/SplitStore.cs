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
/// sign is allowed (a deposit inside a purchase). <see cref="SetAsync"/> replaces all lines at once under the account's lock; no lines gives the booking's own
/// category back. A line is always the person's: no automatic step writes a line's category. Every statement names the owner (DATA-03).
/// </summary>
public sealed class SplitStore(NpgsqlDataSource db, TimeProvider time)
{
    public const int MaxLines = 50, MaxNote = 2000;

    public async Task<List<StoredLine>> LinesAsync(Guid userId, Guid bookingId, CancellationToken ct = default) =>
        await db.QueryAsync("select id, amount, category_id, note from booking_lines where user_id = $1 and booking_id = $2 order by sort, id",
            r => new StoredLine(r.GetGuid(0), MoneyJson.Text(r.GetDecimal(1)), r.IsDBNull(2) ? null : r.GetGuid(2), r.GetString(3)), ct, userId, bookingId);

    public async Task<Result> SetAsync(Guid userId, Guid bookingId, IReadOnlyList<SplitLine> lines, CancellationToken ct = default)
    {
        try { return await db.InTransactionAsync(async (conn, tx) => await SetInAsync(conn, tx, userId, bookingId, lines, null, ct), ct); }
        catch (PostgresException e) when (e.SqlState == PostgresErrorCodes.ForeignKeyViolation) { return Error.NotFound(); }
    }

    /// <summary>The body of <see cref="SetAsync"/> inside the caller's transaction (a person who may split on a shared account calls it with the owner's id). <paramref name="expected"/>: the <c>updated_at</c> the person read, see <see cref="BookingStore.SetNoteInAsync"/>. <paramref name="activeOnly"/> (a person who is not the owner) refuses an archived category as "not found". The caller turns a foreign key violation (a category that is not the owner's) into "not found".</summary>
    public async Task<Result> SetInAsync(NpgsqlConnection conn, NpgsqlTransaction tx, Guid userId, Guid bookingId, IReadOnlyList<SplitLine> lines, DateTimeOffset? expected, CancellationToken ct, bool activeOnly = false)
    {
        if (activeOnly && !await CategoryStore.AllActiveAsync(conn, tx, userId, [.. lines.Where(l => l.CategoryId is not null).Select(l => l.CategoryId!.Value)], ct)) return Error.NotFound();
        Guid account;
        await using (var owner = conn.Cmd(tx, "select account_id from bookings where user_id = $1 and id = $2", userId, bookingId))
            if (await owner.ExecuteScalarAsync(ct) is not Guid a) return Error.NotFound(); else account = a;
        await conn.ExecAsync(tx, AccountLock.Sql, ct, account);
        decimal amount;
        string currency;
        bool refund;
        await using (var find = conn.Cmd(tx, "select amount, currency, refund_of_id is not null, updated_at from bookings where user_id = $1 and id = $2 for update", userId, bookingId))
        await using (var r = await find.ExecuteReaderAsync(ct))
        {
            if (!await r.ReadAsync(ct)) return Error.NotFound();
            if (expected is { } read && r.Time(3) != read) return BookingStore.Changed;
            (amount, currency, refund) = (r.GetDecimal(0), r.GetString(1), r.GetBoolean(2));
        }
        if (lines.Count > 0)
        {
            if (refund) return Error.Conflict("split.refund", "A booking with split lines cannot be a refund.");
            if (lines.Count < 2) return Error.Conflict("split.too_few", "A split has at least two lines.");
            if (lines.Any(l => !Money.Of(l.Amount, currency).Ok)) return Error.Invalid("split.amount_invalid", "A line is not an amount in the currency of the booking.");
            if (lines.Any(l => l.Amount == 0)) return Error.Invalid("split.zero", "A line of nothing is not a line.");
            if (lines.Sum(l => l.Amount) != amount) return Error.Conflict("split.sum_mismatch", "The lines do not add up to the amount of the booking.");
        }
        await conn.ExecAsync(tx, "delete from booking_lines where user_id = $1 and booking_id = $2", ct, userId, bookingId);
        foreach (var (line, sort) in lines.Select((l, i) => (l, i)))
            await conn.ExecAsync(tx, "insert into booking_lines (id, user_id, booking_id, amount, note, sort, category_id) values ($1, $2, $3, $4, $5, $6, $7)", ct, Ids.New(), userId, bookingId, line.Amount, line.Note, sort, line.CategoryId);
        await conn.ExecAsync(tx, "update bookings set updated_at = $3 where user_id = $1 and id = $2", ct, userId, bookingId, time.GetUtcNow());
        return Result.Success;
    }
}
