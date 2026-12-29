using Base.Core;
using Base.Data;
using Finance.Loans;

namespace Finance.Overview;

/// <summary>
/// What the loan payments of the counted rows repay (ARCHITECTURE 15.12): by booking, the principal that is saving and no spending, from the same <see cref="LoanSplitBook"/> and the same switch as the analysis and Start, so the total of
/// an overview is the figure that links to it. One trip; every statement names the person.
/// </summary>
public static class OverviewRepaid
{
    public static readonly IReadOnlyDictionary<Guid, decimal> None = new Dictionary<Guid, decimal>();

    /// <summary>Only the counted rows that can hold money going out can hold a loan payment.</summary>
    public static bool CanHold(Finance.Bookings.BookingsQuery q) => q.Counted && q.Direction != "in";

    public static async Task<IReadOnlyDictionary<Guid, decimal>> LoadAsync(SqlScope sql, Guid userId, DateOnly? from, DateOnly? to, CancellationToken ct)
    {
        var batch = sql.Batch();
        var setting = batch.Add("select value::text from user_settings where user_id = $1 and key = $2", r => r.GetString(0), userId, LoanSettings.Split);
        var (loans, figures) = LoanStore.Add(batch, userId);
        var payments = batch.Add(
            """
            select id, contract_id, day, amount from bookings
            where user_id = $1 and status = 'booked' and amount < 0 and day is not null and contract_id in (select contract_id from loans where user_id = $1 and contract_id is not null)
              and ($2::date is null or day >= $2) and ($3::date is null or day <= $3)
            """, r => (Id: r.GetGuid(0), Contract: r.GetGuid(1), Day: r.GetFieldValue<DateOnly>(2), Amount: r.GetDecimal(3)), userId, from, to);
        await batch.RunAsync(ct);
        if (payments.Items.Count == 0 || !LoanSettings.On(setting.Items.ToDictionary(_ => LoanSettings.Split))) return None;
        var book = LoanStore.SplitBookOf(loans.Items, figures.Items);
        var repaid = new Dictionary<Guid, decimal>();
        foreach (var p in payments.Items)
            if (book.Of(p.Contract, p.Day, p.Amount) is { Principal: > 0 } part) repaid[p.Id] = part.Principal;
        return repaid;
    }
}
