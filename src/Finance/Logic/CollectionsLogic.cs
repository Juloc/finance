using Base.Core;
using Base.Data;
using Finance.Accounts;
using Finance.Audit;
using Finance.Bookings;
using Finance.Categories;
using Npgsql;

namespace Finance.Collections;

/// <summary>One booking of a collection for the conversion into the report currency: its day, its currency and its whole total (a split booking counts whole, like the sums).</summary>
public sealed record CollectionBooked(Guid Collection, DateOnly Day, string Currency, decimal Total);

/// <summary>What the page of collections reads: the rows with their sums per currency, and the booked rows the report-currency totals are made of.</summary>
public sealed record CollectionsRead(IReadOnlyList<CollectionRow> Rows, IReadOnlyList<CollectionBooked> Booked);

/// <summary>
/// The collections of a person (ARCHITECTURE 13.2, FullWorth #218): "a trip", "a project", a second assignment beside the category. A booking may be in several, so <b>sums are never added across collections</b>; membership is the
/// booking's, not a line's, so a split booking counts with its whole amount in each; dates and status are hints for the page, never a rule for what belongs. The sums read <c>counted_rows</c> (booked rows, never ignored, never a
/// transfer) and leave out pending rows, which are only counted. Every statement names the owner (DATA-03). Reads take the request's connection, writes the call's transaction.
/// </summary>
public static class CollectionsLogic
{
    private const string Rows =
        """
        select c.id, c.name, c.note, c.color, c.icon, c.starts_on, c.ends_on, c.status,
          (select count(*) from booking_collections m where m.user_id = c.user_id and m.collection_id = c.id),
          (select count(*) from booking_collections m join bookings b on b.user_id = m.user_id and b.id = m.booking_id where m.user_id = c.user_id and m.collection_id = c.id and b.status = 'pending')
        from collections c where c.user_id = $1
        """;

    /// <summary>
    /// The booked bookings of the collections with their whole total (a split booking counts with the sum of its lines, any other with its amount; never an ignored row, never a transfer): what <c>counted_rows</c> says per booking,
    /// asked of the tables themselves so that the memberships lead (the view as a join partner made a plan over every booking).
    /// </summary>
    private const string BookedFrom =
        """
        from booking_collections m join bookings b on b.user_id = m.user_id and b.id = m.booking_id
        where m.user_id = $1 and m.collection_id = any($2) and b.status = 'booked' and not b.is_ignored and not b.is_transfer
        """;

    private const string TotalOf = "coalesce((select sum(l.amount) from booking_lines l where l.user_id = b.user_id and l.booking_id = b.id), b.amount)";

    private const string SumsSql =
        $"""
        select collection_id, currency, sum(case when total < 0 then total else 0 end), sum(case when total > 0 then total else 0 end), count(*)
        from (select m.collection_id, b.currency, {TotalOf} as total {BookedFrom}) per_booking
        group by collection_id, currency order by collection_id, currency
        """;

    private const string BookedSql = $"select m.collection_id, b.day, b.currency, {TotalOf} {BookedFrom} and b.day is not null";

    private static (Guid Id, string Name, string Note, int? Color, string? Icon, DateOnly? Starts, DateOnly? Ends, string Status, long Bookings, long Pending) Read(NpgsqlDataReader r) =>
        (r.GetGuid(0), r.GetString(1), r.GetString(2), r.IsDBNull(3) ? null : r.GetInt16(3), r.TextOrNull(4), r.IsDBNull(5) ? null : r.GetFieldValue<DateOnly>(5), r.IsDBNull(6) ? null : r.GetFieldValue<DateOnly>(6), r.GetString(7), r.GetInt64(8), r.GetInt64(9));

