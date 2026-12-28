using Base.Data;

namespace Finance.Free;

/// <summary>One transfer between two of the person's own accounts as it was booked: from where, to where and how much (above 0).</summary>
public sealed record FreeTransferRow(Guid From, Guid To, string Name, DateOnly Day, decimal Amount, string Currency);

/// <summary>A transfer that is made month by month, and the day it is expected next.</summary>
public sealed record FreeTransfer(Guid From, Guid To, string Name, DateOnly Day, decimal Amount, string Currency);

/// <summary>
/// The standing orders between the person's own accounts. They are no contract (money that only moves is no spending), so the plan does not know them; "Frei" takes off what goes to an account that is not for spending. Pure after the one statement.
/// </summary>
public static class FreeTransfers
{
    /// <summary>How often it was made, how far apart, and how many days it may be late (a weekend, a holiday) before it is seen as stopped.</summary>
    public const int Least = 3, ShortestGap = 25, LongestGap = 37, LateDays = 5, LookBack = 130;

    private const string RowsSql =
        """
        select b.account_id, o.account_id, a.name, b.day, -b.amount, b.currency
        from bookings b join bookings o on o.user_id = b.user_id and o.transfer_id = b.transfer_id and o.account_id <> b.account_id join accounts a on a.user_id = o.user_id and a.id = o.account_id
        where b.user_id = $1 and b.transfer_id is not null and b.status = 'booked' and b.amount < 0 and b.day between $2 and $3
        """;

    public static SqlBatch.Rows<FreeTransferRow> Add(SqlBatch batch, Guid userId, DateOnly today) =>
        batch.Add(RowsSql, r => new FreeTransferRow(r.GetGuid(0), r.GetGuid(1), r.GetString(2), r.GetFieldValue<DateOnly>(3), r.GetDecimal(4), r.GetString(5)), userId, today.AddDays(-LookBack), today);

    /// <summary>What is expected next: the same amount between the same two accounts, month by month, at least <see cref="Least"/> times up to now.</summary>
    public static IReadOnlyList<FreeTransfer> Next(IEnumerable<FreeTransferRow> rows, DateOnly today)
    {
        var found = new List<FreeTransfer>();
        foreach (var g in rows.GroupBy(r => (r.From, r.To, r.Amount, r.Currency)))
        {
            var days = g.Select(r => r.Day).Distinct().OrderDescending().ToList();
            var times = 1;
            while (times < days.Count && days[times - 1].DayNumber - days[times].DayNumber is >= ShortestGap and <= LongestGap) times++;
            if (times < Least) continue;
            var next = days[0].AddMonths(1);
            if (next < today.AddDays(-LateDays)) continue;
            found.Add(new(g.Key.From, g.Key.To, g.First().Name, next < today ? today : next, g.Key.Amount, g.Key.Currency));
        }
        return found;
    }
}
