using Base.Core;
using Base.Data;
using Finance.Accounts;
using Finance.Audit;
using Npgsql;

namespace Finance.Categories;

/// <summary>A category as the page keeps it: the whole tree is one small list. <see cref="Color"/> and <see cref="Icon"/> are the category's own (null: the parent's).</summary>
public sealed record Category(Guid Id, string Key, Guid? ParentId, string Name, int? Color, string? Icon, int Sort, bool IsDefault, DateTimeOffset? ArchivedAt, long Bookings, long Rules);

/// <summary>What the person sets on a category.</summary>
public sealed record CategoryFields(string Name, Guid? ParentId, int? Color, string? Icon);

/// <summary>
/// The categories of a person (ARCHITECTURE 13.2): seeded once per person, then theirs. The key is the identity; a person renames, recolours and moves
/// freely, and a booking keeps its category whatever happens to the name. Every statement names the owner (DATA-03).
/// </summary>
public sealed class CategoryStore(NpgsqlDataSource db, AppAuditStore audit, TimeProvider time)
{
    public const int MaxDepth = 4, MaxCategories = 1000;

    /// <summary>The columns that point at a category, which <see cref="MergeAsync"/> moves; a test asks the database and fails when another one exists.</summary>
    public static readonly string[] MovedColumns = ["booking_lines.category_id", "bookings.category_id", "budget_categories.category_id", "categories.parent_id", "category_rules.category_id", "contracts.category_id", "tax_mappings.category_id"];

    /// <summary>
    /// Makes the person's default set, once: the marker goes in first (<c>on conflict do nothing</c>) and only the caller whose marker it was inserts the
    /// categories, in the person's language (the base's setting, else German). A default the person deletes never comes back, and a key added to the set
    /// in a later version is not added to anyone's tree. Runs inside whatever transaction the caller has.
    /// </summary>
    public async Task EnsureSeededAsync(NpgsqlConnection conn, NpgsqlTransaction? tx, Guid userId, CancellationToken ct)
    {
        await using var language = conn.Cmd(tx, "select value #>> '{}' from user_settings where user_id = $1 and key = 'lang'", userId);
        var de = !string.Equals(await language.ExecuteScalarAsync(ct) as string, "en", StringComparison.Ordinal);
        var now = time.GetUtcNow();
        if (await conn.ExecAsync(tx, "insert into category_seeds (user_id, seeded_at, language) values ($1, $2, $3) on conflict (user_id) do nothing", ct, userId, now, de ? "de" : "en") == 0) return;
        var ids = CategoryDefaults.All.ToDictionary(e => e.Key, _ => Ids.New());
        await conn.ExecAsync(tx,
            """
            insert into categories (id, user_id, key, parent_id, name, color, icon, sort, is_default, created_at, updated_at)
            select t.id, $1, t.key, t.parent_id, t.name, t.color, t.icon, t.sort, true, $2, $2
            from unnest($3::uuid[], $4::text[], $5::uuid[], $6::text[], $7::smallint[], $8::text[], $9::int[]) as t(id, key, parent_id, name, color, icon, sort)
            """, ct, userId, now, CategoryDefaults.All.Select(e => ids[e.Key]).ToArray(), CategoryDefaults.All.Select(e => e.Key).ToArray(),
            CategoryDefaults.All.Select(e => e.ParentKey is null ? (Guid?)null : ids[e.ParentKey]).ToArray(), CategoryDefaults.All.Select(e => de ? e.De : e.En).ToArray(),
            CategoryDefaults.All.Select(e => (short?)e.Color).ToArray(), CategoryDefaults.All.Select(e => e.Icon).ToArray(), CategoryDefaults.All.Select(e => e.Sort).ToArray());
    }

    private async Task SeedAsync(Guid userId, CancellationToken ct) => await db.InTransactionAsync((conn, tx) => EnsureSeededAsync(conn, tx, userId, ct), ct);

