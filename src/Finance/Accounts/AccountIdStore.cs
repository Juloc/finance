using Base.Accounts;
using Base.Data;
using Finance.Logic;
using Npgsql;

namespace Finance.Accounts;

/// <summary>An account a reference of a file points at, and how (the kind of id that matched).</summary>
public sealed record AccountMatch(Guid AccountId, string Via);

/// <summary>An active account as the name suggestion sees it (<c>Connection</c>: the bank connection that fills it, when one does).</summary>
public sealed record NamedAccount(Guid Id, string Name, string Institution, Guid? Connection = null, string? Currency = null);

/// <summary>
/// The identifications of the person's accounts (<c>account_ids</c>, migration 041): written by the bank sync, read by the import. Every statement names the owner (DATA-03).
/// A write is idempotent: the same id again changes nothing.
/// </summary>
public sealed class AccountIdStore(NpgsqlDataSource db, SecretBox box, TimeProvider time)
{
    /// <summary>Whether the ids of this bank account were never read from the bank (a refresh then asks for the details once).</summary>
    public async Task<bool> NeverReadAsync(Guid userId, Guid bankAccountId, CancellationToken ct = default) =>
        await db.ScalarAsync<bool>("select ids_read_at is null from bank_accounts where user_id = $1 and id = $2", ct, userId, bankAccountId);

    /// <summary>Keeps the ids of an account (the ones it has already stay), the whole number when the account keeps it (<see cref="AccountNumbers"/>), and, with a bank account, notes that they were read. Returns how many are new.</summary>
    public async Task<int> AddAsync(Guid userId, Guid accountId, Guid? bankAccountId, IReadOnlyList<AccountIdValue> ids, (string? Iban, string? Bic) whole = default, CancellationToken ct = default) =>
        await db.InTransactionAsync(async (conn, tx) =>
        {
            var (added, now) = (0, time.GetUtcNow());
            foreach (var id in ids)
                added += await conn.ExecAsync(tx,
                    "insert into account_ids (user_id, account_id, kind, token, last4, created_at) values ($1, $2, $3, $4, $5, $6) on conflict (account_id, token) do nothing",
                    ct, userId, accountId, id.Kind, id.Token, id.Last4, now);
            await AccountNumbers.WriteAsync(new ConnDb(conn, tx), box, userId, accountId, whole.Iban, whole.Bic, ct);
            if (bankAccountId is { } bank) await conn.ExecAsync(tx, "update bank_accounts set ids_read_at = $3 where user_id = $1 and id = $2", ct, userId, bank, now);
            return added;
        }, ct);

    /// <summary>
    /// For each wanted token (hex) the person's active accounts that carry it: by an id of <c>account_ids</c>, or by the IBAN token of the account itself.
    /// Returned as (token, account, kind of id).
    /// </summary>
    public async Task<List<(string Token, Guid AccountId, string Kind)>> FindAsync(Guid userId, string[] tokens, CancellationToken ct = default) =>
        await db.QueryAsync(
            """
            select encode(t.token, 'hex'), t.account_id, t.kind from account_ids t join accounts a on a.id = t.account_id and a.user_id = t.user_id
            where t.user_id = $1 and a.is_active and encode(t.token, 'hex') = any($2)
            union
            select encode(iban_token, 'hex'), id, 'iban' from accounts where user_id = $1 and is_active and iban_token is not null and encode(iban_token, 'hex') = any($2)
            """, r => (r.GetString(0), r.GetGuid(1), r.GetString(2)), ct, userId, tokens);

    /// <summary>The active accounts with their names, for the suggestion by name.</summary>
    public Task<List<NamedAccount>> NamedAsync(Guid userId, CancellationToken ct = default) =>
        db.QueryAsync("""
            select a.id, a.name, a.institution, (select b.connection_id from bank_accounts b where b.user_id = a.user_id and b.account_id = a.id limit 1), a.currency
            from accounts a where a.user_id = $1 and a.is_active order by a.id
            """, r => new NamedAccount(r.GetGuid(0), r.GetString(1), r.GetString(2), r.IsDBNull(3) ? null : r.GetGuid(3), r.GetString(4).Trim()), ct, userId);
}
