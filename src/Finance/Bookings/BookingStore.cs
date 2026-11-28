using System.Globalization;
using Base.Core;
using Base.Data;
using Finance.Accounts;
using Finance.Audit;
using Npgsql;

namespace Finance.Bookings;

/// <summary>A booking as the browser sees it. The source row (<c>raw</c>) and the IBAN token never leave the server.</summary>
public sealed record Booking(
    Guid Id, Guid AccountId, string Key, string Status, DateOnly? Day, DateOnly? BookingDay, DateOnly? ValueDay, decimal Amount, string Currency,
    string Counterparty, string Purpose, string Note, bool IsIgnored, Guid? TransferId, Guid? RefundOfId, DateTimeOffset? EndedAt)
{
    /// <summary>A booking made by hand has the key <c>manual:&lt;id&gt;</c> (ARCHITECTURE 3.2).</summary>
    public bool IsManual => Key.StartsWith(BookingStore.ManualPrefix, StringComparison.Ordinal);
}

/// <summary>What a booking is when somebody asks for its id (ARCHITECTURE 3.2): it is there, a booking replaced it, it is gone, or it never was.</summary>
public abstract record BookingResolution
{
    public sealed record Found(Booking Booking) : BookingResolution;
    public sealed record ReplacedBy(Guid Id) : BookingResolution;
    public sealed record Gone : BookingResolution;
    public sealed record NeverExisted : BookingResolution;
}

/// <summary>The longest text of a booking: what the API takes from a person, and what a file's text is cut to.</summary>
public static class BookingLimits
{
    public const int Counterparty = 200, Purpose = 500, Note = 2000;
}

/// <summary>What narrows the timeline: words in the counterparty or purpose, the direction of the money ("in" or "out"), a period of days (both ends included).</summary>
public sealed record BookingFilter(string? Text = null, string? Direction = null, DateOnly? From = null, DateOnly? To = null)
{
    public static readonly string[] Directions = ["in", "out"];
}

/// <summary>
/// The bookings of a person. Every statement names the owner (DATA-03); an account or a refunded booking of somebody else is refused by the
/// composite keys, so it ends as "not found". Bookings by hand exist only on manual accounts: on an account a file or a bank fills, they would
/// stand beside the real ones and count twice.
/// </summary>
public sealed class BookingStore(NpgsqlDataSource db, AppAuditStore audit, TimeProvider time)
{
    public const string ManualPrefix = "manual:";
    private const string DayFormat = "yyyy-MM-dd";

    private const string Columns =
        "id, account_id, key, status, day, booking_day, value_day, amount, currency, counterparty, purpose, note, is_ignored, transfer_id, refund_of_id, ended_at";

    /// <summary>
    /// The columns of a booking a person owns (ARCHITECTURE 0): a sync or an import never writes them. A later milestone's owner field (a category the
    /// person chose, a collection, a contract link) is added here <b>and</b> to <see cref="Untouched"/>; the test over the table's columns turns red
    /// until it is.
    /// </summary>
    public static readonly string[] OwnerColumns = ["note", "is_ignored", "transfer_id", "refund_of_id"];

    /// <summary>
    /// The one definition of "untouched" (ARCHITECTURE 6.6) as a condition on the bookings table under <paramref name="a"/>: nothing a person added
    /// (a note, ignoring, a transfer, a refund, split lines) and no other booking pointing at it as its refund. A sync deletes only such a pending row.
    /// </summary>
    public static string Untouched(string a) =>
        $"""
         {a}.note = '' and not {a}.is_ignored and {a}.transfer_id is null and {a}.refund_of_id is null
           and not exists (select 1 from booking_lines l where l.user_id = {a}.user_id and l.booking_id = {a}.id)
           and not exists (select 1 from bookings o where o.user_id = {a}.user_id and o.refund_of_id = {a}.id)
         """;

    private static Booking Read(NpgsqlDataReader r) => new(
        r.GetGuid(0), r.GetGuid(1), r.GetString(2), r.GetString(3), Day(r, 4), Day(r, 5), Day(r, 6), r.GetDecimal(7), r.GetString(8),
        r.GetString(9), r.GetString(10), r.GetString(11), r.GetBoolean(12), r.IsDBNull(13) ? null : r.GetGuid(13), r.IsDBNull(14) ? null : r.GetGuid(14),
        r.IsDBNull(15) ? null : r.Time(15));

    private static DateOnly? Day(NpgsqlDataReader r, int column) => r.IsDBNull(column) ? null : r.GetFieldValue<DateOnly>(column);

