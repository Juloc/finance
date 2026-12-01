using System.Globalization;
using Base.Core;
using Base.Data;
using Finance.Accounts;
using Finance.Audit;
using Finance.Categories;
using Finance.Transfers;
using Npgsql;

namespace Finance.Bookings;

/// <summary>A booking as the browser sees it. The source row (<c>raw</c>) and the IBAN token never leave the server.</summary>
public sealed record Booking(
    Guid Id, Guid AccountId, string Key, string Status, DateOnly? Day, DateOnly? BookingDay, DateOnly? ValueDay, decimal Amount, string Currency,
    string Counterparty, string Purpose, string Note, bool IsIgnored, Guid? TransferId, Guid? RefundOfId, DateTimeOffset? EndedAt,
    Guid? CategoryId, string? CategorySource, Guid? MerchantId, bool IsTransfer, string? TransferSource, Guid[] CollectionIds, bool HasLines, Guid? ContractId, string? ContractSource, DateTimeOffset UpdatedAt)
{
    /// <summary>A booking made by hand has the key <c>manual:&lt;id&gt;</c> (ARCHITECTURE 3.2).</summary>
    public bool IsManual => Key.StartsWith(BookingStore.ManualPrefix, StringComparison.Ordinal);
}

/// <summary>A booking that another one points at, as a dialog shows it: the other leg of a transfer, the booking a refund refunds, a refund of this booking.</summary>
public sealed record LinkedBooking(Guid Id, Guid AccountId, DateOnly? Day, string Amount, string Currency, string Counterparty);

/// <summary>What a booking is when somebody asks for its id (ARCHITECTURE 3.2): it is there, a booking replaced it, it is gone, or it never was.</summary>
public abstract record BookingResolution
{
    public sealed record Found(Booking Booking) : BookingResolution;
    public sealed record ReplacedBy(Guid Id) : BookingResolution;
    public sealed record Gone : BookingResolution;
    public sealed record NeverExisted : BookingResolution;
}

/// <summary>The longest text of a booking: what the API takes from a person, and what a file's text is cut to.</summary>
public static class BookingLimits
{
    public const int Counterparty = 200, Purpose = 500, Note = 2000;
}

/// <summary>What narrows the timeline (<c>Counted</c>: only what the analysis counts, read through <c>counted_rows</c> so a refund sits under its original's category; <c>Uncategorised</c>: no category; <c>AccountIds</c>: several accounts; <c>NotSavings</c>: with <c>Counted</c>, not the rows of the category tree <c>savings</c>, which a spending figure leaves out): words in the counterparty or purpose, the direction of the money ("in" or "out"), a period of days (both ends included), categories (with their subcategories), a merchant, only the categories nobody has confirmed, only transfers, the payments of a contract, the bookings named (a budget's counted ones).</summary>
public sealed record BookingFilter(string? Text = null, string? Direction = null, DateOnly? From = null, DateOnly? To = null,
    Guid[]? CategoryIds = null, Guid? MerchantId = null, bool Unconfirmed = false, bool OnlyTransfers = false, Guid? CollectionId = null, Guid? ContractId = null, Guid[]? Ids = null, string? Part = null, DateOnly? Today = null, bool Counted = false, bool Uncategorised = false, Guid[]? AccountIds = null, bool NotSavings = false)
{
    public static readonly string[] Directions = ["in", "out"];
}

/// <summary>
/// The bookings of a person. Every statement names the owner (DATA-03); an account or a refunded booking of somebody else is refused by the
/// composite keys, so it ends as "not found". Bookings by hand exist only on manual accounts: on an account a file or a bank fills, they would
/// stand beside the real ones and count twice.
/// </summary>
public sealed class BookingStore(NpgsqlDataSource db, AppAuditStore audit, BookingWriter writer, Assigner assigner, TransferService transfers, TimeProvider time)
{
    public const string ManualPrefix = "manual:";

    internal const string Columns =
        """
        id, account_id, key, status, day, booking_day, value_day, amount, currency, counterparty, purpose, note, is_ignored, transfer_id, refund_of_id, ended_at,
        category_id, category_source, merchant_id, is_transfer, transfer_source,
        array(select m.collection_id from booking_collections m where m.user_id = bookings.user_id and m.booking_id = bookings.id order by m.collection_id),
        exists (select 1 from booking_lines l where l.user_id = bookings.user_id and l.booking_id = bookings.id),
        contract_id, contract_source, updated_at
        """;

