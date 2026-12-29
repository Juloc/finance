using Base.Core;
using Base.Data;
using Finance.Overview;

namespace Finance.Bookings;

/// <summary>An account or a category of the filter, with the number of bookings it would show under the other choices. <paramref name="Parent"/>: the category it stands under. An account also says its bank and its last digits, which its tile shows apart from the name.</summary>
public sealed record FilterChoice(Guid Id, string Name, string Mark, int? Colour, long Count, string? Parent = null)
{
    public string Bank { get; init; } = "";
    public string? Digits { get; init; }
}

/// <summary>What the filter of Buchungen shows: how many bookings the choice has and their sum (one figure for each currency), the months with what went out (or came in) under the other choices, the accounts and the categories.</summary>
public sealed record BookingFilterView(long Count, IReadOnlyList<(decimal Sum, string Currency)>? Sums, IReadOnlyList<(DateOnly First, decimal Sum)> Months, string Currency, IReadOnlyList<FilterChoice> Accounts, IReadOnlyList<FilterChoice> Categories, long Uncategorised, DateOnly? Oldest = null);

/// <summary>
/// The figures of the filter in one trip and one scan of the bookings: every figure is counted under all the <b>other</b> choices (an account says how many bookings it would show in the period chosen), and the number and the sum under all of them.
/// The number is the list's own: the same conditions (<see cref="BookingStore.Conditions"/>), with the pending rows and those to come. The sum leaves out transfers and ignored bookings, as every sum of the app does (unless only transfers are asked).
/// </summary>
public static class BookingsFilterRead
{
    public const int Months = 13;

    private const string Facets =
        $"""
         {BookingStore.With},
           picked as (select id from categories where user_id = $1 and id = any($32::uuid[]) union select c.id from categories c join picked p on c.parent_id = p.id where c.user_id = $1),
           b as (select date_trunc('month', day)::date as m, account_id, category_id, amount, currency, (is_transfer = $13 and not is_ignored) as adds,
                   ($30::date is null or day >= $30) and ($31::date is null or day <= $31) as z,
                   ($28::uuid[] is null or account_id = any($28)) as k,
                   (not $33 or category_id is null) and ($32::uuid[] is null or category_id in (select id from picked)) as c,
                   ($29::text is null or ($29 = 'in' and amount > 0) or ($29 = 'out' and amount < 0)) and ($34::numeric is null or abs(amount) >= $34) and ($35::numeric is null or abs(amount) <= $35) as a
                 from bookings where {BookingStore.Conditions} and $3::uuid is null and $4::date is null and $5 > 0)
         select case when grouping(account_id) = 0 then 'a' when grouping(category_id) = 0 then 'c' when grouping(m) = 0 then 'm' else 's' end, account_id, category_id, m, currency,
           count(*) filter (where z and k and c and a), coalesce(sum(amount) filter (where z and k and c and a and adds), 0),
           count(*) filter (where z and c and a), count(*) filter (where z and k and a),
           coalesce(sum(abs(amount)) filter (where k and c and a and adds and (amount > 0) = ($29 is not distinct from 'in')), 0)
         from b group by grouping sets ((account_id), (category_id), (m, currency), (currency))
         """;

