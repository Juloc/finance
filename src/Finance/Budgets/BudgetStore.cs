using Base.Core;
using Base.Data;
using Finance.Accounts;
using Finance.Audit;
using Finance.Rates;
using Npgsql;

namespace Finance.Budgets;

/// <summary>One category of a budget's scope; with <see cref="IncludeChildren"/> its whole subtree counts.</summary>
public sealed record ScopeCategory(Guid Id, bool IncludeChildren);

/// <summary>What a budget counts (ARCHITECTURE 14.2): for every kind that has rows, a booking must match any row of that kind; a budget with no rows counts all spending.</summary>
public sealed record BudgetScope(IReadOnlyList<ScopeCategory> Categories, IReadOnlyList<Guid> Accounts, IReadOnlyList<Guid> Merchants, IReadOnlyList<Guid> Collections)
{
    public static readonly BudgetScope Everything = new([], [], [], []);
    public bool IsEmpty => Categories.Count + Accounts.Count + Merchants.Count + Collections.Count == 0;
}

/// <summary>A scope as the queries read it: the categories already expanded to their subtrees.</summary>
public sealed record ScopeSet(Guid[] Categories, Guid[] Accounts, Guid[] Merchants, Guid[] Collections)
{
    /// <summary>
    /// Whether the expected payment of a contract falls inside the scope (ARCHITECTURE 14.4): its category (with children) and its account must match where the scope names
    /// any. A scope with merchants or collections never claims a contract row: a contract has neither.
    /// </summary>
    public bool ClaimsContract(Guid? categoryId, Guid? accountId) =>
        Merchants.Length == 0 && Collections.Length == 0
        && (Categories.Length == 0 || (categoryId is { } c && Categories.Contains(c)))
        && (Accounts.Length == 0 || (accountId is { } a && Accounts.Contains(a)));
}

public sealed record BudgetFields(string Name, decimal Amount, string Currency, string Period, DateOnly? AnchorOn, int? LengthDays, DateOnly? StartsOn, DateOnly? EndsOn,
    string Carry, string CarryStart, DateOnly? CarryFrom, bool IsActive, BudgetScope Scope);

public sealed record OtherCurrency(string Currency, long Bookings);
public sealed record PeriodSpend(DateOnly Start, DateOnly End, string Spent);

/// <summary>A budget as the browser sees it: its fields and the status of the period that holds the asked day (never stored).</summary>
public sealed record BudgetRow(Guid Id, string Name, string Amount, string Currency, string Period, DateOnly? AnchorOn, int? LengthDays, DateOnly? StartsOn, DateOnly? EndsOn,
    string Carry, string CarryStart, DateOnly? CarryFrom, bool IsActive, BudgetScope Scope,
    DateOnly PeriodStart, DateOnly PeriodEnd, string CarriedIn, string Effective, string Spent, string Left, decimal Percent, string State, int DaysLeft, string? PerDay,
    IReadOnlyList<OtherCurrency> OtherCurrencies, IReadOnlyList<PeriodSpend>? History);

public sealed record BudgetHit(Guid Id, string Name, string Period, DateOnly PeriodStart, DateOnly PeriodEnd);

public sealed record SuggestionRow(string Average, string Suggested, int PeriodsUsed, int OutliersDamped, IReadOnlyList<PeriodSpend> Periods);

/// <summary>A plan with its figures: the current period's effective amount and spent, and what is spent in any period (pending and future-dated rows included).</summary>
public sealed record PlanFigures(BudgetPlan Plan, BudgetPeriod Current, decimal Effective, decimal Spent, Func<BudgetPeriod, decimal> SpentIn);

/// <summary>A budget in the form the expected future needs it (ARCHITECTURE 14.4).</summary>
public sealed record BudgetPlan(Guid Id, string Name, string Currency, decimal Amount, BudgetCycle Cycle, DateOnly? StartsOn, DateOnly? EndsOn, ScopeSet Scope, Guid? SingleAccount, Guid? SingleCategory);

/// <summary>
/// The budgets of a person (ARCHITECTURE 14.2). A budget reads <c>counted_rows</c> at the moment of the question (a booking that arrives, a category that is
/// corrected or a split is in the next answer; nothing is kept up to date): booked rows in the budget's currency, whose day lies in the period and that match the
/// scope; the spend of a period is <c>max(0, −Σ signed amounts)</c> of its outgoing and refund rows. Another currency is not counted and not guessed at 1:1: the
/// budget says how many bookings it left out. Carry-over is a calculation over the spends of the earlier periods, never written down. Every statement names the owner (DATA-03).
/// </summary>
public sealed class BudgetStore(NpgsqlDataSource db, AppAuditStore audit, RateStore rates, TimeProvider time)
{
    public const int MaxBudgets = 200;

