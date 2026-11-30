using Base.Data;
using Npgsql;

namespace Finance.Transfers;

/// <summary>What a confirmed transfer taught: this counterparty on this account, in this direction, goes to <see cref="TargetAccountId"/> (null: to an account that is not kept here).</summary>
public sealed record TransferRule(Guid Id, Guid AccountId, string CounterpartyNorm, string Direction, Guid? TargetAccountId, DateTimeOffset UpdatedAt);

/// <summary>
/// The memory of the transfers a person confirmed (ARCHITECTURE 13.2, FullWorth #146): one rule per account, counterparty and direction, the younger decision
/// replacing the older. A rule with no target marks later bookings as transfers by itself (<see cref="Categories.AssignmentContext"/>); one with a target lets a
/// pair that both legs' rules agree on link by itself, even when its days are further apart. Every statement names the owner (DATA-03).
/// </summary>
public sealed class TransferRuleStore(NpgsqlDataSource db)
{
    public Task<List<TransferRule>> ListAsync(Guid userId, CancellationToken ct = default) =>
        db.QueryAsync("select id, account_id, counterparty_norm, direction, target_account_id, updated_at from transfer_rules where user_id = $1 order by updated_at desc, id",
            r => new TransferRule(r.GetGuid(0), r.GetGuid(1), r.GetString(2), r.GetString(3), r.IsDBNull(4) ? null : r.GetGuid(4), r.Time(5)), ct, userId);

    public async Task<bool> DeleteAsync(Guid userId, Guid id, CancellationToken ct = default) =>
        await db.ExecAsync("delete from transfer_rules where user_id = $1 and id = $2", ct, userId, id) > 0;

    /// <summary>The rules as the assignment and the detection read them, loaded once.</summary>
    public static async Task<Dictionary<(Guid Account, string Counterparty, bool Income), Guid?>> LoadMemoryAsync(NpgsqlConnection conn, NpgsqlTransaction? tx, Guid userId, CancellationToken ct)
    {
        var memory = new Dictionary<(Guid, string, bool), Guid?>();
        await using var cmd = conn.Cmd(tx, "select account_id, counterparty_norm, direction, target_account_id from transfer_rules where user_id = $1", userId);
        await using var r = await cmd.ExecuteReaderAsync(ct);
        while (await r.ReadAsync(ct)) memory[(r.GetGuid(0), r.GetString(1), r.GetString(2) == "in")] = r.IsDBNull(3) ? null : r.GetGuid(3);
        return memory;
    }

    /// <summary>Remembers a decision: the younger replaces the older. Nothing is written for a booking without a counterparty text to remember it by.</summary>
    public static async Task RememberAsync(NpgsqlConnection conn, NpgsqlTransaction tx, Guid userId, Guid accountId, string counterpartyNorm, decimal amount, Guid? target, DateTimeOffset now, CancellationToken ct)
    {
        if (counterpartyNorm.Length == 0 || amount == 0) return;
        await conn.ExecAsync(tx,
            """
            insert into transfer_rules (id, user_id, account_id, counterparty_norm, direction, target_account_id, updated_at) values ($1, $2, $3, $4, $5, $6, $7)
            on conflict (user_id, account_id, counterparty_norm, direction) do update set target_account_id = excluded.target_account_id, updated_at = excluded.updated_at
            """, ct, Base.Core.Ids.New(), userId, accountId, counterpartyNorm, amount > 0 ? "in" : "out", target, now);
    }

    public static Task ForgetAsync(NpgsqlConnection conn, NpgsqlTransaction tx, Guid userId, Guid accountId, string counterpartyNorm, decimal amount, CancellationToken ct) =>
        conn.ExecAsync(tx, "delete from transfer_rules where user_id = $1 and account_id = $2 and counterparty_norm = $3 and direction = $4", ct, userId, accountId, counterpartyNorm, amount > 0 ? "in" : "out");
}
