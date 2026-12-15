using System.Text.Json;
using Base.Core;
using Base.Data;
using Base.Web.Settings;
using Finance.Banks;

namespace Finance.Banks;

/// <summary>What Einstellungen › Bankverbindungen shows, read in one trip (PERF-02): the person's application, their connections with the bank accounts and the last runs of each, their switch for reading in the background, and what the installation's settings say that every person needs (the address the bank sends the browser back to, whether FinTS is set up).</summary>
public sealed record BanksView(ProfileView Profile, IReadOnlyList<BankConnection> Connections, IReadOnlyDictionary<Guid, IReadOnlyList<SyncRun>> Runs, bool AutoSync, bool FintsOn);

/// <summary>A bank connection with the accounts of the person that a bank account could fill (those without bookings and without a bank), for the choice after connecting.</summary>
public sealed record BankChoiceView(BankConnection Connection, IReadOnlyList<ChoosableAccount> Own, ProfileView Profile, IReadOnlyList<string>? Currencies = null);

/// <summary>An account of the person's own that a bank account may be read into (<c>existing</c> in the choice).</summary>
public sealed record ChoosableAccount(Guid Id, string Name, string Currency);

/// <summary>The reads of the bank pages over the request's connection (SVC-01): statements, no store, no second connection.</summary>
public static class BanksRead
{
    /// <summary>The last runs of every connection a page shows (a run is about 300 bytes; more is a click on the connection's own list).</summary>
    public const int RunsShown = 5;

    private const string OwnConnections = "select id from bank_connections where user_id = $1 and state not in ('connecting','removed')";

    public static async Task<BanksView> LoadAsync(SqlScope sql, SettingRules rules, Guid userId, CancellationToken ct)
    {
        var batch = sql.Batch();
        var profile = batch.Add("select app_id, environment, active, verified_at from bank_profiles where user_id = $1", r => (r.GetString(0), r.GetString(1), r.GetBoolean(2), r.Time(3)), userId);
        var connections = batch.Add(BankStore.ListSql, BankStore.ReadConnection, userId);
        var accounts = batch.Add(BankStore.AccountsSql.Replace("any($2)", $"any(array({OwnConnections}))"), BankStore.ReadAccount, userId);
        var runs = batch.Add(
            $"""
             select connection_id, id, trigger, started_at, finished_at, result, error_code, provider_code, counts::text from
               (select r.*, row_number() over (partition by connection_id order by started_at desc, id desc) n from bank_sync_runs r where user_id = $1 and connection_id in ({OwnConnections})) x
             where n <= {RunsShown} order by connection_id, started_at desc, id desc
             """, r => (Connection: r.GetGuid(0), Run: ReadRun(r, 1)), userId);
        var kept = batch.Add(
            "select distinct b.connection_id from source_dumps d join bank_accounts b on b.user_id = d.user_id and b.id = d.bank_account_id where d.user_id = $1 and d.kind in ('fints_statement', 'eb_transactions') and b.account_id is not null",
            r => r.GetGuid(0), userId);
        var person = batch.AddPerson(userId);
        var instance = batch.AddInstance();
        await batch.RunAsync(ct);
        var settings = SettingsRead.Declared(instance, rules, SettingScope.Instance);
        var keptIds = kept.Items.ToHashSet();
        var byConnection = accounts.Items.ToLookup(x => x.Connection, x => x.Account);
        var own = SettingsRead.Declared(person, rules, SettingScope.Person);
        return new BanksView(
            new ProfileView(Text(settings, BankSettings.RedirectUrl), profile.Items.Count == 1 ? profile.Items[0].Item1 : null, profile.Items.Count == 1 ? profile.Items[0].Item2 : null,
                profile.Items.Count == 1 ? profile.Items[0].Item3 : null, profile.Items.Count == 1 ? profile.Items[0].Item4 : null),
            [.. connections.Items.Select(c => c with { Accounts = [.. byConnection[c.Id]], HasKept = keptIds.Contains(c.Id) })],
            runs.Items.GroupBy(x => x.Connection).ToDictionary(g => g.Key, g => (IReadOnlyList<SyncRun>)[.. g.Select(x => x.Run)]),
            !own.TryGetValue(BankSettings.AutoSync, out var auto) || JsonSerializer.Deserialize<bool?>(auto) != false,
            Text(settings, BankSettings.FintsProductId).Trim().Length > 0);
    }

    /// <summary>One connection of the person with what the choice of its accounts needs; not found for a connection that is not theirs, still being made or removed.</summary>
    public static async Task<Result<BankChoiceView>> ChoiceAsync(SqlScope sql, SettingRules rules, Guid userId, Guid id, CancellationToken ct)
    {
        var batch = sql.Batch();
        var connection = batch.Add($"select {BankStore.ConnectionColumns} from bank_connections where user_id = $1 and id = $2 and state not in ('connecting','removed')", BankStore.ReadConnection, userId, id);
        var accounts = batch.Add(BankStore.AccountsSql, BankStore.ReadAccount, userId, new[] { id });
        var own = batch.Add(
            """
            select a.id, a.name, a.currency from accounts a
            where a.user_id = $1 and a.is_active and not exists (select 1 from bookings b where b.user_id = $1 and b.account_id = a.id)
              and not exists (select 1 from bank_accounts x where x.user_id = $1 and x.account_id = a.id) order by a.name, a.id limit 200
            """, r => new ChoosableAccount(r.GetGuid(0), r.GetString(1), r.GetString(2)), userId);
        var used = batch.Add("select distinct trim(currency) from accounts where user_id = $1 and is_active order by 1", r => r.GetString(0), userId);
        var instance = batch.AddInstance();
        await batch.RunAsync(ct);
        if (connection.Items.Count == 0) return Error.NotFound();
        var settings = SettingsRead.Declared(instance, rules, SettingScope.Instance);
        return new BankChoiceView(connection.Items[0] with { Accounts = [.. accounts.Items.Select(x => x.Account)] }, own.Items, new ProfileView(Text(settings, BankSettings.RedirectUrl), null, null, null, null), used.Items);
    }

    public static SyncRun ReadRun(Npgsql.NpgsqlDataReader r, int from) =>
        new(r.GetGuid(from), r.GetString(from + 1), r.Time(from + 2), r.IsDBNull(from + 3) ? null : r.Time(from + 3), r.TextOrNull(from + 4), r.TextOrNull(from + 5), r.TextOrNull(from + 6), JsonDocument.Parse(r.GetString(from + 7)).RootElement.Clone());

    private static string Text(Dictionary<string, string> settings, string key) => settings.TryGetValue(key, out var json) ? JsonSerializer.Deserialize<string>(json) ?? "" : "";
}
