using System.Globalization;
using Base.Core;
using Base.Data;
using Npgsql;

namespace Finance.Accounts;

/// <summary>A group of accounts ("Alltag", "Sparen"). <see cref="Name"/> is empty for the default group until the person names it: the page shows it in the person's language.</summary>
public sealed record AccountGroup(Guid Id, string Name, int Sort, bool IsDefault);

/// <summary>The groups a person sorts their accounts into. Every person has exactly one default group, made on first use; a new account lands in it.</summary>
public sealed class AccountGroupStore(NpgsqlDataSource db)
{
    internal const string Columns = "id, name, sort, is_default";

    internal static AccountGroup Read(NpgsqlDataReader r) => new(r.GetGuid(0), r.GetString(1), r.GetInt32(2), r.GetBoolean(3));

    /// <summary>The default group, made now if the person has none. Two requests at once make one: the unique index decides. Only a call that writes calls this (a read does not write).</summary>
    public async Task<AccountGroup> DefaultAsync(Guid userId, CancellationToken ct = default)
    {
        await db.ExecAsync("insert into account_groups (id, user_id, name, sort, is_default) values ($1, $2, '', 0, true) on conflict (user_id) where is_default do nothing", ct, Ids.New(), userId);
        return (await db.FirstAsync($"select {Columns} from account_groups where user_id = $1 and is_default", Read, ct, userId))!;
    }

    /// <summary>In the order the person sorted them, page by page (LIST-01): the cursor is the (sort, id) of the last group.</summary>
    public async Task<Page<AccountGroup>> ListAsync(Guid userId, PageRequest page, CancellationToken ct = default)
    {
        int? afterSort = null;
        Guid? afterId = null;
        if (Cursor.TryDecode(page.Cursor, 2, out var parts) && int.TryParse(parts[0], NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var sort) && Guid.TryParseExact(parts[1], "N", out var id))
            (afterSort, afterId) = (sort, id);
        var rows = await db.QueryAsync(
            $"select {Columns} from account_groups where user_id = $1 and ($3::uuid is null or (sort, id) > ($2, $3)) order by sort, id limit $4",
            Read, ct, userId, afterSort, afterId, page.Limit + 1);
        return Page<AccountGroup>.From(rows, page.Limit, g => Cursor.Encode(g.Sort.ToString(CultureInfo.InvariantCulture), g.Id.ToString("N")));
    }
}
