using Base.Core;
using Base.Data;
using Finance.Accounts;
using Finance.Audit;
using Npgsql;

namespace Finance.Categories;

/// <summary>The tree of the person, with the number of bookings and rules of each, and whether the default set was made for them yet (it is made once, by <see cref="CategoriesLogic.SeedAsync"/>).</summary>
public sealed record CategoriesRead(IReadOnlyList<Category> Items, bool Seeded);

/// <summary>
/// The categories of a person (ARCHITECTURE 13.2): seeded once, then theirs. The key is the identity; a person renames, recolours and moves freely, and a booking keeps its category whatever happens to the name. Every statement
/// names the owner (DATA-03). A read takes the request's connection (one trip), a write the call's transaction under the person's lock (the cap and the depth are checked and written as one step).
/// </summary>
public static class CategoriesLogic
{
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

    /// <summary>The whole tree (a short list the page keeps whole, so it is not paged, bounded by the cap), and whether it was seeded. One trip.</summary>
    public static async Task<CategoriesRead> ReadAsync(SqlScope sql, Guid userId, CancellationToken ct)
    {
        var batch = sql.Batch();
        var items = batch.Add(Counts + $" order by c.sort, c.name, c.id limit {CategoryStore.MaxCategories}", Read, userId);
        var seeded = batch.Add("select exists (select 1 from category_seeds where user_id = $1)", r => r.GetBoolean(0), userId);
        await batch.RunAsync(ct);
        return new(items.Items, seeded.Items[0]);
    }

    /// <summary>Makes the person's default set, once: the marker goes in first (<c>on conflict do nothing</c>) and only the caller whose marker it was inserts the categories, in the person's language (the base's setting, else German). A default the person deletes never comes back.</summary>
    public static async Task SeedAsync(SqlTx tx, TimeProvider time, Guid userId, CancellationToken ct)
    {
        var de = !string.Equals((await tx.QueryAsync("select value #>> '{}' from person_settings where user_id = $1 and key = 'lang'", r => r.TextOrNull(0), ct, userId)).FirstOrDefault(), "en", StringComparison.Ordinal);
        var now = time.GetUtcNow();
        if (await tx.ExecAsync("insert into category_seeds (user_id, seeded_at, language) values ($1, $2, $3) on conflict (user_id) do nothing", ct, userId, now, de ? "de" : "en") == 0) return;
        var all = CategoryDefaults.All;
        var ids = all.ToDictionary(e => e.Key, _ => Ids.New());
        // a key the person has already (rows that came before the first read) stays theirs, and the ones under it hang below it
        foreach (var (key, id) in await tx.QueryAsync("select key, id from categories where user_id = $1", r => (r.GetString(0), r.GetGuid(1)), ct, userId)) ids[key] = id;
        await tx.ExecAsync(
            """
            insert into categories (id, user_id, key, parent_id, name, color, icon, sort, is_default, created_at, updated_at)
            select t.id, $1, t.key, t.parent_id, t.name, t.color, t.icon, t.sort, true, $2, $2
            from unnest($3::uuid[], $4::text[], $5::uuid[], $6::text[], $7::smallint[], $8::text[], $9::int[]) as t(id, key, parent_id, name, color, icon, sort)
            on conflict (user_id, key) do nothing
            """, ct, userId, now, all.Select(e => ids[e.Key]).ToArray(), all.Select(e => e.Key).ToArray(), all.Select(e => e.ParentKey is null ? (Guid?)null : ids[e.ParentKey]).ToArray(),
            all.Select(e => de ? e.De : e.En).ToArray(), all.Select(e => (short?)e.Color).ToArray(), all.Select(e => e.Icon).ToArray(), all.Select(e => e.Sort).ToArray());
    }

    private static async Task<Category?> FindAsync(SqlTx tx, Guid userId, Guid id, CancellationToken ct) =>
        (await tx.QueryAsync(Counts + " and c.id = $2", Read, ct, userId, id)).FirstOrDefault();

    /// <summary>The level of a category (a root is 1), or null when it is not the person's.</summary>
    private static async Task<int?> DepthAsync(SqlTx tx, Guid userId, Guid id, CancellationToken ct)
    {
        var depth = 0;
        Guid? at = id;
        while (at is { } current)
        {
            if (++depth > CategoryStore.MaxDepth + 1) return depth;
            var up = await tx.QueryAsync("select parent_id from categories where user_id = $1 and id = $2", r => r.IsDBNull(0) ? (Guid?)null : r.GetGuid(0), ct, userId, current);
            if (up.Count == 0) return depth == 1 ? null : depth;
            at = up[0];
        }
        return depth;
    }