    private DateOnly Today => DateOnly.FromDateTime(time.GetLocalNow().DateTime);

    internal sealed record Raw(Guid Id, BudgetFields Fields, DateTimeOffset CreatedAt);

    private const string Columns = "id, name, amount, currency, period, anchor_on, length_days, starts_on, ends_on, carry, carry_start, carry_from, is_active, created_at";

    private static DateOnly? Day(NpgsqlDataReader r, int i) => r.IsDBNull(i) ? null : r.GetFieldValue<DateOnly>(i);

    private static Raw ReadRaw(NpgsqlDataReader r, BudgetScope scope) => new(r.GetGuid(0),
        new(r.GetString(1), r.GetDecimal(2), r.GetString(3), r.GetString(4), Day(r, 5), r.IsDBNull(6) ? null : r.GetInt32(6), Day(r, 7), Day(r, 8), r.GetString(9), r.GetString(10), Day(r, 11), r.GetBoolean(12), scope), r.Time(13));

    // ---- scopes

    private async Task<Dictionary<Guid, BudgetScope>> ScopesAsync(Guid userId, Guid? only, CancellationToken ct)
    {
        var categories = await db.QueryAsync("select budget_id, category_id, include_children from budget_categories where user_id = $1 and ($2::uuid is null or budget_id = $2) order by category_id", r => (r.GetGuid(0), new ScopeCategory(r.GetGuid(1), r.GetBoolean(2))), ct, userId, only);
        async Task<List<(Guid, Guid)>> Pairs(string table, string column) =>
            await db.QueryAsync($"select budget_id, {column} from {table} where user_id = $1 and ($2::uuid is null or budget_id = $2) order by {column}", r => (r.GetGuid(0), r.GetGuid(1)), ct, userId, only);
        var (accounts, merchants, collections) = (await Pairs("budget_accounts", "account_id"), await Pairs("budget_merchants", "merchant_id"), await Pairs("budget_collections", "collection_id"));
        var ids = categories.Select(c => c.Item1).Concat(accounts.Select(a => a.Item1)).Concat(merchants.Select(a => a.Item1)).Concat(collections.Select(a => a.Item1)).Distinct();
        return ids.ToDictionary(id => id, id => new BudgetScope([.. categories.Where(c => c.Item1 == id).Select(c => c.Item2)], [.. accounts.Where(a => a.Item1 == id).Select(a => a.Item2)],
            [.. merchants.Where(a => a.Item1 == id).Select(a => a.Item2)], [.. collections.Where(a => a.Item1 == id).Select(a => a.Item2)]));
    }

    /// <summary>The scope with its categories expanded to their subtrees (<c>ExpandCategoryScopes</c> of FullWorth): a row without <c>include_children</c> stays alone.</summary>
    public async Task<ScopeSet> ExpandAsync(Guid userId, BudgetScope scope, CancellationToken ct, ILookup<Guid, Guid>? tree = null)
    {
        var all = new HashSet<Guid>(scope.Categories.Select(c => c.Id));
        if (scope.Categories.Any(c => c.IncludeChildren))
        {
            var children = tree ?? await TreeAsync(userId, ct);
            var queue = new Queue<Guid>(scope.Categories.Where(c => c.IncludeChildren).Select(c => c.Id));
            while (queue.Count > 0)
                foreach (var child in children[queue.Dequeue()])
                    if (all.Add(child)) queue.Enqueue(child);
        }
        return new([.. all], [.. scope.Accounts], [.. scope.Merchants], [.. scope.Collections]);
    }

    /// <summary>The children of every category of the person, read once for all the budgets of a request.</summary>
    private async Task<ILookup<Guid, Guid>> TreeAsync(Guid userId, CancellationToken ct) =>
        (await db.QueryAsync("select id, parent_id from categories where user_id = $1 and parent_id is not null", r => (Id: r.GetGuid(0), Parent: r.GetGuid(1)), ct, userId)).ToLookup(p => p.Parent, p => p.Id);

    // ---- what counts

    /// <summary>A counted row as a budget reads it: an outgoing booking or a refund (an incoming booking that is no refund is no spending); <see cref="AccountId"/> is the account of its original for a refund, never its own, so a refund does not widen a report.</summary>
    internal sealed record Row(Guid BookingId, DateOnly Day, string Status, decimal Amount, string Currency, Guid? CategoryId, Guid? MerchantId, Guid AccountId);

