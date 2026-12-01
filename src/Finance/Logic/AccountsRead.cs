using Base.Data;
using Base.Web.Settings;
using Finance.Balances;
using Finance.Shares;

namespace Finance.Accounts;

/// <summary>
/// What Konten needs, read in one trip (PERF-02): the groups, the accounts with the latest figure of every currency each holds, the accounts shared with the person (through the shared views, DATA-03) and the
/// groups the person folded. A person has a short list of accounts, so it is read whole (LIST-01 bounds a list that grows with the data, and accounts do not).
/// </summary>
public static class AccountsRead
{
    /// <summary>The most groups and accounts of one person the page reads (LIST-01: a list a page reads is bounded; a person has a handful).</summary>
    public const int MaxRows = 500;

    public static async Task<AccountsView> LoadAsync(SqlScope sql, SettingRules rules, Guid userId, CancellationToken ct)
    {
        var batch = sql.Batch();
        var groups = batch.Add($"select {AccountGroupStore.Columns} from account_groups where user_id = $1 order by sort, id limit {MaxRows}", AccountGroupStore.Read, userId);
        var accounts = batch.Add($"select {AccountStore.Columns} from accounts where user_id = $1 order by id limit {MaxRows}", AccountStore.Read, userId);
        var balances = batch.Add(
            $"""
             select {BalanceStore.Columns} from balances b
             where b.user_id = $1 and b.as_of = (select max(m.as_of) from balances m where m.user_id = $1 and m.account_id = b.account_id and m.currency = b.currency)
             """, BalanceStore.Read, userId);
        var sharedAccounts = batch.Add(SharedReadStore.AccountsSql, SharedReadStore.ReadAccount, userId);
        var sharedBalances = batch.Add(SharedReadStore.LatestBalancesSql, SharedReadStore.ReadBalance, userId);
        var settings = batch.AddPerson(userId);
        await batch.RunAsync(ct);
        var latest = balances.Items.ToLookup(b => b.AccountId);
        var folded = SettingsRead.Declared(settings, rules, SettingScope.Person);
        return new AccountsView(
            groups.Items,
            [.. accounts.Items.Select(a => AccountDto.Of(a, CurrentBalance.Choose(latest[a.Id], a.Currency)))],
            SharedReadStore.Compose(sharedAccounts.Items, sharedBalances.Items),
            folded.TryGetValue("accounts.folded", out var json) ? System.Text.Json.JsonSerializer.Deserialize<string[]>(json) ?? [] : []);
    }
}
