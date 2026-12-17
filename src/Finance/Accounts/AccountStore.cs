using Base.Core;
using Base.Data;
using Finance.Audit;
using Finance.Balances;
using Npgsql;

namespace Finance.Accounts;

public sealed record Account(
    Guid Id, Guid? GroupId, string Kind, string Name, string Institution, string Currency, string? IbanLast4, string Source,
    bool IsActive, bool InNetWorth, Guid? CountsAsId, DateTimeOffset CreatedAt, DateTimeOffset UpdatedAt);

/// <summary>What the person sets on an account. A sync never writes these (owner fields, ARCHITECTURE 0); kind and institution only change on a manual account.</summary>
/// <param name="Iban">The account's reference, typed in clear once and turned into a token and its last four characters at once (never stored): null leaves it as it is, empty clears it. A bank's account keeps the reference its bank gave.</param>
public sealed record AccountFields(string Name, string Kind, string Institution, Guid GroupId, bool InNetWorth, Guid? CountsAsId, string? Iban = null);

/// <summary>
/// The accounts of a person. Every statement names the owner (DATA-03), and a group or a "counts as" account of somebody else is refused by the
/// composite keys of the table, so it ends as "not found", exactly like an id that does not exist.
/// </summary>
public sealed class AccountStore(NpgsqlDataSource db, AppAuditStore audit, IbanToken tokens, TimeProvider time)
{
    public static readonly string[] Kinds = ["current", "savings", "credit_card", "wallet", "cash", "depot", "loan", "other"];

    internal const string Columns = "id, group_id, kind, name, institution, currency, iban_last4, source, is_active, in_net_worth, counts_as_id, created_at, updated_at";

    internal static Account Read(NpgsqlDataReader r) => new(
        r.GetGuid(0), r.IsDBNull(1) ? null : r.GetGuid(1), r.GetString(2), r.GetString(3), r.GetString(4), r.GetString(5), r.TextOrNull(6), r.GetString(7),
        r.GetBoolean(8), r.GetBoolean(9), r.IsDBNull(10) ? null : r.GetGuid(10), r.Time(11), r.Time(12));

    /// <summary>
    /// The accounts of the person, hidden ones too (the page shows those as a group of their own), page by page in the order they were made
    /// (LIST-01): ids are UUID version 7, so the id alone is the cursor. The page sorts them into their groups itself.
    /// </summary>
    public async Task<Page<Account>> ListAsync(Guid userId, PageRequest page, CancellationToken ct = default)
    {
        Guid? after = Cursor.TryDecode(page.Cursor, out var id) ? id : null;
        var rows = await db.QueryAsync($"select {Columns} from accounts where user_id = $1 and ($2::uuid is null or id > $2) order by id limit $3", Read, ct, userId, after, page.Limit + 1);
        return Page<Account>.From(rows, page.Limit, a => Cursor.Encode(a.Id));
    }

    /// <summary>Every account of the person, page after page (a person has a short list; used by what adds them up).</summary>
    public async Task<List<Account>> AllAsync(Guid userId, CancellationToken ct = default)
    {
        var all = new List<Account>();
        string? cursor = null;
        do
        {
            var page = await ListAsync(userId, PageRequest.From(PageRequest.MaxLimit, cursor), ct);
            all.AddRange(page.Items);
            cursor = page.Next;
        } while (cursor is not null);
        return all;
    }

    public Task<Account?> FindAsync(Guid userId, Guid id, CancellationToken ct = default) =>
        db.FirstAsync($"select {Columns} from accounts where user_id = $1 and id = $2", Read, ct, userId, id);

    /// <summary>
    /// The accounts a balance history adds up: the one named, whatever its state, else every account that is not hidden and is declared in
    /// <paramref name="currency"/> (without exchange rates only the same currency can be added, ARCHITECTURE 1.1).
    /// </summary>
    public Task<List<Guid>> ScopeAsync(Guid userId, Guid? accountId, string currency, CancellationToken ct = default) =>
        db.QueryAsync("select id from accounts where user_id = $1 and currency = $2 and (($3::uuid is not null and id = $3) or ($3 is null and is_active))",
            r => r.GetGuid(0), ct, userId, currency, accountId);

    /// <summary>The token and the last four characters of a typed reference; both null for none.</summary>
    internal static (byte[]? Token, string? Last4) Reference(IbanToken tokens, string? typed)
    {
        if (string.IsNullOrWhiteSpace(typed)) return (null, null);
        var normal = IbanToken.Normalise(typed);
        return (Convert.FromHexString(tokens.Of(typed)), normal.Length >= 4 ? normal[^4..] : null);
    }

