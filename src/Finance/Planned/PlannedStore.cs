using Base.Core;
using Base.Data;
using Finance.Accounts;
using Finance.Hints;
using Finance.Logic;
using Npgsql;

namespace Finance.Planned;

/// <summary>
/// The planned payments of a person (ARCHITECTURE 14.13). Every statement names the person (DATA-03); every write takes the person's lock first, so a booking is given to one payment and never to two. The rules are
/// <see cref="PlannedRules"/>; nothing here changes a booking or an account.
/// </summary>
public static class PlannedStore
{
    /// <summary>SQL: the payment <paramref name="p"/> is open, also when the booking that met it was deleted since.</summary>
    public static string IsOpen(string p) => $"{p}.state <> 'dropped' and {p}.booking_id is null";

    private const string Columns =
        """
        p.id, p.direction, p.amount, p.currency, p.is_about, p.planned_on, p.planned_month, p.name, p.account_id, p.category_id, p.contract_id, p.note, p.state = 'dropped', p.booking_id, coalesce(p.met_source = 'manual', false), p.created_at,
          array(select c.provider_key from contracts c where c.user_id = p.user_id and c.id = p.contract_id union select a.provider_key from contract_aliases a where a.user_id = p.user_id and a.contract_id = p.contract_id)
        """;

    private static readonly string OpenSql = $"select {Columns} from planned_payments p where p.user_id = $1 and {IsOpen("p")} order by p.created_at, p.id";

    // the bookings that can be one of the open payments: the same limits as PlannedRules.Fits, which decides
    private static readonly string CandidatesSql =
        $"""
        select distinct on (b.id) b.id, b.account_id, b.day, b.amount, b.currency, b.counterparty, b.is_transfer or b.transfer_id is not null, b.is_ignored,
          exists (select 1 from contracts k where k.user_id = b.user_id and k.id = b.contract_id and k.amount = abs(b.amount)), b.first_seen_at
        from planned_payments p join bookings b on b.user_id = p.user_id and b.currency = p.currency and (b.amount > 0) = (p.direction = 'income') and (p.account_id is null or p.account_id = b.account_id)
          and abs(abs(b.amount) - p.amount) <= case when p.is_about then p.amount * 0.2 else 0 end
          and b.day >= coalesce(p.planned_on, p.planned_month) - {PlannedRules.NearDays} and b.day <= coalesce(p.planned_on, (p.planned_month + interval '1 month')::date - 1) + {PlannedRules.NearDays}
        where p.user_id = $1 and {IsOpen("p")} and b.ended_at is null and not b.is_ignored and not b.is_transfer and b.transfer_id is null and b.made_by is null
          and not exists (select 1 from planned_payments met where met.user_id = b.user_id and met.booking_id = b.id)
        order by b.id
        """;

    private static readonly string RefusedSql = $"select key from hint_answers where user_id = $1 and key like '{PlannedRules.Prefix}%'";

    private static DateOnly? Day(NpgsqlDataReader r, int i) => r.IsDBNull(i) ? null : r.GetFieldValue<DateOnly>(i);
    private static Guid? Ref(NpgsqlDataReader r, int i) => r.IsDBNull(i) ? null : r.GetGuid(i);

    private static PlannedPayment Read(NpgsqlDataReader r) => new(r.GetGuid(0),
        new(r.GetString(1), r.GetDecimal(2), r.GetString(3), r.GetBoolean(4), Day(r, 5), Day(r, 6), r.GetString(7), Ref(r, 8), Ref(r, 9), Ref(r, 10), r.GetString(11)),
        r.GetBoolean(12), Ref(r, 13), r.GetBoolean(14), r.Time(15), r.GetFieldValue<string[]>(16));

    private static PlannedCandidate ReadCandidate(NpgsqlDataReader r) => new(r.GetGuid(0), r.GetGuid(1), r.GetFieldValue<DateOnly>(2), r.GetDecimal(3), r.GetString(4), r.GetString(5), r.GetBoolean(6), r.GetBoolean(7), r.GetBoolean(8), r.Time(9));

    // ---- reading

    /// <summary>The open payments as a statement of a batch of the caller's.</summary>
    public static SqlBatch.Rows<PlannedPayment> AddOpen(SqlBatch batch, Guid userId) => batch.Add(OpenSql, Read, userId);

    /// <summary>The bookings that can be one of the open payments, as a statement of a batch of the caller's.</summary>
    public static SqlBatch.Rows<PlannedCandidate> AddCandidates(SqlBatch batch, Guid userId) => batch.Add(CandidatesSql, ReadCandidate, userId);

    /// <summary>All payments of a person, or those of one contract, the newest day first; <paramref name="open"/>: only the open ones.</summary>
    public static SqlBatch.Rows<PlannedPayment> AddList(SqlBatch batch, Guid userId, Guid? contractId, bool open) => batch.Add(
        $"select {Columns} from planned_payments p where p.user_id = $1 and ($2::uuid is null or p.contract_id = $2) and (not $3 or {IsOpen("p")}) order by coalesce(p.planned_on, p.planned_month), p.id limit {PlannedInput.MaxPlanned}",
        Read, userId, contractId, open);