    /// <summary>
    /// The columns of a booking a person owns (ARCHITECTURE 0): a sync or an import never writes them. A later milestone's owner field (a category the
    /// person chose, a collection, a contract link) is added here <b>and</b> to <see cref="Untouched"/>; the test over the table's columns turns red
    /// until it is.
    /// </summary>
    public static readonly string[] OwnerColumns = ["note", "is_ignored", "transfer_id", "refund_of_id", "category_id", "category_source", "merchant_id", "is_transfer", "transfer_source", "contract_id", "contract_source"];

    /// <summary>
    /// The one definition of "untouched" (ARCHITECTURE 6.6) as a condition on the bookings table under <paramref name="a"/>: nothing a person added
    /// (a note, ignoring, a transfer, a refund, a contract link, split lines, a decided tax case) and no other booking pointing at it as its refund. A sync deletes only such a pending row.
    /// </summary>
    public static string Untouched(string a) =>
        $"""
         {a}.note = '' and not {a}.is_ignored and {a}.transfer_id is null and {a}.refund_of_id is null
           and coalesce({a}.category_source, '') not in ('manual', 'import') and coalesce({a}.transfer_source, '') not in ('manual', 'import')
           and coalesce({a}.contract_source, '') not in ('manual', 'none')
           and not exists (select 1 from booking_lines l where l.user_id = {a}.user_id and l.booking_id = {a}.id)
           and not exists (select 1 from booking_collections m where m.user_id = {a}.user_id and m.booking_id = {a}.id)
           and not exists (select 1 from bookings o where o.user_id = {a}.user_id and o.refund_of_id = {a}.id)
           and not {DecidedCase(a)}
         """;

    /// <summary>
    /// A condition on the bookings table under <paramref name="a"/>: the person decided a tax case of it (confirmed or rejected it, or touched a suggestion, ARCHITECTURE 20.9). The case is theirs, and it goes with the booking
    /// (<c>on delete cascade</c>), so nothing automatic may delete or restructure such a booking.
    /// </summary>
    public static string DecidedCase(string a) =>
        $"exists (select 1 from tax_candidates t where t.user_id = {a}.user_id and t.booking_id = {a}.id and (t.status <> 'suggested' or t.reviewed_at is not null))";

    internal static Booking Read(NpgsqlDataReader r) => new(
        r.GetGuid(0), r.GetGuid(1), r.GetString(2), r.GetString(3), Day(r, 4), Day(r, 5), Day(r, 6), r.GetDecimal(7), r.GetString(8),
        r.GetString(9), r.GetString(10), r.GetString(11), r.GetBoolean(12), r.IsDBNull(13) ? null : r.GetGuid(13), r.IsDBNull(14) ? null : r.GetGuid(14),
        r.IsDBNull(15) ? null : r.Time(15), r.IsDBNull(16) ? null : r.GetGuid(16), r.TextOrNull(17), r.IsDBNull(18) ? null : r.GetGuid(18), r.GetBoolean(19), r.TextOrNull(20), r.GetFieldValue<Guid[]>(21), r.GetBoolean(22), r.IsDBNull(23) ? null : r.GetGuid(23), r.TextOrNull(24), r.Time(25));

    private static DateOnly? Day(NpgsqlDataReader r, int column) => r.IsDBNull(column) ? null : r.GetFieldValue<DateOnly>(column);

    internal const string With = """
        with recursive wanted as (select id from categories where user_id = $1 and id = any($10::uuid[]) union select c.id from categories c join wanted w on c.parent_id = w.id where c.user_id = $1),
          savings as (select id from categories where user_id = $1 and key = 'savings' union select c.id from categories c join savings s on c.parent_id = s.id where c.user_id = $1)
        """;