    /// <summary>
    /// The counted rows of the person over a range, read <b>once</b> for every budget of a request (ARCHITECTURE 14.2): the scope of each budget is judged in memory, so twenty
    /// budgets over a hundred thousand bookings cost one scan, not twenty. <c>members</c> are the bookings of the collections some scope names.
    /// </summary>
    internal sealed class Ledger(Row[] rows, Dictionary<Guid, HashSet<Guid>> members, RateBook book)
    {
        public Row[] Rows => rows;
        public Dictionary<Guid, HashSet<Guid>> Members => members;

        /// <summary>
        /// What a row is in the budget's currency: its own amount, or the amount converted at <b>its own day's</b> rate (ARCHITECTURE 15.2: the past is never converted at today's rate); null when
        /// the currency has no rate for that day. Derived, unrounded: only the sum of a period is rounded.
        /// </summary>
        private decimal? In(Row r, string currency) => r.Currency == currency ? r.Amount : book.Convert(r.Amount, r.Currency, currency, r.Day).Value?.Amount;

        private IEnumerable<Row> InScope(ScopeSet s, DateOnly from, DateOnly to) =>
            rows.Where(r => r.Day >= from && r.Day <= to
                && (s.Categories.Length == 0 || (r.CategoryId is { } c && s.Categories.Contains(c))) && (s.Accounts.Length == 0 || s.Accounts.Contains(r.AccountId))
                && (s.Merchants.Length == 0 || (r.MerchantId is { } m && s.Merchants.Contains(m))) && (s.Collections.Length == 0 || s.Collections.Any(c => members.TryGetValue(c, out var set) && set.Contains(r.BookingId))));

        /// <summary>The rows in a scope that count in <paramref name="currency"/>: its own and those of another currency that have a rate. For every kind that has rows the row must match any of them. <paramref name="pending"/> says whether a pending row counts.</summary>
        public IEnumerable<Row> Matching(ScopeSet s, string currency, DateOnly from, DateOnly to, bool pending) =>
            InScope(s, from, to).Where(r => (pending || r.Status == "booked") && In(r, currency) is not null);

        /// <summary>The booked rows of another currency that have no rate for their day: left out of the spend, and the budget says how many (never counted 1:1 and never as 0).</summary>
        public IEnumerable<Row> Unconvertible(ScopeSet s, string currency, DateOnly from, DateOnly to) =>
            InScope(s, from, to).Where(r => r.Status == "booked" && r.Currency != currency && In(r, currency) is null);

        public Ledger Only(Guid bookingId) => new([.. rows.Where(r => r.BookingId == bookingId)], members, book);

        private readonly Dictionary<string, DayTotals> sums = [];

        /// <summary>
        /// The sums per day of a scope: budgets that name the same scope, currency and range (a person's many alike) share one scan of the rows, so two hundred budgets over a hundred
        /// thousand rows are as many scans as there are different scopes.
        /// </summary>
        public DayTotals DaySums(ScopeSet s, string currency, DateOnly from, DateOnly to, bool pending)
        {
            var key = string.Join('|', currency, from.DayNumber, to.DayNumber, pending, string.Join(',', s.Categories.Order()), string.Join(',', s.Accounts.Order()), string.Join(',', s.Merchants.Order()), string.Join(',', s.Collections.Order()));
            if (sums.TryGetValue(key, out var known)) return known;
            return sums[key] = new(Matching(s, currency, from, to, pending).Select(r => (r.Day, Amount: In(r, currency)!.Value)).GroupBy(r => r.Day).ToDictionary(g => g.Key, g => g.Sum(r => r.Amount)));
        }
    }

    private async Task<Ledger> LedgerAsync(Guid userId, DateOnly from, DateOnly to, Guid[] collections, IEnumerable<string> targets, CancellationToken ct)
    {
        var rows = await db.QueryAsync(
            """
            select cr.booking_id, cr.day, cr.status, cr.amount, cr.currency, cr.category_id, cr.merchant_id, coalesce(cr.original_account_id, cr.account_id) from counted_rows cr
            where cr.user_id = $1 and cr.day between $2 and $3 and (cr.amount < 0 or cr.original_account_id is not null)
            """, r => new Row(r.GetGuid(0), r.GetFieldValue<DateOnly>(1), r.GetString(2), r.GetDecimal(3), r.GetString(4), r.IsDBNull(5) ? null : r.GetGuid(5), r.IsDBNull(6) ? null : r.GetGuid(6), r.GetGuid(7)), ct, userId, from, to);
        var members = collections.Length == 0 ? [] : (await db.QueryAsync("select collection_id, booking_id from booking_collections where user_id = $1 and collection_id = any($2)", r => (r.GetGuid(0), r.GetGuid(1)), ct, userId, collections))
            .GroupBy(m => m.Item1).ToDictionary(g => g.Key, g => g.Select(m => m.Item2).ToHashSet());
        return new([.. rows], members, await rates.LoadAsync(rows.Select(r => r.Currency).Concat(targets), from, to, ct));
    }

