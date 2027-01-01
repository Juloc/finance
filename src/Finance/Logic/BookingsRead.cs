using Base.Core;
using Base.Data;
using Finance.Accounts;
using Finance.Budgets;
using Finance.Expected;
using Finance.Forecast;
using Finance.Shares;
using Finance.Transfers;

namespace Finance.Bookings;

/// <summary>
/// Buchungen in two trips (PERF-02): first the rows (past, and the future above them on the first page), the names they show and the checks that every account, category, merchant, collection and contract the address names
/// is the person's own (or "not found", DATA-03); then the balance at the end of each day. The names of a row's account, category, merchant and contract are joined onto the page's own rows, so a row is never asked again.
/// </summary>
public static class BookingsRead
{
    /// <summary>The future above today: the real rows, at most this many (the expected ones of contracts and budgets come with the plan, M5).</summary>
    public const int AheadRows = 40;

    /// <summary>The real rows of the future the first trip reads (the pending ones and those dated after today): more than are shown, so the balance of a day that is shown counts every row before it.</summary>
    private const int AheadRead = 400;

    internal static readonly string Joined =
        $"""
        select p.*, a.name, c.name, coalesce(c.color, pc.color), coalesce(c.icon, pc.icon), m.name, m.color, m.icon,
          (select encode(substring(pic.sha256 from 1 for 4), 'hex') from merchant_pictures pic where pic.user_id = $1 and pic.merchant_id = p.merchant_id),
          k.name, coalesce(k.direction = 'income', false),
          p.transfer_id is not null and exists (select 1 from bookings o join accounts oa on oa.user_id = $1 and oa.id = o.account_id
            where o.user_id = $1 and o.transfer_id = p.transfer_id and o.id <> p.id and {Finance.Transfers.PaymentProviders.AccountSql("oa")})
            or (p.transfer_id is null and coalesce(p.transfer_source, '') = 'auto'),
          case when p.merchant_id is null and p.transfer_id is not null then (select case when count(*) = 1 then max(pp.counterparty) end
            from bookings o join accounts oa on oa.user_id = $1 and oa.id = o.account_id
            join bookings pp on pp.user_id = $1 and pp.account_id = o.account_id and pp.status = 'booked' and not pp.is_transfer and pp.amount = -o.amount and pp.day between o.day - {Finance.Transfers.PaymentProviders.PaymentDaysBefore} and o.day + {Finance.Transfers.PaymentProviders.PaymentDaysAfter}
            where o.user_id = $1 and o.transfer_id = p.transfer_id and o.id <> p.id and {Finance.Transfers.PaymentProviders.AccountSql("oa")})
          when p.merchant_id is null and (p.transfer_id is null and coalesce(p.transfer_source, '') = 'auto') then (select case when count(distinct pp.counterparty) = 1 then max(pp.counterparty) end
            from bookings pp join accounts oa on oa.user_id = $1 and oa.id = pp.account_id
            where pp.user_id = $1 and pp.status = 'booked' and not pp.is_ignored and not pp.is_transfer and pp.amount = p.amount and pp.currency = p.currency
              and pp.day between p.day - {Finance.Transfers.PayLater.Days} and p.day + {Finance.Transfers.PayLater.Before} and {Finance.Transfers.PaymentProviders.AccountSql("oa")}) end,
          sb.shown_day, sb.shown_purpose,
          case when p.merchant_id is null and p.transfer_id is not null then (select o.counterparty
            from bookings o join accounts oa on oa.user_id = $1 and oa.id = o.account_id
            where o.user_id = $1 and o.transfer_id = p.transfer_id and o.id <> p.id and {Finance.Transfers.PaymentProviders.AccountSql("oa")}) end,
          case when p.merchant_id is null and p.transfer_id is not null then exists (select 1 from bookings o join accounts oa on oa.user_id = $1 and oa.id = o.account_id
            join accounts own on own.user_id = $1 and lower(own.name) = lower(o.counterparty)
            where o.user_id = $1 and o.transfer_id = p.transfer_id and o.id <> p.id and {Finance.Transfers.PaymentProviders.AccountSql("oa")}) else false end,
          tl.name, tl.day, tl.id
        from page p
          left join lateral (select oa.name, o.day, o.id from bookings o join accounts oa on oa.user_id = $1 and oa.id = o.account_id where p.transfer_id is not null and o.user_id = $1 and o.transfer_id = p.transfer_id and o.id <> p.id limit 1) tl on true
          left join bookings sb on sb.user_id = $1 and sb.id = p.id
          left join accounts a on a.user_id = $1 and a.id = p.account_id
          left join categories c on c.user_id = $1 and c.id = p.category_id
          left join categories pc on pc.user_id = $1 and pc.id = c.parent_id
          left join merchants m on m.user_id = $1 and m.id = p.merchant_id
          left join contracts k on k.user_id = $1 and k.id = p.contract_id
        """;

