using Base.Data;
using Finance.Loans;
using Npgsql;

namespace Finance.Analysis;

/// <summary>What narrows an analysis: the accounts (none means all) and one collection. A refund never widens an account-filtered report (13.2).</summary>
public sealed record AnalysisFilter(Guid[]? Accounts, Guid? CollectionId);

/// <summary>The one reader of <c>counted_rows</c> for the analysis (ARCHITECTURE 16.1): booked rows only, grouped by what the page asks, a foreign currency kept by day so each day converts at its own rate. Every statement names the owner (DATA-03).</summary>
public sealed class AnalysisStore(NpgsqlDataSource db)
{
    public const string ByBucketMonth = "month", ByBucketDay = "day", ByCategoryMonth = "category_month";

    private static string Key(string by) => by switch
    {
        ByBucketMonth => "to_char(date_trunc('month', day), 'YYYY-MM-DD')",
        ByBucketDay => "to_char(day, 'YYYY-MM-DD')",
        ByCategoryMonth => "coalesce(category_id::text, '') || '|' || to_char(date_trunc('month', day), 'YYYY-MM-DD')",      // the spending hint reads six closed months and this one in a single pass
        _ => throw new ArgumentOutOfRangeException(nameof(by)),
    };

    private const string Where =
        """
        user_id = $1 and day between $2 and $3
          and ($4::uuid[] is null or (account_id = any($4) and (original_account_id is null or original_account_id = any($4))))
          and ($5::uuid is null or booking_id in (select m.booking_id from booking_collections m where m.user_id = $1 and m.collection_id = $5))
        """;

    /// <summary>One loan payment of the window with the keys of the groupings it falls in (15.12): a booking of a contract that is a loan's, not split into lines, outgoing, in no savings category.</summary>
    private sealed record LoanPayment(string? Bucket, string? Category, string? Merchant, string Currency, DateOnly? RateDay, DateOnly Day, decimal Amount, Guid ContractId);

    /// <summary>The loan payments of the window (<paramref name="by"/> the bucket key), read only when the person has a loan with a plan and a contract.</summary>
    private async Task<List<LoanPayment>> LoanPaymentsAsync(Guid userId, string by, DateOnly from, DateOnly to, AnalysisFilter filter, string currency, Guid[] savings, LoanSplitBook split, CancellationToken ct) =>
        await db.QueryAsync(
            $"""
             select {Key(by)}, category_id::text, merchant_id::text, currency, case when currency = $6 then null else day end, day, amount,
                    (select b.contract_id from bookings b where b.user_id = $1 and b.id = counted_rows.booking_id)
             from counted_rows
             where status = 'booked' and line_id is null and original_account_id is null and amount < 0 and not coalesce(category_id = any($7), false)
               and booking_id in (select b.id from bookings b where b.user_id = $1 and b.contract_id = any($8)) and {Where}
             """, r => new LoanPayment(r.IsDBNull(0) ? null : r.GetString(0), r.IsDBNull(1) ? null : r.GetString(1), r.IsDBNull(2) ? null : r.GetString(2), r.GetString(3), r.IsDBNull(4) ? null : r.GetFieldValue<DateOnly>(4),
                r.GetFieldValue<DateOnly>(5), r.GetDecimal(6), r.GetGuid(7)),
            ct, userId, from, to, filter.Accounts, filter.CollectionId, currency, savings, split.Contracts);

    /// <summary>The principal of a loan payment leaves its cell's spending and is counted as <see cref="Cell.Debt"/> in the same cell (the cell exists: the payment's own row made it).</summary>
    private static void TakeOut(List<Cell> cells, string? key, string currency, DateOnly? rateDay, decimal principal)
    {
        if (principal <= 0) return;
        var i = cells.FindIndex(c => c.Key == key && c.Currency == currency && c.RateDay == rateDay);
        if (i < 0) cells.Add(new Cell(key, currency, rateDay, principal, 0, 0, 0, principal));
        else cells[i] = cells[i] with { Spend = cells[i].Spend + principal, Debt = cells[i].Debt + principal };
    }

