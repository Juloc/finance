using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Base.Accounts;
using Base.Core;
using Base.Data;
using Finance.Accounts;
using Finance.Audit;
using Finance.Banks.EnableBanking;
using Npgsql;

namespace Finance.Banks;

/// <summary>What the person's own Enable Banking application looks like from outside: never its key.</summary>
public sealed record BankProfile(string AppId, string Environment, bool Active, DateTimeOffset VerifiedAt);

/// <summary>A bank's account as the person sees it in the choice: what the bank calls it, and where it goes (an account of theirs, or none yet).</summary>
public sealed record BankAccountView(Guid Id, string DisplayName, string? IbanLast4, string? Currency, Guid? AccountId, bool Sync);

/// <summary>A connection with its bank accounts. The session, the secret and the state of the connect are never part of it.</summary>
public sealed record BankConnection(Guid Id, string Provider, string Institution, string Country, string PsuType, string State, DateTimeOffset? ValidUntil,
    DateTimeOffset? NextRunAt, DateTimeOffset? RestUntil, int Failures, string? ErrorCode, DateTimeOffset? LastOkAt, IReadOnlyList<BankAccountView> Accounts)
{
    /// <summary>Answers of the bank are kept for one of its accounts, so a replay has something to read (only the bank page loads it).</summary>
    public bool HasKept { get; init; }
}

/// <summary>One bank account of a session as it is stored: <see cref="EbAccount"/> with its IBAN already turned into a token and its last four characters.</summary>
public sealed record NewBankAccount(string Uid, string Identity, string DisplayName, string? Currency, string? CashAccountType, byte[]? IbanToken, string? IbanLast4, string Holder = "");

/// <summary>What the person chose for one bank account of a connection: <c>new</c> (make an account), <c>existing</c> (this account of theirs) or <c>skip</c>.</summary>
/// <param name="NewId">With <c>new</c>: the id the account is made with (an import planned for it); else a new one.</param>
/// <param name="Kind">With <c>new</c>: the kind the account is made with; else the one the bank's account type says.</param>
public sealed record AccountChoice(Guid BankAccountId, string Choice, Guid? AccountId, string? Currency = null, Guid? NewId = null, string? Kind = null);

/// <summary>A bank account of a live connection as an import offers it: turned on (it fills <c>AccountId</c>) or not yet (no account, it can be chosen and is turned on with the file's currency).</summary>
public sealed record BankAccountOffer(Guid BankAccountId, Guid ConnectionId, string Provider, string Institution, string DisplayName, string? Currency, string? IbanLast4, Guid? AccountId);

/// <summary>
/// The bank profile, the connections, their bank accounts and the states of the connect flow (ARCHITECTURE 1.2, 6.1). Every statement names the owner
/// (DATA-03) and a pointer to another row carries it too, so an id of somebody else ends as "not found". The key, the session and the state never leave:
/// the first two are sealed to their row (1.3), the third is stored only as its SHA-256.
/// </summary>
public sealed class BankStore(NpgsqlDataSource db, SecretBox box, AppAuditStore audit, AccountStore accounts, AccountGroupStore groups, TimeProvider time)
{
    /// <summary>The state of a connect attempt is valid this long (15 minutes): the person is at the bank's page meanwhile.</summary>
    public static readonly TimeSpan StateLifetime = TimeSpan.FromMinutes(15);

    private static readonly TimeSpan CallbackKept = TimeSpan.FromDays(1);

    public static byte[] HashState(string state) => SHA256.HashData(Encoding.UTF8.GetBytes(state));

    // ---- the person's application

    private static BankProfile ReadProfile(NpgsqlDataReader r) => new(r.GetString(0), r.GetString(1), r.GetBoolean(2), r.Time(3));

    public Task<BankProfile?> FindProfileAsync(Guid userId, CancellationToken ct) =>
        db.FirstAsync("select app_id, environment, active, verified_at from bank_profiles where user_id = $1", ReadProfile, ct, userId);

    /// <summary>The application with its key opened, for a call to the provider. Null when there is none, or the key does not open (it was moved to another row, or the server key changed).</summary>
    public async Task<(BankProfile Profile, EbApp App)?> LoadAppAsync(Guid userId, CancellationToken ct)
    {
        var rows = await db.QueryAsync("select app_id, environment, active, verified_at, private_key from bank_profiles where user_id = $1", r => (Profile: ReadProfile(r), Key: r.GetFieldValue<byte[]>(4)), ct, userId);
        return rows.Count == 1 && box.Open("bank_profiles", "private_key", userId, rows[0].Key) is { } pem ? (rows[0].Profile, new EbApp(rows[0].Profile.AppId, pem)) : null;
    }

