using Base.Core;
using Base.Service;
using Finance.Accounts;
using Finance.Bookings;
using Finance.Budgets;

namespace Finance.Services;

/// <summary>The booking the page has already read: what the figures around it are asked for.</summary>
public sealed record BookingAroundQuery(Guid Id, Guid AccountId, DateOnly? Day, string Currency, bool Booked);

/// <summary>
/// What stands around one booking: the last digits of its account, the budget it counts toward with its figures, and the balance of the account at the end of its day (<paramref name="Alone"/>: no other booked row of the account
/// has that day, so it is the balance right after this one). Each is null when it cannot be known.
/// </summary>
public sealed record BookingAround(string? Last4, BudgetRow? Budget, DayBalance? After, bool Alone, BookingDto? Named);

/// <summary>Only the person's own rows. The names of its category and merchant (one trip), one trip for the account and the balance, two for what the booking counts toward and two for that budget's figures.</summary>
[NoTool("only feeds the page of a booking")]
public sealed class ReadBookingAround(BudgetStore budgets) : Service<BookingAroundQuery, BookingAround>
{
    public override ServiceInfo Info => new(Op.Read, FinanzenHost.Perm.Read);

    protected override async ValueTask<Result<BookingAround>> Run(Call<BookingAroundQuery> c)
    {
        var q = c.In;
        var batch = c.Sql.Batch();
        var last4 = batch.Add("select iban_last4 from accounts where user_id = $1 and id = $2", r => r.IsDBNull(0) ? null : r.GetString(0), c.UserId, q.AccountId);
        var others = q.Day is { } on && q.Booked
            ? batch.Add("select count(*) from bookings where user_id = $1 and account_id = $2 and day = $3 and status = 'booked' and id <> $4", r => r.GetInt64(0), c.UserId, q.AccountId, on, q.Id) : null;
        var ends = q.Day is { } day && q.Booked ? DayEnds.AddTo(batch, c.UserId, q.AccountId, q.Currency, [day]) : null;
        await batch.RunAsync(c.Ct);
        var end = ends?.Compose(q.Currency) is [var only] && only is { Amount: not null, Complete: true } ? only : null;
        BudgetRow? budget = null;
        if (q.Booked && await budgets.CountsTowardAsync(c.Sql, c.UserId, q.Id, c.Ct) is [var hit, ..])
            budget = await budgets.GetAsync(c.Sql, c.UserId, hit.Id, q.Day, c.Ct);
        var named = await BookingsRead.ByIdsAsync(c.Sql, c.UserId, [q.Id], PageRequest.From(1, null), c.Ct);
        return new BookingAround(last4.Items.FirstOrDefault(), budget, end, others is { Items: [0, ..] }, named.Items.Count > 0 ? named.Items[0] : null);
    }
}