    /// <summary>The cells of the booked rows from <paramref name="from"/> to <paramref name="to"/> grouped by <paramref name="by"/>. <paramref name="savings"/> are the categories of the tree <c>savings</c>: their rows are set aside, not spent. With a <paramref name="split"/> (the person's switch is on) the principal of a loan payment is not spending but <see cref="Cell.Debt"/> (15.12).</summary>
    public async Task<List<Cell>> CellsAsync(Guid userId, string by, DateOnly from, DateOnly to, AnalysisFilter filter, string currency, Guid[] savings, CancellationToken ct, LoanSplitBook? split = null)
    {
        var cells = await CellsPlainAsync(userId, by, from, to, filter, currency, savings, ct);
        if (split is not { Any: true }) return cells;
        foreach (var p in await LoanPaymentsAsync(userId, by, from, to, filter, currency, savings, split, ct))
            if (split.Of(p.ContractId, p.Day, p.Amount) is { } part) TakeOut(cells, p.Bucket, p.Currency, p.RateDay, part.Principal);
        return cells;
    }

    private Task<List<Cell>> CellsPlainAsync(Guid userId, string by, DateOnly from, DateOnly to, AnalysisFilter filter, string currency, Guid[] savings, CancellationToken ct) =>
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

    /// <summary>
    /// The cells of the buckets, the categories and the merchants in <b>one scan</b> of <c>counted_rows</c> (grouping sets): the view is the cost, so the three groupings share it.
    /// <paramref name="byBucket"/> is <see cref="ByBucketMonth"/> or <see cref="ByBucketDay"/>.
    /// </summary>
    public async Task<(List<Cell> Buckets, List<Cell> Categories, List<Cell> Merchants)> CellsAllAsync(Guid userId, string byBucket, DateOnly from, DateOnly to, AnalysisFilter filter, string currency, Guid[] savings, CancellationToken ct, LoanSplitBook? split = null)
    {
        var rows = await db.QueryAsync(
            $"""
             select bucket, category_id::text, merchant_id::text, currency, rate_day,
                    coalesce(sum(amount) filter (where out and not sv), 0), coalesce(sum(amount) filter (where out and sv), 0), coalesce(sum(amount) filter (where amount > 0 and original_account_id is null), 0), count(*),
                    grouping(bucket, category_id, merchant_id)
             from (select {Key(byBucket)} as bucket, category_id, merchant_id, currency, case when currency = $6 then null else day end as rate_day, amount, original_account_id,
                          (amount < 0 or original_account_id is not null) as out, coalesce(category_id = any($7), false) as sv
                   from counted_rows where status = 'booked' and {Where}) q
             group by grouping sets ((bucket, currency, rate_day), (category_id, currency, rate_day), (merchant_id, currency, rate_day))
             """, r => (Cell: new Cell(null, r.GetString(3), r.IsDBNull(4) ? null : r.GetFieldValue<DateOnly>(4), r.GetDecimal(5), r.GetDecimal(6), r.GetDecimal(7), r.GetInt64(8)), Bucket: r.IsDBNull(0) ? null : r.GetString(0),
                Category: r.IsDBNull(1) ? null : r.GetString(1), Merchant: r.IsDBNull(2) ? null : r.GetString(2), Set: r.GetInt32(9)),
            ct, userId, from, to, filter.Accounts, filter.CollectionId, currency, savings);
        // grouping(...) is 3 for the bucket rows, 5 for the category rows and 6 for the merchant rows
        List<Cell> buckets = [.. rows.Where(x => x.Set == 3).Select(x => x.Cell with { Key = x.Bucket })], categories = [.. rows.Where(x => x.Set == 5).Select(x => x.Cell with { Key = x.Category })], merchants = [.. rows.Where(x => x.Set == 6).Select(x => x.Cell with { Key = x.Merchant })];
        if (split is { Any: true })
            foreach (var p in await LoanPaymentsAsync(userId, byBucket, from, to, filter, currency, savings, split, ct))
                if (split.Of(p.ContractId, p.Day, p.Amount) is { } part)
                {
                    TakeOut(buckets, p.Bucket, p.Currency, p.RateDay, part.Principal);
                    TakeOut(categories, p.Category, p.Currency, p.RateDay, part.Principal);
                    TakeOut(merchants, p.Merchant, p.Currency, p.RateDay, part.Principal);
                }
        return (buckets, categories, merchants);
    }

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
