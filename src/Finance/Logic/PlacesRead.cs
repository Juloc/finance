using System.Text.Json;
using Base.Accounts;
using Base.Core;
using Base.Data;
using Base.Web.Settings;
using Finance.Accounts;
using Finance.Balances;
using Finance.Banks;
using Finance.Cards;
using Finance.Services;

namespace Finance.Bookings;

/// <summary>The latest bookings of one or several accounts: the noted ones (pending, still reported by the bank, nearest first) and the booked ones (newest first), and how many bookings there are at all.</summary>
public sealed record LatestBookings(IReadOnlyList<BookingDto> Noted, IReadOnlyList<BookingDto> Booked, int Count);

/// <summary>The last file that was read into an account.</summary>
public sealed record LastFile(string Name, DateTimeOffset At);

/// <summary>What the page of an account shows: the account with where it stands and its bank, its group, its latest bookings, whether banks are read by themselves, and the last file.</summary>
public sealed record AccountPlace(AccountDto Account, string? Group, LatestBookings Bookings, bool AutoSync, LastFile? File)
{
    /// <summary>The instalment purchases of a card of which a statement was read (14.15).</summary>
    public CardPlace? Card { get; init; }

    /// <summary>The whole IBAN and the BIC, when the owner has them kept; only for the page.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public AccountNumber Number { get; init; } = AccountNumber.None;

    /// <summary>The look the number is shown in.</summary>
    public char NumberLook { get; init; } = Looks.First;
}

/// <summary>A read of a bank with what it brought to each account.</summary>
public sealed record BankRun(SyncRun Run, IReadOnlyList<(Guid AccountId, int New)> New);

/// <summary>What the page of a bank shows: the connection, its accounts with where they stand, their latest bookings, the reads of the last days with what each brought, whether banks are read by themselves, and the day of the oldest booking.</summary>
public sealed record BankPlace(BankConnection Connection, IReadOnlyList<AccountDto> Accounts, LatestBookings Bookings, IReadOnlyList<BankRun> Runs, bool AutoSync, DateOnly? Since);

/// <summary>One read of a connection.</summary>
public sealed record BankRunKey(Guid Connection, Guid Run);

/// <summary>What the dialog of one read shows: the connection, the read with what it brought per account, the accounts of the bank and the bookings it brought.</summary>
public sealed record BankRunView(BankConnection Connection, BankRun Run, IReadOnlyList<(Guid Id, string Name)> Accounts, IReadOnlyList<BookingDto> Bookings);

/// <summary>The pages of one account and of one bank, each in one trip (PERF-02): everything is read through the person's id, so another person's account or connection is "not found" (DATA-03).</summary>
public static class PlacesRead
{
    /// <summary>The booked rows a page shows; the whole list is one tap away.</summary>
    public const int Rows = 17;

    /// <summary>The days of the history of a bank.</summary>
    public const int HistoryDays = 14;

    private sealed record Latest(SqlBatch.Rows<BookingDto> Noted, SqlBatch.Rows<BookingDto> Booked, SqlBatch.Rows<int> Count)
    {
        public LatestBookings Value => new(Noted.Items, Booked.Items, Count.Items[0]);
    }

    private static string Page(string where, string order, string outer) => $"with page as (select {BookingStore.Columns} from bookings where user_id = $1 and account_id in ({{0}}) and {where} order by {order} limit $3) {BookingsRead.Joined} order by {outer}";

    /// <summary>Adds the statements of the latest bookings of the accounts <paramref name="accounts"/> names (a subquery over <c>$1</c>, the person, and <c>$2</c>, the id).</summary>
    private static Latest AddLatest(SqlBatch batch, string accounts, Guid userId, Guid id)
    {
        var noted = Page("status = 'pending' and not is_ignored and ended_at is null", "day asc nulls last, id asc", "p.day asc nulls last, p.id asc").Replace("{0}", accounts);
        var booked = Page("status = 'booked'", "day desc nulls last, id desc", "p.day desc nulls last, p.id desc").Replace("{0}", accounts);
        return new(
            batch.Add(noted, r => BookingsRead.ReadRowAt(r, 26), userId, id, 20),
            batch.Add(booked, r => BookingsRead.ReadRowAt(r, 26), userId, id, Rows),
            batch.Add($"select count(*)::int from bookings where user_id = $1 and account_id in ({accounts})", r => r.GetInt32(0), userId, id));
    }

    private static bool Auto(SqlBatch.Rows<(string Key, string Json)> person, SettingRules rules) =>
        !SettingsRead.Declared(person, rules, SettingScope.Person).TryGetValue(BankSettings.AutoSync, out var auto) || JsonSerializer.Deserialize<bool?>(auto) != false;