    /// <summary>
    /// What narrows a list of bookings, in one place for the timeline and for the rows that are still to come: <c>$1</c> person, <c>$2</c> account, <c>$6</c> to <c>$16</c> the filter,
    /// <c>$19</c> to <c>$22</c> counted, uncategorised, several accounts and not the savings tree, <c>$17</c> and <c>$18</c> the part of time (<c>past</c> is everything but the future below, <c>ahead</c> is the pending rows and those dated after today, from today on).
    /// </summary>
    internal const string Conditions =
        """
        user_id = $1 and ($2::uuid is null or account_id = $2)
               and ($6::text is null or strpos(lower(counterparty || ' ' || purpose), lower($6)) > 0)
               and ($7::text is null or $19 or ($7 = 'in' and amount > 0) or ($7 = 'out' and amount < 0))
               and ($8::date is null or day >= $8) and ($9::date is null or day <= $9)
               and ($10::uuid[] is null or $19 or category_id in (select id from wanted))
               and (not $20 or $19 or category_id is null)
               and ($21::uuid[] is null or $19 or account_id = any($21))
               and ($11::uuid is null or merchant_id = $11)
               and (not $12 or category_source in ('rule', 'learned', 'catalog'))
               and (not $13 or is_transfer)
               and ($14::uuid is null or id in (select m.booking_id from booking_collections m where m.user_id = $1 and m.collection_id = $14))
               and ($15::uuid is null or contract_id = $15)
               and ($16::uuid[] is null or id = any($16))
               and ($17::text is null or ($17 = 'past' and (day is null or day < $18 or (day = $18 and status = 'booked')))
                    or ($17 = 'ahead' and day >= $18 and (status = 'pending' or day > $18)))
               and (not $19 or id in (select cr.booking_id from counted_rows cr
                                      where cr.user_id = $1 and cr.status = 'booked'
                                        and ($10::uuid[] is null or cr.category_id in (select id from wanted))
                                        and (not $20 or cr.category_id is null)
                                        and (not $22 or cr.category_id is null or cr.category_id not in (select id from savings))
                                        and ($7::text is null or ($7 = 'in' and cr.amount > 0 and cr.original_account_id is null) or ($7 = 'out' and (cr.amount < 0 or cr.original_account_id is not null)))
                                        and ($21::uuid[] is null or (cr.account_id = any($21) and (cr.original_account_id is null or cr.original_account_id = any($21))))))
        """;

    internal static object?[] Arguments(Guid userId, Guid? accountId, Guid? afterId, DateOnly? afterDay, int limit, BookingFilter f) =>
        [userId, accountId, afterId, afterDay, limit, f.Text, f.Direction, f.From, f.To, f.CategoryIds, f.MerchantId, f.Unconfirmed, f.OnlyTransfers, f.CollectionId, f.ContractId, f.Ids, f.Part, f.Today, f.Counted, f.Uncategorised, f.AccountIds, f.NotSavings];

    /// <summary>Most real rows of the future one answer holds.</summary>
    public const int AheadLimit = 2000;

    /// <summary>
    /// The pending rows and those dated after today, from <paramref name="today"/> to <paramref name="to"/>, oldest day first (at most <see cref="AheadLimit"/>): the real rows of the future
    /// (ARCHITECTURE 14.4). <c>Truncated</c> says there were more: the caller then ends its answer before the last day it has and the rest is asked for from there.
    /// </summary>
    public async Task<(List<Booking> Rows, bool Truncated)> AheadAsync(Guid userId, Guid? accountId, BookingFilter filter, DateOnly today, DateOnly to, CancellationToken ct = default)
    {
        var rows = await db.QueryAsync($"{With} select {Columns} from bookings where {Conditions} and $3::uuid is null and $4::date is null and $5 > 0 order by day, id limit $5", Read, ct,
            Arguments(userId, accountId, null, null, AheadLimit + 1, filter with { To = to, Part = "ahead", Today = today }));
        return rows.Count > AheadLimit ? (rows[..AheadLimit], true) : (rows, false);
    }

    /// <summary>
    /// The timeline, newest day first, then newest id; bookings without a day come last (LIST-01). The cursor is the (day, id) of the last row,
    /// and the condition below is exactly "comes after it" in that order, so the index <c>bookings_timeline_idx</c> reads straight on.
    /// </summary>
    public async Task<Page<Booking>> ListAsync(Guid userId, Guid? accountId, BookingFilter filter, PageRequest page, CancellationToken ct = default)
    {
        var (afterDay, afterId) = BookingCursor.Parse(page.Cursor);
        var rows = await db.QueryAsync(
            $"""
             {With} select {Columns} from bookings
             where {Conditions}
               and ($3::uuid is null
                    or ($4::date is not null and (day < $4 or (day = $4 and id < $3) or day is null))
                    or ($4::date is null and day is null and id < $3))
             order by day desc nulls last, id desc limit $5
             """, Read, ct, Arguments(userId, accountId, afterId, afterDay, page.Limit + 1, filter));
        return Page<Booking>.From(rows, page.Limit, b => BookingCursor.Of(b.Day, b.Id));
    }

