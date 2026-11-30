using Base.Core;
using Base.Data;
using Finance.Accounts;
using Finance.Bookings;
using Finance.Categories;
using Finance.Rates;
using Npgsql;

namespace Finance.Collections;

/// <summary>What a collection's bookings add up to in one currency: the outgoing and the incoming apart, each booking once.</summary>
public sealed record CollectionSum(string Currency, string Out, string In, long Bookings);

/// <summary>The same in the report currency (ARCHITECTURE 15.2): every booking converted at its own day's rate, the outgoing and the incoming apart; a booking without a rate is left out and named by the total.</summary>
public sealed record CollectionConverted(TotalDto Out, TotalDto In);

public sealed record CollectionRow(
    Guid Id, string Name, string Note, int? Color, string? Icon, DateOnly? StartsOn, DateOnly? EndsOn, string Status, long Bookings, long Pending, IReadOnlyList<CollectionSum> Sums, CollectionConverted? Converted = null);

public sealed record CollectionFields(string Name, string Note, int? Color, string? Icon, DateOnly? StartsOn, DateOnly? EndsOn, string Status);

/// <summary>
/// The collections of a person (ARCHITECTURE 13.2, FullWorth #218): "a trip", "a project", a second assignment beside the category. A booking may be in several, so
/// <b>sums are never added across collections</b>; membership is the booking's, not a line's, so a split booking counts with its whole amount in each; dates and
/// status are hints for the page, never a rule for what belongs. The sums read <c>counted_rows</c> (booked rows, never ignored, never a transfer) and leave out
/// pending rows, which are only counted. Every statement names the owner (DATA-03).
/// </summary>
public sealed class CollectionStore(NpgsqlDataSource db, RateStore rates, ReportCurrency report, TimeProvider time)
{
    public const int MaxMembers = 500, MaxCollections = 500;
    public static readonly string[] States = ["active", "completed", "archived"];

    private const string Rows =
        """
        select c.id, c.name, c.note, c.color, c.icon, c.starts_on, c.ends_on, c.status,
          (select count(*) from booking_collections m where m.user_id = c.user_id and m.collection_id = c.id),
          (select count(*) from booking_collections m join bookings b on b.user_id = m.user_id and b.id = m.booking_id where m.user_id = c.user_id and m.collection_id = c.id and b.status = 'pending')
        from collections c where c.user_id = $1
        """;

    private static CollectionRow Read(NpgsqlDataReader r, IReadOnlyList<CollectionSum> sums, CollectionConverted? converted) => new(r.GetGuid(0), r.GetString(1), r.GetString(2), r.IsDBNull(3) ? null : r.GetInt16(3), r.TextOrNull(4),
        r.IsDBNull(5) ? null : r.GetFieldValue<DateOnly>(5), r.IsDBNull(6) ? null : r.GetFieldValue<DateOnly>(6), r.GetString(7), r.GetInt64(8), r.GetInt64(9), sums, converted);

    /// <summary>All collections of the person, active first, newest first inside a state (a short list the page keeps whole, so it is not paged), each with its sums per currency.</summary>
    public async Task<List<CollectionRow>> ListAsync(Guid userId, CancellationToken ct = default)
    {
        var sums = await SumsAsync(userId, null, ct);
        var converted = await ConvertedAsync(userId, null, ct);
        return await db.QueryAsync(Rows + " order by case c.status when 'active' then 0 when 'completed' then 1 else 2 end, coalesce(c.starts_on, c.created_at::date) desc, c.id",
            r => Read(r, sums.GetValueOrDefault(r.GetGuid(0)) ?? [], converted.GetValueOrDefault(r.GetGuid(0))), ct, userId);
    }

    public async Task<bool> ExistsAsync(Guid userId, Guid id, CancellationToken ct = default) =>
        await db.ScalarAsync<bool>("select exists (select 1 from collections where user_id = $1 and id = $2)", ct, userId, id);

    public async Task<CollectionRow?> GetAsync(Guid userId, Guid id, CancellationToken ct = default)
    {
        var sums = await SumsAsync(userId, id, ct);
        var converted = await ConvertedAsync(userId, id, ct);
        return await db.FirstAsync(Rows + " and c.id = $2", r => Read(r, sums.GetValueOrDefault(id) ?? [], converted.GetValueOrDefault(id)), ct, userId, id);
    }