    /// <summary>Sets or changes the application, sealing the key to the person's row, and writes it to the audit (a new or a changed key; never the key).</summary>
    public Task<BankProfile> SaveProfileAsync(Guid userId, string appId, string privateKeyPem, string environment, bool active, CancellationToken ct) =>
        db.InTransactionAsync(async (conn, tx) =>
        {
            var now = time.GetUtcNow();
            var existed = (bool)(await conn.Cmd(tx, "select exists (select 1 from bank_profiles where user_id = $1)", userId).ExecuteScalarAsync(ct))!;
            await conn.ExecAsync(tx,
                """
                insert into bank_profiles (user_id, app_id, private_key, environment, active, verified_at, created_at, updated_at) values ($1, $2, $3, $4, $5, $6, $6, $6)
                on conflict (user_id) do update set app_id = excluded.app_id, private_key = excluded.private_key, environment = excluded.environment,
                  active = excluded.active, verified_at = excluded.verified_at, updated_at = excluded.updated_at
                """, ct, userId, appId, box.Seal("bank_profiles", "private_key", userId, privateKeyPem), environment, active, now);
            await audit.AddAsync(conn, tx, userId, existed ? "bank.profile_changed" : "bank.profile_set", null, new Dictionary<string, string> { ["environment"] = environment }, ct);
            return new BankProfile(appId, environment, active, now);
        }, ct);

    /// <summary>What a check at the provider found out: the application is active or not, as of now.</summary>
    public Task<int> SetProfileCheckedAsync(Guid userId, bool active, CancellationToken ct) =>
        db.ExecAsync("update bank_profiles set active = $2, verified_at = $3 where user_id = $1", ct, userId, active, time.GetUtcNow());

    /// <summary>Removes the application, unless an Enable Banking connection of the person still lives by it (a FinTS connection has no application, BANKS-9) (the remote sessions are signed with its key).</summary>
    public Task<Result> DeleteProfileAsync(Guid userId, CancellationToken ct) =>
        db.InTransactionAsync<Result>(async (conn, tx) =>
        {
            if (await conn.ExecAsync(tx, "delete from bank_profiles where user_id = $1 and not exists (select 1 from bank_connections where user_id = $1 and provider = 'enable_banking')", ct, userId) == 1)
            {
                await audit.AddAsync(conn, tx, userId, "bank.profile_removed", null, null, ct);
                return Result.Success;
            }
            return (bool)(await conn.Cmd(tx, "select exists (select 1 from bank_profiles where user_id = $1)", userId).ExecuteScalarAsync(ct))!
                ? Error.Conflict("bank.has_connections", "A bank is still connected through this application; remove the connection first.")
                : Error.NotFound();
        }, ct);

    // ---- connecting

    /// <summary>
    /// A connection that is only being made, and the state of its attempt, in one transaction. The state is given as its hash: the state itself is never
    /// stored, so nothing in the database can finish somebody's connect.
    /// </summary>
    public Task<Guid> AddConnectingAsync(Guid userId, EbBank bank, string country, string psuType, byte[] stateHash, Guid? renewsId, CancellationToken ct) =>
        db.InTransactionAsync(async (conn, tx) =>
        {
            var (id, now) = (Ids.New(), time.GetUtcNow());
            await conn.ExecAsync(tx,
                """
                insert into bank_connections (id, user_id, provider, institution, country, psu_type, state, required_psu_headers, renews_id, created_at, updated_at)
                values ($1, $2, 'enable_banking', $3, $4, $5, 'connecting', $6, $8, $7, $7)
                """, ct, id, userId, bank.Name, country, psuType, bank.RequiredPsuHeaders.ToArray(), now, renewsId);
            await conn.ExecAsync(tx, "insert into bank_callbacks (state_hash, user_id, connection_id, expires_at) values ($1, $2, $3, $4)", ct, stateHash, userId, id, now + StateLifetime);
            return id;
        }, ct);

