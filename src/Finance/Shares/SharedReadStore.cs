using Base.Core;
using Base.Data;
using Finance.Accounts;
using Finance.Balances;
using Finance.Bookings;
using Npgsql;

namespace Finance.Shares;

/// <summary>An account shared with the person: what the owner lets them see of it (no group, no counts-as, no connection, no IBAN token) and its current balance.</summary>
public sealed record SharedAccountDto(Guid Id, string Owner, string Mode, string Kind, string Name, string Institution, string Currency, string? IbanLast4, string Source, bool IsActive,
    BalanceDto? Balance, IReadOnlyList<BalanceDto> Balances);

/// <summary>A category of the owner as the guest's picker shows it.</summary>
public sealed record SharedCategoryDto(Guid Id, Guid? ParentId, string Key, string Name, int? Color, string? Icon, int Sort, bool Archived);

/// <summary>A merchant named by a shared booking: its name, colour and symbol and the version of its picture. Never its spellings or rules.</summary>
public sealed record SharedMerchantDto(Guid Id, string Name, int? Color, string? Icon, string? PictureVersion);

/// <summary>
/// <b>The one door to the rows other people shared</b> (ARCHITECTURE 17.1, 17.2): every statement reads a <c>shared_*</c> view with <c>person_id = @me</c>, never a table of the owner.
/// What a view does not carry (the raw row, a booking's key, an IBAN token, the contract link, the group, the connection) cannot reach a guest by a slip in a handler.
/// </summary>
public sealed class SharedReadStore(NpgsqlDataSource db)
{
    /// <summary>The mode the person has on the account when it is shared with them and accepted, else null: the same null for "no such account" and "not shared".</summary>
    public Task<string?> ModeOnAsync(Guid me, Guid accountId, CancellationToken ct = default) =>
        db.FirstAsync(ModeSql, r => r.GetString(0), ct, me, accountId);

    internal const string ModeSql = "select access from shared_accounts where person_id = $1 and id = $2";

    internal const string AccountsSql = "select x.id, u.name, x.access, x.kind, x.name, x.institution, x.currency, x.iban_last4, x.source, x.is_active from shared_accounts x join users u on u.id = x.owner_id where x.person_id = $1 and x.owner_id <> all($2::uuid[]) order by x.name, x.id";

    internal const string LatestBalancesSql =
        """
        select b.id, b.account_id, b.amount, b.currency, b.type, b.source, b.as_of, b.captured_at from shared_balances b
        where b.person_id = $1 and b.as_of = (select max(m.as_of) from shared_balances m where m.person_id = $1 and m.account_id = b.account_id and m.currency = b.currency)
        """;

    internal static (Guid Id, string Owner, string Mode, string Kind, string Name, string Institution, string Currency, string? Last4, string Source, bool Active) ReadAccount(NpgsqlDataReader r) =>
        (r.GetGuid(0), r.GetString(1), r.GetString(2), r.GetString(3), r.GetString(4), r.GetString(5), r.GetString(6), r.TextOrNull(7), r.GetString(8), r.GetBoolean(9));

    internal static Balance ReadBalance(NpgsqlDataReader r) => new(r.GetGuid(0), r.GetGuid(1), r.GetDecimal(2), r.GetString(3), r.GetString(4), r.GetString(5), r.GetFieldValue<DateOnly>(6), r.Time(7));

    public async Task<List<SharedAccountDto>> AccountsAsync(Guid me, CancellationToken ct = default) =>
        Compose(await db.QueryAsync(AccountsSql, ReadAccount, ct, me, Array.Empty<Guid>()), await db.QueryAsync(LatestBalancesSql, ReadBalance, ct, me));

    /// <summary>The accounts shared with the person with their current balance, from the two statements above (alone, or in the batch of a read that makes them anyway).</summary>
    internal static List<SharedAccountDto> Compose(IEnumerable<(Guid Id, string Owner, string Mode, string Kind, string Name, string Institution, string Currency, string? Last4, string Source, bool Active)> accounts, IEnumerable<Balance> balances)
    {
        var latest = balances.ToLookup(b => b.AccountId);
        return [.. accounts.Select(a =>
        {
            var current = CurrentBalance.Choose(latest[a.Id], a.Currency);
            return new SharedAccountDto(a.Id, a.Owner, a.Mode, a.Kind, a.Name, a.Institution, a.Currency, a.Last4, a.Source, a.Active,
                current.Headline is { } h ? ToDto(h) : null, [.. current.PerCurrency.Select(ToDto)]);
        })];
    }

    private static BalanceDto ToDto(Balance b) => BalanceDto.Of(b);

    internal const string BookingColumns =
        "id, account_id, status, day, booking_day, value_day, amount, currency, counterparty, purpose, note, is_ignored, is_transfer, refund_of_id, category_id, category_source, merchant_id, has_lines, is_manual, made_by_me, ended_at, updated_at";

    internal static BookingDto ReadBooking(NpgsqlDataReader r) => new(
        r.GetGuid(0), r.GetGuid(1), r.GetString(2), Day(r, 3), Day(r, 4), Day(r, 5), MoneyJson.Text(r.GetDecimal(6)), r.GetString(7), r.GetString(8), r.GetString(9), r.GetString(10), r.GetBoolean(11),
        null, r.IsDBNull(13) ? null : r.GetGuid(13), r.GetBoolean(18), r.IsDBNull(20) ? null : r.Time(20), r.IsDBNull(14) ? null : r.GetGuid(14), r.TextOrNull(15), r.IsDBNull(16) ? null : r.GetGuid(16),
        r.GetBoolean(12), null, [], r.GetBoolean(17), null, null, r.Time(21), r.GetBoolean(19)) { Value = r.GetDecimal(6) };