    public static SqlBatch.Rows<PlannedPayment> AddOne(SqlBatch batch, Guid userId, Guid id) => batch.Add($"select {Columns} from planned_payments p where p.user_id = $1 and p.id = $2", Read, userId, id);

    private static async Task<PlannedPayment?> OneAsync(IWriteDb db, Guid userId, Guid id, CancellationToken ct) =>
        (await db.QueryAsync($"select {Columns} from planned_payments p where p.user_id = $1 and p.id = $2", Read, ct, userId, id)).FirstOrDefault();

    /// <summary>What the hints read, on a connection of their own (the start page has it already).</summary>
    public static async Task<(IReadOnlyList<PlannedPayment> Open, IReadOnlyList<PlannedCandidate> Bookings)> ForHintsAsync(NpgsqlDataSource db, Guid userId, CancellationToken ct)
    {
        var open = await db.QueryAsync(OpenSql, Read, ct, userId);
        return (open, open.Count == 0 ? [] : await db.QueryAsync(CandidatesSql, ReadCandidate, ct, userId));
    }

    // ---- writing

    public static async Task<Result<Guid>> CreateAsync(IWriteDb db, TimeProvider time, Guid userId, PlannedFields f, CancellationToken ct)
    {
        await PersonLock.TakeAsync(db, userId, ct);
        if ((await db.QueryAsync("select count(*) from planned_payments p where p.user_id = $1 and " + IsOpen("p"), r => r.GetInt64(0), ct, userId))[0] >= PlannedInput.MaxPlanned)
            return Error.Conflict("planned.too_many", "There are too many planned payments.");
        var (id, now) = (Ids.New(), time.GetUtcNow());
        try
        {
            await db.ExecAsync(
                """
                insert into planned_payments (id, user_id, direction, amount, currency, is_about, planned_on, planned_month, name, account_id, category_id, contract_id, note, created_at, updated_at)
                values ($1, $2, $3, $4, $5, $6, $7, $8, $9, $10, $11, $12, $13, $14, $14)
                """, ct, id, userId, f.Direction, f.Amount, f.Currency, f.About, f.Day, f.Month, f.Name, f.AccountId, f.CategoryId, f.ContractId, f.Note, now);
        }
        catch (PostgresException e) when (e.SqlState == PostgresErrorCodes.ForeignKeyViolation) { return Error.NotFound(); }      // an account, a category or a contract of somebody else
        await MatchAsync(db, time, userId, ct);
        return id;
    }

    /// <summary>Changes what is planned; a payment that was met or dropped keeps that.</summary>
    public static async Task<Result> UpdateAsync(IWriteDb db, TimeProvider time, Guid userId, Guid id, PlannedFields f, CancellationToken ct)
    {
        await PersonLock.TakeAsync(db, userId, ct);
        try
        {
            if (await db.ExecAsync(
                """
                update planned_payments set direction = $3, amount = $4, currency = $5, is_about = $6, planned_on = $7, planned_month = $8, name = $9, account_id = $10, category_id = $11, contract_id = $12, note = $13, updated_at = $14
                where user_id = $1 and id = $2
                """, ct, userId, id, f.Direction, f.Amount, f.Currency, f.About, f.Day, f.Month, f.Name, f.AccountId, f.CategoryId, f.ContractId, f.Note, time.GetUtcNow()) == 0) return Error.NotFound();
        }
        catch (PostgresException e) when (e.SqlState == PostgresErrorCodes.ForeignKeyViolation) { return Error.NotFound(); }
        await MatchAsync(db, time, userId, ct);
        return Result.Success;
    }

    /// <summary>"Kommt nicht mehr" and its way back. A payment that was met is not dropped: its link is taken back first.</summary>
    public static async Task<Result> DropAsync(IWriteDb db, TimeProvider time, Guid userId, Guid id, bool dropped, CancellationToken ct)
    {
        await PersonLock.TakeAsync(db, userId, ct);
        if (await OneAsync(db, userId, id, ct) is not { } p) return Error.NotFound();
        if (p.BookingId is not null) return Error.Conflict("planned.met", "A booking is linked to this payment.");
        await db.ExecAsync("update planned_payments set state = $3, met_source = null, met_at = null, updated_at = $4 where user_id = $1 and id = $2", ct, userId, id, dropped ? "dropped" : "open", time.GetUtcNow());
        return Result.Success;
    }

    public static async Task<Result> DeleteAsync(IWriteDb db, Guid userId, Guid id, CancellationToken ct)
    {
        await PersonLock.TakeAsync(db, userId, ct);
        if (await db.ExecAsync("delete from planned_payments where user_id = $1 and id = $2", ct, userId, id) == 0) return Error.NotFound();
        await db.ExecAsync($"delete from hint_answers where user_id = $1 and key like '{PlannedRules.Prefix}' || $2 || ':%'", ct, userId, id.ToString("N"));
        return Result.Success;
    }

