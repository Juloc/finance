using Base.Data;
using Finance.Loans;
using Npgsql;

namespace Finance.Analysis;

/// <summary>What narrows an analysis: the accounts (none means all) and one collection. A refund never widens an account-filtered report (13.2).</summary>
public sealed record AnalysisFilter(Guid[]? Accounts, Guid? CollectionId);

/// <summary>What the page Auswertung is made of: one month of one category and merchant (and currency, and for a foreign one a day), with whether its days lie in the period or in the one it is compared with.</summary>
public sealed record DetailRow(string Month, string? Category, string? Merchant, string Currency, DateOnly? RateDay, bool Now, bool Before, decimal Spend, decimal Saved, decimal Incoming, long N, DateOnly LastDay, decimal Debt = 0)
{
    public Cell Cell(string? key) => new(key, Currency, RateDay, Spend, Saved, Incoming, N, Debt);
}

/// <summary>One of the largest outgoing bookings of a period (its amount is the outgoing part that counts, negative).</summary>
public sealed record LargeRow(Guid Id, DateOnly Day, string Counterparty, string Purpose, string? Merchant, decimal Amount, string Currency, Guid? Category);

/// <summary>The one reader of <c>counted_rows</c> for the analysis (ARCHITECTURE 16.1): booked rows only, grouped by what the page asks, a foreign currency kept by day so each day converts at its own rate. Every statement names the owner (DATA-03).</summary>
/// <summary>What a merchant or a category took in one month, by category and currency.</summary>
public sealed record ThingCell(string Month, Guid? Category, string Currency, DateOnly? RateDay, decimal Out, decimal In, long N, long NIn);

public sealed class AnalysisStore(NpgsqlDataSource db)
{
    public const string ByBucketMonth = "month", ByBucketDay = "day", ByCategoryMonth = "category_month", ByCategory = "category";