    /// <summary>
    /// Takes the state of a connect for this person: it must exist, be unused and not have expired. It is marked used in the same statement, <i>before</i>
    /// the bank is asked anything, so it works once even for two calls at the same moment. Null for every way it can be wrong (unknown, used, expired,
    /// another person's), so the answer does not tell which.
    /// </summary>
    public Task<Guid?> UseStateAsync(Guid userId, byte[] stateHash, CancellationToken ct) =>
        db.ScalarAsync<Guid?>("update bank_callbacks set used_at = $3 where user_id = $1 and state_hash = $2 and used_at is null and expires_at > $3 returning connection_id", ct, userId, stateHash, time.GetUtcNow());

    /// <summary>The connection a state belongs to, while it is only being made: its bank, the headers the bank wants, and the connection it renews.</summary>
    public async Task<(string Institution, string[] RequiredHeaders, Guid? RenewsId)?> FindConnectingAsync(Guid userId, Guid id, CancellationToken ct)
    {
        var rows = await db.QueryAsync("select institution, required_psu_headers, renews_id from bank_connections where user_id = $1 and id = $2 and state = 'connecting'",
            r => (r.GetString(0), r.GetFieldValue<string[]>(1), r.IsDBNull(2) ? (Guid?)null : r.GetGuid(2)), ct, userId, id);
        return rows.Count == 1 ? rows[0] : null;
    }

    /// <summary>A connection a renewal may replace (ARCHITECTURE 6.8): one that reads, fails, or has ended its consent. Its bank, so the renewal need not ask for it again.</summary>
    public async Task<(string Institution, string Country, string PsuType)?> FindRenewableAsync(Guid userId, Guid id, CancellationToken ct)
    {
        var rows = await db.QueryAsync("select institution, country, psu_type from bank_connections where user_id = $1 and id = $2 and provider = 'enable_banking' and state in ('active', 'failing', 'consent_ended')",
            r => (r.GetString(0), r.GetString(1), r.GetString(2)), ct, userId, id);
        return rows.Count == 1 ? rows[0] : null;
    }

    /// <summary>A connect that ended without a session (the person said no, the bank failed): the connection that was only being made goes, with its state.</summary>
    public Task<int> DeleteConnectingAsync(Guid userId, Guid id, CancellationToken ct) =>
        db.ExecAsync("delete from bank_connections where user_id = $1 and id = $2 and state = 'connecting'", ct, userId, id);

    /// <summary>What an activation hands back: the session of the connection it replaced, which the caller closes at the bank (best effort).</summary>
    public sealed record Activated(string? ReplacedSession);

    /// <summary>
    /// The session is there: it is sealed to the connection, the consent's end is kept, the bank's accounts are stored for the choice, and nothing is due
    /// before the person has chosen. <b>A renewal</b> (<paramref name="renewsId"/>) moves what the old connection's bank accounts knew to the new ones by
    /// their <c>identity</c>, which the bank keeps across sessions: the account they fill, whether they are read, the newest booked day, so no account is
    /// doubled and the history is not read again. Those accounts need no choice and are due at once. The old connection goes in the same transaction;
    /// an account the bank no longer lists keeps its Finanzen account and its history, with no bank link.
    /// </summary>
    public Task<Result<Activated>> ActivateAsync(Guid userId, Guid id, string sessionId, DateTimeOffset validUntil, IReadOnlyList<NewBankAccount> bankAccounts, Guid? renewsId, CancellationToken ct) =>
        db.InTransactionAsync<Result<Activated>>(async (conn, tx) =>
        {
            var now = time.GetUtcNow();
            if (await conn.ExecAsync(tx, "update bank_connections set state = 'active', secret = $3, valid_until = $4, next_run_at = null, updated_at = $5 where user_id = $1 and id = $2 and state = 'connecting'", ct,
                    userId, id, box.Seal("bank_connections", "secret", id, JsonSerializer.Serialize(new { session_id = sessionId })), validUntil, now) == 0) return Error.NotFound();
            foreach (var a in bankAccounts)
                await conn.ExecAsync(tx,
                    """
                    insert into bank_accounts (id, user_id, connection_id, identity, provider_uid, display_name, currency, cash_account_type, iban_token, iban_last4, holder_name)
                    values ($1, $2, $3, $4, $5, $6, $7, $8, $9, $10, $11) on conflict (connection_id, identity) do nothing
                    """, ct, Ids.New(), userId, id, a.Identity, a.Uid, a.DisplayName, a.Currency, a.CashAccountType, a.IbanToken, a.IbanLast4, a.Holder);
            var replaced = renewsId is { } old ? await RenewalMoveAsync(conn, tx, userId, id, old, now, ct) : null;
            await audit.AddAsync(conn, tx, userId, "bank.connected", id,
                new Dictionary<string, string> { ["provider"] = "enable_banking", ["accounts"] = bankAccounts.Count.ToString(), ["renewed"] = (replaced is not null).ToString() }, ct);
            return new Activated(replaced?.Session);
        }, ct);

