using Base.Core;
using Base.Data;
using Finance.Accounts;
using Finance.Bookings;
using Npgsql;

namespace Finance.Categories;

/// <summary>What setting a category did: whether a rule was learned from it and how many other bookings that rule changed.</summary>
public sealed record SetOutcome(bool Learned, long Changed);

/// <summary>What a bulk action did: rows it changed, rows it left as they were (already so, or nothing to do), ids that are not the person's (never named).</summary>
public sealed record BulkOutcome(int Changed, int Unchanged, int NotFound);

/// <summary>
/// A person's own act on the category of bookings (ARCHITECTURE 13.2, 13.5): setting one by hand, "Immer so zuordnen", confirming what the app guessed, ignoring.
/// This is the only way past the gate: the category becomes <c>manual</c>, which nothing automatic changes afterwards. Each statement names the owner (DATA-03)
/// and runs under the lock of the booking's account, like every writer of that account's bookings.
/// </summary>
public sealed class BookingCategories(NpgsqlDataSource db, Assigner assigner, RuleStore rules, TimeProvider time)
{
    public const int MaxBulk = 500;

    /// <summary>Sets the category of one booking as the person's (null: no category). With <paramref name="learn"/> it also teaches a rule and applies it to the bookings that are not protected.</summary>
    public async Task<Result<SetOutcome>> SetAsync(Guid userId, Guid bookingId, Guid? categoryId, bool learn, CancellationToken ct = default)
    {
        try { return await db.InTransactionAsync(async (conn, tx) => await SetInAsync(conn, tx, userId, bookingId, categoryId, learn, null, ct), ct); }
        catch (PostgresException e) when (e.SqlState == PostgresErrorCodes.ForeignKeyViolation) { return Error.NotFound(); }
    }

    /// <summary>
    /// The body of <see cref="SetAsync"/> inside the caller's transaction: a person who may categorise on a shared account calls it with the owner's id and without <paramref name="learn"/> (a learned rule
    /// is the owner's, ARCHITECTURE 17.2). <paramref name="expected"/> is the <c>updated_at</c> the person read; a booking changed meanwhile is <c>booking.changed</c>. <paramref name="activeOnly"/> (a person who is not the owner) refuses an archived category as "not found", like one that is not there. The caller turns a foreign key violation (a category that is not the owner's) into "not found".
    /// </summary>
    public async Task<Result<SetOutcome>> SetInAsync(Finance.Logic.IWriteDb db, Guid userId, Guid bookingId, Guid? categoryId, bool learn, DateTimeOffset? expected, CancellationToken ct, bool activeOnly = false, bool byGuest = false)
    {
        if (activeOnly && categoryId is { } picked && !await CategoryStore.AllActiveAsync(db, userId, [picked], ct)) return Error.NotFound();
        var found = await db.QueryAsync("select merchant_id, counterparty_norm, amount from bookings where user_id = $1 and id = $2",
            r => (Merchant: r.IsDBNull(0) ? (Guid?)null : r.GetGuid(0), Norm: r.GetString(1), Amount: r.GetDecimal(2)), ct, userId, bookingId);
        if (found.Count == 0) return Error.NotFound();
        var (merchant, norm, amount) = found[0];
        if (learn) await AccountLock.TakeAllAsync(db, userId, ct); else await AccountLock.TakeForBookingsAsync(db, userId, [bookingId], ct);
        var written = await db.ExecAsync("update bookings set category_id = $3, category_source = case when $3::uuid is null then null else 'manual' end, category_by_guest = case when $3::uuid is null then null else $6::boolean end, updated_at = $4 where user_id = $1 and id = $2 and ($5::timestamptz is null or updated_at = $5)",
            ct, userId, bookingId, categoryId, time.GetUtcNow(), expected, byGuest);
        if (written == 0) return BookingStore.Changed;
        await Finance.Sources.BookingOrigins.AddAsync(db, userId, [bookingId], Finance.Sources.OriginStamp.Manual, Finance.Sources.BookingOrigins.Edited, time.GetUtcNow(), ct, ["category"]);
        if (!learn || categoryId is not { } category || await rules.LearnAsync(db, userId, merchant, norm, amount, category, ct) is null) return new SetOutcome(false, 0);
        var context = await assigner.LoadAsync(db, userId, ct);
        var scope = merchant is { } m ? new AssignScope(MerchantId: m, Income: amount > 0) : new AssignScope(CounterpartyNorm: norm, Income: amount > 0);
        return new SetOutcome(true, (await assigner.ReassignAsync(db, userId, context, scope, false, 0, ct)).Changes);
    }

    /// <summary>The same on a connection and transaction a store opened itself.</summary>
    public Task<Result<SetOutcome>> SetInAsync(NpgsqlConnection conn, NpgsqlTransaction tx, Guid userId, Guid bookingId, Guid? categoryId, bool learn, DateTimeOffset? expected, CancellationToken ct, bool activeOnly = false) =>
        SetInAsync(new Finance.Logic.ConnDb(conn, tx), userId, bookingId, categoryId, learn, expected, ct, activeOnly);
}
