using System.Text.Json;
using Base.Accounts;
using Base.Core;
using Base.Data;
using Finance.Audit;
using Npgsql;

namespace Finance.Banks.FinTs;

/// <summary>A FinTS connection as a flow needs it: its state and what its secret holds (null when it does not open: the key changed or the row was moved).</summary>
public sealed record StoredFinTs(string State, FinTsSecret? Secret);

/// <summary>
/// What FinTS keeps in the database beside the shared tables (ARCHITECTURE 1.2, 6.9): the sealed secret of a connection and the depot reports. Every
/// statement names the owner (DATA-03) and the provider, so the id of an Enable Banking connection is "not found" here. The secret is sealed to its row
/// (<see cref="RowSecret"/>) and goes nowhere but into the client of the bank.
/// </summary>
public sealed class FinTsStore(NpgsqlDataSource db, SecretBox box, ContentMac mac, AppAuditStore audit, TimeProvider time)
{
    private const int KeptReports = 10;
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public async Task<StoredFinTs?> FindAsync(Guid userId, Guid id, CancellationToken ct)
    {
        var rows = await db.QueryAsync("select state, secret from bank_connections where user_id = $1 and id = $2 and provider = 'fints'",
            r => (State: r.GetString(0), Secret: r.IsDBNull(1) ? null : r.GetFieldValue<byte[]>(1)), ct, userId, id);
        if (rows.Count == 0) return null;
        FinTsSecret? secret = null;
        if (rows[0].Secret is { } bytes && box.Open("bank_connections", "secret", id, bytes) is { } json)
        {
            try { secret = JsonSerializer.Deserialize<FinTsSecret>(json, Json); }
            catch (JsonException) { /* a secret that does not read is a secret that is missing */ }
        }
        return new(rows[0].State, secret);
    }

    /// <summary>
    /// Makes the connection and its bank accounts, in one transaction. <paramref name="open"/> says the bank let the login in (<c>active</c>, nothing due
    /// before the person has chosen), otherwise it wants a TAN first and the connection is only being made (<c>connecting</c>). An attempt that was left
    /// open is replaced; a connection that exists is not (<c>bank.fints_exists</c>).
    /// </summary>
    public Task<Result<Guid>> AddConnectionAsync(Guid userId, FinTsSecret secret, bool open, IReadOnlyList<NewBankAccount> accounts, CancellationToken ct) =>
        db.InTransactionAsync<Result<Guid>>(async (conn, tx) =>
        {
            var (id, now) = (Ids.New(), time.GetUtcNow());
            await conn.ExecAsync(tx, "delete from bank_connections where user_id = $1 and provider = 'fints' and state = 'connecting'", ct, userId);
            if (await conn.ExecAsync(tx,
                    """
                    insert into bank_connections (id, user_id, provider, institution, country, psu_type, state, secret, created_at, updated_at)
                    values ($1, $2, 'fints', $3, 'DE', 'personal', $4, $5, $6, $6) on conflict (user_id) where provider = 'fints' do nothing
                    """, ct, id, userId, FinTsBanks.Default.Name, open ? "active" : "connecting", box.Seal("bank_connections", "secret", id, JsonSerializer.Serialize(secret, Json)), now) == 0)
                return Error.Conflict(FinTsFailure.Exists, "A FinTS bank is connected already.");
            foreach (var a in accounts)
                await conn.ExecAsync(tx,
                    """
                    insert into bank_accounts (id, user_id, connection_id, identity, provider_uid, display_name, currency, cash_account_type, iban_token, iban_last4)
                    values ($1, $2, $3, $4, '', $5, $6, $7, $8, $9) on conflict (connection_id, identity) do nothing
                    """, ct, Ids.New(), userId, id, a.Identity, a.DisplayName, a.Currency, a.CashAccountType, a.IbanToken, a.IbanLast4);
            await audit.AddAsync(conn, tx, userId, "bank.connected", id, new Dictionary<string, string> { ["provider"] = "fints", ["accounts"] = accounts.Count.ToString() }, ct);
            return id;
        }, ct);