    /// <summary>All collections of the person (active first, newest first inside a state: a short list the page keeps whole, so it is not paged), or the one <paramref name="only"/>, each with its sums per currency. One trip.</summary>
    public static async Task<CollectionsRead> ReadAsync(SqlScope sql, Guid userId, Guid? only, CancellationToken ct)
    {
        // the ids to sum: the one asked for, else every collection of the person (a statement that names the ids can use the index of the memberships, an "is null or" cannot)
        Guid[] ids = only is { } one ? [one] : [.. await sql.QueryAsync("select id from collections where user_id = $1 limit 1000", r => r.GetGuid(0), ct, userId)];
        var batch = sql.Batch();
        var rows = batch.Add(Rows + " and c.id = any($2) order by case c.status when 'active' then 0 when 'completed' then 1 else 2 end, coalesce(c.starts_on, c.created_at::date) desc, c.id", Read, userId, ids);
        var sums = batch.Add(SumsSql, r => (Collection: r.GetGuid(0), Sum: new CollectionSum(r.GetString(1), MoneyJson.Text(r.GetDecimal(2)), MoneyJson.Text(r.GetDecimal(3)), r.GetInt64(4))), userId, ids);
        var booked = only is null ? null : batch.Add(BookedSql, r => new CollectionBooked(r.GetGuid(0), r.GetFieldValue<DateOnly>(1), r.GetString(2), r.GetDecimal(3)), userId, ids);
        await batch.RunAsync(ct);
        var by = sums.Items.GroupBy(s => s.Collection).ToDictionary(g => g.Key, g => (IReadOnlyList<CollectionSum>)[.. g.Select(s => s.Sum)]);
        return new([.. rows.Items.Select(r => new CollectionRow(r.Id, r.Name, r.Note, r.Color, r.Icon, r.Starts, r.Ends, r.Status, r.Bookings, r.Pending, by.GetValueOrDefault(r.Id) ?? []))], booked?.Items ?? []);
    }

    /// <summary>One collection of the person as its row, read through the transaction that just wrote it.</summary>
    private static async Task<CollectionRow> RowAsync(SqlTx tx, Guid userId, Guid id, CancellationToken ct)
    {
        var batch = tx.Batch();
        var rows = batch.Add(Rows + " and c.id = $2", Read, userId, id);
        var sums = batch.Add(SumsSql, r => new CollectionSum(r.GetString(1), MoneyJson.Text(r.GetDecimal(2)), MoneyJson.Text(r.GetDecimal(3)), r.GetInt64(4)), userId, new[] { id });
        await batch.RunAsync(ct);
        var r = rows.Items[0];
        return new(r.Id, r.Name, r.Note, r.Color, r.Icon, r.Starts, r.Ends, r.Status, r.Bookings, r.Pending, sums.Items);
    }

    public static async Task<Result<CollectionRow>> CreateAsync(SqlTx tx, TimeProvider time, Guid userId, CollectionFields f, CancellationToken ct)
    {
        var id = Ids.New();
        var now = time.GetUtcNow();
        // the person's lock: the cap is counted and the row written as one step
        await tx.ExecAsync(PersonLock.Sql, ct, userId);
        if ((await tx.QueryAsync("select count(*) from collections where user_id = $1", r => r.GetInt64(0), ct, userId))[0] >= CollectionLimits.MaxCollections)
            return Error.Conflict("collection.too_many", "There are too many collections.");
        var made = await tx.ExecAsync(
            "insert into collections (id, user_id, name, name_norm, note, color, icon, starts_on, ends_on, status, created_at, updated_at) values ($1, $2, $3, $4, $5, $6, $7, $8, $9, $10, $11, $11) on conflict (user_id, name_norm) do nothing",
            ct, id, userId, f.Name, Counterparty.Normalise(f.Name), f.Note, (short?)f.Color, f.Icon, f.StartsOn, f.EndsOn, f.Status, now);
        return made == 0 ? Error.Conflict("collection.exists", "There is a collection of this name already.") : await RowAsync(tx, userId, id, ct);
    }

    public static async Task<Result<CollectionRow>> UpdateAsync(SqlTx tx, TimeProvider time, Guid userId, Guid id, CollectionFields f, CancellationToken ct)
    {
        try
        {
            var changed = await tx.ExecAsync(
                "update collections set name = $3, name_norm = $4, note = $5, color = $6, icon = $7, starts_on = $8, ends_on = $9, status = $10, updated_at = $11 where user_id = $1 and id = $2",
                ct, userId, id, f.Name, Counterparty.Normalise(f.Name), f.Note, (short?)f.Color, f.Icon, f.StartsOn, f.EndsOn, f.Status, time.GetUtcNow());
            return changed == 0 ? Error.NotFound() : await RowAsync(tx, userId, id, ct);
        }
        catch (PostgresException e) when (e.SqlState == PostgresErrorCodes.UniqueViolation) { return Error.Conflict("collection.exists", "There is a collection of this name already."); }
    }

