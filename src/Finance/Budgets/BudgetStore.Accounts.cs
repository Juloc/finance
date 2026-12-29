using System.Text.Json;
using Base.Core;
using Base.Data;
using Finance.Accounts;
using Finance.Logic;

namespace Finance.Budgets;

/// <summary>The accounts of several budgets at once, with the way back: what each had is kept in the person's settings (the last such change only).</summary>
public sealed partial class BudgetStore
{
    private const string BeforeKey = "budget.accounts_before";

    private sealed record Before(long At, Dictionary<Guid, Guid[]> Accounts);

    /// <summary>Gives every one of the budgets these accounts (none: all accounts). Gives what <see cref="UndoAccountsAsync"/> takes it back with. A budget or account of somebody else is "not found", an account that is not in use is refused.</summary>
    public async Task<Result<long>> SetAccountsAsync(IWriteDb db, Guid userId, Guid[] budgets, Guid[] accounts, CancellationToken ct = default)
    {
        (budgets, accounts) = ([.. budgets.Distinct()], [.. accounts.Distinct()]);
        await PersonLock.TakeAsync(db, userId, ct);
        if ((await db.QueryAsync("select count(*) from budgets where user_id = $1 and id = any($2)", r => r.GetInt64(0), ct, userId, budgets))[0] != budgets.Length) return Error.NotFound();
        if (!await ScopeOwnedAsync(db, userId, BudgetScope.Everything with { Accounts = accounts }, ct)) return Error.NotFound();
        if ((await db.QueryAsync("select count(*) from accounts where user_id = $1 and is_active and id = any($2)", r => r.GetInt64(0), ct, userId, accounts))[0] != accounts.Length)
        {
            var v = new Validator();
            v.Fail("accounts", Validator.NotValid);
            return v.Error!;
        }
        var had = await db.QueryAsync("select budget_id, account_id from budget_accounts where user_id = $1 and budget_id = any($2)", r => (Budget: r.GetGuid(0), Account: r.GetGuid(1)), ct, userId, budgets);
        var at = DateTimeOffset.UnixEpoch.AddTicks((time.GetUtcNow() - DateTimeOffset.UnixEpoch).Ticks / 10 * 10);      // what the database keeps: microseconds
        var stamp = (at - DateTimeOffset.UnixEpoch).Ticks / 10;
        foreach (var budget in budgets) await WriteAccountsAsync(db, userId, budget, accounts, at, ct);
        var before = new Before(stamp, budgets.ToDictionary(b => b, b => had.Where(x => x.Budget == b).Select(x => x.Account).ToArray()));
        await db.ExecAsync("insert into user_settings (user_id, key, value) values ($1, $2, $3::text::jsonb) on conflict (user_id, key) do update set value = excluded.value, updated_at = now()", ct, userId, BeforeKey, JsonSerializer.Serialize(before));
        return stamp;
    }

    /// <summary>Puts the accounts back that the change of this stamp replaced, within a day. A budget that was changed since stays as it is. Gives how many are back.</summary>
    public async Task<int> UndoAccountsAsync(IWriteDb db, Guid userId, long made, CancellationToken ct = default)
    {
        var now = time.GetUtcNow();
        await PersonLock.TakeAsync(db, userId, ct);
        var kept = await db.QueryAsync("select value::text from user_settings where user_id = $1 and key = $2", r => r.GetString(0), ct, userId, BeforeKey);
        if (kept is not [var json] || JsonSerializer.Deserialize<Before>(json) is not { } before || before.At != made) return 0;
        var at = DateTimeOffset.UnixEpoch.AddTicks(made * 10);
        if (now - at > TimeSpan.FromDays(1)) return 0;
        var back = 0;
        foreach (var (budget, had) in before.Accounts)
        {
            if ((await db.QueryAsync("select id from budgets where user_id = $1 and id = $2 and updated_at = $3 for update", r => r.GetGuid(0), ct, userId, budget, at)).Count == 0) continue;
            var still = await db.QueryAsync("select id from accounts where user_id = $1 and id = any($2)", r => r.GetGuid(0), ct, userId, had);
            // all of its accounts are gone: giving it none would widen it to every account
            if (had.Length > 0 && still.Count == 0) continue;
            await WriteAccountsAsync(db, userId, budget, [.. still], now, ct);
            back++;
        }
        await db.ExecAsync("delete from user_settings where user_id = $1 and key = $2", ct, userId, BeforeKey);
        return back;
    }

    private static async Task WriteAccountsAsync(IWriteDb db, Guid userId, Guid budget, Guid[] accounts, DateTimeOffset at, CancellationToken ct)
    {
        await db.ExecAsync("delete from budget_accounts where user_id = $1 and budget_id = $2", ct, userId, budget);
        foreach (var account in accounts) await db.ExecAsync("insert into budget_accounts (user_id, budget_id, account_id) values ($1, $2, $3)", ct, userId, budget, account);
        await db.ExecAsync("update budgets set updated_at = $3 where user_id = $1 and id = $2", ct, userId, budget, at);
    }
}