    public static async Task<Result<BookingFilterView>> LoadAsync(SqlScope sql, Guid userId, BookingsQuery q, DateOnly today, CancellationToken ct)
    {
        Guid[]? on = q.AccountId is { } one ? [one] : q.AccountIds is { Length: > 0 } several ? several : null;
        var all = OverviewRead.FilterOf(q);
        var open = all with { Direction = null, From = null, To = null, CategoryIds = null, Uncategorised = false, AccountIds = null, Min = null, Max = null };
        var repaid = OverviewRepaid.CanHold(q) ? await OverviewRepaid.LoadAsync(sql, userId, q.From, q.To, ct) : OverviewRepaid.None;
        var batch = sql.Batch();
        var accounts = batch.Add(
            "select id, name || case when iban_last4 is not null and count(*) over (partition by lower(name)) > 1 then ' …' || iban_last4 else '' end, kind, is_active, institution, iban_last4 from accounts where user_id = $1 and kind <> 'depot' order by is_active desc, lower(name), id limit 300",
            r => (Id: r.GetGuid(0), Name: r.GetString(1), Kind: r.GetString(2), Active: r.GetBoolean(3), Bank: r.GetString(4), Digits: r.TextOrNull(5)), userId);
        var categories = batch.Add("select id, parent_id, name, color, icon from categories where user_id = $1 order by sort, name, id",
            r => (Id: r.GetGuid(0), Parent: r.IsDBNull(1) ? (Guid?)null : r.GetGuid(1), Name: r.GetString(2), Colour: r.IsDBNull(3) ? (int?)null : r.GetInt16(3), Icon: r.TextOrNull(4)), userId);
        var facets = batch.Add(Facets, r => (Kind: r.GetString(0), Account: r.IsDBNull(1) ? (Guid?)null : r.GetGuid(1), Category: r.IsDBNull(2) ? (Guid?)null : r.GetGuid(2), Month: r.IsDBNull(3) ? (DateOnly?)null : r.GetFieldValue<DateOnly>(3), Currency: r.TextOrNull(4) ?? "",
                All: r.GetInt64(5), Sum: r.GetDecimal(6), OfAccount: r.GetInt64(7), OfCategory: r.GetInt64(8), Moved: r.GetDecimal(9)),
            [.. BookingStore.Arguments(userId, null, null, null, 1, open), on, q.Direction, q.From, q.To, q.CategoryIds, q.Uncategorised, q.Min, q.Max]);
        // "like in the analysis" counts lines and refunds its own way: the number and the sum come from the statement the overview of that figure uses
        var counted = q.Counted ? batch.Add($"{OverviewRead.Sums} select currency, sum(amt), count(*) from s group by currency order by count(*) desc, currency", r => (Currency: r.GetString(0), Sum: r.GetDecimal(1), Count: r.GetInt64(2)),
            OverviewRead.WithRepaid(BookingStore.Arguments(userId, on is { Length: 1 } ? on[0] : null, null, null, 1, all with { AccountIds = on is { Length: > 1 } ? on : null }), repaid)) : null;
        var oldest = batch.Add("select min(day) from bookings where user_id = $1", r => r.IsDBNull(0) ? (DateOnly?)null : r.GetFieldValue<DateOnly>(0), userId);
        await batch.RunAsync(ct);

        // an account or a category that is not the person's own is "not found" (DATA-03)
        var tree = categories.Items.ToDictionary(c => c.Id);
        if (on is not null && on.Except(accounts.Items.Select(a => a.Id)).Any() || q.CategoryIds is { } asked && asked.Any(c => !tree.ContainsKey(c))) return Error.NotFound();

        var rows = facets.Items;
        var ofAccount = rows.Where(r => r.Kind == "a").ToDictionary(r => r.Account!.Value, r => r.OfAccount);
        var direct = rows.Where(r => r.Kind == "c" && r.Category is not null).ToDictionary(r => r.Category!.Value, r => r.OfCategory);
        // a category shows the bookings of the categories under it too, so its number has them
        var with = new Dictionary<Guid, long>();
        foreach (var (id, n) in direct)
        {
            var seen = new HashSet<Guid>();
            for (Guid? up = id; up is { } at && seen.Add(at) && tree.TryGetValue(at, out var c); up = c.Parent) with[at] = with.GetValueOrDefault(at) + n;
        }
        var sums = counted is not null ? counted.Items.Select(x => (x.Sum, x.Currency)).ToList() : [.. rows.Where(r => r.Kind == "s" && r.All > 0).OrderByDescending(r => r.All).ThenBy(r => r.Currency, StringComparer.Ordinal).Select(r => (r.Sum, r.Currency))];
        var currency = rows.Where(r => r.Kind == "s").OrderByDescending(r => r.All).ThenBy(r => r.Currency, StringComparer.Ordinal).Select(r => r.Currency).FirstOrDefault() ?? "EUR";
        var moved = rows.Where(r => r.Kind == "m" && r.Month is not null && r.Currency == currency).ToDictionary(r => r.Month!.Value, r => r.Moved);
        var first = new DateOnly(today.Year, today.Month, 1);
        return new BookingFilterView(counted is not null ? counted.Items.Sum(x => x.Count) : rows.Where(r => r.Kind == "s").Sum(r => r.All), sums,
            [.. Enumerable.Range(1 - Months, Months).Select(i => first.AddMonths(i)).Select(m => (m, moved.GetValueOrDefault(m)))], currency,
            [.. accounts.Items.Where(a => a.Active || ofAccount.ContainsKey(a.Id) || on?.Contains(a.Id) == true).Select(a => new FilterChoice(a.Id, a.Name, a.Kind, null, ofAccount.GetValueOrDefault(a.Id)) { Bank = a.Bank, Digits = a.Digits })],
            [.. categories.Items.Where(c => with.ContainsKey(c.Id) || q.CategoryIds?.Contains(c.Id) == true)
                .Select(c => new FilterChoice(c.Id, c.Name, c.Icon ?? (c.Parent is { } p ? tree[p].Icon : null) ?? "", c.Colour ?? (c.Parent is { } q2 ? tree[q2].Colour : null), with.GetValueOrDefault(c.Id), c.Parent is { } over ? tree[over].Name : null))
                .OrderByDescending(c => c.Count)],
            rows.Where(r => r.Kind == "c" && r.Category is null).Sum(r => r.OfCategory), oldest.Items.FirstOrDefault());
    }
}
