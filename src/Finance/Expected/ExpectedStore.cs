using System.Globalization;
using Base.Core;
using Base.Data;
using Finance.Bookings;
using Finance.Services;
using Finance.Budgets;
using Finance.Contracts;
using Npgsql;

namespace Finance.Expected;

/// <summary>One row of what is coming: a real booking that is pending or dated after today (<c>pending</c>, with the booking itself), or an expected payment of a contract or the rest of a budget (nothing is stored of these).</summary>
public sealed record AheadRow(string Source, Guid RefId, DateOnly Day, string Amount, string Currency, Guid? AccountId, Guid? CategoryId, string Label, bool Late, BookingDto? Booking);

/// <summary>The sum of the rows of a page for one day, account and currency: the page adds them to the balances it has. A row with no account (a budget over several) has none.</summary>
public sealed record DaySum(DateOnly Day, Guid? AccountId, string Currency, string Amount);

/// <summary><see cref="HorizonEnd"/> is the last day this answer looks at; with <see cref="More"/> the next year is asked for with <c>from</c> one day after it (up to ten years from today). <see cref="Truncated"/>: the real rows of the year were too many (more than <see cref="BookingStore.AheadLimit"/>), so the answer ends earlier, before the last day it holds, and <see cref="More"/> is true.</summary>
public sealed record AheadPage(IReadOnlyList<AheadRow> Items, string? Next, DateOnly HorizonEnd, bool More, IReadOnlyList<DaySum> Sums, bool Truncated);

/// <summary>What narrows the future: the account, words, the direction, categories (with their subcategories) and one contract.</summary>
public sealed record AheadFilter(Guid? AccountId = null, string? Text = null, string? Direction = null, Guid[]? CategoryIds = null, Guid? ContractId = null,
    Guid[]? AccountIds = null, bool Uncategorised = false, decimal? Min = null, decimal? Max = null);

/// <summary>The rows of the generator for a window (ARCHITECTURE 14.4): the contracts' and the budgets', and the scope of each budget (which accounts it covers, empty meaning all).</summary>
public sealed record ExpectedRows(IReadOnlyList<ExpectedItem> Contracts, IReadOnlyList<ExpectedItem> Budgets, IReadOnlyDictionary<Guid, ScopeSet> Scopes);

/// <summary>
/// The expected future in the same list as the real bookings (ARCHITECTURE 14.4): the pending and future-dated bookings, the contracts' expected payments and the rest of
/// every budget, ascending by day, then by source (pending, contract, budget), then by id. The first answer looks a year ahead from today (or from <c>from</c>); the
/// next year is a request of its own, up to ten years, which guards the generator. Everything is computed when asked from what is stored; there is no row to drift.
/// A read asks in the batches of its caller (<see cref="AddContracts"/>, then <see cref="BudgetStore.AddSnapshot"/> and <see cref="BudgetStore.AddSnapshotLedger"/>), so a page that shows the future costs no trip of its own.
/// </summary>
public sealed class ExpectedStore(DataSources sources, BudgetStore budgets, TimeProvider time)
{
    public const int Years = 10;
    private DateOnly Today => DateOnly.FromDateTime(time.GetLocalNow().DateTime);

    /// <summary>The contracts the generator reads and the payments linked to them in the last weeks: statements of a batch of the caller's.</summary>
    public sealed class ContractsRead(SqlBatch.Rows<(Guid Contract, Payment Payment)> payments, SqlBatch.Rows<ExpectedContract> contracts)
    {
        /// <summary>The contracts with the payments met to them (call after the batch ran).</summary>
        public List<ExpectedContract> Contracts()
        {
            var by = payments.Items.ToLookup(p => p.Contract, p => p.Payment);
            return [.. contracts.Items.Select(c => c with { Payments = [.. by[c.Id]] })];
        }
    }

    public static ContractsRead AddContracts(SqlBatch batch, Guid userId, DateOnly today) => new(
        batch.Add($"select contract_id, id, day from bookings where user_id = $1 and contract_id is not null and not is_ignored and day >= $2 and {ContractStore.Paid("bookings")}",
            r => (Contract: r.GetGuid(0), Payment: new Payment(r.GetGuid(1), r.GetFieldValue<DateOnly>(2))), userId, today.AddDays(-30)),
        batch.Add(
            """
            select c.id, c.name, c.direction, c.amount, c.currency, c.cycle, c.interval, c.anchor_on, c.ends_on, c.account_id, c.category_id, c.created_at,
            """ + ContractStore.RecentDays("c") + """
             from contracts c where c.user_id = $1 and c.is_active and c.counts_as_fixed_cost and (c.ends_on is null or c.ends_on >= $2)
            """, r => new ExpectedContract(r.GetGuid(0), r.GetString(1), r.GetString(2), r.GetDecimal(3), r.GetString(4), r.GetString(5), r.GetInt32(6),
                ContractSchedule.DueAnchor(r.GetFieldValue<DateOnly>(7), r.GetString(5), r.GetInt32(6), r.GetFieldValue<DateOnly[]>(12)),
                r.IsDBNull(8) ? null : r.GetFieldValue<DateOnly>(8), r.IsDBNull(9) ? null : r.GetGuid(9), r.IsDBNull(10) ? null : r.GetGuid(10), DateOnly.FromDateTime(r.Time(11).UtcDateTime), []), userId, today.AddDays(-7)));