    internal static string LatestBalances(string accounts) =>
        $"select {BalanceStore.Columns} from balances b where b.user_id = $1 and b.account_id in ({accounts}) and (b.account_id, b.currency, b.as_of) in (select account_id, currency, max(as_of) from balances where user_id = $1 and account_id in ({accounts}) group by account_id, currency)";

    internal static string NotedOf(string accounts) => Standing.NotedSql.Replace("where user_id = $1", $"where user_id = $1 and account_id in ({accounts})");

    public static async Task<Result<AccountPlace>> AccountAsync(SqlScope sql, SettingRules rules, SecretBox box, Guid userId, Guid id, DateOnly today, CancellationToken ct)
    {
        const string one = "$2::uuid";
        var batch = sql.Batch();
        var account = batch.Add($"select {AccountStore.Columns} from accounts where user_id = $1 and id = $2", AccountStore.Read, userId, id);
        var number = batch.Add($"select {AccountNumbers.Columns} from accounts where user_id = $1 and id = $2", r => AccountNumbers.Read(r, box, id), userId, id);
        var group = batch.Add("select g.name from accounts a join account_groups g on g.user_id = $1 and g.id = a.group_id where a.user_id = $1 and a.id = $2 and not g.is_default", r => r.GetString(0), userId, id);
        var balances = batch.Add(LatestBalances(one), BalanceStore.Read, userId, id);
        var noted = batch.Add(NotedOf(one), Standing.ReadNoted, userId, id);
        var bank = batch.Add(
            """
            select c.provider, c.state, c.last_ok_at, c.valid_until, c.error_code, c.id from bank_accounts b join bank_connections c on c.user_id = b.user_id and c.id = b.connection_id
            where b.user_id = $1 and b.account_id = $2 and c.state not in ('connecting', 'removed')
            """, r => new BankNote(r.GetString(0), r.GetString(1), r.IsDBNull(2) ? null : r.Time(2), r.IsDBNull(3) ? null : r.Time(3), r.TextOrNull(4), r.GetGuid(5)), userId, id);
        var latest = AddLatest(batch, one, userId, id);
        var file = batch.Add("select file_name, applied_at from import_runs where user_id = $1 and account_id = $2 and state = 'applied' and applied_at is not null order by applied_at desc limit 1", r => new LastFile(r.GetString(0), r.Time(1)), userId, id);
        var totals = CardStore.AddTotals(batch, userId, id);
        var plans = CardStore.AddPlans(batch, userId, id);
        var outlook = CardStore.AddOutlook(batch, userId, today, id);
        var names = batch.Add("select id, name from accounts where user_id = $1", r => (Id: r.GetGuid(0), Name: r.GetString(1)), userId);
        var person = batch.AddPerson(userId);
        await batch.RunAsync(ct);
        if (account.Items.Count == 0) return Error.NotFound();
        var a = account.Items[0];
        return new AccountPlace(AccountDto.Of(a, CurrentBalance.Choose(balances.Items, a.Currency)) with { Bank = bank.Items.FirstOrDefault(), Standings = Standing.Of(balances.Items, a.Currency, noted.Items) },
            group.Items.FirstOrDefault(), latest.Value, Auto(person, rules), file.Items.FirstOrDefault()) 
        {
            Card = totals.Items.Count == 0 ? null : Card(), Number = number.Items[0], NumberLook = Looks.Of(SettingsRead.Declared(person, rules, SettingScope.Person).GetValueOrDefault(Looks.Key), Looks.AccountNumber),
        };

        CardPlace Card()
        {
            var next = outlook.Rows(today, today.AddYears(1)).FirstOrDefault();
            return new(plans.Items, a.Currency, next is null ? null : new(next.Day, -next.Amount, next.About, next.Late, next.AccountId is { } from ? names.Items.FirstOrDefault(x => x.Id == from).Name : null),
                CardPlans.Gaps(totals.Items), SettingsRead.Declared(person, rules, SettingScope.Person).GetValueOrDefault(CardPlansVersion.Key) == "2" ? 2 : 1);
        }
    }

