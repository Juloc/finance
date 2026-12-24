using Base.Core;
using Base.Data;

namespace Finance.Goals;

/// <summary>A booking on a savings account of the person, as Sparziele reads it.</summary>
public sealed record SavingsBooking(DateOnly Day, decimal Amount, string Currency);

/// <summary>What came onto the savings accounts of one currency a month, the average of the last closed months (null when nothing was booked in them).</summary>
public sealed record SavingsFigures(string Currency, decimal? PerMonth);

/// <summary>The money on accounts of the kind <c>savings</c>, one statement naming the person (DATA-03).</summary>
public static class SavingsAccounts
{
    public const int Closed = 3;

    public static SqlBatch.Rows<SavingsBooking> Add(SqlBatch batch, Guid userId, DateOnly today)
    {
        var first = new DateOnly(today.Year, today.Month, 1);
        return batch.Add(
            """
            select b.day, b.amount, b.currency from bookings b join accounts a on a.user_id = $1 and a.id = b.account_id
            where b.user_id = $1 and a.kind = 'savings' and a.is_active and b.status = 'booked' and b.day >= $2 and b.day < $3
            """, r => new SavingsBooking(r.GetFieldValue<DateOnly>(0), r.GetDecimal(1), r.GetString(2)), userId, first.AddMonths(-Closed), first);
    }

    public static List<SavingsFigures> Of(IReadOnlyList<SavingsBooking> rows, DateOnly today)
    {
        var first = new DateOnly(today.Year, today.Month, 1);
        return [.. rows.GroupBy(r => r.Currency).Select(g =>
        {
            var closed = g.Where(r => r.Day >= first.AddMonths(-Closed) && r.Day < first).ToList();
            return new SavingsFigures(g.Key, closed.Count == 0 ? null : Math.Round(closed.Sum(r => r.Amount) / Closed, Money.Digits(g.Key), MidpointRounding.AwayFromZero));
        })];
    }
}