    /// <summary>
    /// What the generator gives from the first late day to the snapshot's last day, the one source of "what is coming" (14.4): the list of Buchungen and the forecast (16.3) read it. <paramref name="skip"/> leaves contracts out
    /// before the budgets are worked out, as if they did not exist (a scenario of the forecast). The rows go on to the end of the budget period that holds the day the snapshot was made for, so a budget
    /// row that closes after the horizon still spreads its share inside it; a caller that lists the rows cuts them at its own horizon.
    /// </summary>
    public ExpectedRows Compose(ContractsRead contracts, BudgetStore.Snapshot snapshot, ISet<Guid>? skip, DateOnly today)
    {
        var contractRows = ExpectedGenerator.Contracts(contracts.Contracts(), today, snapshot.Until);
        if (skip is { Count: > 0 }) contractRows = [.. contractRows.Where(r => !skip.Contains(r.RefId))];
        // a budget needs the contract rows of its whole current period, which may begin before today
        var plans = budgets.Plans(snapshot);
        return new(contractRows, ExpectedGenerator.Budgets(plans, contractRows, today, snapshot.Until), plans.ToDictionary(p => p.Plan.Id, p => p.Plan.Scope));
    }

    /// <summary>The budgets of a snapshot with their figures (what the forecast plays through with other amounts).</summary>
    public IReadOnlyList<PlanFigures> Plans(BudgetStore.Snapshot snapshot) => budgets.Plans(snapshot);

    /// <summary>The rows from today to <paramref name="to"/>, on a read of their own (two trips): the forecast and the future of a part that has not moved yet.</summary>
    public async Task<ExpectedRows> RowsAsync(SqlScope sql, Guid userId, DateOnly today, DateOnly to, ISet<Guid>? skip, CancellationToken ct = default, BudgetStore.Snapshot? snapshot = null)
    {
        var first = sql.Batch();
        var contracts = AddContracts(first, userId, today);
        var basics = snapshot is null ? BudgetStore.AddPlanSnapshot(first, userId, today) : null;
        await first.RunAsync(ct);
        if (snapshot is null)
        {
            var second = sql.Batch();
            var asked = BudgetStore.AddSnapshotLedger(second, userId, basics!, today, to);
            await second.RunAsync(ct);
            snapshot = await BudgetStore.FinishSnapshotAsync(sql, asked, today, ct);
        }
        return Compose(contracts, snapshot, skip, today);
    }

    /// <summary><see cref="RowsAsync(SqlScope, Guid, DateOnly, DateOnly, ISet{Guid}?, CancellationToken, BudgetStore.Snapshot?)"/> for a part that has not moved yet (the start page): on a scope of its own.</summary>
    public async Task<ExpectedRows> RowsAsync(Guid userId, DateOnly today, DateOnly to, ISet<Guid>? skip, CancellationToken ct = default, BudgetStore.Snapshot? snapshot = null)
    {
        await using var sql = new SqlScope(sources.Read);
        return await RowsAsync(sql, userId, today, to, skip, ct, snapshot);
    }

    /// <summary>The rows that stay after a filter (the account, words, the direction, categories with their subcategories, one contract): what the future of a list narrowed by the person shows.</summary>
    public static Func<ExpectedItem, bool> Keeps(AheadFilter filter, IReadOnlyDictionary<Guid, ScopeSet> scopes, Guid[]? categories) => r =>
    {
        if (filter.ContractId is { } contract && (r.Source != ExpectedGenerator.ContractSource || r.RefId != contract)) return false;
        bool On(Guid[] accounts) => r.Source == ExpectedGenerator.BudgetSource ? scopes[r.RefId].Accounts.Length == 0 || scopes[r.RefId].Accounts.Intersect(accounts).Any() : r.AccountId is { } own && accounts.Contains(own);
        if (filter.AccountId is { } account && !On([account]) || filter.AccountIds is { Length: > 0 } several && !On(several)) return false;
        if (filter.Uncategorised && (r.Source == ExpectedGenerator.BudgetSource || r.CategoryId is not null)) return false;
        if (Math.Abs(r.Amount) < filter.Min || Math.Abs(r.Amount) > filter.Max) return false;
        if (categories is not null && !(r.CategoryId is { } c && categories.Contains(c))) return false;
        if (filter.Direction == "in" && r.Amount <= 0 || filter.Direction == "out" && r.Amount >= 0) return false;
        return filter.Text is not { Length: > 0 } text || r.Label.Contains(text, StringComparison.CurrentCultureIgnoreCase);
    };