    internal const string CursorOlder = "($3::uuid is null or ($4::date is not null and (day < $4 or (day = $4 and id < $3) or day is null)) or ($4::date is null and day is null and id < $3))";
    private const string CursorNewer = "($3::uuid is not null and (($4::date is not null and (day > $4 or (day = $4 and id > $3))) or ($4::date is null and (day is not null or id > $3))))";

    private static BookingDto ReadRow(Npgsql.NpgsqlDataReader r) => ReadRowAt(r, 26);

    /// <summary>A row of <see cref="Joined"/> whose names start at column <paramref name="at"/> (a statement that adds a column of its own to the page puts them one further).</summary>
    internal static BookingDto ReadRowAt(Npgsql.NpgsqlDataReader r, int at)
    {
        var b = BookingStore.Read(r);
        return BookingDto.Of(b) with
        {
            Names = new BookingNames(r.TextOrNull(at), r.TextOrNull(at + 1), r.IsDBNull(at + 2) ? null : r.GetInt16(at + 2), r.TextOrNull(at + 3), r.TextOrNull(at + 4), r.IsDBNull(at + 5) ? null : r.GetInt16(at + 5), r.TextOrNull(at + 6), r.TextOrNull(at + 7), r.TextOrNull(at + 8), r.GetBoolean(at + 9), r.GetBoolean(at + 10), r.TextOrNull(at + 11) ?? Finance.Transfers.PaymentProviders.FundingName(r.TextOrNull(at + 14), r.GetBoolean(at + 15))) { Partner = r.TextOrNull(at + 16), PartnerDay = r.IsDBNull(at + 17) ? null : r.GetFieldValue<DateOnly>(at + 17), PartnerId = r.IsDBNull(at + 18) ? null : r.GetGuid(at + 18) },
            ShownDay = r.IsDBNull(at + 12) ? null : r.GetFieldValue<DateOnly>(at + 12),
            ShownPurpose = r.TextOrNull(at + 13),
        };
    }

