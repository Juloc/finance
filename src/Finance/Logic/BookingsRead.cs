using Base.Core;
using Base.Data;
using Finance.Accounts;
using Finance.Shares;

namespace Finance.Bookings;

/// <summary>
/// Buchungen in two trips (PERF-02): first the rows (past, and the future above them on the first page), the names they show and the checks that every account, category, merchant, collection and contract the address names
/// is the person's own (or "not found", DATA-03); then the balance at the end of each day. The names of a row's account, category, merchant and contract are joined onto the page's own rows, so a row is never asked again.
/// </summary>
public static class BookingsRead
{
    /// <summary>The future above today: the real rows, at most this many (the expected ones of contracts and budgets come with the plan, M5).</summary>
    public const int AheadRows = 40;

    private const string Joined =
        """
        select p.*, a.name, c.name, coalesce(c.color, pc.color), coalesce(c.icon, pc.icon), m.name, m.color, m.icon,
          (select encode(substring(pic.sha256 from 1 for 4), 'hex') from merchant_pictures pic where pic.user_id = $1 and pic.merchant_id = p.merchant_id),
          k.name, coalesce(k.direction = 'income', false)
        from page p
          left join accounts a on a.user_id = $1 and a.id = p.account_id
          left join categories c on c.user_id = $1 and c.id = p.category_id
          left join categories pc on pc.user_id = $1 and pc.id = c.parent_id
          left join merchants m on m.user_id = $1 and m.id = p.merchant_id
          left join contracts k on k.user_id = $1 and k.id = p.contract_id
        """;

    private static BookingDto ReadRow(Npgsql.NpgsqlDataReader r)
    {
        var b = BookingStore.Read(r);
        return BookingDto.Of(b) with
        {
            Names = new BookingNames(r.TextOrNull(26), r.TextOrNull(27), r.IsDBNull(28) ? null : r.GetInt16(28), r.TextOrNull(29), r.TextOrNull(30), r.IsDBNull(31) ? null : r.GetInt16(31), r.TextOrNull(32), r.TextOrNull(33), r.TextOrNull(34), r.GetBoolean(35)),
        };
    }