    /// <summary>How many levels there are under a category, itself included.</summary>
    private static async Task<int> HeightAsync(SqlTx tx, Guid userId, Guid id, CancellationToken ct) =>
        (await tx.QueryAsync(
            """
            with recursive sub as (select id, 1 as level from categories where user_id = $1 and id = $2
                                   union all select c.id, s.level + 1 from categories c join sub s on c.parent_id = s.id where c.user_id = $1)
            cycle id set looped using path
            select coalesce(max(level), 1) from sub where not looped
            """, r => r.GetInt32(0), ct, userId, id))[0];

    /// <summary>Whether <paramref name="descendant"/> is <paramref name="ancestor"/> or lies below it.</summary>
    private static async Task<bool> LiesBelowAsync(SqlTx tx, Guid userId, Guid ancestor, Guid descendant, CancellationToken ct) =>
        (await tx.QueryAsync(
            """
            with recursive up as (select id, parent_id from categories where user_id = $1 and id = $3 union select c.id, c.parent_id from categories c join up u on c.id = u.parent_id where c.user_id = $1)
            select count(*) from up where id = $2
            """, r => r.GetInt64(0), ct, userId, ancestor, descendant))[0] > 0;

    public static async Task<Result<Category>> CreateAsync(SqlTx tx, TimeProvider time, Guid userId, CategoryFields f, CancellationToken ct)
    {
        var id = Ids.New();
        try
        {
            // the person's lock: the cap and the depth are checked and written as one step, and so are the moves of the tree
            await tx.ExecAsync(PersonLock.Sql, ct, userId);
            if ((await tx.QueryAsync("select count(*) from categories where user_id = $1", r => r.GetInt64(0), ct, userId))[0] >= CategoryStore.MaxCategories) return Error.Conflict("category.too_many", "There are too many categories.");
            if (f.ParentId is { } parent)
            {
                if (await DepthAsync(tx, userId, parent, ct) is not { } depth) return Error.NotFound();
                if (depth >= CategoryStore.MaxDepth) return Error.Conflict("category.too_deep", "A category tree is at most four levels deep.");
            }
            var sort = (await tx.QueryAsync("select coalesce(max(sort), 0) + 10 from categories where user_id = $1 and parent_id is not distinct from $2", r => r.GetInt32(0), ct, userId, f.ParentId))[0];
            var now = time.GetUtcNow();
            await tx.ExecAsync(
                "insert into categories (id, user_id, key, parent_id, name, color, icon, sort, is_default, created_at, updated_at) values ($1, $2, $3, $4, $5, $6, $7, $8, false, $9, $9)",
                ct, id, userId, "custom." + id.ToString("N")[^12..], f.ParentId, f.Name, (short?)f.Color, f.Icon, sort, now);
            return (await FindAsync(tx, userId, id, ct))!;
        }
        catch (PostgresException e) when (e.SqlState == PostgresErrorCodes.ForeignKeyViolation) { return Error.NotFound(); }
    }

    /// <summary>Renames, recolours and moves (an <paramref name="archived"/> of null keeps the archived state: an edit form does not un-archive); a move that would make a category its own ancestor, or make the tree deeper than four levels, is refused.</summary>
    public static async Task<Result<Category>> UpdateAsync(SqlTx tx, TimeProvider time, Guid userId, Guid id, CategoryFields f, bool? archived, CancellationToken ct)
    {
        try
        {
            await tx.ExecAsync(PersonLock.Sql, ct, userId);
            if (await FindAsync(tx, userId, id, ct) is not { } current) return Error.NotFound();
            if (f.ParentId != current.ParentId && f.ParentId is { } parent)
            {
                if (await DepthAsync(tx, userId, parent, ct) is not { } depth) return Error.NotFound();
                if (await LiesBelowAsync(tx, userId, id, parent, ct)) return Error.Conflict("category.cycle", "A category cannot be moved under itself.");
                if (depth + await HeightAsync(tx, userId, id, ct) > CategoryStore.MaxDepth) return Error.Conflict("category.too_deep", "A category tree is at most four levels deep.");
            }
            await tx.ExecAsync(
                """
                update categories set name = $3, parent_id = $4, color = $5, icon = $6, updated_at = $7,
                  archived_at = case when $8::bool is null then archived_at when $8 then coalesce(archived_at, $7) else null end
                where user_id = $1 and id = $2
                """, ct, userId, id, f.Name, f.ParentId, (short?)f.Color, f.Icon, time.GetUtcNow(), archived);
            return (await FindAsync(tx, userId, id, ct))!;
        }
        catch (PostgresException e) when (e.SqlState == PostgresErrorCodes.ForeignKeyViolation) { return Error.NotFound(); }
    }

