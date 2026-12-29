using Base.Core;
using Base.Data;
using Finance.Bookings;

namespace Finance.Overview;

/// <summary>
/// The reads of an overview, over ONE set of the person's own bookings (every statement names the owner, DATA-03; a booking of another person's account is never in it). The set is the one condition of Buchungen
/// (<see cref="BookingStore.Conditions"/>: the address of the list and of the analysis, the counted rows included) so an overview holds exactly the rows its link names. The amount of a row is the booking's, except where the set is the
/// <i>counted</i> rows of the analysis: there it is what those rows count of it (a split booking counts its lines), so the sum of the rows is the figure the link came from. The sums are of the booked rows; a pending one is in the list and in no sum.
/// </summary>
public static class OverviewRead
{
    /// <summary>Rows to a page of the list.</summary>
    public const int PageRows = 40;

    private const int FlowRows = 8;

    /// <summary>
    /// What the <i>counted</i> rows of the analysis keep of each booking (a split booking counts its lines, a refund counts against the category it refunds), per booking, read ONCE for the set: the filters of the address on the rows
    /// themselves, as <see cref="BookingStore.Conditions"/> says them. Empty (a constant false) when the set is not the counted one. A loan payment counts without what it repays (<c>$28</c> its booking, <c>$29</c> the principal; <see cref="OverviewRepaid"/>),
    /// as in the analysis: not for a payment split into lines, nor in a savings category.
    /// </summary>
    private const string Kept =
        """
        cr as materialized (select cr.booking_id, sum(cr.amount + coalesce(l.principal, 0)) as amt from counted_rows cr
                            left join unnest($28::uuid[], $29::numeric[]) as l(booking_id, principal) on l.booking_id = cr.booking_id and cr.line_id is null and cr.original_account_id is null
                              and (cr.category_id is null or cr.category_id not in (select id from savings))
                            where $19 and cr.user_id = $1 and cr.status = 'booked'
                              and ($8::date is null or cr.day >= $8) and ($9::date is null or cr.day <= $9)   -- the period first: the view is costly over all the years
                              and ($10::uuid[] is null or cr.category_id in (select id from wanted))
                              and (not $20 or cr.category_id is null)
                              and (not $22 or cr.category_id is null or cr.category_id not in (select id from savings))
                              and ($7::text is null or ($7 = 'in' and cr.amount > 0 and cr.original_account_id is null) or ($7 = 'out' and (cr.amount < 0 or cr.original_account_id is not null)))
                              and ($21::uuid[] is null or (cr.account_id = any($21) and (cr.original_account_id is null or cr.original_account_id = any($21))))
                            group by cr.booking_id)
        """;

    /// <summary>The booked rows of the set with their amount (the booking's, or counted) in one scan: the months and the flows read from it.</summary>
    internal const string Sums =
        $"""
         {BookingStore.With}, {Kept},
         s as materialized (select b.day, b.account_id, b.category_id, b.counterparty, b.purpose, b.currency, case when $19 then coalesce(k.amt, 0) else b.amount end as amt
           from (select day, account_id, category_id, counterparty, purpose, currency, amount, id from bookings
                 where {BookingStore.Conditions} and status = 'booked' and day is not null and $3::uuid is null and $4::date is null and $5 > 0) b
           left join cr k on k.booking_id = b.id),
         cur as (select currency from s group by currency order by count(*) desc, currency limit 1)
         """;

    /// <summary>The months and the three flows of the set as one answer (kind, name, month, currency, sum, count): one statement, so the set is made once.</summary>
    private static readonly string Figures =
        $"""
         {Sums}
         select 'm', ''::text, date_trunc('month', day)::date, currency, sum(amt), count(*) from s group by 3, 4
         union all
         (select 'w', coalesce(nullif(counterparty, ''), nullif(purpose, ''), ''), null::date, currency, sum(amt), count(*) from s where currency = (select currency from cur)
          group by 2, 4 order by abs(sum(amt)) desc, 2 limit {FlowRows})
         union all
         (select 'a', a.name, null::date, s.currency, sum(s.amt), count(*) from s join accounts a on a.user_id = $1 and a.id = s.account_id where s.currency = (select currency from cur)
          group by a.id, a.name, s.currency order by abs(sum(s.amt)) desc, a.name limit {FlowRows})
         union all
         (select 'c', coalesce(c.name, ''), null::date, s.currency, sum(s.amt), count(*) from s left join categories c on c.user_id = $1 and c.id = s.category_id where s.currency = (select currency from cur)
          group by c.id, c.name, s.currency order by abs(sum(s.amt)) desc, c.name limit {FlowRows})
         """;