    public static async Task<Result<BankPlace>> BankAsync(SqlScope sql, SettingRules rules, Guid userId, Guid id, DateTimeOffset from, CancellationToken ct)
    {
        const string linked = "select account_id from bank_accounts where user_id = $1 and connection_id = $2 and account_id is not null";
        var batch = sql.Batch();
        var connection = batch.Add($"select {BankStore.ConnectionColumns} from bank_connections where user_id = $1 and id = $2 and state not in ('connecting','removed')", BankStore.ReadConnection, userId, id);
        var bankAccounts = batch.Add(BankStore.AccountsSql, BankStore.ReadAccount, userId, new[] { id });
        var accounts = batch.Add($"select {AccountStore.Columns} from accounts where user_id = $1 and id in ({linked}) order by is_active desc, name, id", AccountStore.Read, userId, id);
        var balances = batch.Add(LatestBalances(linked), BalanceStore.Read, userId, id);
        var noted = batch.Add(NotedOf(linked), Standing.ReadNoted, userId, id);
        var latest = AddLatest(batch, linked, userId, id);
        var runs = batch.Add(
            """
            select connection_id, id, trigger, started_at, finished_at, result, error_code, provider_code, counts::text from bank_sync_runs
            where user_id = $1 and connection_id = $2 and started_at >= $3 order by started_at desc, id desc limit 50
            """, r => BanksRead.ReadRun(r, 1), userId, id, from);
        // what each read brought, by the note the import itself leaves at a booking it made
        var brought = batch.Add(
            """
            select o.sync_run_id, b.account_id, count(*)::int from booking_origins o join bookings b on b.user_id = $1 and b.id = o.booking_id
            where o.user_id = $1 and o.effect = 'created' and o.at >= $3 and o.sync_run_id in (select id from bank_sync_runs where user_id = $1 and connection_id = $2 and started_at >= $3)
            group by o.sync_run_id, b.account_id
            """, r => (Run: r.GetGuid(0), Account: r.GetGuid(1), New: r.GetInt32(2)), userId, id, from);
        var since = batch.Add($"select min(day) from bookings where user_id = $1 and status = 'booked' and account_id in ({linked})", r => r.IsDBNull(0) ? (DateOnly?)null : r.GetFieldValue<DateOnly>(0), userId, id);
        var kept = batch.Add(
            "select 1 from source_dumps d join bank_accounts b on b.user_id = d.user_id and b.id = d.bank_account_id where d.user_id = $1 and b.connection_id = $2 and d.kind in ('fints_statement', 'eb_transactions') and b.account_id is not null limit 1",
            r => r.GetInt32(0), userId, id);
        var person = batch.AddPerson(userId);
        await batch.RunAsync(ct);
        if (connection.Items.Count == 0) return Error.NotFound();
        var c = connection.Items[0] with { Accounts = [.. bankAccounts.Items.Select(x => x.Account)], HasKept = kept.Items.Count > 0 };
        var note = new BankNote(c.Provider, c.State, c.LastOkAt, c.ValidUntil, c.ErrorCode, c.Id);
        var by = balances.Items.ToLookup(b => b.AccountId);
        var waits = noted.Items.ToLookup(n => n.AccountId);
        var news = brought.Items.ToLookup(x => x.Run, x => (x.Account, x.New));
        return new BankPlace(c, [.. accounts.Items.Select(a => AccountDto.Of(a, CurrentBalance.Choose(by[a.Id], a.Currency)) with { Bank = note, Standings = Standing.Of(by[a.Id], a.Currency, waits[a.Id]) })],
            latest.Value, [.. runs.Items.Select(r => new BankRun(r, [.. news[r.Id]]))], Auto(person, rules), since.Items.FirstOrDefault());
    }

    public static async Task<Result<BankRunView>> RunAsync(SqlScope sql, Guid userId, BankRunKey key, CancellationToken ct)
    {
        const string made = "select booking_id from booking_origins where user_id = $1 and sync_run_id = $2 and effect = 'created'";
        var batch = sql.Batch();
        var connection = batch.Add($"select {BankStore.ConnectionColumns} from bank_connections where user_id = $1 and id = $2 and state not in ('connecting','removed')", BankStore.ReadConnection, userId, key.Connection);
        var run = batch.Add("select id, trigger, started_at, finished_at, result, error_code, provider_code, counts::text from bank_sync_runs where user_id = $1 and connection_id = $2 and id = $3", r => BanksRead.ReadRun(r, 0), userId, key.Connection, key.Run);
        var accounts = batch.Add("select a.id, a.name from accounts a where a.user_id = $1 and a.id in (select account_id from bank_accounts where user_id = $1 and connection_id = $2) order by a.name, a.id", r => (Id: r.GetGuid(0), Name: r.GetString(1)), userId, key.Connection);
        var news = batch.Add($"select account_id, count(*)::int from bookings where user_id = $1 and id in ({made}) group by account_id", r => (AccountId: r.GetGuid(0), New: r.GetInt32(1)), userId, key.Run);
        var rows = batch.Add($"with page as (select {BookingStore.Columns} from bookings where user_id = $1 and id in ({made}) order by day desc nulls last, id desc limit 50) {BookingsRead.Joined} order by p.day desc nulls last, p.id desc", r => BookingsRead.ReadRowAt(r, 26), userId, key.Run);
        await batch.RunAsync(ct);
        if (connection.Items.Count == 0 || run.Items.Count == 0) return Error.NotFound();
        return new BankRunView(connection.Items[0], new BankRun(run.Items[0], [.. news.Items]), accounts.Items, rows.Items);
    }
}