    /// <summary>
    /// The move of a renewal (see <see cref="ActivateAsync"/>): what the old bank accounts know goes to the new ones with the same identity, the old
    /// connection is deleted, and the new one is due at once when it has an account to read. Null when the old connection is gone already: the new
    /// one is then a plain connect. Otherwise the session of the old one, for the caller to close.
    /// </summary>
    private async Task<(string? Session, bool Moved)?> RenewalMoveAsync(NpgsqlConnection conn, NpgsqlTransaction tx, Guid userId, Guid id, Guid old, DateTimeOffset now, CancellationToken ct)
    {
        byte[]? secret;
        await using (var find = conn.Cmd(tx, "select secret from bank_connections where user_id = $1 and id = $2 and state in ('active', 'failing', 'consent_ended') for update", userId, old))
        await using (var r = await find.ExecuteReaderAsync(ct))
        {
            if (!await r.ReadAsync(ct)) return null;
            secret = r.IsDBNull(0) ? null : r.GetFieldValue<byte[]>(0);
        }
        var carried = new List<(string Identity, Guid? AccountId, bool Sync, DateOnly? Latest, DateTimeOffset? Complete)>();
        await using (var read = conn.Cmd(tx,
            """
            select o.identity, o.account_id, o.sync, o.latest_booking_day, o.last_complete_at from bank_accounts o
            where o.user_id = $1 and o.connection_id = $3 and (o.account_id is not null or not o.sync)
              and exists (select 1 from bank_accounts n where n.user_id = $1 and n.connection_id = $2 and n.identity = o.identity)
            """, userId, id, old))
        await using (var r = await read.ExecuteReaderAsync(ct))
            while (await r.ReadAsync(ct))
                carried.Add((r.GetString(0), r.IsDBNull(1) ? null : r.GetGuid(1), r.GetBoolean(2), r.IsDBNull(3) ? null : r.GetFieldValue<DateOnly>(3), r.IsDBNull(4) ? null : r.Time(4)));
        // the old rows give up their accounts first: one account is filled by one bank account (the unique index)
        await conn.ExecAsync(tx, "update bank_accounts set account_id = null where user_id = $1 and connection_id = $2", ct, userId, old);
        foreach (var c in carried)
            await conn.ExecAsync(tx, "update bank_accounts set account_id = $4, sync = $5, latest_booking_day = $6, last_complete_at = $7 where user_id = $1 and connection_id = $2 and identity = $3", ct,
                userId, id, c.Identity, c.AccountId, c.Sync, c.Latest, c.Complete);
        var moved = carried.Any(c => c.AccountId is not null && c.Sync);
        if (moved) await conn.ExecAsync(tx, "update bank_connections set next_run_at = $3 where user_id = $1 and id = $2", ct, userId, id, now);
        await conn.ExecAsync(tx, "delete from bank_connections where user_id = $1 and id = $2", ct, userId, old);
        return (secret is not null && box.Open("bank_connections", "secret", old, secret) is { } json ? SessionOf(json) : null, moved);
    }

    private static string? SessionOf(string json)
    {
        using var doc = JsonDocument.Parse(json);
        return doc.RootElement.TryGetProperty("session_id", out var s) ? s.GetString() : null;
    }

    // ---- reading

    public const string ConnectionColumns = "id, provider, institution, country, psu_type, state, valid_until, next_run_at, rest_until, failures, error_code, last_ok_at";

    /// <summary>
    /// The person's connections, oldest first, page by page (LIST-01): ids are UUID version 7, so the id alone is the cursor. One that is only being
    /// made, or is being removed, is not theirs to see.
    /// </summary>
    public async Task<Page<BankConnection>> ListAsync(Guid userId, PageRequest page, CancellationToken ct)
    {
        Guid? after = Cursor.TryDecode(page.Cursor, 1, out var parts) && Guid.TryParse(parts[0], out var id) ? id : null;
        var rows = await LoadAsync(userId, null, after, page.Limit + 1, ct);
        return Page<BankConnection>.From(rows, page.Limit, c => Cursor.Encode(c.Id.ToString()));
    }