    public static async Task<Result<BookingsView>> LoadAsync(SqlScope sql, ExpectedStore expected, Guid userId, BookingsQuery q, DateOnly today, CancellationToken ct, Guid[]? hidden = null)
    {
        if (q.Check() is { } wrong) return wrong;
        var filter = q.Filter(today);
        var (afterDay, afterId) = BookingCursor.Parse(q.Before is not null ? q.Before : q.After);
        var newer = q.Before is not null;
        var limit = PageRequest.From(q.Limit, null).Limit;
        var batch = sql.Batch();
        // the account the list is of: its currency, and what its page names (name, shown or hidden, made by hand), so the page needs no call of its own for them
        var own = q.AccountId is { } id ? batch.Add($"select id, currency, name, is_active, source = 'manual', source in ('enable_banking', 'fints'), kind = 'depot', {Finance.Accounts.AccountStore.ByHand} from accounts where user_id = $1 and id = $2", r => (Id: r.GetGuid(0), Currency: r.GetString(1), Account: new BookingsAccount(r.GetString(2), r.GetBoolean(3), r.GetBoolean(4), r.GetBoolean(5), r.GetBoolean(6), r.GetBoolean(7))), userId, id) : null;
        var mode = q.AccountId is { } sharedId ? batch.Add("select access, name from shared_accounts where person_id = $1 and id = $2 and owner_id <> all($3::uuid[])", r => (Mode: r.GetString(0), Name: r.GetString(1)), userId, sharedId, (object)(hidden ?? [])) : null;
        var currency = batch.Add("select currency from accounts where user_id = $1 and (($2::uuid[] is null and is_active) or id = any($2)) group by currency order by count(*) desc, currency limit 1", r => r.GetString(0), userId, q.AccountIds is { Length: > 0 } picked ? picked : null);
        var categories = q.CategoryIds is { Length: > 0 } c ? batch.Add("select id, name from categories where user_id = $1 and id = any($2)", r => (Id: r.GetGuid(0), Name: r.GetString(1)), userId, c) : null;
        var accountsOwned = q.AccountIds is { Length: > 0 } ids ? batch.Add("select count(*), min(name) from accounts where user_id = $1 and id = any($2)", r => (Count: r.GetInt64(0), Name: r.TextOrNull(1)), userId, ids) : null;
        var merchant = q.MerchantId is { } m ? batch.Add("select 1 from merchants where user_id = $1 and id = $2", r => r.GetInt32(0), userId, m) : null;
        var collection = q.CollectionId is { } col ? batch.Add("select name from collections where user_id = $1 and id = $2", r => r.GetString(0), userId, col) : null;
        var contract = q.ContractId is { } con ? batch.Add("select name from contracts where user_id = $1 and id = $2", r => r.GetString(0), userId, con) : null;
        // the person's own rows, and (when the address names an account somebody shared with them) the rows of the shared view; whichever the account is, the other statement finds nothing
        var args = BookingStore.Arguments(userId, q.AccountId, afterId, afterDay, limit + 1, filter);
        var rows = batch.Add(
            $"""
             {BookingStore.With}, page as (select {BookingStore.Columns} from bookings where {BookingStore.Conditions} and {(newer ? CursorNewer : CursorOlder)}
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
                 """, ReadRow, BookingStore.Arguments(userId, q.AccountId, null, null, AheadRead, filter with { Part = "ahead", Today = today })) : null;
        // what contracts and budgets expect stands in the future beside the real rows: their statements travel in these two trips, not in trips of their own
        var contracts = ahead is null ? null : expected.AddContracts(batch, userId, today);
        var basics = ahead is null ? null : BudgetStore.AddPlanSnapshot(batch, userId, today, expected.Zone);
        // the list of an account also shows what planned transfers will move on it (14.17); over all accounts they add up to nothing
        var planned = ahead is null || q.AccountId is null && q.AccountIds is not { Length: > 0 } ? null : expected.AddTransfers(batch, userId, today);
        // what is left of a budget goes off its accounts by their shares (16.3): a list of some accounts shows their part of it
        var chosen = q.AccountId is { } only ? new[] { only } : q.AccountIds is { Length: > 0 } some ? some : null;
        var everyAccount = ahead is null || chosen is null ? null : batch.Add($"select {AccountStore.Columns} from accounts where user_id = $1 order by id", AccountStore.Read, userId);
        // an expected payment names its category and account like a booked one, so their names travel with the first trip
        var lookCategories = ahead is null ? null : batch.Add("select c.id, c.name, coalesce(c.color, p.color), coalesce(c.icon, p.icon) from categories c left join categories p on p.user_id = $1 and p.id = c.parent_id where c.user_id = $1",
            r => (Id: r.GetGuid(0), Look: new CategoryLook(r.GetString(1), r.IsDBNull(2) ? null : r.GetInt16(2), r.TextOrNull(3))), userId);
        var lookAccounts = ahead is null ? null : batch.Add("select id, name from accounts where user_id = $1", r => (Id: r.GetGuid(0), Name: r.GetString(1)), userId);
        // a list of one account says it at its head; over several, each row says which, by the bank's sign
        var faces = q.AccountId is null && q.AccountIds is not { Length: 1 } ? Finance.Accounts.AccountFaces.Add(batch, userId) : null;
        await batch.RunAsync(ct);

        // an account, category, merchant, collection or contract that is not the person's own is "not found", never an empty list (DATA-03)
        var shared = q.AccountId is not null && own!.Items.Count == 0;
        var sharedAccount2 = shared ? mode!.Items.Select(x => ((string Mode, string Name)?)x).FirstOrDefault() : null;
        var sharedMode = sharedAccount2?.Mode;
        if (q.AccountId is not null && own!.Items.Count == 0 && sharedMode is null) return Error.NotFound();
        if (sharedMode is not null && (q.CategoryIds is not null || q.MerchantId is not null || q.CollectionId is not null || q.ContractId is not null || q.AccountIds is not null || q.Unconfirmed || q.Transfers || q.Counted || q.Uncategorised || q.NotSavings || q.WithContract || q.NoTransfers)) return Error.NotFound();
        if (categories is not null && categories.Items.Count != q.CategoryIds!.Distinct().Count()) return Error.NotFound();
        if (accountsOwned is not null && accountsOwned.Items[0].Count != q.AccountIds!.Distinct().Count()) return Error.NotFound();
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
        var currencyCode = own is { Items.Count: > 0 } ? own.Items[0].Currency : currency.Items.FirstOrDefault() ?? "EUR";
        var scopeAccount = own is { Items.Count: > 0 } ? q.AccountId : null;
        var days = list.Where(b => b.Day is { } d && d <= today).Select(b => b.Day!.Value).Distinct().ToList();
        var future = ahead is not null && sharedMode is null;
        if (future && !days.Contains(today)) days.Add(today);      // the balance of today is where the expected balances of the days after it start
        days.Sort();
        // the second trip: the balance at the end of each day, and for the future the rows the budgets count
        var second = sql.Batch();
        var ends = sharedMode is null && days.Count > 0 ? DayEnds.AddTo(second, userId, scopeAccount is { } mine ? [mine] : q.AccountIds is { Length: > 0 } ? chosen : null, currencyCode, days) : null;
        var asked = future ? BudgetStore.AddSnapshotLedger(second, userId, basics!, today, today.AddDays(364)) : null;
        await second.RunAsync(ct);
        IReadOnlyList<DayBalance> dayEnds = ends?.Compose(currencyCode) ?? [];
        // several chosen accounts have one balance together only when each has a figure in one currency: else the head of a day says nothing
        if (q.AccountIds is { Length: > 1 }) dayEnds = [.. dayEnds.Select(e => e.Complete ? e : e with { Amount = null })];
        var plan = new List<ExpectedItem>();
        var shown = ahead is null ? [] : ahead.Items;
        List<ExpectedItem> unassigned = [];
        IReadOnlyList<DayBalance> expectedEnds = [];
        if (future)
        {
            var snapshot = await BudgetStore.FinishSnapshotAsync(sql, asked!, today, ct);
            var expectedRows = expected.Compose(contracts!, snapshot, null, today);
            var aheadFilter = new AheadFilter(null, string.IsNullOrWhiteSpace(q.Q) ? null : q.Q.Trim(), q.Direction, q.CategoryIds, q.ContractId, null, q.Uncategorised, q.Min, q.Max, q.WithContract);
            var keeps = ExpectedStore.Keeps(aheadFilter, expectedRows.Scopes, q.CategoryIds is { } categoryIds ? ExpectedStore.WithChildren(categoryIds, snapshot.Tree) : null);
            var horizon = today.AddDays(364);
            // a late payment stands on today (it is still to come, the forecast counts it today too); nothing before the day filter's start or after its end
            var items = expectedRows.Contracts.Concat(expectedRows.Budgets).Concat(planned is null ? [] : Transfers(planned(), expectedRows.Contracts, q, dayEnds, shown, today)).Where(r => r.Day <= horizon && keeps(r) && (q.From is null || r.Day >= q.From) && (q.To is null || r.Day <= q.To))
                .Select(r => r.Day < today ? r with { Day = today } : r).ToList();
            // everything to come belongs to an account: with accounts chosen only theirs stays, and what has none is counted for the line above the list
            if (chosen is not null)
            {
                unassigned = [.. items.Where(r => r.AccountId is null && r.Source != ExpectedGenerator.BudgetSource).GroupBy(r => (r.Source, r.RefId)).Select(g => g.MinBy(r => r.Day)!).OrderBy(r => r.Day).ThenBy(r => r.RefId)];
                items = [.. OfAccounts(items, expectedRows, everyAccount!.Items, chosen)];
            }
            var order = items.Select(r => (r.Day, Rank: ExpectedGenerator.Rank(r.Source), Id: r.RefId, Item: (ExpectedItem?)r, Booking: (BookingDto?)null))
                .Concat(shown.Select(b => (Day: b.Day ?? today, Rank: 0, Id: b.Id, Item: (ExpectedItem?)null, Booking: (BookingDto?)b))).OrderBy(x => x.Day).ThenBy(x => x.Rank).ThenBy(x => x.Id).ToList();
            // the nearest rows, whole days: the cut falls at the end of a day, so the balance of the last day shown is the balance of that day
            var take = Math.Min(order.Count, AheadRows);
            while (take < order.Count && order[take].Day == order[take - 1].Day) take++;
            var kept = order.Take(take).ToList();
            plan = [.. kept.Where(x => x.Item is not null).Select(x => x.Item!)];
            shown = [.. kept.Where(x => x.Booking is not null).Select(x => x.Booking!)];
            // the balance expected at the end of each future day: today's balance and every row (real or expected, in this currency) up to the day; only when nothing narrows the list but the account
            var plain = q.Q is null && q.Direction is null && q.From is null && q.To is null && q.CategoryIds is null && q.ContractId is null && q.CollectionId is null && q.MerchantId is null && !q.Uncategorised && !q.NotSavings && q.Min is null && q.Max is null && !q.WithContract && !q.NoTransfers;
            var start = dayEnds.FirstOrDefault(e => e.Day == today);
            if (plain && start?.Amount is { } balance)
            {
                var complete = start.Complete;
                decimal Moves(IEnumerable<(DateOnly Day, int Rank, Guid Id, ExpectedItem? Item, BookingDto? Booking)> of)
                {
                    var sum = 0m;
                    foreach (var x in of)
                    {
                        var (amount, cur) = x.Item is { } i ? (i.Amount, i.Currency) : (x.Booking!.Value, x.Booking.Currency);
                        if (cur == currencyCode) sum += amount; else complete = false;
                    }
                    return sum;
                }
                var running = balance + Moves(kept.Where(x => x.Day <= today));
                var ahead2 = new List<DayBalance>();
                foreach (var d in kept.Select(x => x.Day).Where(d => d > today).Distinct().Order())
                {
                    running += Moves(kept.Where(x => x.Day == d));
                    ahead2.Add(new DayBalance(d, running, complete));
                }
                expectedEnds = ahead2;
            }
        }
        // the future nearest to today first in the query; the list shows the farthest day on top, so today follows it
        var coming = shown.OrderBy(b => b.Day).ToList();
        coming.Reverse();
        var account = own is { Items.Count: > 0 } ? own.Items[0].Account : sharedAccount2 is { } sa ? new BookingsAccount(sa.Name, true, false) : null;
        var named = new BookingsNames(categories?.Items.ToDictionary(x => x.Id, x => x.Name) ?? [], collection?.Items.FirstOrDefault(), contract?.Items.FirstOrDefault(), q.AccountIds is { Length: 1 } ? accountsOwned!.Items[0].Name : null);
        var look = lookCategories is null ? null : new PlanLook(lookCategories.Items.ToDictionary(x => x.Id, x => x.Look), lookAccounts!.Items.ToDictionary(x => x.Id, x => x.Name));
        return new BookingsView(coming, list, older, newerCursor, dayEnds.Where(e => e.Day <= today).ToList(), currencyCode, sharedMode, account, named, plan, expectedEnds) { Look = look, Faces = faces?.Faces ?? Finance.Accounts.AccountFaces.None, Unassigned = unassigned };
    }

