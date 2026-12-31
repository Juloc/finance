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

/// <summary>What narrows the timeline (<c>Counted</c>: only what the analysis counts, read through <c>counted_rows</c> so a refund sits under its original's category; <c>Uncategorised</c>: no category; <c>AccountIds</c>: several accounts; <c>NotSavings</c>: with <c>Counted</c>, not the rows of the category tree <c>savings</c>, which a spending figure leaves out): words in the counterparty or purpose, the direction of the money ("in" or "out"), a period of days (both ends included), categories (with their subcategories), a merchant, only the categories nobody has confirmed, only transfers, the payments of a contract or of any contract, no transfers, the bookings named (a budget's counted ones).</summary>
public sealed record BookingFilter(string? Text = null, string? Direction = null, DateOnly? From = null, DateOnly? To = null,
    Guid[]? CategoryIds = null, Guid? MerchantId = null, bool Unconfirmed = false, bool OnlyTransfers = false, Guid? CollectionId = null, Guid? ContractId = null, Guid[]? Ids = null, string? Part = null, DateOnly? Today = null, bool Counted = false, bool Uncategorised = false, Guid[]? AccountIds = null, bool NotSavings = false, string[]? Counterparties = null, decimal? Min = null, decimal? Max = null, bool WithContract = false, bool NoTransfers = false)
{
    public static readonly string[] Directions = ["in", "out"];
}