    /// <summary>The spend of a period: <c>max(0, −Σ)</c> of the days inside it and inside the budget's own start and end.</summary>
    private static decimal Spend(DayTotals days, BudgetPeriod period, DateOnly? startsOn, DateOnly? endsOn, string currency)
    {
        var (from, to) = (startsOn is { } s && s > period.Start ? s : period.Start, endsOn is { } e && e < period.End ? e : period.End);
        // rows of other currencies were converted unrounded: the sum of the period is rounded once, to the budget's own minor unit
        return Math.Round(Math.Max(0m, -days.Sum(from, to)), Money.Digits(currency), MidpointRounding.AwayFromZero);
    }

    // ---- the status

    /// <summary>Which periods a budget's figures need, before anything is read: the current one, those a carry reaches, and with history the five before it.</summary>
    internal sealed record Frame(BudgetCycle Cycle, BudgetPeriod Current, List<BudgetPeriod> Prior, List<BudgetPeriod> History, DateOnly First);

    private static Frame FrameOf(Raw raw, DateOnly at, bool withHistory)
    {
        var f = raw.Fields;
        var cycle = BudgetCycle.Resolve(f.Period, f.AnchorOn, f.LengthDays);
        // the current period is the one that holds the day, or the last one when the budget has ended
        var current = cycle.Current(f.EndsOn is { } end && at > end ? end : at);
        var carryFrom = f.Carry == "off" ? current.Start : BudgetCarryOver.ActiveFrom(f.CarryStart, f.CarryFrom, f.StartsOn, DateOnly.FromDateTime(raw.CreatedAt.UtcDateTime), cycle, at);
        var prior = f.Carry == "off" ? [] : BudgetCarryOver.PriorPeriods(cycle, carryFrom, current);
        var history = new List<BudgetPeriod>();
        if (withHistory)
        {
            var back = current;
            for (var i = 0; i < 5; i++) { back = cycle.Previous(back.Start); history.Insert(0, back); }
        }
        return new(cycle, current, prior, history, new[] { current.Start }.Concat(prior.Select(p => p.Start)).Concat(history.Select(p => p.Start)).Min());
    }

    /// <summary>The figures of one budget in one period, before they are written as text.</summary>
    internal sealed record Figures(BudgetPeriod Current, decimal Carried, decimal Effective, decimal Spent, List<(BudgetPeriod Period, decimal Spent)> History, ScopeSet Scope, DayTotals Days);

    /// <param name="until">A last day later than the current period's end: the days after it are in <see cref="Figures.Days"/> too (the expected future asks for the periods ahead).</param>
    private static Figures FiguresOf(Raw raw, Frame frame, ScopeSet scope, Ledger ledger, bool pending, DateOnly? until = null)
    {
        var f = raw.Fields;
        var days = ledger.DaySums(scope, f.Currency, frame.First, until is { } u && u > frame.Current.End ? u : frame.Current.End, pending);
        var carried = BudgetCarryOver.CarriedIn(f.Carry, f.Amount, [.. frame.Prior.Select(p => Spend(days, p, f.StartsOn, f.EndsOn, f.Currency))]);
        return new(frame.Current, carried, f.Amount + carried, Spend(days, frame.Current, f.StartsOn, f.EndsOn, f.Currency), [.. frame.History.Append(frame.Current).Select(p => (p, Spend(days, p, f.StartsOn, f.EndsOn, f.Currency)))], scope, days);
    }

    private static BudgetRow StatusOf(Raw raw, Frame frame, DateOnly at, bool withHistory, ScopeSet scope, Ledger ledger)
    {
        var (f, figures) = (raw.Fields, FiguresOf(raw, frame, scope, ledger, false));
        var (current, effective, spent) = (figures.Current, figures.Effective, figures.Spent);
        var percent = BudgetCarryOver.PercentUsed(effective, spent);
        var left = effective - spent;
        var daysLeft = at > current.End ? 0 : current.End.DayNumber - (at < current.Start ? current.Start : at).DayNumber + 1;
        var (from, to) = (f.StartsOn is { } s && s > current.Start ? s : current.Start, f.EndsOn is { } e && e < current.End ? e : current.End);
        var others = ledger.Unconvertible(scope, f.Currency, from, to).GroupBy(r => r.Currency).OrderBy(g => g.Key, StringComparer.Ordinal).Select(g => new OtherCurrency(g.Key, g.Select(r => r.BookingId).Distinct().Count())).ToList();
        return new(raw.Id, f.Name, MoneyJson.Text(f.Amount), f.Currency, f.Period, f.AnchorOn, f.LengthDays, f.StartsOn, f.EndsOn, f.Carry, f.CarryStart, f.CarryFrom, f.IsActive, f.Scope,
            current.Start, current.End, MoneyJson.Text(figures.Carried), MoneyJson.Text(effective), MoneyJson.Text(spent), MoneyJson.Text(left), percent, others.Count == 0 ? BudgetCarryOver.State(percent) : percent >= 100m ? "over" : "unknown", daysLeft,
            left > 0 && daysLeft > 0 ? MoneyJson.Text(Math.Round(left / daysLeft, Money.Digits(f.Currency), MidpointRounding.AwayFromZero)) : null, others,
            withHistory ? [.. figures.History.Select(h => new PeriodSpend(h.Period.Start, h.Period.End, MoneyJson.Text(h.Spent)))] : null);
    }

