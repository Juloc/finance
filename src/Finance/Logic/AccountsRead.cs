using System.Globalization;
using Base.Core;
using Base.Data;
using Base.Web.Settings;
using Finance.Balances;
using Finance.Shares;

namespace Finance.Accounts;

/// <summary>
/// What Konten needs, in one trip (PERF-02), one PAGE of it (LIST-01): the groups, the accounts after the cursor in the order of their groups (the shown ones by group, the hidden ones last) with the latest figure of each
/// currency they hold, what every group holds as a whole (so the head of a group says it on the page the group starts), the accounts shared with the person (through the shared views, DATA-03; on the last page) and the groups
/// the person folded. The cursor is the (hidden, group, account) of the last row, and the condition is exactly "comes after it" in that order.
/// </summary>
public static class AccountsRead
{
    /// <summary>The most groups of one person the page reads (LIST-01: a person has a handful), and the most accounts a page of accounts holds.</summary>
    public const int MaxRows = 500;

    /// <summary>Accounts to a page of Konten: a row is about 1 kB, so twenty with the frame stay far below the 100 kB of the page budget.</summary>
    public const int PageRows = 20;

    private static string Cursor(bool hidden, int sort, Guid group, Guid account) => Base.Core.Cursor.Encode((hidden ? "1" : "0"), sort.ToString(CultureInfo.InvariantCulture), group.ToString("N"), account.ToString("N"));

    private static bool TryCursor(string? cursor, out (bool Hidden, int Sort, Guid Group, Guid Account) at)
    {
        at = default;
        if (!Base.Core.Cursor.TryDecode(cursor, 4, out var p) || !int.TryParse(p[1], NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var sort) || !Guid.TryParseExact(p[2], "N", out var group) || !Guid.TryParseExact(p[3], "N", out var account)) return false;
        at = (p[0] == "1", sort, group, account);
        return true;
    }

    /// <summary>The order of (hidden, group sort, group, account) as PostgreSQL has it: a uuid compares by its bytes from the left, not as <see cref="Guid"/> does.</summary>
    private static int Compare((bool Hidden, int Sort, Guid Group, Guid Account) a, (bool Hidden, int Sort, Guid Group, Guid Account) b)
    {
        var c = a.Hidden.CompareTo(b.Hidden);
        if (c == 0) c = a.Sort.CompareTo(b.Sort);
        if (c == 0) c = a.Group.ToByteArray(true).AsSpan().SequenceCompareTo(b.Group.ToByteArray(true));
        return c != 0 ? c : a.Account.ToByteArray(true).AsSpan().SequenceCompareTo(b.Account.ToByteArray(true));
    }