    public static async Task<Result<BookingsView>> LoadAsync(SqlScope sql, Guid userId, BookingsQuery q, DateOnly today, CancellationToken ct)
    {
        if (q.Check() is { } wrong) return wrong;
        var filter = q.Filter(today);
        var (afterDay, afterId) = BookingCursor.Parse(q.Before is not null ? q.Before : q.After);
        var newer = q.Before is not null;
        var limit = PageRequest.From(q.Limit, null).Limit;
        var batch = sql.Batch();
        // the account the list is of: its currency, and what its page names (name, shown or hidden, made by hand), so the page needs no call of its own for them
        var own = q.AccountId is { } id ? batch.Add("select id, currency, name, is_active, source = 'manual' from accounts where user_id = $1 and id = $2", r => (Id: r.GetGuid(0), Currency: r.GetString(1), Account: new BookingsAccount(r.GetString(2), r.GetBoolean(3), r.GetBoolean(4))), userId, id) : null;
        var mode = q.AccountId is { } sharedId ? batch.Add("select access, name from shared_accounts where person_id = $1 and id = $2", r => (Mode: r.GetString(0), Name: r.GetString(1)), userId, sharedId) : null;
        var currency = batch.Add("select currency from accounts where user_id = $1 and is_active group by currency order by count(*) desc, currency limit 1", r => r.GetString(0), userId);
        var categories = q.CategoryIds is { Length: > 0 } c ? batch.Add("select id, name from categories where user_id = $1 and id = any($2)", r => (Id: r.GetGuid(0), Name: r.GetString(1)), userId, c) : null;
        var accountsOwned = q.AccountIds is { Length: > 0 } ids ? batch.Add("select count(*) from accounts where user_id = $1 and id = any($2)", r => r.GetInt64(0), userId, ids) : null;
        var merchant = q.MerchantId is { } m ? batch.Add("select 1 from merchants where user_id = $1 and id = $2", r => r.GetInt32(0), userId, m) : null;
        var collection = q.CollectionId is { } col ? batch.Add("select name from collections where user_id = $1 and id = $2", r => r.GetString(0), userId, col) : null;
        var contract = q.ContractId is { } con ? batch.Add("select name from contracts where user_id = $1 and id = $2", r => r.GetString(0), userId, con) : null;
        // the person's own rows, and (when the address names an account somebody shared with them) the rows of the shared view; whichever the account is, the other statement finds nothing
        var cursorOlder = "($3::uuid is null or ($4::date is not null and (day < $4 or (day = $4 and id < $3) or day is null)) or ($4::date is null and day is null and id < $3))";
        var cursorNewer = "($3::uuid is not null and (($4::date is not null and (day > $4 or (day = $4 and id > $3))) or ($4::date is null and (day is not null or id > $3))))";
        var args = BookingStore.Arguments(userId, q.AccountId, afterId, afterDay, limit + 1, filter);
        var rows = batch.Add(
            $"""
             {BookingStore.With}, page as (select {BookingStore.Columns} from bookings where {BookingStore.Conditions} and {(newer ? cursorNewer : cursorOlder)}
               order by {(newer ? "day asc nulls first, id asc" : "day desc nulls last, id desc")} limit $5)
             {Joined} order by p.day {(newer ? "asc nulls first" : "desc nulls last")}, p.id {(newer ? "asc" : "desc")}
             """, ReadRow, args);
        var guest = q.AccountId is { } sharedAccount
            ? batch.Add(SharedReadStore.BookingsSqlFor(newer), SharedReadStore.ReadBooking, userId, sharedAccount, afterId, afterDay, limit + 1, filter.Text, filter.Direction, filter.From, filter.To) : null;
        var ahead = q.ShowsFuture && q.After is null && q.Before is null
            ? batch.Add(
                $"""
                 {BookingStore.With}, page as (select {BookingStore.Columns} from bookings where {BookingStore.Conditions} and $3::uuid is null and $4::date is null
                   order by day asc, id asc limit $5)
                 {Joined} order by p.day asc, p.id asc
                 """, ReadRow, BookingStore.Arguments(userId, q.AccountId, null, null, AheadRows + 1, filter with { Part = "ahead", Today = today })) : null;
        await batch.RunAsync(ct);

        // an account, category, merchant, collection or contract that is not the person's own is "not found", never an empty list (DATA-03)
        var shared = q.AccountId is not null && own!.Items.Count == 0;
        var sharedAccount2 = shared ? mode!.Items.Select(x => ((string Mode, string Name)?)x).FirstOrDefault() : null;
        var sharedMode = sharedAccount2?.Mode;
        if (q.AccountId is not null && own!.Items.Count == 0 && sharedMode is null) return Error.NotFound();
        if (sharedMode is not null && (q.CategoryIds is not null || q.MerchantId is not null || q.CollectionId is not null || q.ContractId is not null || q.AccountIds is not null || q.Unconfirmed || q.Transfers || q.Counted || q.Uncategorised || q.NotSavings)) return Error.NotFound();
        if (categories is not null && categories.Items.Count != q.CategoryIds!.Distinct().Count()) return Error.NotFound();
        if (accountsOwned is not null && accountsOwned.Items[0] != q.AccountIds!.Distinct().Count()) return Error.NotFound();
        if (merchant?.Items.Count == 0 || collection?.Items.Count == 0 || contract?.Items.Count == 0) return Error.NotFound();

        List<BookingDto> list = sharedMode is not null ? guest!.Items : rows.Items;
        // the page ends at the end of a day: a day is never split between two pages (the rows of the one more row's day are left for the next page), unless the whole page is one day
        var more = list.Count > limit;
        if (more)
        {
            var edge = list[limit].Day;
            var kept = list.Take(limit).ToList();
            if (q.WholeDays && kept.Any(b => b.Day != edge)) kept.RemoveAll(b => b.Day == edge);
            list = kept;
        }
        if (newer) list.Reverse();
        var older = list.Count > 0 && (newer || more) ? BookingCursor.Of(list[^1].Day, list[^1].Id) : null;
        var newerCursor = list.Count > 0 && (newer ? more : afterId is not null) ? BookingCursor.Of(list[0].Day, list[0].Id) : null;
        // a page that came by "after" always has newer rows (the page before it); one that came by "before" has newer rows only when the page was cut
        // the future nearest to today first in the query; the list shows the farthest day on top, so today follows it
        var coming = ahead is null ? [] : ahead.Items.Take(AheadRows).Reverse().ToList();
        var currencyCode = own is { Items.Count: > 0 } ? own.Items[0].Currency : currency.Items.FirstOrDefault() ?? "EUR";
        IReadOnlyList<DayBalance> ends = [];
        if (sharedMode is null)
        {
            var days = list.Where(b => b.Day is { } d && d <= today).Select(b => b.Day!.Value).Distinct().Order().ToArray();
            if (days.Length > 0)
            {
                var second = sql.Batch();
                var pending = DayEnds.Add(second, userId, own is { Items.Count: > 0 } ? q.AccountId : null, currencyCode, days);
                await second.RunAsync(ct);
                ends = pending.Compose(currencyCode);
            }
        }
        var account = own is { Items.Count: > 0 } ? own.Items[0].Account : sharedAccount2 is { } sa ? new BookingsAccount(sa.Name, true, false) : null;
        var named = new BookingsNames(categories?.Items.ToDictionary(x => x.Id, x => x.Name) ?? [], collection?.Items.FirstOrDefault(), contract?.Items.FirstOrDefault());
        return new BookingsView(coming, list, older, newerCursor, ends, currencyCode, sharedMode, account, named);
    }
}