    public async Task<BankConnection?> FindAsync(Guid userId, Guid id, CancellationToken ct) => (await LoadAsync(userId, id, null, 1, ct)).FirstOrDefault();

    /// <summary>The bank accounts of connections of the person (<c>$2</c> the connections' ids), the way <see cref="ReadAccount"/> reads them; <c>ReadBanks</c> asks for them in its one batch.</summary>
    public const string AccountsSql = "select connection_id, id, display_name, iban_last4, currency, account_id, sync from bank_accounts where user_id = $1 and connection_id = any($2) order by display_name, id";

    public static (Guid Connection, BankAccountView Account) ReadAccount(NpgsqlDataReader r) =>
        (r.GetGuid(0), new BankAccountView(r.GetGuid(1), r.GetString(2), r.TextOrNull(3), r.TextOrNull(4), r.IsDBNull(5) ? null : r.GetGuid(5), r.GetBoolean(6)));

    /// <summary>The connections of the person that are theirs to see: not one that is only being made, nor one being removed.</summary>
    public const string ListSql = $"select {ConnectionColumns} from bank_connections where user_id = $1 and state not in ('connecting','removed') order by id limit 50";

    private async Task<List<BankConnection>> LoadAsync(Guid userId, Guid? only, Guid? after, int limit, CancellationToken ct)
    {
        var connections = await db.QueryAsync(
            $"""
             select {ConnectionColumns} from bank_connections
             where user_id = $1 and state not in ('connecting','removed') and ($2::uuid is null or id = $2) and ($3::uuid is null or id > $3) order by id limit $4
             """, ReadConnection, ct, userId, only, after, limit);
        var ids = connections.Select(c => c.Id).ToArray();
        var accounts = (await db.QueryAsync(AccountsSql, ReadAccount, ct, userId, ids)).ToLookup(x => x.Connection, x => x.Account);
        return [.. connections.Select(c => c with { Accounts = [.. accounts[c.Id]] })];
    }

    public static BankConnection ReadConnection(NpgsqlDataReader r) => new(r.GetGuid(0), r.GetString(1), r.GetString(2), r.GetString(3), r.GetString(4), r.GetString(5),
        r.IsDBNull(6) ? null : r.Time(6), r.IsDBNull(7) ? null : r.Time(7), r.IsDBNull(8) ? null : r.Time(8), r.GetInt32(9), r.TextOrNull(10), r.IsDBNull(11) ? null : r.Time(11), []);

    // ---- the choice

    /// <summary>
    /// Applies the person's choice for the bank accounts of a connection, all or nothing: <c>new</c> makes an account of Finanzen for the bank account,
    /// <c>existing</c> links an account of the person's own that has no bank link and <b>no bookings</b> (a sync applies without asking, and a file's rows
    /// have other keys, so a bank read into an account with history would double it silently), <c>skip</c> keeps the row and reads nothing of it. Then
    /// the connection is due at once (the caller wakes the runner).
    /// </summary>
    public async Task<Result> ChooseAsync(Guid userId, Guid connectionId, IReadOnlyList<AccountChoice> choices, bool keepIban, CancellationToken ct)
    {
        var group = (await groups.DefaultAsync(userId, ct)).Id;
        await using var conn = await db.OpenConnectionAsync(ct);
        await using var tx = await conn.BeginTransactionAsync(ct);
        (string Institution, string Provider)? found = null;
        await using (var find = conn.Cmd(tx, "select institution, provider from bank_connections where user_id = $1 and id = $2 and state not in ('connecting','removed') for update", userId, connectionId))
        await using (var r = await find.ExecuteReaderAsync(ct))
            if (await r.ReadAsync(ct)) found = (r.GetString(0), r.GetString(1));
        if (found is null) return Error.NotFound();
        var (institution, provider) = found.Value;
        foreach (var choice in choices)
            // a refusal leaves without a commit: nothing of the earlier choices stays
            if (await ApplyChoiceAsync(conn, tx, userId, connectionId, institution, provider, group, choice, ct) is { } refused) return refused;
        if (keepIban)
        {
            var taken = new Finance.Logic.ConnDb(conn, tx);
            foreach (var id in await taken.QueryAsync("select account_id from bank_accounts where user_id = $1 and connection_id = $2 and id = any($3) and account_id is not null", r => r.GetGuid(0), ct, userId, connectionId, choices.Select(c => c.BankAccountId).ToArray()))
                await AccountNumbers.KeepAsync(taken, userId, id, true, time.GetUtcNow(), ct);
        }
        await conn.ExecAsync(tx,
            """
            update bank_connections set next_run_at = $3, updated_at = $3 where user_id = $1 and id = $2 and state = 'active'
              and exists (select 1 from bank_accounts where user_id = $1 and connection_id = $2 and account_id is not null and sync)
            """, ct, userId, connectionId, time.GetUtcNow());
        await tx.CommitAsync(ct);
        return Result.Success;
    }

