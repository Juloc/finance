using Base.Data;
using Npgsql;

namespace Finance.Analysis;

/// <summary>What narrows an analysis: the accounts (none means all) and one collection. A refund never widens an account-filtered report (13.2).</summary>
public sealed record AnalysisFilter(Guid[]? Accounts, Guid? CollectionId);

/// <summary>The one reader of <c>counted_rows</c> for the analysis (ARCHITECTURE 16.1): booked rows only, grouped by what the page asks, a foreign currency kept by day so each day converts at its own rate. Every statement names the owner (DATA-03).</summary>
public sealed class AnalysisStore(NpgsqlDataSource db)
{
    public const string ByBucketMonth = "month", ByBucketDay = "day", ByCategory = "category", ByMerchant = "merchant", ByCategoryMonth = "category_month";

    private static string Key(string by) => by switch
    {
        ByBucketMonth => "to_char(date_trunc('month', day), 'YYYY-MM-DD')",
        ByBucketDay => "to_char(day, 'YYYY-MM-DD')",
        ByCategory => "category_id::text",
        ByMerchant => "merchant_id::text",
        ByCategoryMonth => "coalesce(category_id::text, '') || '|' || to_char(date_trunc('month', day), 'YYYY-MM-DD')",      // the spending hint reads six closed months and this one in a single pass
        _ => throw new ArgumentOutOfRangeException(nameof(by)),
    };

    private const string Where =
        """
        user_id = $1 and day between $2 and $3
          and ($4::uuid[] is null or (account_id = any($4) and (original_account_id is null or original_account_id = any($4))))
          and ($5::uuid is null or booking_id in (select m.booking_id from booking_collections m where m.user_id = $1 and m.collection_id = $5))
        """;

    /// <summary>The cells of the booked rows from <paramref name="from"/> to <paramref name="to"/> grouped by <paramref name="by"/>. <paramref name="savings"/> are the categories of the tree <c>savings</c>: their rows are set aside, not spent.</summary>
    public Task<List<Cell>> CellsAsync(Guid userId, string by, DateOnly from, DateOnly to, AnalysisFilter filter, string currency, Guid[] savings, CancellationToken ct) =>
        db.QueryAsync(
            $"""
             select {Key(by)}, currency, case when currency = $6 then null else day end,
                    coalesce(sum(amount) filter (where (amount < 0 or original_account_id is not null) and not coalesce(category_id = any($7), false)), 0),
                    coalesce(sum(amount) filter (where (amount < 0 or original_account_id is not null) and coalesce(category_id = any($7), false)), 0),
                    coalesce(sum(amount) filter (where amount > 0 and original_account_id is null), 0), count(*)
             from counted_rows where status = 'booked' and {Where}
             group by 1, 2, 3
             """, r => new Cell(r.IsDBNull(0) ? null : r.GetString(0), r.GetString(1), r.IsDBNull(2) ? null : r.GetFieldValue<DateOnly>(2), r.GetDecimal(3), r.GetDecimal(4), r.GetDecimal(5), r.GetInt64(6)),
            ct, userId, from, to, filter.Accounts, filter.CollectionId, currency, savings);

    /// <summary>The pending rows in the same window: not counted, and the page says how many.</summary>
    public Task<long> PendingAsync(Guid userId, DateOnly from, DateOnly to, AnalysisFilter filter, CancellationToken ct) =>
        db.ScalarAsync<long>($"select count(*) from counted_rows where status = 'pending' and {Where}", ct, userId, from, to, filter.Accounts, filter.CollectionId);

    /// <summary>The day of the month the largest active monthly income contract is paid on: the pay day of the pay cycle. Null for a person without one.</summary>
    public Task<int?> PayDayAsync(Guid userId, CancellationToken ct) =>
        db.ScalarAsync<int?>("select extract(day from anchor_on)::int from contracts where user_id = $1 and direction = 'income' and is_active and cycle = 'monthly' and interval = 1 order by amount desc, id limit 1", ct, userId);

    /// <summary>The first day with a booked row: where the period "all" begins. Null without any.</summary>
    public Task<DateOnly?> FirstDayAsync(Guid userId, CancellationToken ct) =>
        db.ScalarAsync<DateOnly?>("select min(day) from bookings where user_id = $1 and status = 'booked' and day is not null", ct, userId);
}