    private const string Counts =
        """
        select c.id, c.key, c.parent_id, c.name, c.color, c.icon, c.sort, c.is_default, c.archived_at,
          (select count(*) from bookings b where b.user_id = c.user_id and b.category_id = c.id)
            + (select count(*) from booking_lines l where l.user_id = c.user_id and l.category_id = c.id),
          (select count(*) from category_rules r where r.user_id = c.user_id and r.category_id = c.id)
        from categories c where c.user_id = $1
        """;

    private static Category Read(NpgsqlDataReader r) => new(r.GetGuid(0), r.GetString(1), r.IsDBNull(2) ? null : r.GetGuid(2), r.GetString(3), r.IsDBNull(4) ? null : r.GetInt16(4),
        r.TextOrNull(5), r.GetInt32(6), r.GetBoolean(7), r.IsDBNull(8) ? null : r.Time(8), r.GetInt64(9), r.GetInt64(10));

    /// <summary>The whole tree with the number of bookings and rules of each (the list is short and the page keeps it, so it is not paged). Seeds on the first read.</summary>
    public async Task<List<Category>> ListAsync(Guid userId, CancellationToken ct = default)
    {
        await SeedAsync(userId, ct);
        return await db.QueryAsync(Counts + " order by c.sort, c.name, c.id", Read, ct, userId);
    }

    /// <summary>The ids of the category tree <c>savings</c> (by key) and everything below it, without the counts and without seeding: what a sum needs to leave the set-aside rows out. A person whose categories are not seeded has none, and no booking of theirs has a category.</summary>
    public Task<List<Guid>> SavingsIdsAsync(Guid userId, CancellationToken ct = default) =>
        db.QueryAsync(
            """
            with recursive tree as (select id from categories where user_id = $1 and key = 'savings' union select c.id from categories c join tree t on c.parent_id = t.id where c.user_id = $1)
            select id from tree
            """, r => r.GetGuid(0), ct, userId);

    public async Task<Category?> FindAsync(Guid userId, Guid id, CancellationToken ct = default) =>
        await db.FirstAsync(Counts + " and c.id = $2", Read, ct, userId, id);

    /// <summary>How many of the ids are categories of the person.</summary>
    public async Task<long> CountOwnedAsync(Guid userId, Guid[] ids, CancellationToken ct = default) =>
        await db.ScalarAsync<long>("select count(*) from categories where user_id = $1 and id = any($2)", ct, userId, ids);

    /// <summary>The ids of a category and all of its descendants, for a filter "with subcategories".</summary>
    public static string WithChildren(string ids) =>
        $"""
         with recursive tree as (select id from categories where user_id = $1 and id = any({ids}) union select c.id from categories c join tree t on c.parent_id = t.id where c.user_id = $1)
         select id from tree
         """;

    /// <summary>A category of the person that is not archived, by key: the ones the catalogue and the writer resolve into.</summary>
    public static async Task<Dictionary<string, Guid>> ActiveByKeyAsync(NpgsqlConnection conn, NpgsqlTransaction? tx, Guid userId, CancellationToken ct)
    {
        var result = new Dictionary<string, Guid>(StringComparer.Ordinal);
        await using var cmd = conn.Cmd(tx, "select key, id from categories where user_id = $1 and archived_at is null", userId);
        await using var r = await cmd.ExecuteReaderAsync(ct);
        while (await r.ReadAsync(ct)) result[r.GetString(0)] = r.GetGuid(1);
        return result;
    }

    /// <summary>Whether every one of the ids is a category of the person that is not archived (a person who writes to the owner's data may pick only those).</summary>
    public static async Task<bool> AllActiveAsync(NpgsqlConnection conn, NpgsqlTransaction tx, Guid userId, Guid[] ids, CancellationToken ct)
    {
        var distinct = ids.Distinct().ToArray();
        if (distinct.Length == 0) return true;
        await using var cmd = conn.Cmd(tx, "select count(*) from categories where user_id = $1 and archived_at is null and id = any($2)", userId, distinct);
        return (long)(await cmd.ExecuteScalarAsync(ct))! == distinct.Length;
    }