    /// <summary>One row that has not moved the booked balance yet: a pending one (whatever its day) or a booked one dated after <c>today</c>.</summary>
    public sealed record Coming(Guid Id, Guid AccountId, DateOnly? Day, decimal Amount, string Currency, string Label, bool Pending);

    /// <summary>
    /// The rows the forecast adds to the booked balance (ARCHITECTURE 16.3): every pending row and every booked row dated after <paramref name="today"/>, of the accounts named, never an ignored one. A transfer counts: it moves the
    /// money of the account the forecast looks at. At most <see cref="AheadLimit"/> (a person has a handful).
    /// </summary>
    public Task<List<Coming>> ComingAsync(Guid userId, Guid[] accountIds, DateOnly today, CancellationToken ct = default) =>
        db.QueryAsync(
            """
            select id, account_id, day, amount, currency, label, pending from (
              (select id, account_id, day, amount, currency, case when counterparty <> '' then counterparty else purpose end as label, true as pending from bookings
               where user_id = $1 and account_id = any($2) and not is_ignored and status = 'pending')
              union all
              (select id, account_id, day, amount, currency, case when counterparty <> '' then counterparty else purpose end, false from bookings
               where user_id = $1 and account_id = any($2) and not is_ignored and status = 'booked' and day > $3)) c
            order by day nulls first, id limit $4
            """, r => new Coming(r.GetGuid(0), r.GetGuid(1), r.IsDBNull(2) ? null : r.GetFieldValue<DateOnly>(2), r.GetDecimal(3), r.GetString(4), r.GetString(5), r.GetBoolean(6)), ct, userId, accountIds, today, AheadLimit);

    /// <summary>
    /// The sum of the booked rows of each day, per account, in one currency: what the walk of a balance from one day to another adds up
    /// (<see cref="Balances.BalanceHistory"/>). Pending rows have not moved the money yet, and a row without a day belongs to no day.
    /// </summary>
    public Task<List<(Guid AccountId, DateOnly Day, decimal Sum)>> DailySumsAsync(Guid userId, Guid[] accountIds, string currency, CancellationToken ct = default) =>
        db.QueryAsync(
            """
            select account_id, day, sum(amount) from bookings
            where user_id = $1 and account_id = any($2) and currency = $3 and status = 'booked' and day is not null group by account_id, day
            """, r => (r.GetGuid(0), r.GetFieldValue<DateOnly>(1), r.GetDecimal(2)), ct, userId, accountIds, currency);

    /// <summary>
    /// The debits that could be the purchase of a security: booked, not ignored, not a transfer, with an ISIN-like or WKN-like text (the depot's matcher decides whether it is one). The counterparty and the purpose
    /// are the text. At most 3 000, newest first; what the depot has already made a trade of or dismissed is left out by the caller.
    /// </summary>
    public Task<List<(Guid Id, DateOnly Day, decimal Amount, string Currency, string Text)>> SecurityCandidatesAsync(Guid userId, CancellationToken ct = default) =>
        db.QueryAsync(
            """
            select id, day, amount, currency, counterparty || ' ' || purpose from bookings
            where user_id = $1 and status = 'booked' and amount < 0 and not is_ignored and not is_transfer and day is not null
              and (purpose ~* '(wkn|[a-z]{2}[a-z0-9]{9}[0-9]|\?[0-9][0-9])' or counterparty ~* '[a-z]{2}[a-z0-9]{9}[0-9]')
            order by day desc, id desc limit 3000
            """, r => (r.GetGuid(0), r.GetFieldValue<DateOnly>(1), r.GetDecimal(2), r.GetString(3), r.GetString(4)), ct, userId);

    /// <summary>The same for every currency at once: the booked rows of each account, currency and day (the walk of a net-worth history). <paramref name="since"/>: only the days from it on, which is all a balance of today needs after its newest figure.</summary>
    public Task<List<(Guid AccountId, string Currency, DateOnly Day, decimal Sum)>> DailySumsAllAsync(Guid userId, Guid[] accountIds, CancellationToken ct = default, DateOnly? since = null) =>
        db.QueryAsync(
            """
            select account_id, currency, day, sum(amount) from bookings
            where user_id = $1 and account_id = any($2) and status = 'booked' and day is not null and ($3::date is null or day >= $3) group by account_id, currency, day
            """, r => (r.GetGuid(0), r.GetString(1), r.GetFieldValue<DateOnly>(2), r.GetDecimal(3)), ct, userId, accountIds, since);