    /// <summary>The bank accounts of the person's live connections, turned on or not (the import offers both, ARCHITECTURE 6.1).</summary>
    public Task<List<BankAccountOffer>> OffersAsync(Guid userId, CancellationToken ct) =>
        db.QueryAsync(
            """
            select b.id, b.connection_id, c.provider, c.institution, b.display_name, b.currency, b.iban_last4, b.account_id
            from bank_accounts b join bank_connections c on c.user_id = b.user_id and c.id = b.connection_id
            where b.user_id = $1 and c.state not in ('connecting','removed') order by c.institution, b.display_name, b.id
            """, r => new BankAccountOffer(r.GetGuid(0), r.GetGuid(1), r.GetString(2), r.GetString(3), r.GetString(4), r.TextOrNull(5), r.TextOrNull(6), r.IsDBNull(7) ? null : r.GetGuid(7)), ct, userId);

    /// <summary>
    /// Turns a bank account on as an account made now (<paramref name="accountId"/>, the id an import planned for), inside the caller's transaction, with the currency the file states when the bank states none. The
    /// same steps as the person's own choice "new"; the connection is due at once. A refusal (already on, no currency) writes nothing.
    /// </summary>
    public async Task<Error?> TurnOnAsync(NpgsqlConnection conn, NpgsqlTransaction tx, Guid userId, Guid bankAccountId, Guid accountId, string kind, string currency, Guid groupId, CancellationToken ct)
    {
        (Guid Connection, string Institution, string Provider)? found = null;
        await using (var find = conn.Cmd(tx,
            """
            select c.id, c.institution, c.provider from bank_accounts b join bank_connections c on c.user_id = b.user_id and c.id = b.connection_id
            where b.user_id = $1 and b.id = $2 and c.state not in ('connecting','removed') for update of c
            """, userId, bankAccountId))
        await using (var r = await find.ExecuteReaderAsync(ct))
            if (await r.ReadAsync(ct)) found = (r.GetGuid(0), r.GetString(1), r.GetString(2));
        if (found is null) return Error.NotFound();
        var (connection, institution, provider) = found.Value;
        if (await ApplyChoiceAsync(conn, tx, userId, connection, institution, provider, groupId, new AccountChoice(bankAccountId, "new", null, currency, accountId, kind), ct) is { } refused) return refused;
        await conn.ExecAsync(tx, "update bank_connections set next_run_at = $3, updated_at = $3 where user_id = $1 and id = $2 and state = 'active'", ct, userId, connection, time.GetUtcNow());
        return null;
    }

    /// <summary>Whether an account made from a file may be the bank account: the same kind where the bank says one, and the same account number where both are known (a card's account is known by its contract, which the bank does not name).</summary>
    public static bool Continues(string? bankType, byte[]? bankToken, string kind, byte[]? token) =>
        (bankType is null || EbData.KindOf(bankType) is var said && (said == "other" || said == kind))
        && (kind == "credit_card" || bankToken is null || token is null || bankToken.AsSpan().SequenceEqual(token));