    /// <summary>Moves a category one place up or down among its siblings (instead of dragging, which is poor on a phone).</summary>
    public static async Task<Result> MoveAsync(SqlTx tx, Guid userId, Guid id, bool up, CancellationToken ct)
    {
        var head = await tx.QueryAsync("select parent_id from categories where user_id = $1 and id = $2 for update", r => r.IsDBNull(0) ? (Guid?)null : r.GetGuid(0), ct, userId, id);
        if (head.Count == 0) return Error.NotFound();
        var siblings = await tx.QueryAsync("select id from categories where user_id = $1 and parent_id is not distinct from $2 order by sort, name, id", r => r.GetGuid(0), ct, userId, head[0]);
        var at = siblings.IndexOf(id);
        var other = at + (up ? -1 : 1);
        if (other < 0 || other >= siblings.Count) return Result.Success;
        (siblings[at], siblings[other]) = (siblings[other], siblings[at]);
        // the places are renumbered, so equal sort values of seeded siblings cannot make a move do nothing
        await tx.ExecAsync("update categories c set sort = t.place * 10 from unnest($2::uuid[], $3::int[]) as t(id, place) where c.user_id = $1 and c.id = t.id", ct, userId, siblings.ToArray(), Enumerable.Range(1, siblings.Count).ToArray());
        return Result.Success;
    }

    /// <summary>Deletes a category nothing uses: no booking, split line, rule or child. Otherwise <c>category.in_use</c>, which says what uses it.</summary>
    public static async Task<Result> DeleteAsync(SqlTx tx, TimeProvider time, Guid userId, Guid id, CancellationToken ct)
    {
        if (await FindAsync(tx, userId, id, ct) is not { } c) return Error.NotFound();
        var children = (await tx.QueryAsync("select count(*) from categories where user_id = $1 and parent_id = $2", r => r.GetInt64(0), ct, userId, id))[0];
        var budgets = (await tx.QueryAsync("select count(*) from budget_categories where user_id = $1 and category_id = $2", r => r.GetInt64(0), ct, userId, id))[0];
        if (c.Bookings + c.Rules + children + budgets > 0)
            return new Error(ErrorKind.Conflict, "category.in_use", "The category is in use.", new Dictionary<string, string>
                { ["bookings"] = c.Bookings.ToString(), ["rules"] = c.Rules.ToString(), ["children"] = children.ToString(), ["budgets"] = budgets.ToString() });
        try { await tx.ExecAsync("delete from categories where user_id = $1 and id = $2", ct, userId, id); }
        catch (PostgresException e) when (e.SqlState == PostgresErrorCodes.ForeignKeyViolation) { return Error.Conflict("category.in_use", "The category is in use."); }
        await AuditLog.AddAsync(tx, time, userId, "category.deleted", id, new Dictionary<string, string> { ["key"] = c.Key }, ct);
        return Result.Success;
    }

