using Base.Data;
using Base.Core;
using Base.Service;
using Finance.Analysis;
using Finance.Categories;
using Npgsql;

namespace Finance.Services;

/// <summary>A booking without a category, as the page Kategorien asks about it: the category the person's other bookings of the same payee have most, when there is one.</summary>
public sealed record OpenBooking(Guid Id, DateOnly? Day, decimal Amount, string Currency, string Counterparty, string Purpose, string Account, Guid? Suggested);

/// <summary>What the page Kategorien shows besides the tree: the figures of the month for every category and the newest bookings without one (with how many there are).</summary>
public sealed record CategoryMonthView(DateOnly Month, string Currency, IReadOnlyDictionary<Guid, (decimal Spent, decimal Income)> Totals, IReadOnlyList<OpenBooking> Open, long OpenCount);

[NoTool("feeds the page; the tools read the categories, the analysis and the bookings")]
public sealed class ReadCategoryMonth(AnalysisService analysis, CategoryStore categories, NpgsqlDataSource db, TimeProvider time) : StoreRead<None, CategoryMonthView>
{
    /// <summary>More than a phone shows: a wide page fills the height beside the groups with them.</summary>
    private const int Shown = 12;

    protected override async ValueTask<Result<CategoryMonthView>> Run(Call<None> c)
    {
        var all = await categories.ListAsync(c.UserId, c.Ct);
        var (currency, totals) = await analysis.CategoryMonthAsync(c.UserId, all, c.Ct);
        // the newest few first, then for each the category of the same payee's other bookings (the other way round would look at every uncategorised row)
        var open = await db.QueryAsync(
            """
            select q.id, q.day, q.amount, q.currency, q.counterparty, q.purpose, a.name, s.category_id, q.total
            from (select b.id, b.day, b.amount, b.currency, b.counterparty, b.counterparty_norm, b.merchant_id, b.purpose, b.account_id, count(*) over () as total
                  from bookings b
                  where b.user_id = $1 and b.category_id is null and b.status = 'booked' and not b.is_ignored and not b.is_transfer and b.refund_of_id is null
                    and not exists (select 1 from booking_lines l where l.user_id = $1 and l.booking_id = b.id)
                  order by b.day desc nulls last, b.id desc limit $2) q
            join accounts a on a.id = q.account_id and a.user_id = $1
            left join lateral (select o.category_id from bookings o join categories k on k.user_id = $1 and k.id = o.category_id and k.archived_at is null
                               where o.user_id = $1 and (o.amount > 0) = (q.amount > 0)
                                 and ((q.merchant_id is not null and o.merchant_id = q.merchant_id) or (q.merchant_id is null and q.counterparty_norm <> '' and o.counterparty_norm = q.counterparty_norm))
                               group by o.category_id order by count(*) desc, o.category_id limit 1) s on true
            order by q.day desc nulls last, q.id desc
            """,
            r => (Row: new OpenBooking(r.GetGuid(0), r.IsDBNull(1) ? null : r.GetFieldValue<DateOnly>(1), r.GetDecimal(2), r.GetString(3), r.GetString(4), r.GetString(5), r.GetString(6), r.IsDBNull(7) ? null : r.GetGuid(7)), Total: r.GetInt64(8)),
            c.Ct, c.UserId, Shown);
        var today = AnalysisService.Today(time);
        return new CategoryMonthView(new DateOnly(today.Year, today.Month, 1), currency, totals, [.. open.Select(x => x.Row)], open.Count == 0 ? 0 : open[0].Total);
    }
}
