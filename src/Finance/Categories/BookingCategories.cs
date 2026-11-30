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
    public static readonly string[] BulkActions = ["category", "confirm_category", "ignore", "unignore", "collection_add", "collection_remove"];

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
    public async Task<Result<SetOutcome>> SetInAsync(NpgsqlConnection conn, NpgsqlTransaction tx, Guid userId, Guid bookingId, Guid? categoryId, bool learn, DateTimeOffset? expected, CancellationToken ct, bool activeOnly = false)
    {
        if (activeOnly && categoryId is { } picked && !await CategoryStore.AllActiveAsync(conn, tx, userId, [picked], ct)) return Error.NotFound();
        Guid? merchant;
        string norm;
        decimal amount;
        await using (var find = conn.Cmd(tx, "select merchant_id, counterparty_norm, amount from bookings where user_id = $1 and id = $2", userId, bookingId))
        await using (var r = await find.ExecuteReaderAsync(ct))
        {
            if (!await r.ReadAsync(ct)) return Error.NotFound();
            (merchant, norm, amount) = (r.IsDBNull(0) ? null : r.GetGuid(0), r.GetString(1), r.GetDecimal(2));
        }
        if (learn) await AccountLock.TakeAllAsync(conn, tx, userId, ct); else await LockAccountsAsync(conn, tx, userId, [bookingId], ct);
        var written = await conn.ExecAsync(tx, "update bookings set category_id = $3, category_source = case when $3::uuid is null then null else 'manual' end, updated_at = $4 where user_id = $1 and id = $2 and ($5::timestamptz is null or updated_at = $5)",
            ct, userId, bookingId, categoryId, time.GetUtcNow(), expected);
        if (written == 0) return BookingStore.Changed;
        if (!learn || categoryId is not { } category || await rules.LearnAsync(conn, tx, userId, merchant, norm, amount, category, ct) is null) return new SetOutcome(false, 0);
        var context = await assigner.LoadAsync(conn, tx, userId, ct);
        var scope = merchant is { } m ? new AssignScope(MerchantId: m, Income: amount > 0) : new AssignScope(CounterpartyNorm: norm, Income: amount > 0);
        return new SetOutcome(true, (await assigner.ReassignAsync(conn, tx, userId, context, scope, false, 0, ct)).Changes);
    }

    /// <summary>How many other bookings "Immer so zuordnen" would give this category: those that are not protected and have the same merchant (else counterparty) and direction.</summary>
    public async Task<long?> LearnPreviewAsync(Guid userId, Guid bookingId, Guid categoryId, CancellationToken ct = default)
    {
        var find = await db.QueryAsync("select merchant_id, counterparty_norm, amount from bookings where user_id = $1 and id = $2",
            r => (Merchant: r.IsDBNull(0) ? (Guid?)null : r.GetGuid(0), Norm: r.GetString(1), Amount: r.GetDecimal(2)), ct, userId, bookingId);
        if (find.Count == 0 || find[0].Amount == 0 || find[0].Merchant is null && find[0].Norm.Length == 0) return find.Count == 0 ? null : 0;
        var (merchant, norm, amount) = find[0];
        return await db.ScalarAsync<long>(
            """
            select count(*) from bookings where user_id = $1 and id <> $2 and coalesce(category_source, '') not in ('manual', 'import') and category_id is distinct from $3
              and (($4::uuid is not null and merchant_id = $4) or ($4::uuid is null and counterparty_norm = $5)) and (amount > 0) = $6
            """, ct, userId, bookingId, categoryId, merchant, norm, amount > 0);
    }

    /// <summary>
    /// A bulk action on at most <see cref="MaxBulk"/> bookings: <c>category</c> (the person's own, or none), <c>confirm_category</c> (what the app guessed becomes
    /// the person's, the category unchanged), <c>ignore</c>, <c>unignore</c>. An id that is not the person's is counted, never named.
    /// </summary>
    public Task<BulkOutcome> BulkAsync(Guid userId, Guid[] ids, string action, Guid? categoryId, CancellationToken ct = default) =>
        db.InTransactionAsync(async (conn, tx) =>
        {
            var owned = (await QueryAsync(conn, tx, "select id from bookings where user_id = $1 and id = any($2)", r => r.GetGuid(0), userId, ids)).ToArray();
            await LockAccountsAsync(conn, tx, userId, owned, ct);
            var now = time.GetUtcNow();
            var changed = action switch
            {
                "category" => await conn.ExecAsync(tx,
                    "update bookings set category_id = $3, category_source = case when $3::uuid is null then null else 'manual' end, updated_at = $4 where user_id = $1 and id = any($2) and (category_id is distinct from $3 or category_source is distinct from case when $3::uuid is null then null else 'manual' end)",
                    ct, userId, owned, categoryId, now),
                "confirm_category" => await conn.ExecAsync(tx, "update bookings set category_source = 'manual', updated_at = $3 where user_id = $1 and id = any($2) and category_source in ('rule', 'learned', 'catalog')", ct, userId, owned, now),
                "ignore" => await conn.ExecAsync(tx, "update bookings set is_ignored = true, updated_at = $3 where user_id = $1 and id = any($2) and not is_ignored", ct, userId, owned, now),
                _ => await conn.ExecAsync(tx, "update bookings set is_ignored = false, updated_at = $3 where user_id = $1 and id = any($2) and is_ignored", ct, userId, owned, now),
            };
            return new BulkOutcome(changed, owned.Length - changed, ids.Length - owned.Length);
        }, ct);

    /// <summary>Takes the locks of the accounts the bookings are on, in the order of their ids (two writers that take several can then never wait for each other).</summary>
    private static async Task LockAccountsAsync(NpgsqlConnection conn, NpgsqlTransaction tx, Guid userId, Guid[] bookings, CancellationToken ct)
    {
        foreach (var account in await QueryAsync(conn, tx, "select distinct account_id from bookings where user_id = $1 and id = any($2) order by 1", r => r.GetGuid(0), userId, bookings))
            await conn.ExecAsync(tx, AccountLock.Sql, ct, account);
    }

    private static async Task<List<T>> QueryAsync<T>(NpgsqlConnection conn, NpgsqlTransaction tx, string sql, Func<NpgsqlDataReader, T> map, params object?[] args)
    {
        await using var cmd = conn.Cmd(tx, sql, args);
        await using var r = await cmd.ExecuteReaderAsync();
        var list = new List<T>();
        while (await r.ReadAsync()) list.Add(map(r));
        return list;
    }
}