    /// <summary>
    /// Everything of <paramref name="source"/> goes to <paramref name="target"/> in one transaction (bookings, split lines, rules, children), then the source is archived or deleted. Neither changes a booking's <c>category_source</c>.
    /// Budget scopes and contracts follow it; a test asks the database which columns point at <c>categories</c> and fails for one this does not move.
    /// </summary>
    public static async Task<Result> MergeAsync(SqlTx tx, TimeProvider time, Guid userId, Guid source, Guid target, bool archive, CancellationToken ct)
    {
        if (source == target) return Error.Invalid("category.merge_self", "A category cannot be merged into itself.");
        // the person's lock for the tree, then every account's: the merge writes bookings of all of them (ARCHITECTURE 3.1)
        await tx.ExecAsync(PersonLock.Sql, ct, userId);
        foreach (var account in await tx.QueryAsync("select id from accounts where user_id = $1 order by id", r => r.GetGuid(0), ct, userId)) await tx.ExecAsync(AccountLock.Sql, ct, account);
        if (await FindAsync(tx, userId, source, ct) is not { } from || await FindAsync(tx, userId, target, ct) is null) return Error.NotFound();
        if (await LiesBelowAsync(tx, userId, source, target, ct)) return Error.Conflict("category.cycle", "A category cannot be merged into one of its own subcategories.");
        // the source's children move under the target: the tree must stay within four levels
        var children = await tx.QueryAsync("select id from categories where user_id = $1 and parent_id = $2", r => r.GetGuid(0), ct, userId, source);
        var depth = await DepthAsync(tx, userId, target, ct) ?? 1;
        foreach (var child in children)
            if (depth + await HeightAsync(tx, userId, child, ct) > CategoryStore.MaxDepth) return Error.Conflict("category.too_deep", "A category tree is at most four levels deep.");
        var counts = new Dictionary<string, string>
        {
            ["bookings"] = (await tx.ExecAsync("update bookings set category_id = $3 where user_id = $1 and category_id = $2", ct, userId, source, target)).ToString(),
            ["lines"] = (await tx.ExecAsync("update booking_lines set category_id = $3 where user_id = $1 and category_id = $2", ct, userId, source, target)).ToString(),
            ["rules"] = (await tx.ExecAsync("update category_rules set category_id = $3 where user_id = $1 and category_id = $2", ct, userId, source, target)).ToString(),
            ["children"] = (await tx.ExecAsync("update categories set parent_id = $3 where user_id = $1 and parent_id = $2", ct, userId, source, target)).ToString(),
            ["budgets"] = (await tx.ExecAsync("insert into budget_categories (user_id, budget_id, category_id, include_children) select user_id, budget_id, $3, include_children from budget_categories where user_id = $1 and category_id = $2 on conflict (budget_id, category_id) do update set include_children = budget_categories.include_children or excluded.include_children", ct, userId, source, target)).ToString(),
            ["contracts"] = (await tx.ExecAsync("update contracts set category_id = $3 where user_id = $1 and category_id = $2", ct, userId, source, target)).ToString(),
            ["planned"] = (await tx.ExecAsync("update planned_payments set category_id = $3 where user_id = $1 and category_id = $2", ct, userId, source, target)).ToString(),
        };
        // what an import run recorded as a booking's category before it enriched it follows, so a rollback puts back the category the person still has
        await tx.ExecAsync("update import_effects set before = jsonb_set(before, '{category_id}', to_jsonb($3::text)) where user_id = $1 and before ->> 'category_id' = $2::text", ct, userId, source, target);
        await tx.ExecAsync("delete from budget_categories where user_id = $1 and category_id = $2", ct, userId, source);
        // a "Nein" to a budget proposal goes with the category: the merged one stays dismissed when either was
        await tx.ExecAsync("insert into budget_proposal_dismissals (user_id, category_id, dismissed_at) select user_id, $3, dismissed_at from budget_proposal_dismissals where user_id = $1 and category_id = $2 on conflict do nothing", ct, userId, source, target);
        await tx.ExecAsync("delete from budget_proposal_dismissals where user_id = $1 and category_id = $2", ct, userId, source);
        // what the tax sorter learned about the source's category goes to the target; where the target has its own, that stays (ARCHITECTURE 20.2)
        await tx.ExecAsync("delete from tax_mappings where user_id = $1 and category_id = $2 and exists (select 1 from tax_mappings t where t.user_id = $1 and t.category_id = $3)", ct, userId, source, target);
        await tx.ExecAsync("update tax_mappings set category_id = $3 where user_id = $1 and category_id = $2", ct, userId, source, target);
        // what the AI proposed and nobody took yet follows too
        await tx.ExecAsync("update tidy_offers set category_id = $3 where user_id = $1 and category_id = $2", ct, userId, source, target);
        if (archive) await tx.ExecAsync("update categories set archived_at = $3, updated_at = $3 where user_id = $1 and id = $2", ct, userId, source, time.GetUtcNow());
        else await tx.ExecAsync("delete from categories where user_id = $1 and id = $2", ct, userId, source);
        counts["key"] = from.Key;
        await AuditLog.AddAsync(tx, time, userId, "category.merged", source, counts, ct);
        return Result.Success;
    }

    /// <summary>What the person's file imports left that the catalogue has already (<see cref="FileCategoryMap.Propose"/>). One trip.</summary>
    public static async Task<List<TidyProposal>> TidyAsync(ISqlRead sql, Guid userId, CancellationToken ct) =>
        FileCategoryMap.Propose(await sql.QueryAsync(CategoryStore.TidySql, CategoryStore.ReadTidy, ct, userId));

    /// <summary>
    /// Merges the proposals the person ticked, each into its catalogue category, the source deleted, in the call's one transaction: all or none. A source that is no proposal (any more) is left as it is; the answer is how many were merged.
    /// The target is always the one the server works out, never one the request names.
    /// </summary>
    public static async Task<Result<int>> MergeProposalsAsync(SqlTx tx, TimeProvider time, Guid userId, IReadOnlyCollection<Guid> sources, CancellationToken ct)
    {
        await tx.ExecAsync(PersonLock.Sql, ct, userId);
        var wanted = sources.ToHashSet();
        var merged = 0;
        foreach (var p in (await TidyAsync(tx, userId, ct)).Where(p => wanted.Contains(p.SourceId)))
        {
            var done = await MergeAsync(tx, time, userId, p.SourceId, p.TargetId, false, ct);
            if (!done.Ok) return done.Error!;
            merged++;
        }
        return merged;
    }
}