    private static string Key(string by) => by switch
    {
        ByBucketMonth => "to_char(date_trunc('month', day), 'YYYY-MM-DD')",
        ByBucketDay => "to_char(day, 'YYYY-MM-DD')",
        ByCategory => "category_id::text",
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

    /// <summary>
    /// Every figure of the page Auswertung from <b>one scan</b>: the booked rows from <paramref name="from"/> to <paramref name="to"/> by month, category and merchant, flagged for the period (<paramref name="now"/>) and the one before (<paramref name="before"/>, null for none).
    /// With a <paramref name="split"/> the principal of loan payments leaves the spending, as everywhere (15.12).
    /// </summary>
    public async Task<List<DetailRow>> DetailAsync(Guid userId, DateOnly from, DateOnly to, (DateOnly From, DateOnly To) now, (DateOnly From, DateOnly To)? before, AnalysisFilter filter, string currency, Guid[] savings, CancellationToken ct, LoanSplitBook? split = null)
    {
        var (pf, pt) = before ?? (DateOnly.MinValue, DateOnly.MinValue);
        var rows = await db.QueryAsync(
            $"""
             select to_char(date_trunc('month', day), 'YYYY-MM'), category_id::text, merchant_id::text, currency, case when currency = $6 then null else day end,
                    day between $7 and $8, day between $9 and $10,
                    coalesce(sum(amount) filter (where (amount < 0 or original_account_id is not null) and not coalesce(category_id = any($11), false)), 0),
                    coalesce(sum(amount) filter (where (amount < 0 or original_account_id is not null) and coalesce(category_id = any($11), false)), 0),
                    coalesce(sum(amount) filter (where amount > 0 and original_account_id is null), 0), count(*), max(day)
             from counted_rows where status = 'booked' and {Where}
             group by 1, 2, 3, 4, 5, 6, 7
             """, r => new DetailRow(r.GetString(0), r.IsDBNull(1) ? null : r.GetString(1), r.IsDBNull(2) ? null : r.GetString(2), r.GetString(3), r.IsDBNull(4) ? null : r.GetFieldValue<DateOnly>(4),
                r.GetBoolean(5), r.GetBoolean(6), r.GetDecimal(7), r.GetDecimal(8), r.GetDecimal(9), r.GetInt64(10), r.GetFieldValue<DateOnly>(11)),
            ct, userId, from, to, filter.Accounts, filter.CollectionId, currency, now.From, now.To, pf, pt, savings);
        if (split is not { Any: true }) return rows;
        foreach (var p in await LoanPaymentsAsync(userId, ByBucketMonth, from, to, filter, currency, savings, split, ct))
        {
            if (split.Of(p.ContractId, p.Day, p.Amount) is not { } part || part.Principal <= 0) continue;
            var i = rows.FindIndex(r => r.Month == p.Bucket![..7] && r.Category == p.Category && r.Merchant == p.Merchant && r.Currency == p.Currency && r.RateDay == p.RateDay
                && r.Now == (p.Day >= now.From && p.Day <= now.To) && r.Before == (p.Day >= pf && p.Day <= pt));
            if (i >= 0) rows[i] = rows[i] with { Spend = rows[i].Spend + part.Principal, Debt = rows[i].Debt + part.Principal };
        }
        return rows;
    }

    /// <summary>One day of one category in one currency: what went out (with refunds, negative) and what came in.</summary>
    public sealed record DayCell(DateOnly Day, Guid? Category, string Currency, decimal Out, decimal In, long N);

    /// <summary>The booked rows from <paramref name="from"/> to <paramref name="to"/> by day, category and currency, as a statement of a batch of the caller's: the start page makes every sum of it (tiles, months, categories, the usual spending). Savings are told apart by the caller.</summary>
    public static SqlBatch.Rows<DayCell> AddDayCells(SqlBatch batch, Guid userId, DateOnly from, DateOnly to) => batch.Add(
        """
        select day, category_id, currency,
               coalesce(sum(amount) filter (where amount < 0 or original_account_id is not null), 0),
               coalesce(sum(amount) filter (where amount > 0 and original_account_id is null), 0), count(*), count(*) filter (where amount > 0 and original_account_id is null)
        from counted_rows where status = 'booked' and user_id = $1 and day between $2 and $3
        group by 1, 2, 3
        """, r => new DayCell(r.GetFieldValue<DateOnly>(0), r.IsDBNull(1) ? null : r.GetGuid(1), r.GetString(2), r.GetDecimal(3), r.GetDecimal(4), r.GetInt64(5)), userId, from, to);

    /// <summary>The principal of each loan payment of the window, by the day and category whose spending it leaves (15.12).</summary>
    public async Task<List<(DateOnly Day, Guid? Category, string Currency, decimal Principal)>> PrincipalsAsync(Guid userId, DateOnly from, DateOnly to, Guid[] savings, LoanSplitBook split, CancellationToken ct)
    {
        var list = new List<(DateOnly, Guid?, string, decimal)>();
        foreach (var p in await LoanPaymentsAsync(userId, ByBucketDay, from, to, new(null, null), "", savings, split, ct))
            if (split.Of(p.ContractId, p.Day, p.Amount) is { Principal: > 0 } part) list.Add((p.Day, p.Category is { } c ? Guid.Parse(c) : null, p.Currency, part.Principal));
        return list;
    }

    /// <summary>The five largest outgoing bookings of the period, savings left out, each with the outgoing part that counts.</summary>
    public Task<List<LargeRow>> LargestAsync(Guid userId, DateOnly from, DateOnly to, AnalysisFilter filter, Guid[] savings, CancellationToken ct) =>
        db.QueryAsync(
            $"""
             select b.id, b.day, b.counterparty, b.purpose, m.name, c.amount, c.currency, c.category_id
             from (select booking_id, currency, sum(amount) as amount, (array_agg(category_id order by amount))[1] as category_id
                   from counted_rows where status = 'booked' and amount < 0 and not coalesce(category_id = any($6), false) and {Where}
                   group by booking_id, currency order by sum(amount), booking_id limit 5) c
             join bookings b on b.id = c.booking_id and b.user_id is not distinct from $1
             left join merchants m on m.id = b.merchant_id and m.user_id = $1
             order by c.amount, b.day
             """, r => new LargeRow(r.GetGuid(0), r.GetFieldValue<DateOnly>(1), r.GetString(2), Banks.EnableBanking.TransactionPurpose.Readable(r.GetString(3)), r.IsDBNull(4) ? null : r.GetString(4), r.GetDecimal(5), r.GetString(6), r.IsDBNull(7) ? null : r.GetGuid(7)),
            ct, userId, from, to, filter.Accounts, filter.CollectionId, savings);

    /// <summary>
    /// Every booked row the figures of the window are made of, oldest first: what the file of the period holds. The rows and the words of their bookings are read by themselves and put together here: joined in one
    /// statement, a person with many new bookings that the statistics do not know yet (just imported) made the database read all bookings anew for every row, for longer than the time limit.
    /// </summary>
    public async Task<List<CountedRow>> RowsAsync(Guid userId, DateOnly from, DateOnly to, AnalysisFilter filter, CancellationToken ct)
    {
        var words = (await db.QueryAsync(
            """
            select b.id, coalesce(m.name, b.counterparty), b.purpose, a.name
            from bookings b join accounts a on a.id = b.account_id and a.user_id = $1 left join merchants m on m.id = b.merchant_id and m.user_id = $1
            where b.user_id = $1 and b.day between $2 and $3
            """, r => (Id: r.GetGuid(0), Who: r.GetString(1), Purpose: r.GetString(2), Account: r.GetString(3)), ct, userId, from, to)).ToDictionary(w => w.Id);
        var rows = await db.QueryAsync(
            $"select booking_id, day, category_id, amount, currency, original_account_id is not null from counted_rows where status = 'booked' and {Where} order by day, booking_id",
            r => (Id: r.GetGuid(0), Day: r.GetFieldValue<DateOnly>(1), Category: r.IsDBNull(2) ? (Guid?)null : r.GetGuid(2), Amount: r.GetDecimal(3), Currency: r.GetString(4), Refund: r.GetBoolean(5)),
            ct, userId, from, to, filter.Accounts, filter.CollectionId);
        // a booking that came or went between the two reads is left out
        return [.. rows.Where(r => words.ContainsKey(r.Id)).Select(r => (Row: r, Words: words[r.Id])).Select(x =>
            new CountedRow(x.Row.Day, x.Words.Who, Banks.EnableBanking.TransactionPurpose.Readable(x.Words.Purpose), x.Row.Category, x.Row.Amount, x.Row.Currency, x.Words.Account, x.Row.Refund))];
    }

    /// <summary>The booked rows that count of one merchant, of some categories or of a collection, by month, category and currency; a row of another currency by its day too, for its rate.</summary>
    public Task<List<ThingCell>> ThingAsync(Guid userId, DateOnly from, DateOnly to, Guid? merchant, Guid[]? categories, string currency, CancellationToken ct, Guid? collection = null) => db.QueryAsync(
        """
        select to_char(date_trunc('month', day), 'YYYY-MM'), category_id, currency, case when currency = $6 then null else day end,
               coalesce(sum(amount) filter (where amount < 0 or original_account_id is not null), 0), coalesce(sum(amount) filter (where amount > 0 and original_account_id is null), 0), count(*), count(*) filter (where amount > 0 and original_account_id is null)
        from counted_rows where status = 'booked' and user_id = $1 and day between $2 and $3 and ($4::uuid is null or merchant_id = $4) and ($5::uuid[] is null or category_id = any($5))
          and ($7::uuid is null or booking_id in (select m.booking_id from booking_collections m where m.user_id = $1 and m.collection_id = $7))
        group by 1, 2, 3, 4
        """, r => new ThingCell(r.GetString(0), r.IsDBNull(1) ? null : r.GetGuid(1), r.GetString(2), r.IsDBNull(3) ? null : r.GetFieldValue<DateOnly>(3), r.GetDecimal(4), r.GetDecimal(5), r.GetInt64(6), r.GetInt64(7)),
        ct, userId, from, to, merchant, categories, currency, collection);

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
