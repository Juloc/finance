using System.Globalization;
using Base.Core;
using Base.Data;
using Finance.Bookings;
using Finance.Services;
using Finance.Budgets;
using Finance.Cards;
using Finance.Contracts;
using Finance.Planned;
using Npgsql;

namespace Finance.Expected;

/// <summary>One row of what is coming: a real booking that is pending or dated after today (<c>pending</c>, with the booking itself), an expected payment of a contract or the rest of a budget (nothing is stored of these), or a payment the person planned (<c>planned</c>, <c>/planned/{id}</c>).</summary>
public sealed record AheadRow(string Source, Guid RefId, DateOnly Day, string Amount, string Currency, Guid? AccountId, Guid? CategoryId, string Label, bool Late, BookingDto? Booking);

/// <summary>The sum of the rows of a page for one day, account and currency: the page adds them to the balances it has. A row with no account (a budget over several) has none.</summary>
public sealed record DaySum(DateOnly Day, Guid? AccountId, string Currency, string Amount);

/// <summary><see cref="HorizonEnd"/> is the last day this answer looks at; with <see cref="More"/> the next year is asked for with <c>from</c> one day after it (up to ten years from today). <see cref="Truncated"/>: the real rows of the year were too many (more than <see cref="BookingStore.AheadLimit"/>), so the answer ends earlier, before the last day it holds, and <see cref="More"/> is true.</summary>
public sealed record AheadPage(IReadOnlyList<AheadRow> Items, string? Next, DateOnly HorizonEnd, bool More, IReadOnlyList<DaySum> Sums, bool Truncated);

/// <summary>What narrows the future: the account, words, the direction, categories (with their subcategories) and one contract.</summary>
public sealed record AheadFilter(Guid? AccountId = null, string? Text = null, string? Direction = null, Guid[]? CategoryIds = null, Guid? ContractId = null,
    Guid[]? AccountIds = null, bool Uncategorised = false, decimal? Min = null, decimal? Max = null, bool WithContract = false);

/// <summary>The rows of the generator for a window (ARCHITECTURE 14.4): the contracts' with the planned payments (<see cref="ExpectedGenerator.PlannedSource"/>) and the debits of cards (<see cref="ExpectedGenerator.CardSource"/>) among them, and the budgets', and the scope of each budget (which accounts it covers, empty meaning all).</summary>
public sealed record ExpectedRows(IReadOnlyList<ExpectedItem> Contracts, IReadOnlyList<ExpectedItem> Budgets, IReadOnlyDictionary<Guid, ScopeSet> Scopes)
{
    /// <summary>Per budget, what each account had in its last closed periods (<see cref="PlanFigures.Counted"/>).</summary>
    public IReadOnlyDictionary<Guid, IReadOnlyDictionary<Guid, decimal>> Counted { get; init; } = new Dictionary<Guid, IReadOnlyDictionary<Guid, decimal>>();
}

/// <summary>
/// The expected future in the same list as the real bookings (ARCHITECTURE 14.4): the pending and future-dated bookings, the contracts' expected payments, the planned ones and the rest of
/// every budget, ascending by day, then by source (pending, contract, planned, card, budget), then by id. The first answer looks a year ahead from today (or from <c>from</c>); the
/// next year is a request of its own, up to ten years, which guards the generator. Everything is computed when asked from what is stored; there is no row to drift.
/// A read asks in the batches of its caller (<see cref="AddContracts"/>, then <see cref="BudgetStore.AddSnapshot"/> and <see cref="BudgetStore.AddSnapshotLedger"/>), so a page that shows the future costs no trip of its own.
/// </summary>
public sealed class ExpectedStore(DataSources sources, BudgetStore budgets, PersonDay days)
{
    public const int Years = 10;
    private DateOnly Today => days.Today;

    /// <summary>The zone of the person\'s days, for a read that has this store at hand.</summary>
    public TimeZoneInfo Zone => days.Zone;