    /// <summary>Reads what a set of budgets needs and expands their scopes: the frames, one ledger over the widest range, one tree.</summary>
    private async Task<(List<(Raw Raw, Frame Frame, ScopeSet Scope)> Items, Ledger Ledger)> LoadAsync(Guid userId, List<Raw> raws, DateOnly at, bool withHistory, CancellationToken ct, DateOnly? until = null)
    {
        var tree = await TreeAsync(userId, ct);
        var items = new List<(Raw, Frame, ScopeSet)>();
        foreach (var raw in raws) items.Add((raw, FrameOf(raw, at, withHistory), await ExpandAsync(userId, raw.Fields.Scope, ct, tree)));
        if (items.Count == 0) return (items, new Ledger([], [], RateBook.Empty));
        return (items, await LedgerAsync(userId, items.Min(i => i.Item2.First), new[] { items.Max(i => i.Item2.Current.End), until ?? DateOnly.MinValue }.Max(), [.. items.SelectMany(i => i.Item3.Collections).Distinct()], items.Select(i => i.Item1.Fields.Currency), ct));
    }

    /// <summary>
    /// The budgets of a person and the counted rows they need, read <b>once</b> for everything one request asks of them: the status of each (<see cref="BudgetStore.Statuses"/>) and the plans of the expected future
    /// (<see cref="BudgetStore.Plans"/>). The start page used to read the rows four times. <see cref="Until"/> is the last day the rows were read to: the end of the period that holds the day asked for, so a
    /// budget row that closes after a horizon still has its days inside it.
    /// </summary>
    public sealed class Snapshot
    {
        internal Snapshot(DateOnly today, DateOnly until, List<(Raw Raw, Frame Frame, ScopeSet Scope)> items, Ledger ledger) { Today = today; Until = until; Items = items; Ledger = ledger; }
        public DateOnly Today { get; }
        public DateOnly Until { get; }
        internal List<(Raw Raw, Frame Frame, ScopeSet Scope)> Items { get; }
        internal Ledger Ledger { get; }
    }

    /// <param name="through">The day the expected future is asked for; each budget is read to the end of its period that holds it.</param>
    public async Task<Snapshot> SnapshotAsync(Guid userId, DateOnly today, DateOnly through, CancellationToken ct = default)
    {
        var tree = await TreeAsync(userId, ct);
        var items = new List<(Raw, Frame, ScopeSet)>();
        foreach (var raw in await RawsAsync(userId, "", ct)) items.Add((raw, FrameOf(raw, today, false), await ExpandAsync(userId, raw.Fields.Scope, ct, tree)));
        if (items.Count == 0) return new(today, through, items, new Ledger([], [], RateBook.Empty));
        var until = new[] { through, items.Max(i => i.Item2.Current.End), items.Max(i => i.Item2.Cycle.Current(through).End) }.Max();
        return new(today, until, items, await LedgerAsync(userId, items.Min(i => i.Item2.First), until, [.. items.SelectMany(i => i.Item3.Collections).Distinct()], items.Select(i => i.Item1.Fields.Currency), ct));
    }

    /// <summary><see cref="ListAsync"/> for the day the snapshot was made for.</summary>
    public List<BudgetRow> Statuses(Snapshot s) =>
        [.. s.Items.OrderBy(i => Array.IndexOf(BudgetCycle.Periods, i.Raw.Fields.Period)).ThenBy(i => i.Raw.Fields.Name, StringComparer.CurrentCultureIgnoreCase).ThenBy(i => i.Raw.Id).Select(i => StatusOf(i.Raw, i.Frame, s.Today, false, i.Scope, s.Ledger))];

    /// <summary><see cref="PlansAsync"/> up to <see cref="Snapshot.Until"/>.</summary>
    public List<PlanFigures> Plans(Snapshot s) => [.. s.Items.Where(i => i.Raw.Fields.IsActive && (i.Raw.Fields.EndsOn is not { } end || end >= s.Today)).Select(i => PlanOf(i.Raw, i.Frame, i.Scope, s.Ledger, s.Until))];