    /// <summary>
    /// A booking by hand on a manual account, booked on <paramref name="day"/>, under the account's lock: an import of the same account is not
    /// reading its bookings while this one is written (<see cref="AccountLock"/>). It is inserted by <see cref="BookingWriter"/> like every booking, so it has
    /// its category and merchant at once.
    /// </summary>
    public async Task<Result<Booking>> AddManualAsync(Guid userId, Guid accountId, DateOnly day, Money money, string counterparty, string purpose, string note, CancellationToken ct = default)
    {
        var result = await db.InTransactionAsync(async (conn, tx) => await AddManualInAsync(conn, tx, userId, accountId, day, money, counterparty, purpose, note, null, ct), ct);
        if (result.Ok) await transfers.DetectAfterAsync(userId, [accountId]);
        return result;
    }

    /// <summary>
    /// The body of <see cref="AddManualAsync"/> inside the caller's transaction, for a person who may book on a shared account (ARCHITECTURE 17.2): <paramref name="userId"/> is the
    /// owner, <paramref name="madeBy"/> the person who booked (null: the owner). The booking is the account's: its owner is the owner's; a guest's booking is assigned nothing (<see cref="AssignmentContext.None"/>). The caller looks for transfers after the commit (not for a guest's).
    /// </summary>
    public async Task<Result<Booking>> AddManualInAsync(NpgsqlConnection conn, NpgsqlTransaction tx, Guid userId, Guid accountId, DateOnly day, Money money, string counterparty, string purpose, string note, Guid? madeBy, CancellationToken ct)
    {
        var id = Ids.New();
        await using (var find = conn.Cmd(tx, "select source from accounts where user_id = $1 and id = $2", userId, accountId))
            switch (await find.ExecuteScalarAsync(ct))
            {
                case null: return Error.NotFound();
                case not "manual": return Error.Conflict("booking.account_not_manual", "Bookings by hand go only onto a manual account.");
            }
        await conn.ExecAsync(tx, AccountLock.Sql, ct, accountId);
        var guest = madeBy is { } by && by != userId;
        var context = guest ? AssignmentContext.None : await assigner.LoadAsync(conn, tx, userId, ct);
        await writer.InsertAsync(conn, tx, userId, accountId, time.GetUtcNow(), [new NewBooking(id, ManualPrefix + id, "booked", day, null, money.Amount, money.Currency, counterparty, purpose, null, null, null, null)], context, ct);
        // a guest's row is linked to no contract ('none', which the owner can still override by hand), so it is no evidence for the contract jobs either
        await conn.ExecAsync(tx, "update bookings set note = $3, made_by = $4, contract_source = case when $4::uuid is null then contract_source else 'none' end where user_id = $1 and id = $2", ct, userId, id, note, guest ? madeBy : null);
        await using var read = conn.Cmd(tx, $"select {Columns} from bookings where user_id = $1 and id = $2", userId, id);
        await using var r = await read.ExecuteReaderAsync(ct);
        await r.ReadAsync(ct);
        return Read(r);
    }

    /// <summary>
    /// Sets the note of a booking inside the caller's transaction. <paramref name="expected"/> is the <c>updated_at</c> the person read: a booking that changed meanwhile is
    /// <c>booking.changed</c>, so two people editing one booking never overwrite each other silently (ARCHITECTURE 17.2). Null checks nothing (the owner's own page).
    /// </summary>
    public async Task<Result> SetNoteInAsync(NpgsqlConnection conn, NpgsqlTransaction tx, Guid userId, Guid id, string note, DateTimeOffset? expected, CancellationToken ct)
    {
        var changed = await conn.ExecAsync(tx, "update bookings set note = $3, updated_at = $4 where user_id = $1 and id = $2 and ($5::timestamptz is null or updated_at = $5)", ct, userId, id, note, time.GetUtcNow(), expected);
        if (changed > 0) return Result.Success;
        return await conn.Cmd(tx, "select exists (select 1 from bookings where user_id = $1 and id = $2)", userId, id).ExecuteScalarAsync(ct) is true ? Changed : Error.NotFound();
    }

    public static readonly Error Changed = Error.Conflict("booking.changed", "The booking was changed by somebody else meanwhile.");