    public async Task<Result<Category>> CreateAsync(Guid userId, CategoryFields f, CancellationToken ct = default)
    {
        await SeedAsync(userId, ct);
        var id = Ids.New();
        var now = time.GetUtcNow();
        try
        {
            return await db.InTransactionAsync<Result<Category>>(async (conn, tx) =>
            {
                // the person's lock: the cap and the depth are checked and written as one step, and so are the moves of the tree
                await PersonLock.TakeAsync(conn, tx, userId, ct);
                if (await CountAsync(conn, tx, userId, ct) >= MaxCategories) return Error.Conflict("category.too_many", "There are too many categories.");
                if (f.ParentId is { } parent)
                {
                    if (await DepthAsync(conn, tx, userId, parent, ct) is not { } depth) return Error.NotFound();
                    if (depth >= MaxDepth) return Error.Conflict("category.too_deep", "A category tree is at most four levels deep.");
                }
                var sort = await conn.Cmd(tx, "select coalesce(max(sort), 0) + 10 from categories where user_id = $1 and parent_id is not distinct from $2", userId, f.ParentId).ExecuteScalarAsync(ct);
                await conn.ExecAsync(tx,
                    "insert into categories (id, user_id, key, parent_id, name, color, icon, sort, is_default, created_at, updated_at) values ($1, $2, $3, $4, $5, $6, $7, $8, false, $9, $9)",
                    ct, id, userId, "custom." + id.ToString("N")[^12..], f.ParentId, f.Name, (short?)f.Color, f.Icon, sort, now);
                return (await FindInAsync(conn, tx, userId, id, ct))!;
            }, ct);
        }
        catch (PostgresException e) when (e.SqlState == PostgresErrorCodes.ForeignKeyViolation) { return Error.NotFound(); }
    }

    private static async Task<long> CountAsync(NpgsqlConnection conn, NpgsqlTransaction tx, Guid userId, CancellationToken ct) =>
        Convert.ToInt64(await conn.Cmd(tx, "select count(*) from categories where user_id = $1", userId).ExecuteScalarAsync(ct));

    /// <summary>The level of a category (a root is 1), or null when it is not the person's.</summary>
    private static async Task<int?> DepthAsync(NpgsqlConnection conn, NpgsqlTransaction tx, Guid userId, Guid id, CancellationToken ct)
    {
        var depth = 0;
        Guid? at = id;
        while (at is { } current)
        {
            if (++depth > MaxDepth + 1) return depth;
            await using var up = conn.Cmd(tx, "select parent_id from categories where user_id = $1 and id = $2", userId, current);
            await using var r = await up.ExecuteReaderAsync(ct);
            if (!await r.ReadAsync(ct)) return depth == 1 ? null : depth;
            at = r.IsDBNull(0) ? null : r.GetGuid(0);
        }
        return depth;
    }

    /// <summary>How many levels there are under a category, itself included.</summary>
    private static async Task<int> HeightAsync(NpgsqlConnection conn, NpgsqlTransaction tx, Guid userId, Guid id, CancellationToken ct) =>
        Convert.ToInt32(await conn.Cmd(tx,
            """
            with recursive sub as (select id, 1 as level from categories where user_id = $1 and id = $2
                                   union all select c.id, s.level + 1 from categories c join sub s on c.parent_id = s.id where c.user_id = $1)
            cycle id set looped using path
            select coalesce(max(level), 1) from sub where not looped
            """, userId, id).ExecuteScalarAsync(ct));

    private async Task<Category?> FindInAsync(NpgsqlConnection conn, NpgsqlTransaction tx, Guid userId, Guid id, CancellationToken ct)
    {
        await using var cmd = conn.Cmd(tx, Counts + " and c.id = $2", userId, id);
        await using var r = await cmd.ExecuteReaderAsync(ct);
        return await r.ReadAsync(ct) ? Read(r) : null;
    }

