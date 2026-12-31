using Base.Data;
using Npgsql;

namespace Finance.Hints;

/// <summary>
/// The bookings the question "the same payment?" looks at, in one statement: a booked booking with another of the same account, currency and signed amount within the widest window of the rule (<see cref="Finance.Imports.Ingest.WindowAfter"/> days; the rule
/// decides the rest, <see cref="SamePayment"/>). A hidden one is read only when the answer "the same payment" hid it. Every part of the statement names the person (DATA-03).
/// </summary>
public static class SamePaymentStore
{
    private const string Columns =
        """
        n.id, n.account_id, n.key, n.status, n.day, n.amount, n.currency, n.counterparty, n.counterparty_norm, n.purpose, n.is_ignored, n.is_transfer or n.transfer_id is not null, n.refund_of_id,
          n.contract_id, n.first_seen_at, coalesce(n.category_source = 'manual', false), n.note <> '',
          exists (select 1 from booking_lines l where l.user_id = $1 and l.booking_id = n.id),
          array(select distinct o.kind || ':' || coalesce(o.import_run_id::text, '') from booking_origins o where o.user_id = $1 and o.booking_id = n.id and o.effect <> 'edited')
        """;

    private static readonly string Sql =
        $"""
        with near as (
          select b.*, lag(b.day) over w as before, lead(b.day) over w as after
          from bookings b
          where b.user_id = $1 and b.status = 'booked' and b.day >= $2
            and (not b.is_ignored or '{SamePayment.HiddenPrefix}' || replace(b.id::text, '-', '') in (select key from hint_answers where user_id = $1))
          window w as (partition by b.account_id, b.currency, b.amount order by b.day, b.id)
        )
        select {Columns}
        from near n
        where n.day - n.before <= {Finance.Imports.Ingest.WindowAfter} or n.after - n.day <= {Finance.Imports.Ingest.WindowAfter}
        """;

    private static readonly string ByIdSql = $"select {Columns} from bookings n where n.user_id = $1 and n.id = any($2) and n.day is not null";

    private static PaymentRow Read(NpgsqlDataReader r) => new(
        r.GetGuid(0), r.GetGuid(1), r.GetString(2), r.GetString(3), r.GetFieldValue<DateOnly>(4), r.GetDecimal(5), r.GetString(6), r.GetString(7), r.GetString(8), Finance.Imports.Ingest.PurposeNorm(r.GetString(9)),
        r.GetBoolean(10), r.GetBoolean(11), r.IsDBNull(12) ? null : r.GetGuid(12), r.IsDBNull(13) ? null : r.GetGuid(13), r.Time(14), r.GetBoolean(15), r.GetBoolean(16), r.GetBoolean(17), r.GetFieldValue<string[]>(18));

    private static DateOnly Since(DateOnly today) => today.AddMonths(-SamePayment.MaxMonths);

    /// <summary>The rows of any number of pairs as one statement of a batch; <see cref="Found"/> takes a pair out of them.</summary>
    public static SqlBatch.Rows<PaymentRow> AddByIds(SqlBatch batch, Guid userId, Guid[] ids) => batch.Add(ByIdSql, Read, userId, ids);

    /// <summary>The rows as a statement of a batch of the caller's.</summary>
    public static SqlBatch.Rows<PaymentRow> Add(SqlBatch batch, Guid userId, DateOnly today) => batch.Add(Sql, Read, userId, Since(today));

    public static Task<List<PaymentRow>> ReadAsync(NpgsqlDataSource db, Guid userId, DateOnly today, CancellationToken ct) => db.QueryAsync(Sql, Read, ct, userId, Since(today));

    /// <summary>The two bookings a key names, or null when one of them is not the person's (or has no day).</summary>
    public static async Task<(PaymentRow Older, PaymentRow Younger)?> PairAsync(Finance.Logic.IWriteDb db, Guid userId, Guid older, Guid younger, CancellationToken ct)
    {
        var rows = await db.QueryAsync(ByIdSql, Read, ct, userId, new[] { older, younger });
        return Found(rows, older, younger);
    }

    public static async Task<(PaymentRow Older, PaymentRow Younger)?> PairAsync(ISqlRead db, Guid userId, Guid older, Guid younger, CancellationToken ct) =>
        Found(await db.QueryAsync(ByIdSql, Read, ct, userId, new[] { older, younger }), older, younger);

    public static (PaymentRow Older, PaymentRow Younger)? Found(List<PaymentRow> rows, Guid older, Guid younger) =>
        rows.FirstOrDefault(r => r.Id == older) is { } a && rows.FirstOrDefault(r => r.Id == younger) is { } b ? (a, b) : null;
}