    private async Task<Dictionary<Guid, IReadOnlyList<CollectionSum>>> SumsAsync(Guid userId, Guid? only, CancellationToken ct)
    {
        var rows = await db.QueryAsync(
            """
            select collection_id, currency, sum(case when total < 0 then total else 0 end), sum(case when total > 0 then total else 0 end), count(*)
            from (select m.collection_id, cr.booking_id, cr.currency, sum(cr.amount) as total
                  from booking_collections m join counted_rows cr on cr.user_id = m.user_id and cr.booking_id = m.booking_id
                  where m.user_id = $1 and ($2::uuid is null or m.collection_id = $2) and cr.status = 'booked'
                  group by m.collection_id, cr.booking_id, cr.currency) per_booking
            group by collection_id, currency order by collection_id, currency
            """, r => (Collection: r.GetGuid(0), Sum: new CollectionSum(r.GetString(1), MoneyJson.Text(r.GetDecimal(2)), MoneyJson.Text(r.GetDecimal(3)), r.GetInt64(4))), ct, userId, only);
        return rows.GroupBy(r => r.Collection).ToDictionary(g => g.Key, g => (IReadOnlyList<CollectionSum>)[.. g.Select(r => r.Sum)]);
    }

    /// <summary>
    /// The outgoing and the incoming of each collection in the report currency, every booking converted at <b>its own day's</b> rate (a booking is one amount in one currency; a split booking counts whole,
    /// like the sums above). A booking of a currency with no rate that day is left out and the total says so: it is never counted 1:1 and never as 0.
    /// </summary>
    private async Task<Dictionary<Guid, CollectionConverted>> ConvertedAsync(Guid userId, Guid? only, CancellationToken ct)
    {
        var rows = await db.QueryAsync(
            """
            select m.collection_id, cr.day, cr.currency, sum(cr.amount)
            from booking_collections m join counted_rows cr on cr.user_id = m.user_id and cr.booking_id = m.booking_id
            where m.user_id = $1 and ($2::uuid is null or m.collection_id = $2) and cr.status = 'booked'
            group by m.collection_id, cr.booking_id, cr.day, cr.currency
            """, r => (Collection: r.GetGuid(0), Day: r.GetFieldValue<DateOnly>(1), Currency: r.GetString(2), Total: r.GetDecimal(3)), ct, userId, only);
        if (rows.Count == 0) return [];
        var currency = await report.ResolveAsync(userId, null, ct);
        var book = await rates.LoadAsync(rows.Select(r => r.Currency).Append(currency), rows.Min(r => r.Day), rows.Max(r => r.Day), ct);
        return rows.GroupBy(r => r.Collection).ToDictionary(g => g.Key, g =>
        {
            Sum outgoing = new(currency), incoming = new(currency);
            foreach (var row in g) (row.Total < 0 ? outgoing : incoming).Add(book.Convert(row.Total, row.Currency, currency, row.Day));
            return new CollectionConverted(TotalDto.From(outgoing.Total()), TotalDto.From(incoming.Total()));
        });
    }

    public async Task<Result<CollectionRow>> CreateAsync(Guid userId, CollectionFields f, CancellationToken ct = default)
    {
        var id = Ids.New();
        var now = time.GetUtcNow();
        // the person's lock: the cap is counted and the row written as one step
        var made = await db.InTransactionAsync<Result>(async (conn, tx) =>
        {
            await PersonLock.TakeAsync(conn, tx, userId, ct);
            if (Convert.ToInt64(await conn.Cmd(tx, "select count(*) from collections where user_id = $1", userId).ExecuteScalarAsync(ct)) >= MaxCollections)
                return Error.Conflict("collection.too_many", "There are too many collections.");
            return await conn.ExecAsync(tx,
                "insert into collections (id, user_id, name, name_norm, note, color, icon, starts_on, ends_on, status, created_at, updated_at) values ($1, $2, $3, $4, $5, $6, $7, $8, $9, $10, $11, $11) on conflict (user_id, name_norm) do nothing",
                ct, id, userId, f.Name, Counterparty.Normalise(f.Name), f.Note, (short?)f.Color, f.Icon, f.StartsOn, f.EndsOn, f.Status, now) == 0
                ? Error.Conflict("collection.exists", "There is a collection of this name already.") : Result.Success;
        }, ct);
        return made.Ok ? (await GetAsync(userId, id, ct))! : made.Error!;
    }

    public async Task<Result<CollectionRow>> UpdateAsync(Guid userId, Guid id, CollectionFields f, CancellationToken ct = default)
    {
        try
        {
            var changed = await db.ExecAsync(
                "update collections set name = $3, name_norm = $4, note = $5, color = $6, icon = $7, starts_on = $8, ends_on = $9, status = $10, updated_at = $11 where user_id = $1 and id = $2",
                ct, userId, id, f.Name, Counterparty.Normalise(f.Name), f.Note, (short?)f.Color, f.Icon, f.StartsOn, f.EndsOn, f.Status, time.GetUtcNow());
            return changed == 0 ? Error.NotFound() : (await GetAsync(userId, id, ct))!;
        }
        catch (PostgresException e) when (e.SqlState == PostgresErrorCodes.UniqueViolation) { return Error.Conflict("collection.exists", "There is a collection of this name already."); }
    }