    /// <summary>Renames, recolours and moves; a move that would make a category its own ancestor, or make the tree deeper than four levels, is refused.</summary>
    public async Task<Result<Category>> UpdateAsync(Guid userId, Guid id, CategoryFields f, bool archived, CancellationToken ct = default)
    {
        try
        {
            return await db.InTransactionAsync<Result<Category>>(async (conn, tx) =>
            {
                await PersonLock.TakeAsync(conn, tx, userId, ct);
                if (await FindInAsync(conn, tx, userId, id, ct) is not { } current) return Error.NotFound();
                if (f.ParentId != current.ParentId && f.ParentId is { } parent)
                {
                    if (await DepthAsync(conn, tx, userId, parent, ct) is not { } depth) return Error.NotFound();
                    var below = Convert.ToInt64(await conn.Cmd(tx,
                        """
                        with recursive up as (select id, parent_id from categories where user_id = $1 and id = $3 union select c.id, c.parent_id from categories c join up u on c.id = u.parent_id where c.user_id = $1)
                        select count(*) from up where id = $2
                        """, userId, id, parent).ExecuteScalarAsync(ct));
                    if (below > 0) return Error.Conflict("category.cycle", "A category cannot be moved under itself.");
                    if (depth + await HeightAsync(conn, tx, userId, id, ct) > MaxDepth) return Error.Conflict("category.too_deep", "A category tree is at most four levels deep.");
                }
                var now = time.GetUtcNow();
                await conn.ExecAsync(tx,
                    """
                    update categories set name = $3, parent_id = $4, color = $5, icon = $6, updated_at = $7,
                      archived_at = case when $8 then coalesce(archived_at, $7) else null end
                    where user_id = $1 and id = $2
                    """, ct, userId, id, f.Name, f.ParentId, (short?)f.Color, f.Icon, now, archived);
                return (await FindInAsync(conn, tx, userId, id, ct))!;
            }, ct);
        }
        catch (PostgresException e) when (e.SqlState == PostgresErrorCodes.ForeignKeyViolation) { return Error.NotFound(); }
    }

    /// <summary>Moves a category one place up or down among its siblings (instead of dragging, which is poor on a phone).</summary>
    public Task<Result> MoveAsync(Guid userId, Guid id, bool up, CancellationToken ct = default) =>
        db.InTransactionAsync<Result>(async (conn, tx) =>
        {
            await using var find = conn.Cmd(tx, "select parent_id from categories where user_id = $1 and id = $2 for update", userId, id);
            await using var head = await find.ExecuteReaderAsync(ct);
            if (!await head.ReadAsync(ct)) return Error.NotFound();
            var parent = head.IsDBNull(0) ? (Guid?)null : head.GetGuid(0);
            await head.DisposeAsync();
            var siblings = await QueryAsync(conn, tx, "select id from categories where user_id = $1 and parent_id is not distinct from $2 order by sort, name, id", r => r.GetGuid(0), userId, parent);
            var at = siblings.IndexOf(id);
            var other = at + (up ? -1 : 1);
            if (other < 0 || other >= siblings.Count) return Result.Success;
            (siblings[at], siblings[other]) = (siblings[other], siblings[at]);
            // the places are renumbered, so equal sort values of seeded siblings cannot make a move do nothing
            await conn.ExecAsync(tx, "update categories c set sort = t.place * 10 from unnest($2::uuid[], $3::int[]) as t(id, place) where c.user_id = $1 and c.id = t.id", ct,
                userId, siblings.ToArray(), Enumerable.Range(1, siblings.Count).ToArray());
            return Result.Success;
        }, ct);

