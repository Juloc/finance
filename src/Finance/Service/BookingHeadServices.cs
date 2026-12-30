using Base.Core;
using Base.Data;
using Base.Service;
using Finance.Accounts;
using Finance.Bookings;

namespace Finance.Services;

/// <summary>What the head of the list is asked for: the accounts looked at (none: all) and the first day of the month shown.</summary>
public sealed record BookingHeadQuery(Guid[]? Accounts, DateOnly Month);

/// <summary>One account a key of the head names.</summary>
public sealed record HeadAccount(Guid Id, AccountFace Face);

/// <summary>The money of the accounts looked at today (null: they have none together), what came in and went out in the month up to today, and the balance at the end of each day of it up to today.</summary>
public sealed record BookingHeadView(IReadOnlyList<HeadAccount> Accounts, string Currency, decimal? Today, decimal In, decimal Out, IReadOnlyList<DayBalance> Days);

/// <summary>The head of the list in its looks (this branch only): the same balances as the heads of the days, and the month's bookings summed (transfers and ignored rows are not money that came or went).</summary>
[NoTool("feeds the head of a page")]
public sealed class ReadBookingHead(TimeProvider time) : Service<BookingHeadQuery, BookingHeadView>
{
    public override ServiceInfo Info => new(Op.Read, FinanzenHost.Perm.Read);

    protected override async ValueTask<Result<BookingHeadView>> Run(Call<BookingHeadQuery> c)
    {
        var today = DateOnly.FromDateTime(time.GetLocalNow().DateTime);
        var (chosen, first) = (c.In.Accounts, c.In.Month);
        var batch = c.Sql.Batch();
        var accounts = batch.Add($"select {AccountStore.Columns} from accounts where user_id = $1 and is_active order by name, id", AccountStore.Read, c.UserId);
        var currency = batch.Add("select currency from accounts where user_id = $1 and (($2::uuid[] is null and is_active) or id = any($2)) group by currency order by count(*) desc, currency limit 1", r => r.GetString(0), c.UserId, chosen);
        var month = batch.Add(
            """
            select b.currency, coalesce(sum(b.amount) filter (where b.amount > 0), 0), coalesce(sum(b.amount) filter (where b.amount < 0), 0)
            from bookings b join accounts a on a.user_id = $1 and a.id = b.account_id
            where b.user_id = $1 and b.status = 'booked' and not b.is_ignored and not b.is_transfer and b.day >= $3 and b.day <= $4 and (($2::uuid[] is null and a.is_active) or a.id = any($2))
            group by b.currency
            """, r => (Currency: r.GetString(0), In: r.GetDecimal(1), Out: r.GetDecimal(2)), c.UserId, chosen, first, Min(first.AddMonths(1).AddDays(-1), today));
        await batch.RunAsync(c.Ct);
        var code = currency.Items.FirstOrDefault() ?? "EUR";
        var days = new List<DateOnly>();
        for (var d = first; d <= Min(first.AddMonths(1).AddDays(-1), today); d = d.AddDays(1)) days.Add(d);
        if (!days.Contains(today)) days.Add(today);
        var ends = await Finance.Bookings.DayEnds.ReadAsync(c.Sql, c.UserId, chosen, code, days, c.Ct);
        // several chosen accounts: one figure only when each of them has one (the rule of the day heads)
        if (chosen is { Length: > 1 }) ends = [.. ends.Select(e => e.Complete ? e : e with { Amount = null })];
        var sum = month.Items.FirstOrDefault(x => x.Currency == code);
        return new BookingHeadView([.. accounts.Items.Select(a => new HeadAccount(a.Id, new AccountFace(a.Name, a.Institution, a.Kind, a.IbanLast4)))], code,
            ends.FirstOrDefault(e => e.Day == today)?.Amount, sum.In, sum.Out, [.. ends.Where(e => e.Day >= first && e.Day < first.AddMonths(1))]);
    }

    private static DateOnly Min(DateOnly a, DateOnly b) => a < b ? a : b;
}
