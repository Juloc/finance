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
public sealed class CategoryStore(NpgsqlDataSource db, TimeProvider time)
{
    public const int MaxDepth = 4, MaxCategories = 1000;

    /// <summary>The columns that point at a category, which <see cref="MergeAsync"/> moves; a test asks the database and fails when another one exists.</summary>
    public static readonly string[] MovedColumns = ["booking_lines.category_id", "bookings.category_id", "budget_categories.category_id", "budget_proposal_dismissals.category_id", "categories.parent_id", "category_rules.category_id", "contracts.category_id", "planned_payments.category_id", "tax_mappings.category_id", "tidy_offers.category_id"];

    /// <summary>
    /// Makes the person's default set, once: the marker goes in first (<c>on conflict do nothing</c>) and only the caller whose marker it was inserts the
    /// categories, in the person's language (the base's setting, else German). A default the person deletes never comes back, and a key added to the set
    /// in a later version is not added to anyone's tree. Runs inside whatever transaction the caller has.
    /// </summary>
    public async Task EnsureSeededAsync(Finance.Logic.IWriteDb db, Guid userId, CancellationToken ct)
    {
        var language = (await db.QueryAsync("select value #>> '{}' from person_settings where user_id = $1 and key = 'lang'", r => r.IsDBNull(0) ? null : r.GetString(0), ct, userId)).FirstOrDefault();
        var de = !string.Equals(language, "en", StringComparison.Ordinal);
        var now = time.GetUtcNow();
        if (await db.ExecAsync("insert into category_seeds (user_id, seeded_at, language) values ($1, $2, $3) on conflict (user_id) do nothing", ct, userId, now, de ? "de" : "en") == 0) return;
        var ids = CategoryDefaults.All.ToDictionary(e => e.Key, _ => Ids.New());
        // a key the person has already (rows that came before the first read) stays theirs, and the ones under it hang below it
        foreach (var (key, id) in await db.QueryAsync("select key, id from categories where user_id = $1", r => (r.GetString(0), r.GetGuid(1)), ct, userId)) ids[key] = id;
        await db.ExecAsync(
            """
            insert into categories (id, user_id, key, parent_id, name, color, icon, sort, is_default, created_at, updated_at)
            select t.id, $1, t.key, t.parent_id, t.name, t.color, t.icon, t.sort, true, $2, $2
            from unnest($3::uuid[], $4::text[], $5::uuid[], $6::text[], $7::smallint[], $8::text[], $9::int[]) as t(id, key, parent_id, name, color, icon, sort)
            on conflict (user_id, key) do nothing
            """, ct, userId, now, CategoryDefaults.All.Select(e => ids[e.Key]).ToArray(), CategoryDefaults.All.Select(e => e.Key).ToArray(),
            CategoryDefaults.All.Select(e => e.ParentKey is null ? (Guid?)null : ids[e.ParentKey]).ToArray(), CategoryDefaults.All.Select(e => de ? e.De : e.En).ToArray(),
            CategoryDefaults.All.Select(e => (short?)e.Color).ToArray(), CategoryDefaults.All.Select(e => e.Icon).ToArray(), CategoryDefaults.All.Select(e => e.Sort).ToArray());
    }

    /// <summary>The same on a connection and transaction a store opened itself.</summary>
    public Task EnsureSeededAsync(NpgsqlConnection conn, NpgsqlTransaction? tx, Guid userId, CancellationToken ct) => EnsureSeededAsync(new Finance.Logic.ConnDb(conn, tx), userId, ct);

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

    /// <summary>How many of the ids are categories of the person.</summary>
    public async Task<long> CountOwnedAsync(Guid userId, Guid[] ids, CancellationToken ct = default) =>
        await db.ScalarAsync<long>("select count(*) from categories where user_id = $1 and id = any($2)", ct, userId, ids);

    /// <summary>A category of the person that is not archived, by key: the ones the catalogue and the writer resolve into.</summary>
    public static async Task<Dictionary<string, Guid>> ActiveByKeyAsync(Finance.Logic.IWriteDb db, Guid userId, CancellationToken ct)
    {
        var result = new Dictionary<string, Guid>(StringComparer.Ordinal);
        foreach (var (key, id) in await db.QueryAsync("select key, id from categories where user_id = $1 and archived_at is null", r => (r.GetString(0), r.GetGuid(1)), ct, userId)) result[key] = id;
        return result;
    }

