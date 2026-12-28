using Base.Core;
using Base.Data;
using Finance.Audit;
using Finance.Balances;
using Npgsql;

namespace Finance.Accounts;

/// <summary>
/// What changes the accounts and their groups, inside the transaction of a write service (<c>c.Tx</c>: one call, one transaction, so a change and its audit row are one commit). Every statement names the owner (DATA-03);
/// a group, a "counts as" account or an account of somebody else is refused by the composite keys and ends as "not found". The reads of Konten are <see cref="AccountsRead"/>.
/// </summary>
public static class AccountsWrite
{
    /// <summary>The default group, made now if the person has none. Two requests at once make one: the unique index decides.</summary>
    public static async ValueTask<AccountGroup> DefaultGroupAsync(SqlTx tx, Guid userId, CancellationToken ct)
    {
        await tx.ExecAsync("insert into account_groups (id, user_id, name, sort, is_default) values ($1, $2, '', 0, true) on conflict (user_id) where is_default do nothing", ct, Ids.New(), userId);
        return (await tx.QueryAsync($"select {AccountGroupStore.Columns} from account_groups where user_id = $1 and is_default", AccountGroupStore.Read, ct, userId))[0];
    }

    /// <summary>A new group goes to the end; the person's default group is made first if there is none yet, so the first group made is never the only one.</summary>
    public static async ValueTask<AccountGroup> CreateGroupAsync(SqlTx tx, Guid userId, string name, CancellationToken ct)
    {
        await DefaultGroupAsync(tx, userId, ct);
        return (await tx.QueryAsync(
            $"insert into account_groups (id, user_id, name, sort) values ($1, $2, $3, coalesce((select max(sort) from account_groups where user_id = $2), 0) + 1) returning {AccountGroupStore.Columns}",
            AccountGroupStore.Read, ct, Ids.New(), userId, name))[0];
    }

    public static async ValueTask<AccountGroup?> RenameGroupAsync(SqlTx tx, Guid userId, Guid id, string name, CancellationToken ct) =>
        (await tx.QueryAsync($"update account_groups set name = $3 where user_id = $1 and id = $2 returning {AccountGroupStore.Columns}", AccountGroupStore.Read, ct, userId, id, name)).FirstOrDefault();

    /// <summary>Deletes a group that is not the default one. Its accounts move to the default group in the same transaction, so none is left without a group.</summary>
    public static async ValueTask<Result> DeleteGroupAsync(SqlTx tx, Guid userId, Guid id, CancellationToken ct)
    {
        var fallback = await DefaultGroupAsync(tx, userId, ct);
        var found = await tx.QueryAsync("select is_default from account_groups where user_id = $1 and id = $2 for update", r => r.GetBoolean(0), ct, userId, id);
        if (found.Count == 0) return Error.NotFound();
        if (found[0]) return Error.Conflict("group.default", "The default group cannot be deleted.");
        await tx.ExecAsync("update accounts set group_id = $3 where user_id = $1 and group_id = $2", ct, userId, id, fallback.Id);
        await tx.ExecAsync("delete from account_groups where user_id = $1 and id = $2", ct, userId, id);
        return Result.Success;
    }