    public Task<Booking?> FindAsync(Guid userId, Guid id, CancellationToken ct = default) =>
        db.FirstAsync($"select {Columns} from bookings where user_id = $1 and id = $2", Read, ct, userId, id);

    /// <summary>The bookings a booking is tied to: the other leg of its transfer, the booking it refunds, and the refunds of it.</summary>
    public async Task<(LinkedBooking? Partner, LinkedBooking? RefundOf, List<LinkedBooking> Refunds)> RelatedAsync(Guid userId, Booking b, CancellationToken ct = default)
    {
        static LinkedBooking Link(NpgsqlDataReader r) => new(r.GetGuid(0), r.GetGuid(1), r.IsDBNull(2) ? null : r.GetFieldValue<DateOnly>(2), MoneyJson.Text(r.GetDecimal(3)), r.GetString(4), r.GetString(5));
        const string Select = "select id, account_id, day, amount, currency, counterparty from bookings where user_id = $1 and ";
        var partner = b.TransferId is { } t ? (await db.QueryAsync(Select + "transfer_id = $2 and id <> $3", Link, ct, userId, t, b.Id)).FirstOrDefault() : null;
        var original = b.RefundOfId is { } o ? (await db.QueryAsync(Select + "id = $2", Link, ct, userId, o)).FirstOrDefault() : null;
        return (partner, original, await db.QueryAsync(Select + "refund_of_id = $2 order by day, id", Link, ct, userId, b.Id));
    }

    /// <summary>The note and the ignore mark of any booking. A sync or an import never writes these.</summary>
    public async Task<Result<Booking>> UpdateAsync(Guid userId, Guid id, string note, bool isIgnored, CancellationToken ct = default)
    {
        var booking = await db.FirstAsync($"update bookings set note = $3, is_ignored = $4, updated_at = $5 where user_id = $1 and id = $2 returning {Columns}", Read, ct, userId, id, note, isIgnored, time.GetUtcNow());
        return booking is null ? Error.NotFound() : booking;
    }

    /// <summary>
    /// Deletes a booking a person may delete: one made by hand, and a pending row of a bank that the bank no longer reports or that a booking replaced (its mark <c>ended_at</c>; owner question 8). Any other stays,
    /// because the next import or sync would only bring it back; it can be ignored. The id is remembered as gone (<see cref="ResolveAsync"/>).
    /// </summary>
    public async Task<Result> DeleteAsync(Guid userId, Guid id, CancellationToken ct = default)
    {
        var outcome = await DeleteManyAsync(userId, [id], ct);
        return outcome.Changed == 1 ? Result.Success
            : outcome.NotFound == 1 ? Error.NotFound()
            : Error.Conflict("booking.not_manual", "Only a booking made by hand, or a pending row the bank no longer reports, can be deleted; ignore this one instead.");
    }

    /// <summary>
    /// <see cref="DeleteAsync"/> for several at once, ALL in one transaction (all or nothing): the locks of the accounts the rows are on first, in the order of their ids (an import holds the lock and then touches rows, so taking
    /// them in the other order could make two wait for each other), then the rows, then the deletion in one statement. What cannot be deleted is counted as kept, what is not the person's as not found, and never named.
    /// </summary>
    public Task<BulkOutcome> DeleteManyAsync(Guid userId, Guid[] ids, CancellationToken ct = default) =>
        db.InTransactionAsync(async (conn, tx) =>
        {
            var accounts = new List<Guid>();
            await using (var owners = conn.Cmd(tx, "select distinct account_id from bookings where user_id = $1 and id = any($2) order by 1", userId, ids))
            await using (var r = await owners.ExecuteReaderAsync(ct))
                while (await r.ReadAsync(ct)) accounts.Add(r.GetGuid(0));
            foreach (var account in accounts) await conn.ExecAsync(tx, AccountLock.Sql, ct, account);
            var rows = new List<(Guid Id, Guid Account, string Key, string Status, bool Ended)>();
            await using (var find = conn.Cmd(tx, "select id, account_id, key, status, ended_at is not null from bookings where user_id = $1 and id = any($2) order by id for update", userId, ids))
            await using (var r = await find.ExecuteReaderAsync(ct))
                while (await r.ReadAsync(ct)) rows.Add((r.GetGuid(0), r.GetGuid(1), r.GetString(2), r.GetString(3), r.GetBoolean(4)));
            var deletable = rows.Where(x => x.Key.StartsWith(ManualPrefix, StringComparison.Ordinal) || (x.Status == "pending" && x.Ended)).ToList();
            if (deletable.Count > 0)
            {
                var now = time.GetUtcNow();
                await conn.ExecAsync(tx, "delete from bookings where user_id = $1 and id = any($2)", ct, userId, deletable.Select(x => x.Id).ToArray());
                await conn.ExecAsync(tx,
                    """
                    insert into booking_successors (user_id, old_id, new_id, account_id, old_key, at)
                    select $1, x.id, null, x.account, case when x.status = 'pending' then x.key end, $2 from unnest($3::uuid[], $4::uuid[], $5::text[], $6::text[]) as x(id, account, key, status)
                    on conflict (user_id, old_id) do nothing
                    """, ct, userId, now, deletable.Select(x => x.Id).ToArray(), deletable.Select(x => x.Account).ToArray(), deletable.Select(x => x.Key).ToArray(), deletable.Select(x => x.Status).ToArray());
                foreach (var gone in deletable) await audit.AddAsync(conn, tx, userId, "booking.deleted", gone.Id, new Dictionary<string, string> { ["account"] = gone.Account.ToString() }, ct);
            }
            return new BulkOutcome(deletable.Count, rows.Count - deletable.Count, ids.Length - rows.Count);
        }, ct);