    private async Task<Error?> ApplyChoiceAsync(NpgsqlConnection conn, NpgsqlTransaction tx, Guid userId, Guid connectionId, string institution, string provider, Guid group, AccountChoice choice, CancellationToken ct)
    {
        (string Name, string? Currency, string? Type, byte[]? Token, string? Last4, Guid? Linked) bank;
        await using (var find = conn.Cmd(tx, "select display_name, currency, cash_account_type, iban_token, iban_last4, account_id from bank_accounts where user_id = $1 and connection_id = $2 and id = $3 for update",
            userId, connectionId, choice.BankAccountId))
        await using (var r = await find.ExecuteReaderAsync(ct))
        {
            if (!await r.ReadAsync(ct)) return Error.NotFound();
            bank = (r.GetString(0), r.TextOrNull(1), r.TextOrNull(2), r.IsDBNull(3) ? null : r.GetFieldValue<byte[]>(3), r.TextOrNull(4), r.IsDBNull(5) ? null : r.GetGuid(5));
        }
        if (choice.Choice == "skip")
        {
            await conn.ExecAsync(tx, "update bank_accounts set sync = false where user_id = $1 and id = $2", ct, userId, choice.BankAccountId);
            return null;
        }
        if (bank.Linked is not null) return Error.Conflict("bank.already_linked", "This bank account already fills an account.");
        Guid target;
        if (choice.Choice == "new")
        {
            // never a guess: the bank's own currency, else the one the person picked (a 3-letter upper-case code); with neither nothing is made
            var currency = bank.Currency ?? (choice.Currency is { Length: 3 } picked && picked.All(char.IsAsciiLetterUpper) ? picked : null);
            if (currency is null) return Error.Conflict("bank.currency_unknown", "The bank states no currency for this account, so no account can be made for it.");
            target = choice.NewId ?? Ids.New();
            await accounts.AddFromBankAsync(conn, tx, userId, target, group, bank.Name, institution, choice.Kind ?? EbData.KindOf(bank.Type), currency, bank.Token, bank.Last4, provider, ct);
            if (bank.Currency is null) await conn.ExecAsync(tx, "update bank_accounts set currency = $3 where user_id = $1 and id = $2 and currency is null", ct, userId, choice.BankAccountId, currency);
        }
        else
        {
            target = choice.AccountId!.Value;
            await conn.ExecAsync(tx, AccountLock.Sql, ct, target);
            string? currency = null, source = null, kind = null;
            byte[]? token = null;
            await using (var find = conn.Cmd(tx, "select currency, source, kind, iban_token from accounts where user_id = $1 and id = $2", userId, target))
            await using (var r = await find.ExecuteReaderAsync(ct))
                if (await r.ReadAsync(ct)) (currency, source, kind, token) = (r.GetString(0), r.GetString(1), r.GetString(2), r.IsDBNull(3) ? null : r.GetFieldValue<byte[]>(3));
            if (currency is null) return Error.NotFound();
            // the page only offers accounts of the bank account's currency; the server holds to it too, or rows would be booked in a wrong currency (BANKS-3)
            if (bank.Currency is not null && !string.Equals(bank.Currency, currency.Trim(), StringComparison.OrdinalIgnoreCase))
                return Error.Conflict("bank.currency_mismatch", "This account has another currency than the bank account.");
            if ((bool)(await conn.Cmd(tx, "select exists (select 1 from bookings where user_id = $1 and account_id = $2)", userId, target).ExecuteScalarAsync(ct))!)
            {
                // an account a file made goes on with the bank: what both have is recognised when it is read
                if (source != "file") return Error.Conflict("bank.account_has_bookings", "An account that has bookings cannot be filled by a bank: its rows would be read twice.");
                if (!Continues(bank.Type, bank.Token, kind!, token))
                    return Error.Conflict("bank.account_mismatch", "This account is of another kind or another account number than the bank account.");
            }
            if ((bool)(await conn.Cmd(tx, "select exists (select 1 from bank_accounts where user_id = $1 and account_id = $2)", userId, target).ExecuteScalarAsync(ct))!)
                return Error.Conflict("bank.account_taken", "Another bank account already fills this account.");
        }
        await conn.ExecAsync(tx, "update bank_accounts set account_id = $3, sync = true where user_id = $1 and id = $2", ct, userId, choice.BankAccountId, target);
        return null;
    }

    // ---- removing

    /// <summary>
    /// Marks a connection removed. Its accounts and bookings stay (deleting data is the account's own action); the runner closes the session at the bank
    /// and then deletes the row (6.8). Not found for one that is only being made, or already removed.
    /// </summary>
    public Task<Result> MarkRemovedAsync(Guid userId, Guid id, CancellationToken ct) =>
        db.InTransactionAsync<Result>(async (conn, tx) =>
        {
            var provider = (string?)await conn.Cmd(tx, "update bank_connections set state = 'removed', next_run_at = null, updated_at = $3 where user_id = $1 and id = $2 and state not in ('connecting','removed') returning provider",
                userId, id, time.GetUtcNow()).ExecuteScalarAsync(ct);
            if (provider is null) return Error.NotFound();
            // FinTS has no consent at the bank to close (6.9): the row goes at once, with its sealed login and PIN
            if (provider == "fints") await conn.ExecAsync(tx, "delete from bank_connections where user_id = $1 and id = $2", ct, userId, id);
            await audit.AddAsync(conn, tx, userId, "bank.removed", id, new Dictionary<string, string> { ["provider"] = provider }, ct);
            return Result.Success;
        }, ct);