    /// <summary>The secret only: the bank's data cache moved on, or a TAN was parked or dropped. The state is not touched.</summary>
    public Task<int> SaveSecretAsync(Guid userId, Guid id, FinTsSecret secret, CancellationToken ct) =>
        db.ExecAsync("update bank_connections set secret = $3, updated_at = $4 where user_id = $1 and id = $2 and provider = 'fints' and state <> 'removed'", ct,
            userId, id, box.Seal("bank_connections", "secret", id, JsonSerializer.Serialize(secret, Json)), time.GetUtcNow());

    /// <summary>
    /// The connection works again: the secret as given, the state <c>active</c>, no fault on record, and the next read at <paramref name="nextRunAt"/>
    /// (null: nothing is due, the person has to choose first). A TAN that was accepted, or a PIN that was changed.
    /// </summary>
    public Task<int> ActivateAsync(Guid userId, Guid id, FinTsSecret secret, DateTimeOffset? nextRunAt, CancellationToken ct) =>
        db.ExecAsync(
            "update bank_connections set secret = $3, state = 'active', next_run_at = $4, failures = 0, error_code = null, updated_at = $5 where user_id = $1 and id = $2 and provider = 'fints' and state <> 'removed'", ct,
            userId, id, box.Seal("bank_connections", "secret", id, JsonSerializer.Serialize(secret, Json)), nextRunAt, time.GetUtcNow());

    /// <summary>A fresh login of an existing connection waits for a TAN or an approval: the secret with the parked challenge, the state <c>tan_needed</c>, nothing due (the TAN page finishes it).</summary>
    public Task<int> ParkAsync(Guid userId, Guid id, FinTsSecret secret, CancellationToken ct) =>
        db.ExecAsync("update bank_connections set secret = $3, state = 'tan_needed', next_run_at = null, error_code = 'bank.tan_needed', updated_at = $4 where user_id = $1 and id = $2 and provider = 'fints' and state <> 'removed'", ct,
            userId, id, box.Seal("bank_connections", "secret", id, JsonSerializer.Serialize(secret, Json)), time.GetUtcNow());

    /// <summary>The connection needs a person, and nothing is due: a wrong PIN, a locked access.</summary>
    public Task<int> SetFailingAsync(Guid userId, Guid id, string errorCode, CancellationToken ct) =>
        db.ExecAsync("update bank_connections set state = 'failing', next_run_at = null, error_code = $3, updated_at = $4 where user_id = $1 and id = $2 and provider = 'fints' and state <> 'removed'", ct,
            userId, id, errorCode, time.GetUtcNow());

    /// <summary>Whether the person has a FinTS bank already (one that is only being made does not count: it is replaced).</summary>
    public Task<bool> ExistsAsync(Guid userId, CancellationToken ct) =>
        db.ScalarAsync<bool>("select exists (select 1 from bank_connections where user_id = $1 and provider = 'fints' and state <> 'connecting')", ct, userId);

    /// <summary>A connect that came to nothing (the TAN was refused or cancelled while the connection was only being made): it goes, with its secret.</summary>
    public Task<int> DeleteConnectingAsync(Guid userId, Guid id, CancellationToken ct) =>
        db.ExecAsync("delete from bank_connections where user_id = $1 and id = $2 and provider = 'fints' and state = 'connecting'", ct, userId, id);

    /// <summary>Records a change of the PIN in the audit, never the PIN.</summary>
    public Task AuditPinChangedAsync(Guid userId, Guid id, CancellationToken ct) =>
        db.InTransactionAsync(async (conn, tx) => await audit.AddAsync(conn, tx, userId, "bank.fints_pin_changed", id, null, ct), ct);

    // ---- depot reports