/// <summary>
/// The bookings of a person. Every statement names the owner (DATA-03); an account or a refunded booking of somebody else is refused by the
/// composite keys, so it ends as "not found". Bookings by hand exist only on manual accounts: on an account a file or a bank fills, they would
/// stand beside the real ones and count twice.
/// </summary>
public sealed class BookingStore(NpgsqlDataSource db, BookingWriter writer, Assigner assigner, TimeProvider time)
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
    public static readonly string[] OwnerColumns = ["note", "is_ignored", "transfer_id", "refund_of_id", "category_id", "category_source", "category_by_guest", "merchant_id", "is_transfer", "transfer_source", "contract_id", "contract_source", "merchant_source", "shown_day", "shown_purpose"];

    /// <summary>
    /// The one definition of "untouched" (ARCHITECTURE 6.6) as a condition on the bookings table under <paramref name="a"/>: nothing a person added
    /// (a note, ignoring, a transfer, a refund, a contract link, split lines, a decided tax case) and no other booking pointing at it as its refund. A sync deletes only such a pending row.
    /// </summary>
    public static string Untouched(string a) =>
        $"""
         {a}.note = '' and not {a}.is_ignored and {a}.transfer_id is null and {a}.refund_of_id is null
           and coalesce({a}.category_source, '') not in ('manual', 'import') and coalesce({a}.transfer_source, '') not in ('manual', 'import', 'none')
           and coalesce({a}.contract_source, '') not in ('manual', 'none')
           and coalesce({a}.merchant_source, '') not in ('import', 'manual', 'provider') and {a}.shown_day is null and {a}.shown_purpose is null
           and not exists (select 1 from booking_lines l where l.user_id = {a}.user_id and l.booking_id = {a}.id)
           and not exists (select 1 from booking_collections m where m.user_id = {a}.user_id and m.booking_id = {a}.id)
           and not exists (select 1 from booking_ratings g where g.user_id = {a}.user_id and g.booking_id = {a}.id)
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
    /// <c>$19</c> to <c>$22</c> counted, uncategorised, several accounts and not the savings tree, <c>$24</c> and <c>$25</c> the amount from and to without its sign, <c>$26</c> only payments of a contract and <c>$27</c> no transfers, <c>$17</c> and <c>$18</c> the part of time (<c>past</c> is everything but the future below, <c>ahead</c> is the pending rows and those dated after today, from today on; a pending row that ended is never still to come).
    /// </summary>
    internal const string Conditions =
        """
        user_id = $1 and ($2::uuid is null or account_id = $2)
               and ($6::text is null or strpos(lower(counterparty || ' ' || purpose), lower($6)) > 0)
               and ($7::text is null or $19 or ($7 = 'in' and amount > 0) or ($7 = 'out' and amount < 0))
               and ($24::numeric is null or abs(amount) >= $24) and ($25::numeric is null or abs(amount) <= $25)
               and ($8::date is null or day >= $8) and ($9::date is null or day <= $9)
               and ($10::uuid[] is null or $19 or category_id in (select id from wanted))
               and (not $20 or $19 or category_id is null)
               and ($21::uuid[] is null or $19 or account_id = any($21))
               and ($11::uuid is null or merchant_id = $11)
               and (not $12 or category_source in ('rule', 'learned', 'catalog', 'contract'))
               and (not $13 or is_transfer)
               and ($14::uuid is null or id in (select m.booking_id from booking_collections m where m.user_id = $1 and m.collection_id = $14))
               and ($15::uuid is null or contract_id = $15)
               and (not $26 or contract_id is not null)
               and (not $27 or not is_transfer)
               and ($16::uuid[] is null or id = any($16))
               and ($23::text[] is null or counterparty = any($23))
               and ($17::text is null or ($17 = 'past' and (day is null or day < $18 or (day = $18 and status = 'booked') or (day >= $18 and ended_at is not null)))
                    or ($17 = 'ahead' and day >= $18 and ended_at is null and (status = 'pending' or day > $18)))
               and (not $19 or id in (select cr.booking_id from counted_rows cr
                                      where cr.user_id = $1 and cr.status = 'booked'
                                        and ($8::date is null or cr.day >= $8) and ($9::date is null or cr.day <= $9)
                                        and ($10::uuid[] is null or cr.category_id in (select id from wanted))
                                        and (not $20 or cr.category_id is null)
                                        and (not $22 or cr.category_id is null or cr.category_id not in (select id from savings))
                                        and ($7::text is null or ($7 = 'in' and cr.amount > 0 and cr.original_account_id is null) or ($7 = 'out' and (cr.amount < 0 or cr.original_account_id is not null)))
                                        and ($21::uuid[] is null or (cr.account_id = any($21) and (cr.original_account_id is null or cr.original_account_id = any($21))))))
        """;

    internal static object?[] Arguments(Guid userId, Guid? accountId, Guid? afterId, DateOnly? afterDay, int limit, BookingFilter f) =>
        [userId, accountId, afterId, afterDay, limit, f.Text, f.Direction, f.From, f.To, f.CategoryIds, f.MerchantId, f.Unconfirmed, f.OnlyTransfers, f.CollectionId, f.ContractId, f.Ids, f.Part, f.Today, f.Counted, f.Uncategorised, f.AccountIds, f.NotSavings, f.Counterparties, f.Min, f.Max, f.WithContract, f.NoTransfers];

    /// <summary>Most real rows of the future one answer holds.</summary>
    public const int AheadLimit = 2000;

    /// <summary>One row that has not moved the booked balance yet: a pending one (whatever its day) or a booked one dated after <c>today</c>.</summary>
    public sealed record Coming(Guid Id, Guid AccountId, DateOnly? Day, decimal Amount, string Currency, string Label, bool Pending);

    private const string ComingSql =
"""
        select id, account_id, day, amount, currency, label, pending from (
          (select id, account_id, day, amount, currency, case when counterparty <> '' then counterparty else purpose end as label, true as pending from bookings
           where user_id = $1 and account_id = any($2) and not is_ignored and status = 'pending' and ended_at is null)
          union all
          (select id, account_id, day, amount, currency, case when counterparty <> '' then counterparty else purpose end, false from bookings
           where user_id = $1 and account_id = any($2) and not is_ignored and status = 'booked' and day > $3)) c
        order by day nulls first, id limit $4
        """;

    private static Coming ReadComing(NpgsqlDataReader r) => new(r.GetGuid(0), r.GetGuid(1), r.IsDBNull(2) ? null : r.GetFieldValue<DateOnly>(2), r.GetDecimal(3), r.GetString(4), r.GetString(5), r.GetBoolean(6));

    /// <summary>The rows the forecast adds to the booked balance (ARCHITECTURE 16.3) as a statement of a batch of the caller's, for every account of the person: every pending row and every booked row dated after <paramref name="today"/>, never an ignored one, at most <see cref="AheadLimit"/>.</summary>
    public static SqlBatch.Rows<Coming> AddComing(SqlBatch batch, Guid userId, DateOnly today) =>
        batch.Add(ComingSql.Replace("account_id = any($2) and ", "account_id = any(select id from accounts where user_id = $1) and $2::uuid[] is null and ", StringComparison.Ordinal), ReadComing, userId, null, today, AheadLimit);

    /// <summary>
    /// The debits that could be the purchase of a security: booked, not ignored, not a transfer, with an ISIN-like or WKN-like text (the depot's matcher decides whether it is one). The counterparty and the purpose
    /// are the text. At most 3 000, newest first; what the depot has already made a trade of or dismissed is left out by the caller.
    /// </summary>
    public Task<List<(Guid Id, DateOnly Day, decimal Amount, string Currency, string Text)>> SecurityCandidatesAsync(Guid userId, CancellationToken ct = default) =>
        db.QueryAsync(SecurityCandidatesSql, ReadCandidate, ct, userId);

    /// <summary><see cref="SecurityCandidatesAsync"/> as a statement of a page's batch.</summary>
    public static SqlBatch.Rows<(Guid Id, DateOnly Day, decimal Amount, string Currency, string Text)> AddSecurityCandidates(SqlBatch batch, Guid userId) => batch.Add(SecurityCandidatesSql, ReadCandidate, userId);

    private const string SecurityCandidatesSql =
        """
        select id, day, amount, currency, counterparty || ' ' || purpose from bookings
        where user_id = $1 and status = 'booked' and amount < 0 and not is_ignored and not is_transfer and day is not null
          and (purpose ~* '(wkn|[a-z]{2}[a-z0-9]{9}[0-9]|\?[0-9][0-9])' or counterparty ~* '[a-z]{2}[a-z0-9]{9}[0-9]')
        order by day desc, id desc limit 3000
        """;

    private static (Guid Id, DateOnly Day, decimal Amount, string Currency, string Text) ReadCandidate(NpgsqlDataReader r) => (r.GetGuid(0), r.GetFieldValue<DateOnly>(1), r.GetDecimal(2), r.GetString(3), r.GetString(4));

    /// <summary><see cref="DailySumsAllAsync"/> for every account of the person, as a statement of a batch of the caller's.</summary>
    public static SqlBatch.Rows<(Guid AccountId, string Currency, DateOnly Day, decimal Sum)> AddDailySums(SqlBatch batch, Guid userId) => batch.Add(
        "select account_id, currency, day, sum(amount) from bookings where user_id = $1 and status = 'booked' and day is not null group by account_id, currency, day",
        r => (r.GetGuid(0), r.GetString(1), r.GetFieldValue<DateOnly>(2), r.GetDecimal(3)), userId);

    /// <summary>The same for every currency at once: the booked rows of each account, currency and day (the walk of a net-worth history). <paramref name="since"/>: only the days from it on, which is all a balance of today needs after its newest figure.</summary>
    public Task<List<(Guid AccountId, string Currency, DateOnly Day, decimal Sum)>> DailySumsAllAsync(Guid userId, Guid[] accountIds, CancellationToken ct = default, DateOnly? since = null) =>
        db.QueryAsync(
            """
            select account_id, currency, day, sum(amount) from bookings
            where user_id = $1 and account_id = any($2) and status = 'booked' and day is not null and ($3::date is null or day >= $3) group by account_id, currency, day
            """, r => (r.GetGuid(0), r.GetString(1), r.GetFieldValue<DateOnly>(2), r.GetDecimal(3)), ct, userId, accountIds, since);

    /// <summary>
    /// A booking by hand inside the caller's transaction, also for a person who may book on a shared account (ARCHITECTURE 17.2): <paramref name="userId"/> is the
    /// owner, <paramref name="madeBy"/> the person who booked (null: the owner). The booking is the account's: its owner is the owner's; a guest's booking is assigned nothing (<see cref="AssignmentContext.None"/>). The caller looks for transfers after the commit (not for a guest's).
    /// </summary>
    public async Task<Result<Booking>> AddManualInAsync(Finance.Logic.IWriteDb db, Guid userId, Guid accountId, DateOnly day, Money money, string counterparty, string purpose, string note, Guid? madeBy, CancellationToken ct)
    {
        var id = Ids.New();
        var byHand = await db.QueryAsync($"select {Finance.Accounts.AccountStore.ByHand} from accounts where user_id = $1 and id = $2", r => r.GetBoolean(0), ct, userId, accountId);
        if (byHand.Count == 0) return Error.NotFound();
        if (!byHand[0]) return Error.Conflict("booking.account_not_manual", "Bookings by hand go only onto a manual account.");
        await db.ExecAsync(AccountLock.Sql, ct, accountId);
        var guest = madeBy is { } by && by != userId;
        var context = guest ? AssignmentContext.None : await assigner.LoadAsync(db, userId, ct);
        await writer.InsertAsync(db, userId, accountId, time.GetUtcNow(), [new NewBooking(id, ManualPrefix + id, "booked", day, null, money.Amount, money.Currency, counterparty, purpose, null, null, null, null)], context, ct, Finance.Sources.OriginStamp.Manual);
        // a guest's row is linked to no contract ('none', which the owner can still override by hand), so it is no evidence for the contract jobs either
        await db.ExecAsync("update bookings set note = $3, made_by = $4, contract_source = case when $4::uuid is null then contract_source else 'none' end where user_id = $1 and id = $2", ct, userId, id, note, guest ? madeBy : null);
        return (await db.QueryAsync($"select {Columns} from bookings where user_id = $1 and id = $2", Read, ct, userId, id))[0];
    }

    /// <summary>
    /// Sets the note of a booking inside the caller's transaction. <paramref name="expected"/> is the <c>updated_at</c> the person read: a booking that changed meanwhile is
    /// <c>booking.changed</c>, so two people editing one booking never overwrite each other silently (ARCHITECTURE 17.2). Null checks nothing (the owner's own page).
    /// </summary>
    public async Task<Result> SetNoteInAsync(Finance.Logic.IWriteDb db, Guid userId, Guid id, string note, DateTimeOffset? expected, CancellationToken ct)
    {
        var changed = await db.ExecAsync("update bookings set note = $3, updated_at = $4 where user_id = $1 and id = $2 and ($5::timestamptz is null or updated_at = $5)", ct, userId, id, note, time.GetUtcNow(), expected);
        if (changed > 0)
        {
            await Finance.Sources.BookingOrigins.AddAsync(db, userId, [id], Finance.Sources.OriginStamp.Manual, Finance.Sources.BookingOrigins.Edited, time.GetUtcNow(), ct, ["note"]);
            return Result.Success;
        }
        return (await db.QueryAsync("select exists (select 1 from bookings where user_id = $1 and id = $2)", r => r.GetBoolean(0), ct, userId, id))[0] ? Changed : Error.NotFound();
    }

    public static readonly Error Changed = Error.Conflict("booking.changed", "The booking was changed by somebody else meanwhile.");

    public Task<Booking?> FindAsync(Guid userId, Guid id, CancellationToken ct = default) =>
        db.FirstAsync($"select {Columns} from bookings where user_id = $1 and id = $2", Read, ct, userId, id);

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