    /// <summary>Deletes a category nothing uses: no booking, split line, rule or child. Otherwise <c>category.in_use</c>, which says what uses it.</summary>
    public Task<Result> DeleteAsync(Guid userId, Guid id, CancellationToken ct = default) =>
        db.InTransactionAsync<Result>(async (conn, tx) =>
        {
            if (await FindInAsync(conn, tx, userId, id, ct) is not { } c) return Error.NotFound();
            var children = Convert.ToInt64(await conn.Cmd(tx, "select count(*) from categories where user_id = $1 and parent_id = $2", userId, id).ExecuteScalarAsync(ct));
            var budgets = Convert.ToInt64(await conn.Cmd(tx, "select count(*) from budget_categories where user_id = $1 and category_id = $2", userId, id).ExecuteScalarAsync(ct));
            if (c.Bookings + c.Rules + children + budgets > 0)
                return new Error(ErrorKind.Conflict, "category.in_use", "The category is in use.", new Dictionary<string, string>
                    { ["bookings"] = c.Bookings.ToString(), ["rules"] = c.Rules.ToString(), ["children"] = children.ToString(), ["budgets"] = budgets.ToString() });
            try { await conn.ExecAsync(tx, "delete from categories where user_id = $1 and id = $2", ct, userId, id); }
            catch (PostgresException e) when (e.SqlState == PostgresErrorCodes.ForeignKeyViolation) { return Error.Conflict("category.in_use", "The category is in use."); }
            await audit.AddAsync(conn, tx, userId, "category.deleted", id, new Dictionary<string, string> { ["key"] = c.Key }, ct);
            return Result.Success;
        }, ct);

    /// <summary>
    /// Everything of <paramref name="source"/> goes to <paramref name="target"/> in one transaction (bookings, split lines, rules, children), then the source
    /// is archived or deleted. Neither changes a booking's <c>category_source</c>. Budget scopes and contracts follow it; a test asks the database which
    /// columns point at <c>categories</c> and fails for one this does not move.
    /// </summary>
    public Task<Result> MergeAsync(Guid userId, Guid source, Guid target, bool archive, CancellationToken ct = default) =>
        db.InTransactionAsync<Result>(async (conn, tx) =>
        {
            if (source == target) return Error.Invalid("category.merge_self", "A category cannot be merged into itself.");
            // the person's lock for the tree, then every account's: the merge writes bookings of all of them (ARCHITECTURE 3.1)
            await PersonLock.TakeAsync(conn, tx, userId, ct);
            await AccountLock.TakeAllAsync(conn, tx, userId, ct);
            if (await FindInAsync(conn, tx, userId, source, ct) is not { } from || await FindInAsync(conn, tx, userId, target, ct) is null) return Error.NotFound();
            var inside = Convert.ToInt64(await conn.Cmd(tx,
                """
                with recursive up as (select id, parent_id from categories where user_id = $1 and id = $3 union select c.id, c.parent_id from categories c join up u on c.id = u.parent_id where c.user_id = $1)
                select count(*) from up where id = $2
                """, userId, source, target).ExecuteScalarAsync(ct));
            if (inside > 0) return Error.Conflict("category.cycle", "A category cannot be merged into one of its own subcategories.");
            // the source's children move under the target: the tree must stay within four levels
            var children = await QueryAsync(conn, tx, "select id from categories where user_id = $1 and parent_id = $2", r => r.GetGuid(0), userId, source);
            var depth = await DepthAsync(conn, tx, userId, target, ct) ?? 1;
            foreach (var child in children)
                if (depth + await HeightAsync(conn, tx, userId, child, ct) > MaxDepth) return Error.Conflict("category.too_deep", "A category tree is at most four levels deep.");
            var counts = new Dictionary<string, string>
            {
                ["bookings"] = (await conn.ExecAsync(tx, "update bookings set category_id = $3 where user_id = $1 and category_id = $2", ct, userId, source, target)).ToString(),
                ["lines"] = (await conn.ExecAsync(tx, "update booking_lines set category_id = $3 where user_id = $1 and category_id = $2", ct, userId, source, target)).ToString(),
                ["rules"] = (await conn.ExecAsync(tx, "update category_rules set category_id = $3 where user_id = $1 and category_id = $2", ct, userId, source, target)).ToString(),
                ["children"] = (await conn.ExecAsync(tx, "update categories set parent_id = $3 where user_id = $1 and parent_id = $2", ct, userId, source, target)).ToString(),
                ["budgets"] = (await conn.ExecAsync(tx, "insert into budget_categories (user_id, budget_id, category_id, include_children) select user_id, budget_id, $3, include_children from budget_categories where user_id = $1 and category_id = $2 on conflict (budget_id, category_id) do update set include_children = budget_categories.include_children or excluded.include_children", ct, userId, source, target)).ToString(),
                ["contracts"] = (await conn.ExecAsync(tx, "update contracts set category_id = $3 where user_id = $1 and category_id = $2", ct, userId, source, target)).ToString(),
            };
            // what an import run recorded as a booking's category before it enriched it follows, so a rollback puts back the category the person still has
            await conn.ExecAsync(tx,
                "update import_effects set before = jsonb_set(before, '{category_id}', to_jsonb($3::text)) where user_id = $1 and before ->> 'category_id' = $2::text", ct, userId, source, target);
            await conn.ExecAsync(tx, "delete from budget_categories where user_id = $1 and category_id = $2", ct, userId, source);
            // what the tax sorter learned about the source's category goes to the target; where the target has its own, that stays (ARCHITECTURE 20.2)
            await conn.ExecAsync(tx, "delete from tax_mappings where user_id = $1 and category_id = $2 and exists (select 1 from tax_mappings t where t.user_id = $1 and t.category_id = $3)", ct, userId, source, target);
            await conn.ExecAsync(tx, "update tax_mappings set category_id = $3 where user_id = $1 and category_id = $2", ct, userId, source, target);
            if (archive) await conn.ExecAsync(tx, "update categories set archived_at = $3, updated_at = $3 where user_id = $1 and id = $2", ct, userId, source, time.GetUtcNow());
            else await conn.ExecAsync(tx, "delete from categories where user_id = $1 and id = $2", ct, userId, source);
            counts["key"] = from.Key;
            await audit.AddAsync(conn, tx, userId, "category.merged", source, counts, ct);
            return Result.Success;
        }, ct);