    /// <summary>The rows that are of these accounts: what names one of them, and their part of what is left of each budget (the shares of the forecast and of the warning, <see cref="BudgetShares"/>).</summary>
    private static IEnumerable<ExpectedItem> OfAccounts(IEnumerable<ExpectedItem> items, ExpectedRows rows, IReadOnlyList<Account> all, Guid[] chosen)
    {
        var none = new Dictionary<Guid, decimal>();
        foreach (var r in items)
        {
            if (r.Source != ExpectedGenerator.BudgetSource) { if (r.AccountId is { } own && chosen.Contains(own)) yield return r; continue; }
            var shares = BudgetShares.Of(rows.Scopes[r.RefId].Accounts, all, rows.Counted.GetValueOrDefault(r.RefId) ?? none);
            var part = BudgetShares.Split(r.Amount, shares, Money.Digits(r.Currency)).Where(p => chosen.Contains(p.Key)).Sum(p => p.Value);
            if (part != 0) yield return r with { Amount = part, AccountId = chosen.Length == 1 ? chosen[0] : null };
        }
    }

    /// <summary>
    /// The open planned transfers as rows of the accounts looked at. A share of the balance is only known for the one account of the list, from its balance today and what is coming until the day.
    /// </summary>
    private static IEnumerable<ExpectedItem> Transfers(TransferData data, IReadOnlyList<ExpectedItem> rows, BookingsQuery q, IReadOnlyList<DayBalance> dayEnds, IReadOnlyList<BookingDto> ahead, DateOnly today)
    {
        var only = q.AccountId ?? (q.AccountIds is { Length: 1 } single ? single[0] : null);
        var balance = only is null ? null : dayEnds.FirstOrDefault(e => e.Day == today)?.Amount;
        var chosen = (q.AccountIds ?? []).Concat(q.AccountId is { } one ? [one] : []).ToHashSet();
        decimal? Expecting(Guid account, DateOnly day) => account != only || balance is not { } start ? null
            : start + rows.Where(r => r.AccountId == account && (r.Late ? today : r.Day) <= day).Sum(r => r.Amount) + ahead.Where(b => (b.Day ?? today) <= day).Sum(b => b.Value);
        return TransferOutlook.Of(data, rows, Expecting, today, today.AddDays(364)).Moves(chosen, today, today.AddDays(364))
            .Select(m => new ExpectedItem(ExpectedGenerator.TransferSource, m.RefId, m.Day, m.Amount, m.Currency, m.AccountId, null, m.Label, m.Late));
    }

    /// <summary>
    /// The bookings with these ids (the rows a budget counts) as a page of the list, newest day first, with their names, in one trip: ids that are not the person's are simply not found, since every statement names the owner.
    /// </summary>
    public static async Task<Page<BookingDto>> ByIdsAsync(SqlScope sql, Guid userId, Guid[] ids, PageRequest page, CancellationToken ct)
    {
        var (afterDay, afterId) = BookingCursor.Parse(page.Cursor);
        var rows = await sql.QueryAsync(
            $"""
             {BookingStore.With}, page as (select {BookingStore.Columns} from bookings where {BookingStore.Conditions} and {CursorOlder}
               order by day desc nulls last, id desc limit $5)
             {Joined} order by p.day desc nulls last, p.id desc
             """, ReadRow, ct, BookingStore.Arguments(userId, null, afterId, afterDay, page.Limit + 1, new BookingFilter(Ids: ids)));
        return Page<BookingDto>.From(rows, page.Limit, b => BookingCursor.Of(b.Day, b.Id));
    }
}