    public static async Task<AccountsView> LoadAsync(SqlScope sql, SettingRules rules, Guid userId, AccountsQuery q, CancellationToken ct, Guid[]? hidden = null)
    {
        var page = PageRequest.From(q.Limit ?? PageRows, q.After);
        var from = TryCursor(page.Cursor, out var at) ? at : (Hidden: false, Sort: int.MinValue, Group: Guid.Empty, Account: Guid.Empty);
        var batch = sql.Batch();
        var groups = batch.Add($"select {AccountGroupStore.Columns} from account_groups where user_id = $1 order by sort, id limit {MaxRows}", AccountGroupStore.Read, userId);
        // the accounts of the person, once, in the order hidden-last, group, account; the group of one that has none is the default group (read once, in the CTE)
        var every = batch.Add(
            $"""
             with d as (select id from account_groups where user_id = $1 and is_default),
                  a as (select {AccountStore.Columns}, coalesce(group_id, (select id from d)) as grp from accounts where user_id = $1)
             select a.*, not a.is_active as hid, coalesce(g.sort, 0) as gsort from a left join account_groups g on g.user_id = $1 and g.id = a.grp
             order by hid, gsort, coalesce(a.grp, '00000000-0000-0000-0000-000000000000'::uuid), a.id limit {MaxRows * 10}
             """,
            r => (Account: AccountStore.Read(r), Group: r.IsDBNull(13) ? (Guid?)null : r.GetGuid(13), Hidden: r.GetBoolean(14), Sort: r.GetInt32(15)), userId);
        var latest = batch.Add(
            $"""
             select {BalanceStore.Columns} from balances b
             where b.user_id = $1 and (b.account_id, b.currency, b.as_of) in (select account_id, currency, max(as_of) from balances where user_id = $1 group by account_id, currency)
             """, BalanceStore.Read, userId);
        var sharedAccounts = batch.Add(SharedReadStore.AccountsSql, SharedReadStore.ReadAccount, userId, (object)(hidden ?? []));
        var sharedBalances = batch.Add(SharedReadStore.LatestBalancesSql, SharedReadStore.ReadBalance, userId);
        var banks = batch.Add(
            """
            select b.account_id, c.provider, c.state, c.last_ok_at, c.valid_until, c.error_code, c.id from bank_accounts b join bank_connections c on c.user_id = b.user_id and c.id = b.connection_id
            where b.user_id = $1 and b.account_id is not null and c.state not in ('connecting', 'removed')
            """, r => (Account: r.GetGuid(0), Note: new BankNote(r.GetString(1), r.GetString(2), r.IsDBNull(3) ? null : r.Time(3), r.IsDBNull(4) ? null : r.Time(4), r.TextOrNull(5), r.GetGuid(6))), userId);
        var settings = batch.AddPerson(userId);
        await batch.RunAsync(ct);
        var bankOf = banks.Items.ToDictionary(x => x.Account, x => x.Note);
        var byAccount = latest.Items.ToLookup(b => b.AccountId);
        // the page: the accounts after the cursor, in the order of the query (the same uuid order as PostgreSQL's)
        var after = every.Items.Select(x => (x.Account, x.Hidden, x.Sort, Group: x.Group ?? Guid.Empty)).Where(x => Compare((x.Hidden, x.Sort, x.Group, x.Account.Id), from) > 0).ToList();
        var more = after.Count > page.Limit;
        var rows = after.Take(page.Limit).ToList();
        // what each group holds as a whole (the shown accounts, with the currency each is declared in) and how many are hidden, from the same list
        var infos = every.Items.Where(a => !a.Hidden).GroupBy(a => a.Group).Select(g =>
        {
            var sums = new SortedDictionary<string, decimal>(StringComparer.Ordinal);
            foreach (var a in g)
                foreach (var b in CurrentBalance.Choose(byAccount[a.Account.Id], a.Account.Currency).PerCurrency) sums[b.Currency] = sums.GetValueOrDefault(b.Currency) + b.Amount;
            return new GroupInfo(g.Key, g.Count(), [.. sums.Select(x => (x.Key, x.Value))]);
        }).ToList();
        var folded = SettingsRead.Declared(settings, rules, SettingScope.Person);
        var next = more ? Cursor(rows[^1].Hidden, rows[^1].Sort, rows[^1].Group, rows[^1].Account.Id) : null;
        var first = rows.Count > 0 ? rows[0] : default;
        // the hidden accounts are one card whatever their groups; a shown group continues when the cursor's row is of the same group
        var continues = rows.Count > 0 && TryCursor(page.Cursor, out _) && (first.Hidden ? from.Hidden : !from.Hidden && first.Group == from.Group);
        return new AccountsView(
            groups.Items,
            [.. rows.Select(x => AccountDto.Of(x.Account, CurrentBalance.Choose(byAccount[x.Account.Id], x.Account.Currency)) with { Bank = bankOf.GetValueOrDefault(x.Account.Id) })],
            more ? [] : SharedReadStore.Compose(sharedAccounts.Items, sharedBalances.Items),
            folded.TryGetValue("accounts.folded", out var json) ? System.Text.Json.JsonSerializer.Deserialize<string[]>(json) ?? [] : [],
            next, infos, new(from.Group == Guid.Empty ? null : from.Group, continues, every.Items.Count(a => a.Hidden)));
    }

    /// <summary>One account for its form, with the groups to choose from, in one trip (the form of an account must not depend on the page of the list it stands on).</summary>
    public static async Task<Result<AccountFormView>> FormAsync(SqlScope sql, Guid userId, Guid? id, CancellationToken ct)
    {
        var batch = sql.Batch();
        var groups = batch.Add($"select {AccountGroupStore.Columns} from account_groups where user_id = $1 order by sort, id limit {MaxRows}", AccountGroupStore.Read, userId);
        var account = id is { } one ? batch.Add($"select {AccountStore.Columns} from accounts where user_id = $1 and id = $2", AccountStore.Read, userId, one) : null;
        await batch.RunAsync(ct);
        if (account is null) return new AccountFormView(null, groups.Items);
        return account.Items.Count == 0 ? Error.NotFound() : new AccountFormView(AccountDto.Of(account.Items[0], new(null, [])), groups.Items);
    }
}
