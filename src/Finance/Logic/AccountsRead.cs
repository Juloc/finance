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

    private const string DefaultGroup = "(select id from account_groups where user_id = $1 and is_default)";

    private static string Cursor(bool hidden, int sort, Guid group, Guid account) => Base.Core.Cursor.Encode((hidden ? "1" : "0"), sort.ToString(CultureInfo.InvariantCulture), group.ToString("N"), account.ToString("N"));

    private static bool TryCursor(string? cursor, out (bool Hidden, int Sort, Guid Group, Guid Account) at)
    {
        at = default;
        if (!Base.Core.Cursor.TryDecode(cursor, 4, out var p) || !int.TryParse(p[1], NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var sort) || !Guid.TryParseExact(p[2], "N", out var group) || !Guid.TryParseExact(p[3], "N", out var account)) return false;
        at = (p[0] == "1", sort, group, account);
        return true;
    }

    public static async Task<AccountsView> LoadAsync(SqlScope sql, SettingRules rules, Guid userId, AccountsQuery q, CancellationToken ct, Guid[]? hidden = null)
    {
        var page = PageRequest.From(q.Limit ?? PageRows, q.After);
        var from = TryCursor(page.Cursor, out var at) ? at : (Hidden: false, Sort: int.MinValue, Group: Guid.Empty, Account: Guid.Empty);
        var batch = sql.Batch();
        var groups = batch.Add($"select {AccountGroupStore.Columns} from account_groups where user_id = $1 order by sort, id limit {MaxRows}", AccountGroupStore.Read, userId);
        // the page: the accounts after the cursor in the order hidden-last, group, account; the group of one that has none is the default group
        var accounts = batch.Add(
            $"""
             select * from (select {AccountStore.Columns}, not is_active as hid, coalesce((select g.sort from account_groups g where g.user_id = $1 and g.id = coalesce(accounts.group_id, {DefaultGroup})), 0) as gsort,
                              coalesce(group_id, {DefaultGroup}, '00000000-0000-0000-0000-000000000000'::uuid) as gid from accounts where user_id = $1) x
             where (hid, gsort, gid, id) > ($2, $3, $4, $5) order by hid, gsort, gid, id limit $6
             """,
            r => (Account: AccountStore.Read(r), Hidden: r.GetBoolean(13), Sort: r.GetInt32(14), Group: r.GetGuid(15)), userId, from.Hidden, from.Sort, from.Group, from.Account, page.Limit + 1);
        var latest = batch.Add(
            $"""
             select {BalanceStore.Columns} from balances b
             where b.user_id = $1 and (b.account_id, b.currency, b.as_of) in (select account_id, currency, max(as_of) from balances where user_id = $1 group by account_id, currency)
             """, BalanceStore.Read, userId);
        // what each group holds as a whole (the shown accounts, with the currency each is declared in) and how many are hidden
        var all = batch.Add($"select id, currency, coalesce(group_id, {DefaultGroup}), is_active from accounts where user_id = $1 limit {MaxRows * 10}", r => (Id: r.GetGuid(0), Currency: r.GetString(1), Group: r.IsDBNull(2) ? (Guid?)null : r.GetGuid(2), Active: r.GetBoolean(3)), userId);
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
        var more = accounts.Items.Count > page.Limit;
        var rows = accounts.Items.Take(page.Limit).ToList();
        var infos = all.Items.Where(a => a.Active).GroupBy(a => a.Group).Select(g =>
        {
            var sums = new SortedDictionary<string, decimal>(StringComparer.Ordinal);
            foreach (var a in g)
                foreach (var b in CurrentBalance.Choose(byAccount[a.Id], a.Currency).PerCurrency) sums[b.Currency] = sums.GetValueOrDefault(b.Currency) + b.Amount;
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
            next, infos, new(from.Group == Guid.Empty ? null : from.Group, continues, all.Items.Count(a => !a.Active)));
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