    /// <summary>The connections waiting for their session to be closed, and since when. The runner's own question: it has no person, and only learns whose row to work on.</summary>
    public Task<List<(Guid UserId, Guid Id, DateTimeOffset Since)>> RemovedAsync(CancellationToken ct) =>
        db.QueryAsync("select user_id, id, updated_at from bank_connections where state = 'removed' order by updated_at", r => (r.GetGuid(0), r.GetGuid(1), r.Time(2)), ct);

    /// <summary>The session of a connection, opened. Null when it has none, or it does not open.</summary>
    public async Task<string?> SessionIdAsync(Guid userId, Guid id, CancellationToken ct)
    {
        var secret = await db.ScalarAsync<byte[]>("select secret from bank_connections where user_id = $1 and id = $2", ct, userId, id);
        return secret is not null && box.Open("bank_connections", "secret", id, secret) is { } json ? SessionOf(json) : null;
    }

    public Task<int> DeleteRemovedAsync(Guid userId, Guid id, CancellationToken ct) =>
        db.ExecAsync("delete from bank_connections where user_id = $1 and id = $2 and state = 'removed'", ct, userId, id);

    // ---- housekeeping and health (the runner's jobs; none of them has a person)

    /// <summary>
    /// Deletes the states of connect attempts a day after they were used or ran out, the connections that were only being made and have no state
    /// and no session left, and a FinTS attempt that has waited a day for a TAN. Like the base's purge of sessions, it works on time alone and reads no content of anybody.
    /// </summary>
    public async Task PurgeCallbacksAsync(CancellationToken ct)
    {
        await ExpireStaleConnectingAsync(ct);
        var before = time.GetUtcNow() - CallbackKept;
        await db.ExecAsync("delete from bank_callbacks where used_at < $1 or expires_at < $1", ct, before);
        await db.ExecAsync("delete from bank_connections c where c.state = 'connecting' and c.secret is null and not exists (select 1 from bank_callbacks b where b.connection_id = c.id)", ct);
        // a FinTS attempt waits for a TAN, not for a callback: one nobody answered for a day goes with its sealed login and PIN
        await db.ExecAsync("delete from bank_connections where provider = 'fints' and state = 'connecting' and updated_at < $1", ct, before);
    }

    /// <summary>
    /// An Enable Banking attempt that was left at the bank (closed tab, refused redirect) is no connection once its sign-in has run out
    /// (<see cref="StateLifetime"/>): the row goes, with its state, and the audit says so. A row with a bank account, or whose state could still be used, stays.
    /// </summary>
    public async Task<int> ExpireStaleConnectingAsync(CancellationToken ct)
    {
        var now = time.GetUtcNow();
        return await db.InTransactionAsync(async (conn, tx) =>
        {
            var gone = new List<(Guid User, Guid Id)>();
            await using (var cmd = conn.Cmd(tx,
                """
                delete from bank_connections c where c.provider = 'enable_banking' and c.state = 'connecting' and c.created_at < $1
                  and not exists (select 1 from bank_accounts a where a.connection_id = c.id and a.user_id = c.user_id)
                  and not exists (select 1 from bank_callbacks b where b.connection_id = c.id and b.user_id = c.user_id and b.used_at is null and b.expires_at > $2)
                returning c.user_id, c.id
                """, now - StateLifetime, now))
            await using (var r = await cmd.ExecuteReaderAsync(ct))
                while (await r.ReadAsync(ct)) gone.Add((r.GetGuid(0), r.GetGuid(1)));
            foreach (var (user, id) in gone)
                await audit.AddAsync(conn, tx, user, "bank.connect_expired", id, new Dictionary<string, string> { ["provider"] = "enable_banking" }, ct);
            return gone.Count;
        }, ct);
    }

    /// <summary>Some connection keeps failing on its own (state <c>failing</c> with a time to try again): the installation, not the person, has a problem (6.3).</summary>
    public async Task<bool> AnyFailingAsync(CancellationToken ct) =>
        await db.ScalarAsync<bool>("select exists (select 1 from bank_connections where state = 'failing' and next_run_at is not null)", ct);
}