    /// <summary>The categories of a filter with their subcategories (a category of the filter and everything under it).</summary>
    public static Guid[] WithChildren(Guid[] ids, ILookup<Guid, Guid> tree) =>
        [.. BudgetStore.Expand(new([.. ids.Select(i => new ScopeCategory(i, true))], [], [], []), tree).Categories];

    /// <summary>The day the answer for <paramref name="from"/> starts and ends: a year from the day, never later than ten years from today; null when the day lies beyond.</summary>
    public (DateOnly Start, DateOnly To, DateOnly CapDay)? Window(DateOnly? from)
    {
        var today = Today;
        var start = from is { } f && f > today ? f : today;
        var capDay = today.AddDays(Years * 365);
        if (start > capDay) return null;      // before any AddDays: a day near the end of the calendar must not overflow
        return (start, start.AddDays(364) < capDay ? start.AddDays(364) : capDay, capDay);
    }

    /// <summary>
    /// One page of what is coming from the rows read (<paramref name="contractRows"/>, <paramref name="budgetRows"/> and the real rows <paramref name="real"/> of the window): sorted by day, source and id, after the cursor, cut to a page, with the sum per day.
    /// </summary>
    public AheadPage Page(DateOnly start, DateOnly to, DateOnly capDay, bool truncated, IReadOnlyList<Booking> real, IReadOnlyList<ExpectedItem> contractRows, IReadOnlyList<ExpectedItem> budgetRows,
        Func<ExpectedItem, bool> keeps, PageRequest page)
    {
        var today = Today;
        if (truncated && real[^1].Day is { } cut && cut > start)
        {
            to = cut.AddDays(-1);      // the cut day may be half there: this answer ends before it and the next one starts on it
            real = [.. real.Where(b => b.Day is { } d && d <= to)];
        }
        // the first answer (from today) also holds the late rows: unmet and within their window of the past
        var lower = start == today ? DateOnly.MinValue : start;
        var rows = contractRows.Concat(budgetRows).Where(r => r.Day >= lower && r.Day <= to && keeps(r))
            .Select(r => (r.Day, Rank: ExpectedGenerator.Rank(r.Source), Id: r.RefId, r.Amount, Row: new AheadRow(r.Source, r.RefId, r.Day, MoneyJson.Text(r.Amount), r.Currency, r.AccountId, r.CategoryId, r.Label, r.Late, null)))
            .Concat(real.Where(b => b.Day is { } d && d >= start).Select(b => (Day: b.Day!.Value, Rank: 0, Id: b.Id, b.Amount,
                Row: new AheadRow(ExpectedGenerator.PendingSource, b.Id, b.Day!.Value, MoneyJson.Text(b.Amount), b.Currency, b.AccountId, b.CategoryId, b.Counterparty.Length > 0 ? b.Counterparty : b.Purpose, false, BookingDto.Of(b)))))
            .OrderBy(r => r.Day).ThenBy(r => r.Rank).ThenBy(r => r.Id).ToList();

        if (Cursor.TryDecode(page.Cursor, 3, out var parts) && DateOnly.TryParseExact(parts[0], "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var cDay) && int.TryParse(parts[1], out var cRank) && Guid.TryParseExact(parts[2], "N", out var cId))
            rows = [.. rows.Where(r => (r.Day, r.Rank, r.Id).CompareTo((cDay, cRank, cId)) > 0)];
        var taken = rows.Take(page.Limit).ToList();
        string? next = rows.Count > page.Limit ? Cursor.Encode(taken[^1].Day.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture), taken[^1].Rank.ToString(CultureInfo.InvariantCulture), taken[^1].Id.ToString("N")) : null;
        var sums = taken.GroupBy(r => (r.Day, r.Row.AccountId, r.Row.Currency)).Select(g => new DaySum(g.Key.Day, g.Key.AccountId, g.Key.Currency, MoneyJson.Text(g.Sum(r => r.Amount)))).ToList();
        return new([.. taken.Select(r => r.Row)], next, to, to < capDay, sums, truncated);
    }
}