    /// <summary>One note for several bookings in one statement, all in one transaction under the locks of their accounts (like <see cref="BookingCategories.BulkAsync"/>): the rows that already say it are left as they are.</summary>
    public Task<BulkOutcome> SetNotesAsync(Guid userId, Guid[] ids, string note, CancellationToken ct = default) =>
        db.InTransactionAsync(async (conn, tx) =>
        {
            var owned = new List<Guid>();
            var accounts = new List<Guid>();
            await using (var find = conn.Cmd(tx, "select id, account_id from bookings where user_id = $1 and id = any($2)", userId, ids))
            await using (var r = await find.ExecuteReaderAsync(ct))
                while (await r.ReadAsync(ct)) { owned.Add(r.GetGuid(0)); accounts.Add(r.GetGuid(1)); }
            foreach (var account in accounts.Distinct().Order()) await conn.ExecAsync(tx, AccountLock.Sql, ct, account);
            var changed = await conn.ExecAsync(tx, "update bookings set note = $3, updated_at = $4 where user_id = $1 and id = any($2) and note <> $3", ct, userId, owned.ToArray(), note, time.GetUtcNow());
            return new BulkOutcome(changed, owned.Count - changed, ids.Length - owned.Count);
        }, ct);

    /// <summary>
    /// What a booking id is (ARCHITECTURE 3.2, 6.6): the booking, or the booking that replaced it (the chain is followed, at most 5 links), or gone
    /// (deleted, rolled back, a pending row the bank dropped), or an id that never existed. Never an empty 404 for an id that once was.
    /// </summary>
    public async Task<BookingResolution> ResolveAsync(Guid userId, Guid id, CancellationToken ct = default)
    {
        if (await db.FirstAsync($"select {Columns} from bookings where user_id = $1 and id = $2", Read, ct, userId, id) is { } booking) return new BookingResolution.Found(booking);
        var current = id;
        for (var link = 0; link < 5; link++)
        {
            var successor = await db.QueryAsync("select new_id from booking_successors where user_id = $1 and old_id = $2", r => r.IsDBNull(0) ? (Guid?)null : r.GetGuid(0), ct, userId, current);
            if (successor.Count == 0) return link == 0 ? new BookingResolution.NeverExisted() : new BookingResolution.Gone();
            if (successor[0] is not { } next) return new BookingResolution.Gone();
            if (await db.ScalarAsync<bool>("select exists (select 1 from bookings where user_id = $1 and id = $2)", ct, userId, next)) return new BookingResolution.ReplacedBy(next);
            current = next;
        }
        return new BookingResolution.Gone();
    }
}

/// <summary>The one statement that remembers an id that is gone, or was replaced (ARCHITECTURE 3.2): <c>$3</c> is the booking that replaced it, or null.</summary>
public static class BookingSuccessors
{
    /// <summary>Parameters: user, old id, new id, account, old key (a replaced pending key, else null), moment.</summary>
    public const string Add = "insert into booking_successors (user_id, old_id, new_id, account_id, old_key, at) values ($1, $2, $3, $4, $5, $6) on conflict (user_id, old_id) do nothing";
}