    /// <summary>Deletes the collection and its memberships; the bookings stay. A collection that a budget's scope names is refused with <c>collection.in_use</c> (taking it out of the scope would widen the budget).</summary>
    public static async Task<Result> DeleteAsync(SqlTx tx, TimeProvider time, Guid userId, Guid id, CancellationToken ct)
    {
        if ((await tx.QueryAsync("select 1 from collections where user_id = $1 and id = $2 for update", r => r.GetInt32(0), ct, userId, id)).Count == 0) return Error.NotFound();
        var budgets = (await tx.QueryAsync("select count(*) from budget_collections where user_id = $1 and collection_id = $2", r => r.GetInt64(0), ct, userId, id))[0];
        if (budgets > 0) return new Error(ErrorKind.Conflict, "collection.in_use", "The collection is in the scope of a budget.", new Dictionary<string, string> { ["budgets"] = budgets.ToString() });
        await tx.ExecAsync("delete from collections where user_id = $1 and id = $2", ct, userId, id);
        await AuditLog.AddAsync(tx, time, userId, "collection.deleted", id, null, ct);
        return Result.Success;
    }

    /// <summary>Adds bookings to the collection (those that are not the person's are counted, never named) or takes them out.</summary>
    public static async Task<Result<BulkOutcome>> ChangeMembersAsync(SqlTx tx, TimeProvider time, Guid userId, Guid id, Guid[] bookingIds, bool remove, CancellationToken ct)
    {
        // the updated_at below is a write to bookings: the lock of every account they are on, in the order of their ids (ARCHITECTURE 3.1)
        await TakeLocksAsync(tx, userId, bookingIds, ct);
        if ((await tx.QueryAsync("select 1 from collections where user_id = $1 and id = $2", r => r.GetInt32(0), ct, userId, id)).Count == 0) return Error.NotFound();
        var owned = (int)(await tx.QueryAsync("select count(*) from bookings where user_id = $1 and id = any($2)", r => r.GetInt64(0), ct, userId, bookingIds))[0];
        var now = time.GetUtcNow();
        var touched = remove
            ? await tx.QueryAsync("delete from booking_collections where user_id = $1 and collection_id = $2 and booking_id = any($3) returning booking_id", r => r.GetGuid(0), ct, userId, id, bookingIds)
            : await tx.QueryAsync("insert into booking_collections (user_id, collection_id, booking_id, added_at) select $1, $2, b.id, $4 from bookings b where b.user_id = $1 and b.id = any($3) on conflict do nothing returning booking_id", r => r.GetGuid(0), ct, userId, id, bookingIds, now);
        var changed = touched.Count;
        // a membership is the person's work on a booking, like a note: the booking says when it last changed. Only the bookings whose membership changed (ORDNEN-12)
        if (changed > 0) await tx.ExecAsync("update bookings set updated_at = $3 where user_id = $1 and id = any($2)", ct, userId, touched.ToArray(), now);
        return new BulkOutcome(changed, owned - changed, bookingIds.Length - owned);
    }

    /// <summary>The collections of one booking become exactly <paramref name="ids"/>. A collection that is not the person's is "not found".</summary>
    public static async Task<Result> SetForBookingAsync(SqlTx tx, TimeProvider time, Guid userId, Guid bookingId, Guid[] ids, CancellationToken ct)
    {
        try
        {
            await TakeLocksAsync(tx, userId, [bookingId], ct);
            if ((await tx.QueryAsync("select 1 from bookings where user_id = $1 and id = $2", r => r.GetInt32(0), ct, userId, bookingId)).Count == 0) return Error.NotFound();
            var now = time.GetUtcNow();
            var removed = await tx.ExecAsync("delete from booking_collections where user_id = $1 and booking_id = $2 and collection_id <> all($3)", ct, userId, bookingId, ids);
            var added = await tx.ExecAsync("insert into booking_collections (user_id, collection_id, booking_id, added_at) select $1, c, $2, $4 from unnest($3::uuid[]) c on conflict do nothing", ct, userId, bookingId, ids, now);
            // the same set is no change, so the booking is not touched (ORDNEN-12)
            if (removed + added > 0) await tx.ExecAsync("update bookings set updated_at = $3 where user_id = $1 and id = $2", ct, userId, bookingId, now);
            return Result.Success;
        }
        catch (PostgresException e) when (e.SqlState == PostgresErrorCodes.ForeignKeyViolation) { return Error.NotFound(); }
    }

    /// <summary>The lock of every account that holds one of the bookings, in the order of their ids (ids that are not the person's lock nothing).</summary>
    public static async Task TakeLocksAsync(SqlTx tx, Guid userId, Guid[] bookingIds, CancellationToken ct)
    {
        foreach (var account in await tx.QueryAsync("select distinct account_id from bookings where user_id = $1 and id = any($2) order by 1", r => r.GetGuid(0), ct, userId, bookingIds))
            await tx.ExecAsync(AccountLock.Sql, ct, account);
    }
}