    /// <summary>The change and the figures the account holds now, in one transaction: the answer is what the account is after the change, never a mixture of two moments.</summary>
    public static async ValueTask<Result<(Account Account, List<Balance> Latest)>> UpdateAsync(SqlTx tx, TimeProvider time, IbanToken tokens, Guid userId, Guid id, AccountFields f, CancellationToken ct)
    {
        var (token, last4) = AccountStore.Reference(tokens, f.Iban);
        try
        {
            var changed = await tx.QueryAsync(
                $"""
                 update accounts set name = $3, group_id = $4, in_net_worth = coalesce($5, in_net_worth), counts_as_id = $6,
                   kind = case when source = 'manual' then $7 when kind not in ('depot', 'loan') then coalesce($13, kind) else kind end,
                   kind_set = kind_set or (source <> 'manual' and kind not in ('depot', 'loan') and coalesce($13 <> kind, false)),
                   institution = case when source = 'manual' then $8 else institution end,
                   iban_token = case when $10 and source in ('manual', 'file') then $11 else iban_token end,
                   iban_last4 = case when $10 and source in ('manual', 'file') then $12 else iban_last4 end,
                   updated_at = $9
                 where user_id = $1 and id = $2 returning {AccountStore.Columns}
                 """, AccountStore.Read, ct, userId, id, f.Name, f.GroupId, f.InNetWorth, f.CountsAsId, f.Kind, f.Institution, time.GetUtcNow(), f.Iban is not null, token, last4, f.OwnKind);
            if (changed.Count == 0) return Error.NotFound();
            var latest = await tx.QueryAsync(
                $"""
                 select {BalanceStore.Columns} from balances b where b.user_id = $1 and b.account_id = $2
                   and (b.account_id, b.currency, b.as_of) in (select account_id, currency, max(as_of) from balances where user_id = $1 and account_id = $2 group by account_id, currency)
                 """, BalanceStore.Read, ct, userId, id);
            return (changed[0], latest);
        }
        catch (PostgresException e) when (e.SqlState == PostgresErrorCodes.ForeignKeyViolation) { return Error.NotFound(); }
    }

    public static async ValueTask<Result<Account>> CreateManualAsync(SqlTx tx, AppAuditStore audit, TimeProvider time, IbanToken tokens, Guid userId, AccountFields f, string currency, CancellationToken ct)
    {
        var (token, last4) = AccountStore.Reference(tokens, f.Iban);
        try
        {
            var made = (await tx.QueryAsync(
                $"""
                 insert into accounts (id, user_id, group_id, kind, name, institution, currency, source, in_net_worth, counts_as_id, iban_token, iban_last4, created_at, updated_at, in_sum)
                 values ($1, $2, $3, $4, $5, $6, $7, 'manual', $8, $9, $11, $12, $10, $10, $13) returning {AccountStore.Columns}
                 """, AccountStore.Read, ct, Ids.New(), userId, f.GroupId, f.Kind, f.Name, f.Institution, currency, f.InNetWorth ?? true, f.CountsAsId, time.GetUtcNow(), token, last4, AccountStore.StartsInSum(f.Kind)))[0];
            await audit.AddAsync(tx, userId, "account.created", made.Id, new Dictionary<string, string> { ["kind"] = made.Kind, ["source"] = made.Source }, ct);
            return made;
        }
        catch (PostgresException e) when (e.SqlState == PostgresErrorCodes.ForeignKeyViolation) { return Error.NotFound(); }
    }

    /// <summary>Hides an account or shows it again (owner field). A hidden account keeps everything and can still be given a balance.</summary>
    public static async ValueTask<Account?> SetActiveAsync(SqlTx tx, TimeProvider time, Guid userId, Guid id, bool active, CancellationToken ct) =>
        (await tx.QueryAsync($"update accounts set is_active = $3, updated_at = $4 where user_id = $1 and id = $2 returning {AccountStore.Columns}", AccountStore.Read, ct, userId, id, active, time.GetUtcNow())).FirstOrDefault();

    /// <summary>Counts an account in the sum on top of Konten or leaves it out (owner field). The net worth has its own field and does not move.</summary>
    /// <summary>Whether the account counts in one of the figures (<see cref="AccountCounting"/>); a figure that does not exist is refused before.</summary>
    public static async ValueTask<Account?> SetCountsAsync(SqlTx tx, TimeProvider time, Guid userId, Guid id, string column, bool on, CancellationToken ct) =>
        (await tx.QueryAsync($"update accounts set {column} = $3, updated_at = $4 where user_id = $1 and id = $2 returning {AccountStore.Columns}", AccountStore.Read, ct, userId, id, on, time.GetUtcNow())).FirstOrDefault();

    /// <summary>The same for several accounts at once; how many of them are the person's.</summary>
    public static async ValueTask<int> SetCountsAsync(SqlTx tx, TimeProvider time, Guid userId, Guid[] ids, string column, bool on, CancellationToken ct) =>
        await tx.ExecAsync($"update accounts set {column} = $3, updated_at = $4 where user_id = $1 and id = any($2)", ct, userId, ids, on, time.GetUtcNow());