    private static PlanFigures PlanOf(Raw raw, Frame frame, ScopeSet scope, Ledger ledger, DateOnly until)
    {
        var (f, figures) = (raw.Fields, FiguresOf(raw, frame, scope, ledger, true, until));
        Guid? account = scope.Accounts.Length == 1 ? scope.Accounts[0] : null;
        Guid? category = f.Scope.Categories.Count == 1 && f.Scope.Merchants.Count == 0 && f.Scope.Collections.Count == 0 ? f.Scope.Categories[0].Id : null;
        return new PlanFigures(new BudgetPlan(raw.Id, f.Name, f.Currency, f.Amount, frame.Cycle, f.StartsOn, f.EndsOn, scope, account, category), figures.Current, figures.Effective, figures.Spent,
            period => Spend(figures.Days, period, f.StartsOn, f.EndsOn, f.Currency));
    }

    private async Task<List<Raw>> RawsAsync(Guid userId, string where, CancellationToken ct, params object?[] args)
    {
        var scopes = await ScopesAsync(userId, null, ct);
        return [.. (await db.QueryAsync($"select {Columns} from budgets where user_id = $1 {where}", r => ReadRaw(r, BudgetScope.Everything), ct, [userId, .. args])).Select(r => r with { Fields = r.Fields with { Scope = scopes.GetValueOrDefault(r.Id, BudgetScope.Everything) } })];
    }

    /// <summary>The budgets of the person with the status of the period that holds <paramref name="at"/> (default today), by period and name (a short list the page keeps whole, so it is not paged).</summary>
    public async Task<List<BudgetRow>> ListAsync(Guid userId, DateOnly? at, CancellationToken ct = default)
    {
        var day = at ?? Today;
        return Statuses(await SnapshotAsync(userId, day, day, ct));
    }

    private async Task<Raw?> FindRawAsync(Guid userId, Guid id, CancellationToken ct) => (await RawsAsync(userId, "and id = $2", ct, id)).FirstOrDefault();

    /// <summary>One budget with the spends of its last six periods for the small line.</summary>
    public async Task<BudgetRow?> GetAsync(Guid userId, Guid id, DateOnly? at, CancellationToken ct = default)
    {
        if (await FindRawAsync(userId, id, ct) is not { } raw) return null;
        var day = at ?? Today;
        var (items, ledger) = await LoadAsync(userId, [raw], day, true, ct);
        return StatusOf(raw, items[0].Frame, day, true, items[0].Scope, ledger);
    }

    public async Task<bool> ExistsAsync(Guid userId, Guid id, CancellationToken ct = default) =>
        await db.ScalarAsync<bool>("select exists (select 1 from budgets where user_id = $1 and id = $2)", ct, userId, id);

    /// <summary>The ids of the bookings a budget counts in the period that holds <paramref name="at"/>, pending rows left out; null when it is not the person's.</summary>
    public async Task<Guid[]?> BookingIdsAsync(Guid userId, Guid id, DateOnly? at, CancellationToken ct = default)
    {
        if (await FindRawAsync(userId, id, ct) is not { } raw) return null;
        var f = raw.Fields;
        var current = BudgetCycle.Resolve(f.Period, f.AnchorOn, f.LengthDays).Current(f.EndsOn is { } end && (at ?? Today) > end ? end : at ?? Today);
        var scope = await ExpandAsync(userId, f.Scope, ct);
        var (from, to) = (f.StartsOn is { } s && s > current.Start ? s : current.Start, f.EndsOn is { } e && e < current.End ? e : current.End);
        return [.. (await LedgerAsync(userId, from, to, scope.Collections, [f.Currency], ct)).Matching(scope, f.Currency, from, to, false).Select(r => r.BookingId).Distinct()];
    }

    // ---- one budget

    private static bool Owned(Exception e) => e is PostgresException { SqlState: PostgresErrorCodes.ForeignKeyViolation };

