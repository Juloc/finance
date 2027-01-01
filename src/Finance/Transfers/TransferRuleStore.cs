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
public static class TransferRuleStore
{
    /// <summary>The rules as the assignment and the detection read them, loaded once.</summary>
    internal const string MemorySql = "select account_id, counterparty_norm, direction, target_account_id from transfer_rules where user_id = $1 and answer is distinct from 'no'";

    /// <summary>The same for the assignment, which marks a booking by a rule without a target: an answer "it is" marks too, whatever its target.</summary>
    private const string MarksSql = "select account_id, counterparty_norm, direction, case when answer = 'marks' then null else target_account_id end from transfer_rules where user_id = $1 and answer is distinct from 'no'";

    internal static (Guid Account, string Counterparty, bool Income, Guid? Target) ReadMemory(NpgsqlDataReader r) => (r.GetGuid(0), r.GetString(1), r.GetString(2) == "in", r.IsDBNull(3) ? null : r.GetGuid(3));

    public static async Task<Dictionary<(Guid Account, string Counterparty, bool Income), Guid?>> LoadMemoryAsync(Finance.Logic.IWriteDb db, Guid userId, CancellationToken ct)
    {
        var memory = new Dictionary<(Guid, string, bool), Guid?>();
        foreach (var (account, counterparty, income, target) in await db.QueryAsync(MemorySql, ReadMemory, ct, userId))
            memory[(account, counterparty, income)] = target;
        return memory;
    }

    /// <summary>What the assignment marks by (the assigner of an import or a sync): a rule without a target, and every answer "it is a transfer".</summary>
    public static async Task<Dictionary<(Guid Account, string Counterparty, bool Income), Guid?>> LoadMarksAsync(Finance.Logic.IWriteDb db, Guid userId, CancellationToken ct)
    {
        var memory = new Dictionary<(Guid, string, bool), Guid?>();
        foreach (var (account, counterparty, income, target) in await db.QueryAsync(MarksSql, ReadMemory, ct, userId))
            memory[(account, counterparty, income)] = target;
        return memory;
    }

    /// <summary>The same on a connection and transaction a store opened itself.</summary>
    public static Task<Dictionary<(Guid Account, string Counterparty, bool Income), Guid?>> LoadMemoryAsync(NpgsqlConnection conn, NpgsqlTransaction? tx, Guid userId, CancellationToken ct) =>
        LoadMemoryAsync(new Finance.Logic.ConnDb(conn, tx), userId, ct);
}