    /// <summary>The filter of the set an address names: all of it, with the future and the pending rows (no split between the past and the future).</summary>
    public static BookingFilter FilterOf(BookingsQuery q) => q.Filter(DateOnly.MinValue) with { Part = null, Today = null };

    /// <summary>The arguments of the statements that read <see cref="Sums"/> or the rows: those of the list, then what the loan payments repay.</summary>
    internal static object?[] WithRepaid(object?[] args, IReadOnlyDictionary<Guid, decimal> repaid) => [.. args, repaid.Keys.ToArray(), repaid.Values.ToArray()];

    /// <param name="repaid">What the loan payments repay, when the caller has read it for several sets; null: read here when the set can hold them.</param>
    public static async Task<Result<OverviewView>> LoadAsync(SqlScope sql, Finance.Budgets.BudgetStore budgets, Guid userId, OverviewQuery query, CancellationToken ct, IReadOnlyDictionary<Guid, decimal>? repaid = null)
    {
        var q = query.Filter;
        if (q.Check() is { } wrong) return wrong;
        var filter = FilterOf(q);
        string? contractName = null;
        var byContract = false;
        if (query.BookingId is { } booking)
        {
            // which bookings are "the same": the contract's, else the same provider's by the one rule contracts use (Counterparty.SameKey)
            var first = sql.Batch();
            var own = first.Add("select counterparty, contract_id, (select name from contracts k where k.user_id = $1 and k.id = bookings.contract_id) from bookings where user_id = $1 and id = $2",
                r => (Name: r.GetString(0), Contract: r.IsDBNull(1) ? (Guid?)null : r.GetGuid(1), ContractName: r.IsDBNull(2) ? null : r.GetString(2)), userId, booking);
            var names = first.Add("select distinct counterparty from bookings where user_id = $1 and counterparty <> ''", r => r.GetString(0), userId);
            await first.RunAsync(ct);
            if (own.Items.Count == 0) return Error.NotFound();
            var (counterparty, contract, name) = own.Items[0];
            if (contract is { } contractId) { filter = filter with { ContractId = contractId }; contractName = name; byContract = true; }
            else if (counterparty.Length == 0) filter = filter with { Ids = [booking] };
            else
            {
                var key = Finance.Bookings.Counterparty.ProviderKey(counterparty);
                filter = filter with { Counterparties = [.. names.Items.Where(n => n == counterparty || Finance.Bookings.Counterparty.SameKey(key, Finance.Bookings.Counterparty.ProviderKey(n)))] };
            }
        }
        if (query.BudgetId is { } budget)
        {
            // the rows a budget counts in its current period (the ones its spent figure is made of); they are the counted rows of those bookings
            if (await budgets.BookingIdsAsync(sql, userId, budget, null, ct) is not { } counted) return Error.NotFound();
            filter = filter with { Ids = counted, Counted = true };
        }
        // a budget counts a payment whole, so its set does too
        var loans = query.BudgetId is not null || !OverviewRepaid.CanHold(q) ? OverviewRepaid.None : repaid ?? await OverviewRepaid.LoadAsync(sql, userId, q.From, q.To, ct);
        var (afterDay, afterId) = BookingCursor.Parse(query.After);
        var batch = sql.Batch();
        var categories = q.CategoryIds is { Length: > 0 } c ? batch.Add("select id, name from categories where user_id = $1 and id = any($2)", r => (Id: r.GetGuid(0), Name: r.GetString(1)), userId, c) : null;
        var accountsOwned = q.AccountIds is { Length: > 0 } ids ? batch.Add("select count(*) from accounts where user_id = $1 and id = any($2)", r => r.GetInt64(0), userId, ids) : null;
        var account = q.AccountId is { } a ? batch.Add("select 1 from accounts where user_id = $1 and id = $2", r => r.GetInt32(0), userId, a) : null;
        var merchant = q.MerchantId is { } m ? batch.Add("select 1 from merchants where user_id = $1 and id = $2", r => r.GetInt32(0), userId, m) : null;
        var collection = q.CollectionId is { } col ? batch.Add("select name from collections where user_id = $1 and id = $2", r => r.GetString(0), userId, col) : null;
        var contractAsked = q.ContractId is { } con ? batch.Add("select name from contracts where user_id = $1 and id = $2", r => r.GetString(0), userId, con) : null;
        object?[] Args(int limit, Guid? id = null, DateOnly? day = null) => WithRepaid(BookingStore.Arguments(userId, q.AccountId, id, day, limit, filter), loans);
        var figures = batch.Add(Figures, r => (Kind: r.GetString(0), Name: r.GetString(1), Month: r.IsDBNull(2) ? (DateOnly?)null : r.GetFieldValue<DateOnly>(2), Currency: r.GetString(3), Sum: r.GetDecimal(4), Count: r.GetInt64(5)), Args(1));
        // the largest first: what is spent is the most negative, what came in the most positive
        var largest = q.Direction == "in" ? "desc" : "asc";
        var (number, inner, outer) = query.ByAmount
            ? ("count(*) over (partition by currency)", $"(status = 'booked' and day is not null) desc, n desc, currency, camt {largest}, id", $"(p.status = 'booked' and p.day is not null) desc, p.n desc, p.currency, p.camt {largest}, p.id")
            : ("0", "day desc nulls last, id desc", "p.day desc nulls last, p.id desc");
        var rows = batch.Add(
            $"""
             {BookingStore.With}, {Kept},
               page as (select {BookingStore.Columns}, case when $19 then coalesce(k.amt, 0) else amount end as camt, {number} as n from bookings left join cr k on k.booking_id = bookings.id where {BookingStore.Conditions} and {BookingsRead.CursorOlder}
               order by {inner} limit $5)
             {BookingsRead.Joined} order by {outer}
             """, r =>
             {
                 var row = BookingsRead.ReadRowAt(r, 28);
                 var counted = r.GetDecimal(26);
                 return row with { Value = counted, Repaid = loans.TryGetValue(row.Id, out var p) && counted == row.Value + p ? p : null };
             }, Args(PageRows + 1, afterId, afterDay));
        await batch.RunAsync(ct);

        // a category, account, merchant, collection or contract that is not the person's own is "not found", never an empty overview (DATA-03)
        if (categories is not null && categories.Items.Count != q.CategoryIds!.Distinct().Count()) return Error.NotFound();
        if (accountsOwned is not null && accountsOwned.Items[0] != q.AccountIds!.Distinct().Count()) return Error.NotFound();
        if (account?.Items.Count == 0 || merchant?.Items.Count == 0 || collection?.Items.Count == 0 || contractAsked?.Items.Count == 0) return Error.NotFound();
        var list = rows.Items;
        var more = list.Count > PageRows;
        if (more) list = [.. list.Take(PageRows)];
        var older = more && !query.ByAmount && list.Count > 0 ? BookingCursor.Of(list[^1].Day, list[^1].Id) : null;
        var named = new BookingsNames(categories?.Items.ToDictionary(x => x.Id, x => x.Name) ?? [], collection?.Items.FirstOrDefault(), contractAsked?.Items.FirstOrDefault());
        var all = figures.Items;
        List<FlowItem> Of(string kind) => [.. all.Where(x => x.Kind == kind).Select(x => new FlowItem(x.Name, x.Sum, x.Count))];
        var monthRows = all.Where(x => x.Kind == "m").Select(x => new OverviewMonth(x.Month!.Value, x.Currency, x.Sum, x.Count)).ToList();
        return new OverviewView(monthRows, Of("w"), Of("a"), Of("c"), list, older, named, contractName ?? contractAsked?.Items.FirstOrDefault(), byContract);
    }
}