    private async Task WriteScopeAsync(NpgsqlConnection conn, NpgsqlTransaction tx, Guid userId, Guid id, BudgetScope s, CancellationToken ct)
    {
        foreach (var table in new[] { "budget_categories", "budget_accounts", "budget_merchants", "budget_collections" })
            await conn.ExecAsync(tx, $"delete from {table} where user_id = $1 and budget_id = $2", ct, userId, id);
        foreach (var c in s.Categories.DistinctBy(c => c.Id)) await conn.ExecAsync(tx, "insert into budget_categories (user_id, budget_id, category_id, include_children) values ($1, $2, $3, $4)", ct, userId, id, c.Id, c.IncludeChildren);
        foreach (var a in s.Accounts.Distinct()) await conn.ExecAsync(tx, "insert into budget_accounts (user_id, budget_id, account_id) values ($1, $2, $3)", ct, userId, id, a);
        foreach (var m in s.Merchants.Distinct()) await conn.ExecAsync(tx, "insert into budget_merchants (user_id, budget_id, merchant_id) values ($1, $2, $3)", ct, userId, id, m);
        foreach (var c in s.Collections.Distinct()) await conn.ExecAsync(tx, "insert into budget_collections (user_id, budget_id, collection_id) values ($1, $2, $3)", ct, userId, id, c);
    }

    public async Task<Result<BudgetRow>> CreateAsync(Guid userId, BudgetFields f, CancellationToken ct = default)
    {
        var id = Ids.New();
        try
        {
            var made = await db.InTransactionAsync<Result>(async (conn, tx) =>
            {
                await PersonLock.TakeAsync(conn, tx, userId, ct);       // the cap is counted under the person's lock (ARCHITECTURE 13.11)
                if (await conn.Cmd(tx, "select count(*) from budgets where user_id = $1", userId).ExecuteScalarAsync(ct) is long n && n >= MaxBudgets) return Error.Conflict("budget.too_many", "There are too many budgets.");
                await conn.ExecAsync(tx,
                    """
                    insert into budgets (id, user_id, name, amount, currency, period, anchor_on, length_days, starts_on, ends_on, carry, carry_start, carry_from, is_active, created_at, updated_at)
                    values ($1, $2, $3, $4, $5, $6, $7, $8, $9, $10, $11, $12, $13, $14, $15, $15)
                    """, ct, id, userId, f.Name, f.Amount, f.Currency, f.Period, f.AnchorOn, f.LengthDays, f.StartsOn, f.EndsOn, f.Carry, f.CarryStart, f.CarryFrom, f.IsActive, time.GetUtcNow());
                await WriteScopeAsync(conn, tx, userId, id, f.Scope, ct);
                await audit.AddAsync(conn, tx, userId, "budget.created", id, null, ct);
                return Result.Success;
            }, ct);
            return made.Ok ? (await GetAsync(userId, id, null, ct))! : made.Error!;
        }
        catch (PostgresException e) when (Owned(e)) { return Error.NotFound(); }
    }

    public async Task<Result<BudgetRow>> UpdateAsync(Guid userId, Guid id, BudgetFields f, CancellationToken ct = default)
    {
        try
        {
            var done = await db.InTransactionAsync<Result>(async (conn, tx) =>
            {
                var changed = await conn.ExecAsync(tx,
                    """
                    update budgets set name = $3, amount = $4, currency = $5, period = $6, anchor_on = $7, length_days = $8, starts_on = $9, ends_on = $10, carry = $11, carry_start = $12, carry_from = $13,
                      is_active = $14, updated_at = $15 where user_id = $1 and id = $2
                    """, ct, userId, id, f.Name, f.Amount, f.Currency, f.Period, f.AnchorOn, f.LengthDays, f.StartsOn, f.EndsOn, f.Carry, f.CarryStart, f.CarryFrom, f.IsActive, time.GetUtcNow());
                if (changed == 0) return Error.NotFound();
                await WriteScopeAsync(conn, tx, userId, id, f.Scope, ct);
                return Result.Success;
            }, ct);
            return done.Ok ? (await GetAsync(userId, id, null, ct))! : done.Error!;
        }
        catch (PostgresException e) when (Owned(e)) { return Error.NotFound(); }
    }

    public Task<bool> DeleteAsync(Guid userId, Guid id, CancellationToken ct = default) =>
        db.InTransactionAsync(async (conn, tx) =>
        {
            if (await conn.ExecAsync(tx, "delete from budgets where user_id = $1 and id = $2", ct, userId, id) == 0) return false;
            await audit.AddAsync(conn, tx, userId, "budget.deleted", id, null, ct);
            return true;
        }, ct);

    /// <summary>Whether every id of a scope is the person's own: a scope that names another person's row is "not found" before anything is read with it.</summary>
    public async Task<bool> ScopeOwnedAsync(Guid userId, BudgetScope s, CancellationToken ct = default)
    {
        async Task<bool> All(string table, Guid[] ids) => ids.Length == 0 || await db.ScalarAsync<long>($"select count(*) from {table} where user_id = $1 and id = any($2)", ct, userId, ids) == ids.Length;
        return await All("categories", [.. s.Categories.Select(c => c.Id).Distinct()]) && await All("accounts", [.. s.Accounts.Distinct()]) && await All("merchants", [.. s.Merchants.Distinct()]) && await All("collections", [.. s.Collections.Distinct()]);
    }