    /// <summary>The change and the figures the account holds now, in ONE transaction: the answer is what the account is after the change, never a mixture of two moments.</summary>
    public async Task<Result<(Account Account, List<Balance> Latest)>> UpdateAsync(Guid userId, Guid id, AccountFields f, CancellationToken ct = default)
    {
        try
        {
            return await db.InTransactionAsync<Result<(Account, List<Balance>)>>(async (conn, tx) =>
            {
                var reference = Reference(tokens, f.Iban);
                Account account;
                await using (var update = conn.Cmd(tx,
                    $"""
                     update accounts set name = $3, group_id = $4, in_net_worth = $5, counts_as_id = $6,
                       kind = case when source = 'manual' then $7 else kind end,
                       institution = case when source = 'manual' then $8 else institution end,
                       iban_token = case when $10 and source in ('manual', 'file') then $11 else iban_token end,
                       iban_last4 = case when $10 and source in ('manual', 'file') then $12 else iban_last4 end,
                       updated_at = $9
                     where user_id = $1 and id = $2 returning {Columns}
                     """, userId, id, f.Name, f.GroupId, f.InNetWorth, f.CountsAsId, f.Kind, f.Institution, time.GetUtcNow(), f.Iban is not null, reference.Token, reference.Last4))
                await using (var r = await update.ExecuteReaderAsync(ct))
                {
                    if (!await r.ReadAsync(ct)) return Error.NotFound();
                    account = Read(r);
                }
                var latest = new List<Balance>();
                await using var figures = conn.Cmd(tx,
                    $"""
                     select {BalanceStore.Columns} from balances b where b.user_id = $1 and b.account_id = $2
                       and (b.account_id, b.currency, b.as_of) in (select account_id, currency, max(as_of) from balances where user_id = $1 and account_id = $2 group by account_id, currency)
                     """, userId, id);
                await using (var r = await figures.ExecuteReaderAsync(ct))
                    while (await r.ReadAsync(ct)) latest.Add(BalanceStore.Read(r));
                return (account, latest);
            }, ct);
        }
        catch (PostgresException e) when (e.SqlState == PostgresErrorCodes.ForeignKeyViolation) { return Error.NotFound(); }
    }

    /// <summary>
    /// An account a file named and nobody had yet, made by the apply of its import inside the import's transaction, with the id its plan was made
    /// for (ARCHITECTURE 3.3): its file keys were computed with that id. It lands in the default group, as every new account does.
    /// </summary>
    public async Task AddFromFileAsync(NpgsqlConnection conn, NpgsqlTransaction tx, Guid userId, Guid id, Guid groupId, string name, string currency, string? ibanLast4, byte[]? ibanToken, CancellationToken ct, string kind = "current", string institution = "")
    {
        var now = time.GetUtcNow();
        if (!Kinds.Contains(kind)) kind = "current";
        await conn.ExecAsync(tx,
            """
            insert into accounts (id, user_id, group_id, kind, name, institution, currency, iban_last4, iban_token, source, created_at, updated_at)
            values ($1, $2, $3, $9, $4, $10, $5, $6, $8, 'file', $7, $7)
            """, ct, id, userId, groupId, name, currency, ibanLast4, now, ibanToken, kind, institution);
        await audit.AddAsync(conn, tx, userId, "account.created", id, new Dictionary<string, string> { ["kind"] = kind, ["source"] = "file" }, ct);
    }

    /// <summary>
    /// An account a person chose to have made for a bank account (ARCHITECTURE 6.1, "new"), inside the choice's transaction. It lands in the default
    /// group; its name is what the bank calls the account, which the person can change at once, and a sync never does (owner field).
    /// </summary>
    public async Task AddFromBankAsync(NpgsqlConnection conn, NpgsqlTransaction tx, Guid userId, Guid id, Guid groupId, string name, string institution, string kind, string currency,
        byte[]? ibanToken, string? ibanLast4, string source, CancellationToken ct)
    {
        var now = time.GetUtcNow();
        await conn.ExecAsync(tx,
            """
            insert into accounts (id, user_id, group_id, kind, name, institution, currency, iban_token, iban_last4, source, created_at, updated_at)
            values ($1, $2, $3, $4, $5, $6, $7, $8, $9, $11, $10, $10)
            """, ct, id, userId, groupId, kind, name, institution, currency, ibanToken, ibanLast4, now, source);
        await audit.AddAsync(conn, tx, userId, "account.created", id, new Dictionary<string, string> { ["kind"] = kind, ["source"] = source }, ct);
    }

    /// <summary>A file that names its account's reference gives an account of the person (manual or from a file) that has none the reference it needs to be found as the other leg of a transfer; one that has one keeps it.</summary>
    public Task<int> SetReferenceIfMissingAsync(NpgsqlConnection conn, NpgsqlTransaction tx, Guid userId, Guid id, byte[] token, string last4, CancellationToken ct) =>
        conn.ExecAsync(tx, "update accounts set iban_token = coalesce(iban_token, $3), iban_last4 = coalesce(iban_last4, $4) where user_id = $1 and id = $2 and source in ('manual', 'file')", ct, userId, id, token, last4);

    /// <summary>Whether a budget's scope names the account: it is then neither deleted nor taken out of the scope by a rollback (that would widen the budget to every account).</summary>
    public async Task<bool> InBudgetScopeAsync(NpgsqlConnection conn, NpgsqlTransaction? tx, Guid userId, Guid id, CancellationToken ct) =>
        (bool)(await conn.Cmd(tx, "select exists (select 1 from budget_accounts where user_id = $1 and account_id = $2)", userId, id).ExecuteScalarAsync(ct))!;

    /// <summary>Deletes an account an import made once its rollback left nothing on it (no booking, no balance); one with anything on it stays, and so does one that a budget's scope names (it then stays empty).</summary>
    public async Task<bool> DeleteIfEmptyAsync(NpgsqlConnection conn, NpgsqlTransaction tx, Guid userId, Guid id, CancellationToken ct)
    {
        await using var delete = conn.Cmd(tx,
            """
            delete from accounts a where a.user_id = $1 and a.id = $2
              and not exists (select 1 from bookings b where b.user_id = $1 and b.account_id = a.id)
              and not exists (select 1 from balances x where x.user_id = $1 and x.account_id = a.id)
              and not exists (select 1 from budget_accounts s where s.user_id = $1 and s.account_id = a.id)
            returning a.kind
            """, userId, id);
        if (await delete.ExecuteScalarAsync(ct) is not string kind) return false;
        await audit.AddAsync(conn, tx, userId, "account.deleted", id, new Dictionary<string, string> { ["kind"] = kind }, ct);
        return true;
    }
}
