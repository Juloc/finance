using Base.Data;
using Base.Core;
using Base.Service;
using Finance.Analysis;
using Finance.Categories;
using Npgsql;

namespace Finance.Services;

/// <summary>What the page Kategorien shows besides the tree: the figures of the month for every category and how many bookings have none.</summary>
public sealed record CategoryMonthView(DateOnly Month, string Currency, IReadOnlyDictionary<Guid, (decimal Spent, decimal Income)> Totals, long OpenCount);

[NoTool("feeds the page; the tools read the categories, the analysis and the bookings")]
public sealed class ReadCategoryMonth(AnalysisService analysis, CategoryStore categories, NpgsqlDataSource db, TimeProvider time) : StoreRead<None, CategoryMonthView>
{
    protected override async ValueTask<Result<CategoryMonthView>> Run(Call<None> c)
    {
        var all = await categories.ListAsync(c.UserId, c.Ct);
        var (currency, totals) = await analysis.CategoryMonthAsync(c.UserId, all, c.Ct);
        var open = await db.ScalarAsync<long>(
            """
            select count(*) from bookings b
            where b.user_id = $1 and b.category_id is null and b.status = 'booked' and not b.is_ignored and not b.is_transfer and b.refund_of_id is null
              and not exists (select 1 from booking_lines l where l.user_id = $1 and l.booking_id = b.id)
            """, c.Ct, c.UserId);
        var today = AnalysisService.Today(time);
        return new CategoryMonthView(new DateOnly(today.Year, today.Month, 1), currency, totals, open);
    }
}