    private static DateOnly? Day(NpgsqlDataReader r, int i) => r.IsDBNull(i) ? null : r.GetFieldValue<DateOnly>(i);

    /// <summary>
    /// The timeline of one shared account in one statement: <c>$1</c> person, <c>$2</c> account, <c>$3</c> and <c>$4</c> the cursor, <c>$5</c> the limit, <c>$6</c> words, <c>$7</c> direction, <c>$8</c> and <c>$9</c> the days.
    /// Older: the rows after the cursor, newest first. Newer: the rows before the cursor, nearest first (oldest of them last in the answer's order), so a person who pages back to later days is given them too.
    /// </summary>
    internal static string BookingsSqlFor(bool newer) =>
        $"""
         select {BookingColumns} from shared_bookings
         where person_id = $1 and account_id = $2
           and ($6::text is null or strpos(lower(counterparty || ' ' || purpose), lower($6)) > 0)
           and ($7::text is null or ($7 = 'in' and amount > 0) or ($7 = 'out' and amount < 0))
           and ($8::date is null or day >= $8) and ($9::date is null or day <= $9)
           and {(newer
               ? "($3::uuid is not null and (($4::date is not null and (day > $4 or (day = $4 and id > $3))) or ($4::date is null and (day is not null or id > $3))))"
               : "($3::uuid is null or ($4::date is not null and (day < $4 or (day = $4 and id < $3) or day is null)) or ($4::date is null and day is null and id < $3))")}
         order by {(newer ? "day asc nulls first, id asc" : "day desc nulls last, id desc")} limit $5
         """;

    internal static readonly string BookingsSql = BookingsSqlFor(false);

    /// <summary>The timeline of one shared account, newest day first: words, the direction of the money and a period of days, nothing the owner's own rows would add to it.</summary>
    public async Task<Page<BookingDto>> BookingsAsync(Guid me, Guid accountId, string? text, string? direction, DateOnly? from, DateOnly? to, PageRequest page, CancellationToken ct = default)
    {
        var (afterDay, afterId) = BookingCursor.Parse(page.Cursor);
        var rows = await db.QueryAsync(BookingsSql, ReadBooking, ct, me, accountId, afterId, afterDay, page.Limit + 1, text, direction, from, to);
        return Page<BookingDto>.From(rows, page.Limit, b => BookingCursor.Of(b.Day, b.Id));
    }

    /// <summary>One shared booking with its lines, or null: not shared, not there, or only invited are all the same.</summary>
    public async Task<(BookingDto Booking, List<StoredLine> Lines, string Mode)?> BookingAsync(Guid me, Guid id, CancellationToken ct = default)
    {
        var booking = await db.FirstAsync($"select {BookingColumns} from shared_bookings where person_id = $1 and id = $2", ReadBooking, ct, me, id);
        if (booking is null) return null;
        var lines = await db.QueryAsync("select id, amount, category_id, note from shared_booking_lines where person_id = $1 and booking_id = $2 order by sort, id",
            r => new StoredLine(r.GetGuid(0), MoneyJson.Text(r.GetDecimal(1)), r.IsDBNull(2) ? null : r.GetGuid(2), r.GetString(3)), ct, me, id);
        return (booking, lines, (await ModeOnAsync(me, booking.AccountId, ct))!);
    }

    internal const string CategoriesSql =
        """
        select c.id, c.parent_id, c.key, c.name, c.color, c.icon, c.sort, c.archived from shared_categories c
        where c.person_id = $1 and ($2::uuid is null or c.owner_id = (select owner_id from shared_accounts where person_id = $1 and id = $2)) order by c.sort, c.name, c.id
        """;

    internal static SharedCategoryDto ReadCategory(NpgsqlDataReader r) =>
        new(r.GetGuid(0), r.IsDBNull(1) ? null : r.GetGuid(1), r.GetString(2), r.GetString(3), r.IsDBNull(4) ? null : r.GetInt16(4), r.TextOrNull(5), r.GetInt32(6), r.GetBoolean(7));

    internal const string MerchantsSql =
        """
        select m.id, m.name, m.color, m.icon, m.picture_version from shared_merchants m where m.person_id = $1
          and ($2::uuid is null or m.id in (select b.merchant_id from shared_bookings b where b.person_id = $1 and b.account_id = $2)) order by m.name, m.id
        """;

    internal static SharedMerchantDto ReadMerchant(NpgsqlDataReader r) => new(r.GetGuid(0), r.GetString(1), r.IsDBNull(2) ? null : r.GetInt16(2), r.TextOrNull(3), r.TextOrNull(4));

    /// <summary>The owner's categories as the picker of a shared account: the ones its bookings use with their ancestors, the whole tree for a person who may change.</summary>
    public async Task<List<SharedCategoryDto>> CategoriesAsync(Guid me, Guid? accountId, CancellationToken ct = default) =>
        await db.QueryAsync(CategoriesSql, ReadCategory, ct, me, accountId);

    public async Task<List<SharedMerchantDto>> MerchantsAsync(Guid me, Guid? accountId, CancellationToken ct = default) =>
        await db.QueryAsync(MerchantsSql, ReadMerchant, ct, me, accountId);

    /// <summary>The owner of a merchant that a booking shared with the person names, or null: the one door to a merchant's picture for a guest.</summary>
    public async Task<Guid?> MerchantOwnerAsync(Guid me, Guid merchantId, CancellationToken ct = default) =>
        (await db.QueryAsync("select owner_id from shared_bookings where person_id = $1 and merchant_id = $2 limit 1", r => (Guid?)r.GetGuid(0), ct, me, merchantId)).FirstOrDefault();
}