    public static async ValueTask<Account?> SetInSumAsync(SqlTx tx, TimeProvider time, Guid userId, Guid id, bool inSum, CancellationToken ct) =>
        (await tx.QueryAsync($"update accounts set in_sum = $3, updated_at = $4 where user_id = $1 and id = $2 returning {AccountStore.Columns}", AccountStore.Read, ct, userId, id, inSum, time.GetUtcNow())).FirstOrDefault();

    /// <summary>
    /// Deletes a manual account that has no bookings and that no budget's scope names (<c>account.in_use</c>). An account that came from a file or a bank is hidden instead, and one with bookings keeps
    /// them: deleting would take history with it that no import brings back.
    /// </summary>
    public static async ValueTask<Result> DeleteManualAsync(SqlTx tx, AppAuditStore audit, Guid userId, Guid id, CancellationToken ct)
    {
        // the shares first, then the account: a person who may change the account holds his share row and then writes to the account, so taking them in this order cannot make two wait for each other
        var guests = await tx.QueryAsync("select s.person_id from account_shares s join accounts a on a.id = s.account_id where a.user_id = $1 and s.account_id = $2 order by s.person_id for update of s", r => r.GetGuid(0), ct, userId, id);
        // the lock first, the question about bookings after it: a booking added meanwhile is then seen, never deleted along with the account
        var found = await tx.QueryAsync("select kind, source from accounts where user_id = $1 and id = $2 for update", r => (Kind: r.GetString(0), Source: r.GetString(1)), ct, userId, id);
        if (found.Count == 0) return Error.NotFound();
        if (found[0].Source != "manual") return Error.Conflict("account.not_manual", "Only a manual account can be deleted; hide this one instead.");
        if ((await tx.QueryAsync("select exists (select 1 from bookings where user_id = $1 and account_id = $2)", r => r.GetBoolean(0), ct, userId, id))[0]) return Error.Conflict("account.has_bookings", "An account with bookings cannot be deleted.");
        if ((await tx.QueryAsync("select exists (select 1 from budget_accounts where user_id = $1 and account_id = $2)", r => r.GetBoolean(0), ct, userId, id))[0]) return Error.Conflict("account.in_use", "The account is in the scope of a budget.");
        await tx.ExecAsync("delete from accounts where user_id = $1 and id = $2", ct, userId, id);
        // the cascade took the shares with it: each one is taken back in both histories, like a revoke (ARCHITECTURE 17.10)
        foreach (var guest in guests)
        {
            await audit.AddAsync(tx, userId, "share.revoked", id, new Dictionary<string, string> { ["person"] = guest.ToString() }, ct);
            await audit.AddAsync(tx, guest, "share.revoked", id, new Dictionary<string, string> { ["owner"] = userId.ToString() }, ct);
        }
        await audit.AddAsync(tx, userId, "account.deleted", id, new Dictionary<string, string> { ["kind"] = found[0].Kind }, ct);
        return Result.Success;
    }

    /// <summary>A figure the person entered. An account of somebody else is not found: the composite key refuses it, whatever the id.</summary>
    public static async ValueTask<Result<Finance.Balances.Balance>> AddBalanceAsync(SqlTx tx, TimeProvider time, Guid userId, Guid accountId, Money money, DateOnly asOf, string note, CancellationToken ct)
    {
        try
        {
            return (await tx.QueryAsync(
                $"insert into balances (id, user_id, account_id, amount, currency, type, source, as_of, note, captured_at) values ($1, $2, $3, $4, $5, $6, 'manual', $7, $8, $9) returning {Finance.Balances.BalanceStore.Columns}",
                Finance.Balances.BalanceStore.Read, ct, Ids.New(), userId, accountId, money.Amount, money.Currency, Finance.Balances.CurrentBalance.Entered, asOf, note, time.GetUtcNow()))[0];
        }
        catch (PostgresException e) when (e.SqlState == PostgresErrorCodes.ForeignKeyViolation) { return Error.NotFound(); }
    }
}