    // ---- the suggestion

    /// <summary>
    /// The amount a budget could have, from the closed periods before today (ARCHITECTURE 14.2): only periods that begin after the person's first booking in that currency
    /// (the first one is a part), at most as many as the period's window says. The periods it used come back with their spends.
    /// </summary>
    public async Task<SuggestionRow> SuggestAsync(Guid userId, string currency, string period, DateOnly? anchorOn, int? lengthDays, BudgetScope scope, CancellationToken ct = default)
    {
        var cycle = BudgetCycle.Resolve(period, anchorOn, lengthDays);
        var window = BudgetSuggestion.HistoryWindow(period);
        var firstDay = await db.ScalarAsync<DateOnly?>("select min(day) from bookings where user_id = $1 and currency = $2 and day is not null", ct, userId, currency);
        var periods = new List<BudgetPeriod>();
        var cursor = cycle.Previous(Today);
        while (periods.Count < window && firstDay is { } first && cursor.Start >= first && periods.Count < 400) { periods.Insert(0, cursor); cursor = cycle.Previous(cursor.Start); }
        if (periods.Count == 0) return new(MoneyJson.Text(0m), MoneyJson.Text(0m), 0, 0, []);
        var set = await ExpandAsync(userId, scope, ct);
        var days = (await LedgerAsync(userId, periods[0].Start, periods[^1].End, set.Collections, [currency], ct)).DaySums(set, currency, periods[0].Start, periods[^1].End, false);
        var spends = periods.Select(p => Spend(days, p, null, null, currency)).ToList();
        var proposal = BudgetSuggestion.Propose(spends, period);
        return new(MoneyJson.Text(proposal.Average), MoneyJson.Text(proposal.Suggested), proposal.PeriodsUsed, proposal.OutliersDamped, [.. periods.Select((p, i) => new PeriodSpend(p.Start, p.End, MoneyJson.Text(spends[i])))]);
    }

    // ---- what a booking counts toward

    /// <summary>The active budgets a booking counts toward, with the period that holds its day ("Zählt zu: Lebensmittel, Dezember 2026"); only a booked outgoing row or a refund counts.</summary>
    public async Task<List<BudgetHit>> CountsTowardAsync(Guid userId, Guid bookingId, CancellationToken ct = default)
    {
        var booking = (await db.QueryAsync("select day, currency, status from bookings where user_id = $1 and id = $2", r => (Day: Day(r, 0), Currency: r.GetString(1), Status: r.GetString(2)), ct, userId, bookingId)).FirstOrDefault();
        if (booking.Day is not { } day || booking.Status != "booked") return [];
        var hits = new List<BudgetHit>();
        var scopes = await ScopesAsync(userId, null, ct);
        // every active budget: a booking of another currency counts toward it when a rate for its day exists, as it does in the budget's spend (ARCHITECTURE 15.2)
        var raws = await db.QueryAsync($"select {Columns} from budgets where user_id = $1 and is_active", r => ReadRaw(r, BudgetScope.Everything), ct, userId);
        var tree = await TreeAsync(userId, ct);
        var sets = new List<(Raw Raw, ScopeSet Set)>();
        foreach (var raw in raws) sets.Add((raw, await ExpandAsync(userId, scopes.GetValueOrDefault(raw.Id, BudgetScope.Everything), ct, tree)));
        var ledger = await LedgerAsync(userId, day, day, [.. sets.SelectMany(x => x.Set.Collections).Distinct()], sets.Select(x => x.Raw.Fields.Currency), ct);
        var mine = ledger.Only(bookingId);
        foreach (var (raw, set) in sets)
        {
            var f = raw.Fields;
            if ((f.StartsOn is { } s && day < s) || (f.EndsOn is { } e && day > e)) continue;
            if (mine.Matching(set, f.Currency, day, day, false).Any())
            {
                var period = BudgetCycle.Resolve(f.Period, f.AnchorOn, f.LengthDays).Current(day);
                hits.Add(new(raw.Id, f.Name, f.Period, period.Start, period.End));
            }
        }
        return hits;
    }

    // ---- the expected future

    /// <summary>
    /// The active budgets that have not ended, in the form the expected future needs, and, for the current period of each, what has been spent including pending rows (they are on the list
    /// on their own days). <see cref="PlanFigures.SpentIn"/> says the same for any period up to <paramref name="to"/>: a bank-announced debit of a later period is spent there too.
    /// </summary>
    public async Task<List<PlanFigures>> PlansAsync(Guid userId, DateOnly today, DateOnly to, CancellationToken ct = default) => Plans(await SnapshotAsync(userId, today, to, ct));
}