    /// <summary>Deletes the collection and its memberships; the bookings stay. A collection that a budget's scope names is refused with <c>collection.in_use</c> (taking it out of the scope would widen the budget).</summary>
    public async Task<Result> DeleteAsync(Guid userId, Guid id, CancellationToken ct = default) =>
        await db.InTransactionAsync<Result>(async (conn, tx) =>
        {
            await using (var find = conn.Cmd(tx, "select 1 from collections where user_id = $1 and id = $2 for update", userId, id))
                if (await find.ExecuteScalarAsync(ct) is null) return Error.NotFound();
            var budgets = Convert.ToInt64(await conn.Cmd(tx, "select count(*) from budget_collections where user_id = $1 and collection_id = $2", userId, id).ExecuteScalarAsync(ct));
            if (budgets > 0) return new Error(ErrorKind.Conflict, "collection.in_use", "The collection is in the scope of a budget.", new Dictionary<string, string> { ["budgets"] = budgets.ToString() });
            await conn.ExecAsync(tx, "delete from collections where user_id = $1 and id = $2", ct, userId, id);
            await conn.ExecAsync(tx, "insert into app_audit (id, user_id, at, action, subject, detail) values ($1, $2, $3, 'collection.deleted', $4, '{}'::jsonb)", ct, Ids.New(), userId, time.GetUtcNow(), id);
            return Result.Success;
        }, ct);

    /// <summary>Adds bookings to the collection (those that are not the person's are counted, never named) or takes them out.</summary>
    public async Task<Result<BulkOutcome>> ChangeMembersAsync(Guid userId, Guid id, Guid[] bookingIds, bool remove, CancellationToken ct = default) =>
        await db.InTransactionAsync<Result<BulkOutcome>>(async (conn, tx) =>
        {
            // the updated_at below is a write to bookings: the lock of every account they are on, in the order of their ids (ARCHITECTURE 3.1)
            await AccountLock.TakeForBookingsAsync(conn, tx, userId, bookingIds, ct);
            await using (var find = conn.Cmd(tx, "select 1 from collections where user_id = $1 and id = $2", userId, id))
                if (await find.ExecuteScalarAsync(ct) is null) return Error.NotFound();
            var owned = Convert.ToInt32(await conn.Cmd(tx, "select count(*) from bookings where user_id = $1 and id = any($2)", userId, bookingIds).ExecuteScalarAsync(ct));
            var changed = remove
                ? await conn.ExecAsync(tx, "delete from booking_collections where user_id = $1 and collection_id = $2 and booking_id = any($3)", ct, userId, id, bookingIds)
                : await conn.ExecAsync(tx, "insert into booking_collections (user_id, collection_id, booking_id, added_at) select $1, $2, b.id, $4 from bookings b where b.user_id = $1 and b.id = any($3) on conflict do nothing", ct, userId, id, bookingIds, time.GetUtcNow());
            // a membership is the person's work on a booking, like a note: the booking says when it last changed
            if (changed > 0) await conn.ExecAsync(tx, "update bookings set updated_at = $3 where user_id = $1 and id = any($2)", ct, userId, bookingIds, time.GetUtcNow());
            return new BulkOutcome(changed, owned - changed, bookingIds.Length - owned);
        }, ct);

    /// <summary>The collections of one booking become exactly <paramref name="ids"/>. A collection that is not the person's is "not found".</summary>
    public async Task<Result> SetForBookingAsync(Guid userId, Guid bookingId, Guid[] ids, CancellationToken ct = default)
    {
        try
        {
            return await db.InTransactionAsync<Result>(async (conn, tx) =>
            {
                await AccountLock.TakeForBookingsAsync(conn, tx, userId, [bookingId], ct);
                await using (var find = conn.Cmd(tx, "select 1 from bookings where user_id = $1 and id = $2", userId, bookingId))
                    if (await find.ExecuteScalarAsync(ct) is null) return Error.NotFound();
                await conn.ExecAsync(tx, "delete from booking_collections where user_id = $1 and booking_id = $2 and collection_id <> all($3)", ct, userId, bookingId, ids);
                await conn.ExecAsync(tx, "insert into booking_collections (user_id, collection_id, booking_id, added_at) select $1, c, $2, $4 from unnest($3::uuid[]) c on conflict do nothing", ct, userId, bookingId, ids, time.GetUtcNow());
                await conn.ExecAsync(tx, "update bookings set updated_at = $3 where user_id = $1 and id = $2", ct, userId, bookingId, time.GetUtcNow());
                return Result.Success;
            }, ct);
        }
        catch (PostgresException e) when (e.SqlState == PostgresErrorCodes.ForeignKeyViolation) { return Error.NotFound(); }
    }
}