    /// <summary>The answer to "is this the planned payment?": a yes links the booking, a no is remembered. Only a booking that can be it is taken; one that is gone, or of somebody else, is "not found".</summary>
    public static async Task<Result> AnswerAsync(IWriteDb db, TimeProvider time, Guid userId, Guid id, Guid bookingId, bool yes, CancellationToken ct)
    {
        await PersonLock.TakeAsync(db, userId, ct);
        if (await OneAsync(db, userId, id, ct) is not { Open: true } p) return Error.NotFound();
        var found = (await db.QueryAsync(CandidatesSql, ReadCandidate, ct, userId)).FirstOrDefault(b => b.Id == bookingId);
        if (found is null || !PlannedRules.Fits(p.Fields, found)) return Error.NotFound();
        if (yes)
        {
            await LinkAsync(db, time, userId, id, bookingId, "manual", ct);
            await db.ExecAsync("delete from hint_answers where user_id = $1 and key = $2", ct, userId, PlannedRules.Key(id, bookingId));      // an earlier "no" is over
        }
        else
        {
            await SamePaymentAnswers.StoreAsync(db, userId, PlannedRules.Key(id, bookingId), HintStore.Ignored, time.GetUtcNow(), ct);
            await MatchAsync(db, time, userId, ct);      // with this one out, another may be the only one left
        }
        return Result.Success;
    }

    /// <summary>Takes the "no" back: the question comes again.</summary>
    public static async Task<Result> AskAgainAsync(IWriteDb db, Guid userId, Guid id, Guid bookingId, CancellationToken ct)
    {
        await PersonLock.TakeAsync(db, userId, ct);
        return await db.ExecAsync("delete from hint_answers where user_id = $1 and key = $2", ct, userId, PlannedRules.Key(id, bookingId)) == 0 ? Error.NotFound() : Result.Success;
    }

    /// <summary>"Doch nicht diese Buchung": the link goes, the payment is open again, and the app does not make the same link by itself a second time.</summary>
    public static async Task<Result> UnlinkAsync(IWriteDb db, TimeProvider time, Guid userId, Guid id, CancellationToken ct)
    {
        await PersonLock.TakeAsync(db, userId, ct);
        if (await OneAsync(db, userId, id, ct) is not { BookingId: { } booking }) return Error.NotFound();
        await db.ExecAsync("update planned_payments set state = 'open', booking_id = null, met_source = null, met_at = null, updated_at = $3 where user_id = $1 and id = $2", ct, userId, id, time.GetUtcNow());
        await SamePaymentAnswers.StoreAsync(db, userId, PlannedRules.Key(id, booking), HintStore.Ignored, time.GetUtcNow(), ct);
        return Result.Success;
    }

    private static ValueTask<int> LinkAsync(IWriteDb db, TimeProvider time, Guid userId, Guid id, Guid bookingId, string source, CancellationToken ct) => db.ExecAsync(
        $"""
        update planned_payments p set state = 'met', booking_id = $3, met_source = $4, met_at = $5, updated_at = $5
        where p.user_id = $1 and p.id = $2 and {IsOpen("p")} and not exists (select 1 from planned_payments x where x.user_id = $1 and x.booking_id = $3)
        """, ct, userId, id, bookingId, source, time.GetUtcNow());

    /// <summary>Links the bookings that are surely a planned payment (<see cref="PlannedRules.Find"/>). The caller holds the person's lock.</summary>
    public static async Task<int> MatchAsync(IWriteDb db, TimeProvider time, Guid userId, CancellationToken ct)
    {
        var open = await db.QueryAsync(OpenSql, Read, ct, userId);
        if (open.Count == 0) return 0;
        var bookings = await db.QueryAsync(CandidatesSql, ReadCandidate, ct, userId);
        if (bookings.Count == 0) return 0;
        var refused = (await db.QueryAsync(RefusedSql, r => r.GetString(0), ct, userId)).ToHashSet(StringComparer.Ordinal);
        var linked = 0;
        foreach (var f in PlannedRules.Find(open, bookings, refused).Where(f => f.Sure)) linked += await LinkAsync(db, time, userId, f.Payment.Id, f.Booking.Id, "auto", ct);
        return linked;
    }

    /// <summary>After an import, a sync or a booking by hand, in a transaction of its own.</summary>
    public static async Task MatchAsync(NpgsqlDataSource db, TimeProvider time, Guid userId, CancellationToken ct = default) =>
        await db.InTransactionAsync(async (conn, tx) =>
        {
            var on = new ConnDb(conn, tx);
            await PersonLock.TakeAsync(on, userId, ct);
            return await MatchAsync(on, time, userId, ct);
        }, ct);

    /// <summary>A stored booking takes the place of another (a pending row that is now booked, a copy that is merged): the planned payment it met goes with it.</summary>
    public static ValueTask<int> MoveAsync(IWriteDb db, Guid userId, Guid from, Guid to, CancellationToken ct) => db.ExecAsync(
        "update planned_payments p set booking_id = $3 where p.user_id = $1 and p.booking_id = $2 and not exists (select 1 from planned_payments x where x.user_id = $1 and x.booking_id = $3)", ct, userId, from, to);
}