    /// <summary>
    /// Keeps a report as the bank sent it, sealed, once per content (the same report again only moves its time), and the last 10 of the account
    /// (ARCHITECTURE 6.9). Nothing reads it before the investments milestone, and nothing derives a holding from it here (1.1).
    /// </summary>
    public Task AddRawReportAsync(Guid userId, Guid accountId, string body, CancellationToken ct) =>
        db.InTransactionAsync(async (conn, tx) =>
        {
            var id = Ids.New();
            await conn.ExecAsync(tx,
                """
                insert into bank_raw_reports (id, user_id, account_id, kind, body, body_mac, captured_at) values ($1, $2, $3, 'mt535', $4, $5, $6)
                on conflict (account_id, body_mac) do update set captured_at = excluded.captured_at
                """, ct, id, userId, accountId, box.Seal("bank_raw_reports", "body", id, body), mac.Of(body), time.GetUtcNow());
            await conn.ExecAsync(tx,
                """
                delete from bank_raw_reports where user_id = $1 and account_id = $2
                  and id not in (select id from bank_raw_reports where user_id = $1 and account_id = $2 order by captured_at desc, id desc limit $3)
                """, ct, userId, accountId, KeptReports);
        }, ct);

    /// <summary>A depot report the depot module has not read yet: whose it is, which depot account, when it was captured, and the report itself (opened).</summary>
    public sealed record UnreadReport(Guid UserId, Guid Id, Guid AccountId, DateTimeOffset CapturedAt, string? Body);

    /// <summary>
    /// The oldest reports nobody has read yet, over all people (ARCHITECTURE 15.4: the depot module reads through this store and the bank module never knows the depot). A report that does not open (the key
    /// changed) comes with no body and is marked read by the caller like any other, so it does not fail at every tick.
    /// </summary>
    public async Task<List<UnreadReport>> NextUnreadReportsAsync(int limit, CancellationToken ct)
    {
        var rows = await db.QueryAsync("select user_id, id, account_id, captured_at, body from bank_raw_reports where read_at is null and not access_halted(user_id) order by captured_at, id limit $1",
            r => (UserId: r.GetGuid(0), Id: r.GetGuid(1), AccountId: r.GetGuid(2), At: r.Time(3), Body: r.GetFieldValue<byte[]>(4)), ct, limit);
        return [.. rows.Select(r => new UnreadReport(r.UserId, r.Id, r.AccountId, r.At, box.Open("bank_raw_reports", "body", r.Id, r.Body)))];
    }

    /// <summary>
    /// The depot job has read the report; it stays for the last-10 rule. Inside the transaction of the snapshot. <paramref name="problem"/> is <c>empty</c> (it named no holding the job could use) or
    /// <c>unreadable</c> (it did not open or parse): no snapshot was made from it, and <see cref="DepotsWithUnreadReportAsync"/> says so until a later one is.
    /// </summary>
    public static Task MarkReadAsync(NpgsqlConnection conn, NpgsqlTransaction tx, Guid userId, Guid reportId, DateTimeOffset at, string? problem, CancellationToken ct) =>
        conn.ExecAsync(tx, "update bank_raw_reports set read_at = $3, read_problem = $4 where user_id = $1 and id = $2", ct, userId, reportId, at, problem);

    /// <summary>The depot accounts of a person whose newest report gave no snapshot and no snapshot is newer than it: what the bank said last could not be used, so the depot's value is not known to be complete.</summary>
    public async Task<HashSet<Guid>> DepotsWithUnreadReportAsync(Guid userId, CancellationToken ct) =>
        [.. await db.QueryAsync(
            """
            select r.account_id from bank_raw_reports r
            where r.user_id = $1 and r.read_problem is not null
              and r.captured_at = (select max(x.captured_at) from bank_raw_reports x where x.user_id = r.user_id and x.account_id = r.account_id)
              and not exists (select 1 from depot_snapshots s where s.user_id = r.user_id and s.account_id = r.account_id and s.captured_at >= r.captured_at)
            """, r => r.GetGuid(0), ct, userId)];
}
