using Base.Data;
using Npgsql;

namespace Finance.Rates;

/// <summary>
/// <c>fx_rates</c>: the ECB's daily reference rates (ARCHITECTURE 15.1). The one table of the app besides <c>job_state</c> that belongs to no person, so no statement on it names an
/// owner; it holds nothing a person said. <see cref="NeedFromAsync"/> is the one method that reads something of persons (the earliest day, one aggregate over everybody), which is
/// why it is a method of its own.
/// </summary>
public sealed class RateStore(NpgsqlDataSource db)
{
    /// <summary>Stores a window in one transaction; a day and currency already there are replaced (a revised fixing is taken again).</summary>
    public Task StoreAsync(IReadOnlyList<RateRow> rows, DateTimeOffset now, CancellationToken ct) =>
        db.InTransactionAsync(async (conn, tx) =>
        {
            foreach (var chunk in rows.Chunk(2000))
                await conn.ExecAsync(tx,
                    """
                    insert into fx_rates (day, currency, rate, fetched_at)
                    select d, c, r, $4 from unnest($1::date[], $2::text[], $3::numeric[]) as t(d, c, r)
                    on conflict (day, currency) do update set rate = excluded.rate, fetched_at = excluded.fetched_at
                    """, ct, chunk.Select(r => r.Day).ToArray(), chunk.Select(r => r.Currency).ToArray(), chunk.Select(r => r.Rate).ToArray(), now);
        }, ct);

    public async Task<(DateOnly? Oldest, DateOnly? Newest, DateTimeOffset? FetchedAt)> BoundsAsync(CancellationToken ct) =>
        (await db.QueryAsync("select min(day), max(day), max(fetched_at) from fx_rates",
            r => (r.IsDBNull(0) ? (DateOnly?)null : r.GetFieldValue<DateOnly>(0), r.IsDBNull(1) ? (DateOnly?)null : r.GetFieldValue<DateOnly>(1), r.IsDBNull(2) ? (DateTimeOffset?)null : r.Time(2)), ct)).Single();

    /// <summary>The earliest booked day or balance day of anybody: how far back the table has to reach. One aggregate over all persons; nothing else of them is read.</summary>
    public Task<DateOnly?> NeedFromAsync(CancellationToken ct) =>
        db.ScalarAsync<DateOnly?>("select least((select min(day) from bookings where day is not null), (select min(as_of) from balances))", ct);

    private const string WindowSql = "select day, currency, rate from fx_rates where currency = any($1) and day between $2 and $3";

    private static RateBook Book(List<(DateOnly, string, decimal)> rows) => new(rows);

    private static (DateOnly, string, decimal) Row(NpgsqlDataReader r) => (r.GetFieldValue<DateOnly>(0), r.GetString(1), r.GetDecimal(2));

    /// <summary>The rates a window of days needs, read once: the days of the window and the lookback before it, for the currencies asked (EUR needs none).</summary>
    public async Task<RateBook> LoadAsync(IEnumerable<string> currencies, DateOnly from, DateOnly to, CancellationToken ct)
    {
        var wanted = currencies.Where(c => c != "EUR").Distinct().ToArray();
        return wanted.Length == 0 ? RateBook.Empty : Book(await db.QueryAsync(WindowSql, Row, ct, wanted, from.AddDays(-RateBook.LookbackDays), to));
    }

    /// <summary><see cref="LoadAsync(IEnumerable{string}, DateOnly, DateOnly, CancellationToken)"/> on the request's own read connection (a service that reads the rates and nothing else of a person).</summary>
    public async Task<RateBook> LoadAsync(SqlScope sql, IEnumerable<string> currencies, DateOnly from, DateOnly to, CancellationToken ct)
    {
        var wanted = currencies.Where(c => c != "EUR").Distinct().ToArray();
        return wanted.Length == 0 ? RateBook.Empty : Book(await sql.QueryAsync(WindowSql, Row, ct, wanted, from.AddDays(-RateBook.LookbackDays), to));
    }

    /// <summary>The currencies that have any fixing within the lookback of <paramref name="day"/>: what the status says is known.</summary>
    internal const string CoveredSql = "select distinct currency from fx_rates where day between $1 and $2 order by 1";

    public Task<List<string>> CoveredAsync(DateOnly day, CancellationToken ct) =>
        db.QueryAsync(CoveredSql, r => r.GetString(0), ct, day.AddDays(-RateBook.LookbackDays), day);

    /// <summary>The currencies other than EUR the person holds or has booked: what they would miss when the table lacks it. The currencies of the bookings are found one at a time through the index (a step per currency, not a scan of every booking).</summary>
    internal const string HeldSql =
"""
        with recursive booked(currency) as (
          (select currency from bookings where user_id = $1 order by currency limit 1)
          union all
          select (select b.currency from bookings b where b.user_id = $1 and b.currency > booked.currency order by b.currency limit 1) from booked where booked.currency is not null)
        select currency from (select currency from accounts where user_id = $1 union select currency from balances where user_id = $1 union select currency from booked where currency is not null) c
        where currency <> 'EUR' order by 1
        """;

    public Task<List<string>> HeldAsync(Guid userId, CancellationToken ct) =>
        db.QueryAsync(HeldSql, r => r.GetString(0), ct, userId);
}