    /// <summary>
    /// The categories a file names (a main and a sub category per row), as the person's own: matched by name, case-insensitively, the subcategory first and then the
    /// main one; a pair whose names none of the person's categories has makes one category of their own (no parent, named as in the file, the more specific name, once per
    /// text), so a first import also fills the tree they will work with.
    /// </summary>
    public async Task<Dictionary<(string? Main, string? Sub), Guid>> ResolveFileCategoriesAsync(NpgsqlConnection conn, NpgsqlTransaction tx, Guid userId, IReadOnlyCollection<(string? Main, string? Sub)> pairs, CancellationToken ct)
    {
        var result = new Dictionary<(string?, string?), Guid>();
        if (pairs.Count == 0) return result;
        var known = new Dictionary<string, Guid>(StringComparer.OrdinalIgnoreCase);
        foreach (var (name, id) in await QueryAsync(conn, tx, "select name, id from categories where user_id = $1 and archived_at is null order by is_default desc, sort, id", r => (r.GetString(0), r.GetGuid(1)), userId))
            known.TryAdd(name, id);
        var now = time.GetUtcNow();
        // a file may name any number of categories: past the cap the rest stay unassigned rather than fill the tree (the import itself is never refused for it)
        var room = MaxCategories - await CountAsync(conn, tx, userId, ct);
        foreach (var pair in pairs.Distinct())
        {
            var (main, sub) = pair;
            if (sub is not null && known.TryGetValue(sub, out var bySub)) { result[pair] = bySub; continue; }
            if (main is not null && known.TryGetValue(main, out var byMain)) { result[pair] = byMain; continue; }
            var name = sub ?? main;
            if (name is null || room <= 0) continue;
            room--;
            var id = Ids.New();
            await conn.ExecAsync(tx,
                "insert into categories (id, user_id, key, name, sort, is_default, created_at, updated_at) values ($1, $2, $3, $4, (select coalesce(max(sort), 0) + 10 from categories where user_id = $2 and parent_id is null), false, $5, $5)",
                ct, id, userId, "custom." + id.ToString("N")[^12..], name, now);
            known[name] = id;
            result[pair] = id;
        }
        return result;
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