    /// <summary>The contracts the generator reads, the payments linked to them and the planned payments: statements of a batch of the caller's.</summary>
    public sealed class ContractsRead(ContractStore.Standing standing, SqlBatch.Rows<PlannedPayment> planned, CardStore.OutlookRead cards, DateOnly today)
    {
        /// <summary>The planned payments that are open.</summary>
        public IReadOnlyList<PlannedPayment> Planned => planned.Items;

        /// <summary>What the banks of the person's cards will collect up to a day (14.15).</summary>
        public IEnumerable<ExpectedItem> Cards(DateOnly to) => cards.Rows(today, to);

        /// <summary>The contracts with the payments met to them (call after the batch ran); one whose payments stopped is not among them.</summary>
        public List<ExpectedContract> Contracts() => standing.Expected(today.AddDays(-7));

        /// <summary>The ids of the contracts whose past payments are no everyday spending, those that stopped too.</summary>
        public HashSet<Guid> Explained() => standing.Explained(today.AddDays(-7));
    }

    public ContractsRead AddContracts(SqlBatch batch, Guid userId, DateOnly today) => new(ContractStore.AddStanding(batch, userId, today, days.Zone), PlannedStore.AddOpen(batch, userId), CardStore.AddOutlook(batch, userId, today), today);

    /// <summary>What the planned transfers are worked out from (14.17): statements of a batch of the caller's.</summary>
    public Func<Finance.Transfers.TransferData> AddTransfers(SqlBatch batch, Guid userId, DateOnly today, Guid? alsoFrom = null) => Finance.Transfers.TransferPlanStore.Add(batch, userId, today, days.Zone, alsoFrom);

    /// <summary>
    /// What the generator gives from the first late day to the snapshot's last day, the one source of "what is coming" (14.4): the list of Buchungen and the forecast (16.3) read it. <paramref name="skip"/> leaves contracts out
    /// before the budgets are worked out, as if they did not exist (a scenario of the forecast). The rows go on to the end of the budget period that holds the day the snapshot was made for, so a budget
    /// row that closes after the horizon still spreads its share inside it; a caller that lists the rows cuts them at its own horizon.
    /// </summary>
    public ExpectedRows Compose(ContractsRead contracts, BudgetStore.Snapshot snapshot, ISet<Guid>? skip, DateOnly today)
    {
        var contractRows = ExpectedGenerator.Contracts(contracts.Contracts(), today, snapshot.Until);
        if (skip is { Count: > 0 }) contractRows = [.. contractRows.Where(r => !skip.Contains(r.RefId))];
        contractRows.AddRange(PlannedRules.Rows(contracts.Planned, today, snapshot.Until).Where(r => skip?.Contains(r.RefId) != true));
        contractRows.AddRange(contracts.Cards(snapshot.Until).Where(r => skip?.Contains(r.RefId) != true));
        // a budget needs the contract rows of its whole current period, which may begin before today
        var plans = budgets.Plans(snapshot);
        return new(contractRows, ExpectedGenerator.Budgets(plans, contractRows, today, snapshot.Until), plans.ToDictionary(p => p.Plan.Id, p => p.Plan.Scope)) { Counted = plans.ToDictionary(p => p.Plan.Id, p => p.Counted) };
    }

    /// <summary>The budgets of a snapshot with their figures (what the forecast plays through with other amounts).</summary>
    public IReadOnlyList<PlanFigures> Plans(BudgetStore.Snapshot snapshot) => budgets.Plans(snapshot);

    /// <summary>The rows from today to <paramref name="to"/>, on a read of their own (two trips): the forecast and the future of a part that has not moved yet.</summary>
    public async Task<ExpectedRows> RowsAsync(SqlScope sql, Guid userId, DateOnly today, DateOnly to, ISet<Guid>? skip, CancellationToken ct = default, BudgetStore.Snapshot? snapshot = null)
    {
        var first = sql.Batch();
        var contracts = AddContracts(first, userId, today);
        var basics = snapshot is null ? BudgetStore.AddPlanSnapshot(first, userId, today, days.Zone) : null;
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
        if (filter.ContractId is { } contract && (r.Source == ExpectedGenerator.ContractSource ? r.RefId : r.ContractId) != contract) return false;
        if (filter.WithContract && r.Source != ExpectedGenerator.ContractSource && r.ContractId is null) return false;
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