    /// <summary>
    /// The timeline, newest day first, then newest id; bookings without a day come last (LIST-01). The cursor is the (day, id) of the last row,
    /// and the condition below is exactly "comes after it" in that order, so the index <c>bookings_timeline_idx</c> reads straight on.
    /// </summary>
    public async Task<Page<Booking>> ListAsync(Guid userId, Guid? accountId, BookingFilter filter, PageRequest page, CancellationToken ct = default)
    {
        Guid? afterId = null;
        DateOnly? afterDay = null;
        if (Cursor.TryDecode(page.Cursor, 2, out var parts) && Guid.TryParseExact(parts[1], "N", out var id))
        {
            if (parts[0] == "") afterId = id;
            else if (DateOnly.TryParseExact(parts[0], DayFormat, CultureInfo.InvariantCulture, DateTimeStyles.None, out var day)) (afterDay, afterId) = (day, id);
        }
        var rows = await db.QueryAsync(
            $"""
             select {Columns} from bookings
             where user_id = $1 and ($2::uuid is null or account_id = $2)
               and ($6::text is null or strpos(lower(counterparty || ' ' || purpose), lower($6)) > 0)
               and ($7::text is null or ($7 = 'in' and amount > 0) or ($7 = 'out' and amount < 0))
               and ($8::date is null or day >= $8) and ($9::date is null or day <= $9)
               and ($3::uuid is null
                    or ($4::date is not null and (day < $4 or (day = $4 and id < $3) or day is null))
                    or ($4::date is null and day is null and id < $3))
             order by day desc nulls last, id desc limit $5
             """, Read, ct, userId, accountId, afterId, afterDay, page.Limit + 1, filter.Text, filter.Direction, filter.From, filter.To);
        return Page<Booking>.From(rows, page.Limit, b => Cursor.Encode(b.Day?.ToString(DayFormat, CultureInfo.InvariantCulture) ?? "", b.Id.ToString("N")));
    }

    /// <summary>
    /// The sum of the booked rows of each day, per account, in one currency: what the walk of a balance from one day to another adds up
    /// (<see cref="Balances.BalanceHistory"/>). Pending rows have not moved the money yet, and a row without a day belongs to no day.
    /// </summary>
    public Task<List<(Guid AccountId, DateOnly Day, decimal Sum)>> DailySumsAsync(Guid userId, Guid[] accountIds, string currency, CancellationToken ct = default) =>
        db.QueryAsync(
            """
            select account_id, day, sum(amount) from bookings
            where user_id = $1 and account_id = any($2) and currency = $3 and status = 'booked' and day is not null group by account_id, day
            """, r => (r.GetGuid(0), r.GetFieldValue<DateOnly>(1), r.GetDecimal(2)), ct, userId, accountIds, currency);

    /// <summary>
    /// A booking by hand on a manual account, booked on <paramref name="day"/>, under the account's lock: an import of the same account is not
    /// reading its bookings while this one is written (<see cref="AccountLock"/>).
    /// </summary>
    public async Task<Result<Booking>> AddManualAsync(Guid userId, Guid accountId, DateOnly day, Money money, string counterparty, string purpose, string note, Guid? refundOfId, CancellationToken ct = default)
    {
        var id = Ids.New();
        var now = time.GetUtcNow();
        try
        {
            return await db.InTransactionAsync<Result<Booking>>(async (conn, tx) =>
            {
                await conn.ExecAsync(tx, AccountLock.Sql, ct, accountId);
                // the select names the owner and the manual source: no row is written for an account that is somebody else's or not manual
                await using var insert = conn.Cmd(tx,
                    $"""
                     insert into bookings (id, user_id, account_id, key, status, booking_day, amount, currency, counterparty, counterparty_norm, purpose, note, refund_of_id, first_seen_at, updated_at)
                     select $1, $2, a.id, $4, 'booked', $5, $6, $7, $8, $9, $10, $11, $12, $13, $13 from accounts a where a.user_id = $2 and a.id = $3 and a.source = 'manual'
                     returning {Columns}
                     """, id, userId, accountId, ManualPrefix + id, day, money.Amount, money.Currency, counterparty, Counterparty.Normalise(counterparty), purpose, note, refundOfId, now);
                await using (var r = await insert.ExecuteReaderAsync(ct))
                    if (await r.ReadAsync(ct)) return Read(r);
                await using var exists = conn.Cmd(tx, "select true from accounts where user_id = $1 and id = $2", userId, accountId);
                return await exists.ExecuteScalarAsync(ct) is true
                    ? Error.Conflict("booking.account_not_manual", "Bookings by hand go only onto a manual account.")
                    : Error.NotFound();
            }, ct);
        }
        catch (PostgresException e) when (e.SqlState == PostgresErrorCodes.ForeignKeyViolation) { return Error.NotFound(); }
    }

