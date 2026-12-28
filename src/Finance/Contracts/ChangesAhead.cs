using Base.Core;
using Base.Data;
using Finance.Logic;

namespace Finance.Contracts;

/// <summary>What a person knows of a contract's future: from <see cref="Day"/> it costs <see cref="Amount"/> and/or is paid from <see cref="AccountId"/>; what is empty stays as it is (ARCHITECTURE 14.14).</summary>
public sealed record ChangeAhead(Guid Id, Guid ContractId, DateOnly Day, decimal? Amount, Guid? AccountId);

/// <summary>A change ahead as the page and an AI see it, the amount as text.</summary>
public sealed record ChangeAheadRow(Guid Id, DateOnly Day, string? Amount, Guid? AccountId);

/// <summary>
/// The changes of a contract that are still to come (ARCHITECTURE 14.14). <see cref="On"/> is the one rule that says what a contract costs on a day and which account pays it: the expected payments, the fixed costs of the months ahead, the budgets and
/// the forecast ask it. The contract itself keeps the amount of today, and with it the cost of a year, until the daily job makes the change.
/// </summary>
public static class ChangesAhead
{
    /// <summary>So many changes ahead one contract can have: a contract with a price for every month of two years.</summary>
    public const int MaxPerContract = 24;

    /// <summary>The amount and the account of a contract on <paramref name="day"/>: those of today, with every change up to that day applied in the order of the days.</summary>
    public static (decimal Amount, Guid? AccountId) On(decimal amount, Guid? accountId, IEnumerable<ChangeAhead> ahead, DateOnly day)
    {
        foreach (var change in ahead.Where(a => a.Day <= day).OrderBy(a => a.Day)) (amount, accountId) = (change.Amount ?? amount, change.AccountId ?? accountId);
        return (amount, accountId);
    }

    internal const string Columns = "id, contract_id, day, amount, account_id";

    internal static ChangeAhead Read(Npgsql.NpgsqlDataReader r) => new(r.GetGuid(0), r.GetGuid(1), r.GetFieldValue<DateOnly>(2), r.IsDBNull(3) ? null : r.GetDecimal(3), r.IsDBNull(4) ? null : r.GetGuid(4));

    internal static SqlBatch.Rows<ChangeAhead> AddAll(SqlBatch batch, Guid userId) => batch.Add($"select {Columns} from contract_changes_ahead where user_id = $1 order by contract_id, day", Read, userId);

    internal static async Task<List<ChangeAhead>> OfAsync(IWriteDb db, Guid userId, Guid contract, CancellationToken ct) =>
        await db.QueryAsync($"select {Columns} from contract_changes_ahead where user_id = $1 and contract_id = $2 order by day", Read, ct, userId, contract);
}
