using Base.Core;
using Base.Data;

namespace Finance.Goals;

/// <summary>A booking on a savings account of the person, as Sparziele reads it.</summary>
public sealed record SavingsBooking(Guid Id, DateOnly Day, decimal Amount, string Currency, string Counterparty, string Account);

/// <summary>One month of the savings accounts: its first day and what they gained (negative: they lost).</summary>
public sealed record SavingsMonth(DateOnly Month, decimal Net);

/// <summary>
/// What the savings accounts of one currency did: the last <see cref="SavingsAccounts.Months"/> months (the current one last), what came in a month on average over the last three closed months
/// (null when nothing was booked in them) and the newest money that came in. Which of it belongs to which goal nobody has said, so it is never shared out.
/// </summary>
public sealed record SavingsFigures(string Currency, IReadOnlyList<SavingsMonth> ByMonth, decimal? PerMonth, IReadOnlyList<SavingsBooking> Latest);

/// <summary>The money on accounts of the kind <c>savings</c>, one statement naming the person (DATA-03).</summary>
public static class SavingsAccounts
{
    public const int Months = 6, Closed = 3, Newest = 4;

    public static DateOnly From(DateOnly today) => new DateOnly(today.Year, today.Month, 1).AddMonths(1 - Months);

    public static SqlBatch.Rows<SavingsBooking> Add(SqlBatch batch, Guid userId, DateOnly today) => batch.Add(
        """
        select b.id, b.day, b.amount, b.currency, b.counterparty, a.name from bookings b join accounts a on a.user_id = $1 and a.id = b.account_id
        where b.user_id = $1 and a.kind = 'savings' and a.is_active and b.status = 'booked' and b.day between $2 and $3 order by b.day desc, b.id desc
        """, r => new SavingsBooking(r.GetGuid(0), r.GetFieldValue<DateOnly>(1), r.GetDecimal(2), r.GetString(3), r.GetString(4), r.GetString(5)), userId, From(today), today);

    public static List<SavingsFigures> Of(IReadOnlyList<SavingsBooking> rows, DateOnly today)
    {
        var first = new DateOnly(today.Year, today.Month, 1);
        return [.. rows.GroupBy(r => r.Currency).Select(g =>
        {
            var months = Enumerable.Range(0, Months).Select(i => From(today).AddMonths(i)).Select(m => new SavingsMonth(m, g.Where(r => r.Day >= m && r.Day < m.AddMonths(1)).Sum(r => r.Amount))).ToList();
            var closed = g.Any(r => r.Day >= first.AddMonths(-Closed) && r.Day < first);
            var average = closed ? Math.Round(g.Where(r => r.Day >= first.AddMonths(-Closed) && r.Day < first).Sum(r => r.Amount) / Closed, Money.Digits(g.Key), MidpointRounding.AwayFromZero) : (decimal?)null;
            return new SavingsFigures(g.Key, months, average, [.. g.Where(r => r.Amount > 0).Take(Newest)]);
        })];
    }
}