    /// <summary>The owner fields of any booking: the note, whether it is ignored, the booking it refunds. A sync or an import never writes these.</summary>
    public async Task<Result<Booking>> UpdateAsync(Guid userId, Guid id, string note, bool isIgnored, Guid? refundOfId, CancellationToken ct = default)
    {
        try
        {
            var booking = await db.FirstAsync(
                $"update bookings set note = $3, is_ignored = $4, refund_of_id = $5, updated_at = $6 where user_id = $1 and id = $2 returning {Columns}",
                Read, ct, userId, id, note, isIgnored, refundOfId, time.GetUtcNow());
            return booking is null ? Error.NotFound() : booking;
        }
        catch (PostgresException e) when (e.SqlState == PostgresErrorCodes.ForeignKeyViolation) { return Error.NotFound(); }
    }

    /// <summary>
    /// Deletes a booking a person may delete: one made by hand, and a pending row of a bank that the bank no longer reports or that a booking replaced (its
    /// mark <c>ended_at</c>; owner question 8). Any other stays, because the next import or sync would only bring it back; it can be ignored. The id is
    /// remembered as gone (<see cref="ResolveAsync"/>).
    /// </summary>
    public Task<Result> DeleteAsync(Guid userId, Guid id, CancellationToken ct = default) =>
        db.InTransactionAsync<Result>(async (conn, tx) =>
        {
            // the lock first (the account is read without a row lock, since no booking changes its account), then the booking: an import holds the lock and
            // then touches rows, so taking them in the other order could wait for each other
            await using var owner = conn.Cmd(tx, "select account_id from bookings where user_id = $1 and id = $2", userId, id);
            if (await owner.ExecuteScalarAsync(ct) is not Guid accountId) return Error.NotFound();
            await conn.ExecAsync(tx, AccountLock.Sql, ct, accountId);
            string key, status;
            bool ended;
            await using (var find = conn.Cmd(tx, "select key, status, ended_at is not null from bookings where user_id = $1 and id = $2 for update", userId, id))
            await using (var r = await find.ExecuteReaderAsync(ct))
            {
                if (!await r.ReadAsync(ct)) return Error.NotFound();
                (key, status, ended) = (r.GetString(0), r.GetString(1), r.GetBoolean(2));
            }
            if (!key.StartsWith(ManualPrefix, StringComparison.Ordinal) && !(status == "pending" && ended))
                return Error.Conflict("booking.not_manual", "Only a booking made by hand, or a pending row the bank no longer reports, can be deleted; ignore this one instead.");
            await conn.ExecAsync(tx, "delete from bookings where user_id = $1 and id = $2", ct, userId, id);
            await conn.ExecAsync(tx, BookingSuccessors.Add, ct, userId, id, null, accountId, status == "pending" ? key : null, time.GetUtcNow());
            await audit.AddAsync(conn, tx, userId, "booking.deleted", id, new Dictionary<string, string> { ["account"] = accountId.ToString() }, ct);
            return Result.Success;
        }, ct);

    /// <summary>
    /// What a booking id is (ARCHITECTURE 3.2, 6.6): the booking, or the booking that replaced it (the chain is followed, at most 5 links), or gone
    /// (deleted, rolled back, a pending row the bank dropped), or an id that never existed. Never an empty 404 for an id that once was.
    /// </summary>
    public async Task<BookingResolution> ResolveAsync(Guid userId, Guid id, CancellationToken ct = default)
    {
        if (await db.FirstAsync($"select {Columns} from bookings where user_id = $1 and id = $2", Read, ct, userId, id) is { } booking) return new BookingResolution.Found(booking);
        var current = id;
        for (var link = 0; link < 5; link++)
        {
            var successor = await db.QueryAsync("select new_id from booking_successors where user_id = $1 and old_id = $2", r => r.IsDBNull(0) ? (Guid?)null : r.GetGuid(0), ct, userId, current);
            if (successor.Count == 0) return link == 0 ? new BookingResolution.NeverExisted() : new BookingResolution.Gone();
            if (successor[0] is not { } next) return new BookingResolution.Gone();
            if (await db.ScalarAsync<bool>("select exists (select 1 from bookings where user_id = $1 and id = $2)", ct, userId, next)) return new BookingResolution.ReplacedBy(next);
            current = next;
        }
        return new BookingResolution.Gone();
    }
}

/// <summary>The one statement that remembers an id that is gone, or was replaced (ARCHITECTURE 3.2): <c>$3</c> is the booking that replaced it, or null.</summary>
public static class BookingSuccessors
{
    /// <summary>Parameters: user, old id, new id, account, old key (a replaced pending key, else null), moment.</summary>
    public const string Add = "insert into booking_successors (user_id, old_id, new_id, account_id, old_key, at) values ($1, $2, $3, $4, $5, $6) on conflict (user_id, old_id) do nothing";
}