    public static Task<Dictionary<string, Guid>> ActiveByKeyAsync(NpgsqlConnection conn, NpgsqlTransaction? tx, Guid userId, CancellationToken ct) => ActiveByKeyAsync(new Finance.Logic.ConnDb(conn, tx), userId, ct);

    /// <summary>Whether every one of the ids is a category of the person that is not archived (a person who writes to the owner's data may pick only those).</summary>
    public static async Task<bool> AllActiveAsync(Finance.Logic.IWriteDb db, Guid userId, Guid[] ids, CancellationToken ct)
    {
        var distinct = ids.Distinct().ToArray();
        if (distinct.Length == 0) return true;
        return (await db.QueryAsync("select count(*) from categories where user_id = $1 and archived_at is null and id = any($2)", r => r.GetInt64(0), ct, userId, distinct))[0] == distinct.Length;
    }

    public static Task<bool> AllActiveAsync(NpgsqlConnection conn, NpgsqlTransaction tx, Guid userId, Guid[] ids, CancellationToken ct) => AllActiveAsync(new Finance.Logic.ConnDb(conn, tx), userId, ids, ct);

    /// <summary>The rows <see cref="FileCategoryMap.Propose"/> reads: every category of the person, with the number of bookings and split lines for their own (<c>custom.</c>) ones only.</summary>
    public const string TidySql =
        """
        select c.id, c.key, c.parent_id, c.name, c.archived_at is not null,
          case when c.key like 'custom.%' then (select count(*) from bookings b where b.user_id = c.user_id and b.category_id = c.id) + (select count(*) from booking_lines l where l.user_id = c.user_id and l.category_id = c.id) else 0 end,
          case when c.key like 'custom.%' then array(select substr(a.key, length('tidy:' || c.key || ':') + 1) from hint_answers a where a.user_id = $1 and starts_with(a.key, 'tidy:' || c.key || ':')) end
        from categories c where c.user_id = $1
        """;

    public static TidyRow ReadTidy(NpgsqlDataReader r) => new(r.GetGuid(0), r.GetString(1), r.IsDBNull(2) ? null : r.GetGuid(2), r.GetString(3), r.GetBoolean(4), r.GetInt64(5), r.IsDBNull(6) ? null : r.GetFieldValue<string[]>(6));

    /// <summary>What a person's file imports left that the catalogue has already (one trip, no seeding: a person without categories has none).</summary>
    public async Task<List<TidyProposal>> ReadTidyAsync(Guid userId, CancellationToken ct = default) =>
        FileCategoryMap.Propose(await db.QueryAsync(TidySql, ReadTidy, ct, userId));

    private static async Task<long> CountAsync(NpgsqlConnection conn, NpgsqlTransaction tx, Guid userId, CancellationToken ct) =>
        Convert.ToInt64(await conn.Cmd(tx, "select count(*) from categories where user_id = $1", userId).ExecuteScalarAsync(ct));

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
        var byKey = new Dictionary<string, Guid>(StringComparer.Ordinal);
        foreach (var (name, id, key) in await QueryAsync(conn, tx, "select name, id, key from categories where user_id = $1 and archived_at is null order by is_default desc, sort, id", r => (r.GetString(0), r.GetGuid(1), r.GetString(2)), userId))
        {
            known.TryAdd(name, id);
            byKey.TryAdd(key, id);
        }
        var now = time.GetUtcNow();
        // a file may name any number of categories: past the cap the rest stay unassigned rather than fill the tree (the import itself is never refused for it)
        var room = MaxCategories - await CountAsync(conn, tx, userId, ct);
        foreach (var pair in pairs.Distinct())
        {
            var (main, sub) = pair;
            if (sub is not null && known.TryGetValue(sub, out var bySub)) { result[pair] = bySub; continue; }
            if (main is not null && known.TryGetValue(main, out var byMain)) { result[pair] = byMain; continue; }
            // a name the catalogue has already (Finanzguru's "Shopping", "Kredit") is the person's catalogue category, not a new one
            if (FileCategoryMap.KeyOf(sub) is { } subKey && byKey.TryGetValue(subKey, out var mappedSub)) { result[pair] = mappedSub; continue; }
            if (FileCategoryMap.KeyOf(main) is { } mainKey && byKey.TryGetValue(mainKey, out var mappedMain)) { result[pair] = mappedMain; continue; }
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
