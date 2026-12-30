using Base.Core;
using Base.Data;
using Finance.Accounts;
using Finance.Logic;
using Finance.Services;
using Finance.Shares;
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
    string Carry, string CarryStart, DateOnly? CarryFrom, bool IsActive, BudgetScope Scope, decimal? CarryCap = null, Guid? RestGoalId = null);

public sealed record OtherCurrency(string Currency, long Bookings);
public sealed record PeriodSpend(DateOnly Start, DateOnly End, string Spent);

/// <summary>A budget as the browser sees it: its fields and the status of the period that holds the asked day (never stored).</summary>
public sealed record BudgetRow(Guid Id, string Name, string Amount, string Currency, string Period, DateOnly? AnchorOn, int? LengthDays, DateOnly? StartsOn, DateOnly? EndsOn,
    string Carry, string CarryStart, DateOnly? CarryFrom, bool IsActive, BudgetScope Scope,
    DateOnly PeriodStart, DateOnly PeriodEnd, string CarriedIn, string Effective, string Spent, string Left, decimal Percent, string State, int DaysLeft, string? PerDay,
    IReadOnlyList<OtherCurrency> OtherCurrencies, IReadOnlyList<PeriodSpend>? History, string? CarryCap = null, Guid? RestGoalId = null);

/// <summary>The budgets of the person with the status of the period that holds the asked day, and beside them those of other people that count only accounts shared with the person (ARCHITECTURE 17.4).</summary>
public sealed record BudgetsView(IReadOnlyList<BudgetRow> Items, IReadOnlyList<SharedBudgetDto> Shared)
{
    /// <summary>What the page draws beside the figures (signs, the last periods): for a page only.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public BudgetsLook? Look { get; init; }
}

/// <summary>The words of what a budget counts, so its page can say "Lebensmittel, Konto Giro" without a second read: the names of the rows of its scope, by kind.</summary>
public sealed record BudgetScopeNames(IReadOnlyList<string> Categories, IReadOnlyList<string> Accounts, IReadOnlyList<string> Merchants, IReadOnlyList<string> Collections);

public sealed record BudgetDetail(BudgetRow Row, BudgetScopeNames Names)
{
    /// <summary>What the page of a budget draws beside its figures: for a page only.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public BudgetPeriodLook? Look { get; init; }

    /// <summary>The savings goal the rest goes to, and what the last closed periods gave (at most six, newest first).</summary>
    public string? GoalName { get; init; }
    public IReadOnlyList<BudgetRest> Rests { get; init; } = [];
}

/// <summary>The rows a person may put in the scope of a budget (one kind: the names of what they made, at most <see cref="BudgetStore.MaxChoices"/>) and what the budget has now.</summary>
public sealed record BudgetScopeChoices(BudgetScope Scope, IReadOnlyList<ChoiceName> Choices);

public sealed record BudgetHit(Guid Id, string Name, string Period, DateOnly PeriodStart, DateOnly PeriodEnd);

public sealed record SuggestionRow(string Average, string Suggested, int PeriodsUsed, int OutliersDamped, IReadOnlyList<PeriodSpend> Periods);

/// <summary>A plan with its figures: the current period's effective amount and spent, and what is spent in any period (pending and future-dated rows included).</summary>
public sealed record PlanFigures(BudgetPlan Plan, BudgetPeriod Current, decimal Effective, decimal Spent, Func<BudgetPeriod, decimal> SpentIn)
{
    /// <summary>What each account had in what the budget counted in its last three closed periods (spending above 0): what its rest is shared by (<see cref="Finance.Forecast.BudgetShares"/>).</summary>
    public IReadOnlyDictionary<Guid, decimal> Counted { get; init; } = new Dictionary<Guid, decimal>();
}

/// <summary>A budget in the form the expected future needs it (ARCHITECTURE 14.4).</summary>
public sealed record BudgetPlan(Guid Id, string Name, string Currency, decimal Amount, BudgetCycle Cycle, DateOnly? StartsOn, DateOnly? EndsOn, ScopeSet Scope, Guid? SingleAccount, Guid? SingleCategory);

/// <summary>
/// The budgets of a person (ARCHITECTURE 14.2). A budget reads <c>counted_rows</c> at the moment of the question (a booking that arrives, a category that is
/// corrected or a split is in the next answer; nothing is kept up to date): booked rows in the budget's currency, whose day lies in the period and that match the
/// scope; the spend of a period is <c>max(0, −Σ signed amounts)</c> of its outgoing and refund rows. Another currency is not counted and not guessed at 1:1: the
/// budget says how many bookings it left out. Carry-over is a calculation over the spends of the earlier periods, never written down. Every statement names the owner (DATA-03).
/// </summary>
public sealed partial class BudgetStore(DataSources sources, AppAuditStore audit, TimeProvider time, PersonDay days)
{
    public const int MaxBudgets = 200;

    private DateOnly Today => days.Today;

    internal sealed record Raw(Guid Id, BudgetFields Fields, DateTimeOffset CreatedAt);

    private const string Columns = "id, name, amount, currency, period, anchor_on, length_days, starts_on, ends_on, carry, carry_start, carry_from, is_active, created_at, carry_cap, rest_goal_id";

    private static DateOnly? Day(NpgsqlDataReader r, int i) => r.IsDBNull(i) ? null : r.GetFieldValue<DateOnly>(i);

    // the day a budget was made is the person's, so its time comes in as their wall clock
    private static Raw ReadRaw(NpgsqlDataReader r, BudgetScope scope, TimeZoneInfo zone) => new(r.GetGuid(0),
        new(r.GetString(1), r.GetDecimal(2), r.GetString(3), r.GetString(4), Day(r, 5), r.IsDBNull(6) ? null : r.GetInt32(6), Day(r, 7), Day(r, 8), r.GetString(9), r.GetString(10), Day(r, 11), r.GetBoolean(12), scope, r.IsDBNull(14) ? null : r.GetDecimal(14), r.IsDBNull(15) ? null : r.GetGuid(15)), TimeZoneInfo.ConvertTime(r.Time(13), zone));

    // ---- scopes and the tree: the first trip of every read

    /// <summary>The first trip of a set of budgets: the budgets (all, the active ones, or one), the rows of their scopes and the category tree. The scopes are put together in memory.</summary>
    internal sealed class Basics(SqlBatch.Rows<Raw> raws, SqlBatch.Rows<(Guid, ScopeCategory)> categories, SqlBatch.Rows<(Guid, Guid)> accounts, SqlBatch.Rows<(Guid, Guid)> merchants, SqlBatch.Rows<(Guid, Guid)> collections,
        SqlBatch.Rows<(Guid Id, Guid Parent)> tree)
    {
        public List<Raw> Raws()
        {
            var scopes = new Dictionary<Guid, BudgetScope>();
            foreach (var id in categories.Items.Select(c => c.Item1).Concat(accounts.Items.Select(a => a.Item1)).Concat(merchants.Items.Select(a => a.Item1)).Concat(collections.Items.Select(a => a.Item1)).Distinct())
                scopes[id] = new BudgetScope([.. categories.Items.Where(c => c.Item1 == id).Select(c => c.Item2)], [.. accounts.Items.Where(a => a.Item1 == id).Select(a => a.Item2)],
                    [.. merchants.Items.Where(a => a.Item1 == id).Select(a => a.Item2)], [.. collections.Items.Where(a => a.Item1 == id).Select(a => a.Item2)]);
            return [.. raws.Items.Select(r => r with { Fields = r.Fields with { Scope = scopes.GetValueOrDefault(r.Id, BudgetScope.Everything) } })];
        }

        public ILookup<Guid, Guid> Tree() => tree.Items.ToLookup(p => p.Parent, p => p.Id);
    }

    /// <param name="notEndedBefore">Only the budgets that are active and have not ended before this day (what the expected future needs); null: all of them.</param>
    internal static Basics AddBasics(SqlBatch batch, Guid userId, TimeZoneInfo zone, Guid? only, bool activeOnly, DateOnly? notEndedBefore = null)
    {
        var raws = notEndedBefore is { } day
            ? batch.Add($"select {Columns} from budgets where user_id = $1 and ($2::uuid is null or id = $2) and is_active and (ends_on is null or ends_on >= $3)", r => ReadRaw(r, BudgetScope.Everything, zone), userId, only, day)
            : batch.Add($"select {Columns} from budgets where user_id = $1 and ($2::uuid is null or id = $2){(activeOnly ? " and is_active" : "")}", r => ReadRaw(r, BudgetScope.Everything, zone), userId, only);
        var categories = batch.Add("select budget_id, category_id, include_children from budget_categories where user_id = $1 and ($2::uuid is null or budget_id = $2) order by category_id", r => (r.GetGuid(0), new ScopeCategory(r.GetGuid(1), r.GetBoolean(2))), userId, only);
        (SqlBatch.Rows<(Guid, Guid)>, SqlBatch.Rows<(Guid, Guid)>, SqlBatch.Rows<(Guid, Guid)>) pairs = (
            Pairs(batch, "budget_accounts", "account_id", userId, only), Pairs(batch, "budget_merchants", "merchant_id", userId, only), Pairs(batch, "budget_collections", "collection_id", userId, only));
        var tree = batch.Add("select id, parent_id from categories where user_id = $1 and parent_id is not null", r => (Id: r.GetGuid(0), Parent: r.GetGuid(1)), userId);
        return new(raws, categories, pairs.Item1, pairs.Item2, pairs.Item3, tree);
    }

    private static SqlBatch.Rows<(Guid, Guid)> Pairs(SqlBatch batch, string table, string column, Guid userId, Guid? only) =>
        batch.Add($"select budget_id, {column} from {table} where user_id = $1 and ($2::uuid is null or budget_id = $2) order by {column}", r => (r.GetGuid(0), r.GetGuid(1)), userId, only);

    /// <summary>The scope with its categories expanded to their subtrees (<c>ExpandCategoryScopes</c> of FullWorth): a row without <c>include_children</c> stays alone.</summary>
    public static ScopeSet Expand(BudgetScope scope, ILookup<Guid, Guid> children)
    {
        var all = new HashSet<Guid>(scope.Categories.Select(c => c.Id));
        if (scope.Categories.Any(c => c.IncludeChildren))
        {
            var queue = new Queue<Guid>(scope.Categories.Where(c => c.IncludeChildren).Select(c => c.Id));
            while (queue.Count > 0)
                foreach (var child in children[queue.Dequeue()])
                    if (all.Add(child)) queue.Enqueue(child);
        }
        return new([.. all], [.. scope.Accounts], [.. scope.Merchants], [.. scope.Collections]);
    }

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
        public RateBook Book => book;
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

        /// <summary>What counts of each booking in a scope: the sum of its booked rows in <paramref name="currency"/> (a split counts only the lines that match).</summary>
        public Dictionary<Guid, decimal> Amounts(ScopeSet s, string currency, DateOnly from, DateOnly to) =>
            Matching(s, currency, from, to, false).GroupBy(r => r.BookingId).ToDictionary(g => g.Key, g => g.Sum(r => In(r, currency)!.Value));

        public Ledger Only(Guid bookingId) => new([.. rows.Where(r => r.BookingId == bookingId)], members, book);

        /// <summary>What was spent of a scope from each account, refunds taken off, in <paramref name="currency"/>.</summary>
        public Dictionary<Guid, decimal> ByAccount(ScopeSet s, string currency, DateOnly from, DateOnly to) =>
            Matching(s, currency, from, to, false).GroupBy(r => r.AccountId).ToDictionary(g => g.Key, g => -g.Sum(r => In(r, currency)!.Value));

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

    /// <summary>The counted rows of the person over a range and the members of the collections a scope names, asked in a batch of the caller's (the second trip of a read, beside what else that trip asks); <see cref="FinishAsync"/> then adds the rates.</summary>
    internal sealed class LedgerRead(SqlBatch.Rows<Row> rows, SqlBatch.Rows<(Guid, Guid)>? members, string[] targets, DateOnly from, DateOnly to, SqlBatch.Rows<string>? ahead = null)
    {
        /// <summary>The rates are a further trip, and only when a row or a budget is in a currency other than EUR.</summary>
        public async Task<Ledger> FinishAsync(SqlScope sql, CancellationToken ct)
        {
            var wanted = rows.Items.Select(r => r.Currency).Concat(targets).Concat(ahead?.Items ?? []).Where(c => c != "EUR").Distinct().ToArray();
            var book = wanted.Length == 0 ? RateBook.Empty
                : new RateBook(await sql.QueryAsync("select day, currency, rate from fx_rates where currency = any($1) and day between $2 and $3", r => (r.GetFieldValue<DateOnly>(0), r.GetString(1), r.GetDecimal(2)), ct, wanted, from.AddDays(-RateBook.LookbackDays), to));
            return new([.. rows.Items], members?.Items.GroupBy(m => m.Item1).ToDictionary(g => g.Key, g => g.Select(m => m.Item2).ToHashSet()) ?? [], book);
        }
    }

    internal static LedgerRead AddLedger(SqlBatch batch, Guid userId, DateOnly from, DateOnly to, Guid[] collections, IEnumerable<string> targets, SqlBatch.Rows<string>? ahead = null)
    {
        var rows = batch.Add(
            """
            select cr.booking_id, cr.day, cr.status, cr.amount, cr.currency, cr.category_id, cr.merchant_id, coalesce(cr.original_account_id, cr.account_id) from counted_rows cr
            where cr.user_id = $1 and cr.day between $2 and $3 and (cr.amount < 0 or cr.original_account_id is not null)
              and (cr.status <> 'pending' or not exists (select 1 from bookings e where e.user_id = cr.user_id and e.id = cr.booking_id and e.ended_at is not null))
            """, r => new Row(r.GetGuid(0), r.GetFieldValue<DateOnly>(1), r.GetString(2), r.GetDecimal(3), r.GetString(4), r.IsDBNull(5) ? null : r.GetGuid(5), r.IsDBNull(6) ? null : r.GetGuid(6), r.GetGuid(7)), userId, from, to);
        var members = collections.Length == 0 ? null : batch.Add("select collection_id, booking_id from booking_collections where user_id = $1 and collection_id = any($2)", r => (r.GetGuid(0), r.GetGuid(1)), userId, collections);
        return new(rows, members, [.. targets.Distinct()], from, to, ahead);
    }

    private static async Task<Ledger> LedgerAsync(SqlScope sql, Guid userId, DateOnly from, DateOnly to, Guid[] collections, IEnumerable<string> targets, CancellationToken ct)
    {
        var batch = sql.Batch();
        var read = AddLedger(batch, userId, from, to, collections, targets);
        await batch.RunAsync(ct);
        return await read.FinishAsync(sql, ct);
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

    /// <summary>The day whose period a budget shows: after its end the last one, and a project that has not begun as it will be.</summary>
    private static DateOnly Held(BudgetFields f, DateOnly at) => f.EndsOn is { } end && at > end ? end : f.Period == "project" && f.StartsOn is { } begin && at < begin ? begin : at;

    private static Frame FrameOf(Raw raw, DateOnly at, int back)
    {
        var f = raw.Fields;
        var cycle = BudgetCycle.Resolve(f.Period, f.AnchorOn, f.LengthDays);
        // the current period is the one that holds the day, or the last one when the budget has ended
        var current = cycle.Current(Held(f, at));
        if (f.Period == "project") back = 0;
        var carryFrom = f.Carry == "off" ? current.Start : BudgetCarryOver.ActiveFrom(f.CarryStart, f.CarryFrom, f.StartsOn, DateOnly.FromDateTime(raw.CreatedAt.DateTime), cycle);
        var prior = f.Carry == "off" ? [] : BudgetCarryOver.PriorPeriods(cycle, carryFrom, current);
        var history = new List<BudgetPeriod>();
        var earlier = current;
        for (var i = 0; i < back; i++) { earlier = cycle.Previous(earlier.Start); history.Insert(0, earlier); }
        return new(cycle, current, prior, history, new[] { current.Start }.Concat(prior.Select(p => p.Start)).Concat(history.Select(p => p.Start)).Min());
    }

    /// <summary>The figures of one budget in one period, before they are written as text.</summary>
    internal sealed record Figures(BudgetPeriod Current, decimal Carried, decimal Effective, decimal Spent, List<(BudgetPeriod Period, decimal Spent)> History, ScopeSet Scope, DayTotals Days);

    /// <param name="until">A last day later than the current period's end: the days after it are in <see cref="Figures.Days"/> too (the expected future asks for the periods ahead).</param>
    private static Figures FiguresOf(Raw raw, Frame frame, ScopeSet scope, Ledger ledger, bool pending, DateOnly? until = null)
    {
        var f = raw.Fields;
        var days = ledger.DaySums(scope, f.Currency, frame.First, until is { } u && u > frame.Current.End ? u : frame.Current.End, pending);
        var carried = BudgetCarryOver.CarriedIn(f.Carry, f.Amount, [.. frame.Prior.Select(p => Spend(days, p, f.StartsOn, f.EndsOn, f.Currency))], f.CarryCap);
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
            withHistory ? [.. figures.History.TakeLast(ApiHistory + 1).Select(h => new PeriodSpend(h.Period.Start, h.Period.End, MoneyJson.Text(h.Spent)))] : null, f.CarryCap is { } cap ? MoneyJson.Text(cap) : null, f.RestGoalId);
    }

    /// <summary>Reads what a set of budgets needs and expands their scopes: the frames, one ledger over the widest range, one tree.</summary>
    private static async Task<(List<(Raw Raw, Frame Frame, ScopeSet Scope)> Items, Ledger Ledger)> LoadAsync(SqlScope sql, Guid userId, Basics basics, DateOnly at, int back, CancellationToken ct, DateOnly? until = null)
    {
        var tree = basics.Tree();
        var items = new List<(Raw, Frame, ScopeSet)>();
        foreach (var raw in basics.Raws()) items.Add((raw, FrameOf(raw, at, back), Expand(raw.Fields.Scope, tree)));
        if (items.Count == 0) return (items, new Ledger([], [], RateBook.Empty));
        return (items, await LedgerAsync(sql, userId, items.Min(i => i.Item2.First), new[] { items.Max(i => i.Item2.Current.End), until ?? DateOnly.MinValue }.Max(), [.. items.SelectMany(i => i.Item3.Collections).Distinct()], items.Select(i => i.Item1.Fields.Currency), ct));
    }

    /// <summary>
    /// The budgets of a person and the counted rows they need, read <b>once</b> for everything one request asks of them: the status of each (<see cref="BudgetStore.Statuses"/>) and the plans of the expected future
    /// (<see cref="BudgetStore.Plans"/>). <see cref="Until"/> is the last day the rows were read to: the end of the period that holds the day asked for, so a budget row that closes after a horizon still has its days inside it.
    /// </summary>
    public sealed class Snapshot
    {
        internal Snapshot(DateOnly today, DateOnly until, List<(Raw Raw, Frame Frame, ScopeSet Scope)> items, Ledger ledger) { Today = today; Until = until; Items = items; Ledger = ledger; }
        public DateOnly Today { get; }
        public DateOnly Until { get; }
        internal List<(Raw Raw, Frame Frame, ScopeSet Scope)> Items { get; }
        internal Ledger Ledger { get; }
        /// <summary>The category tree of the person, kept for what filters by a category with its subcategories (the future of Buchungen).</summary>
        public ILookup<Guid, Guid> Tree { get; internal init; } = Enumerable.Empty<Guid>().ToLookup(_ => Guid.Empty);
        public RateBook Rates => Ledger.Book;
    }

    /// <summary>The first trip of a snapshot, asked in a batch of the caller's: the budgets, their scopes and the category tree.</summary>
    internal static Basics AddSnapshot(SqlBatch batch, Guid userId, TimeZoneInfo zone) => AddBasics(batch, userId, zone, null, false);

    /// <summary>The first trip of a snapshot that only plans the future (Buchungen, the forecast): the active budgets that have not ended, not the whole list the Budgets page keeps. Its <see cref="Statuses"/> would miss the others.</summary>
    internal static Basics AddPlanSnapshot(SqlBatch batch, Guid userId, DateOnly today, TimeZoneInfo zone) => AddBasics(batch, userId, zone, null, false, today);

    /// <summary>What the second trip of a snapshot asks (add it to a batch of the caller's with <see cref="AddSnapshotLedger"/>), until <see cref="FinishSnapshotAsync"/> composes the snapshot.</summary>
    internal sealed record SnapshotLedger(List<(Raw Raw, Frame Frame, ScopeSet Scope)> Items, ILookup<Guid, Guid> Tree, DateOnly Until, LedgerRead? Read);

    /// <param name="since">A first day the counted rows are needed from, when it lies before the periods the figures need (an own card of the start page shows months).</param>
    internal static SnapshotLedger AddSnapshotLedger(SqlBatch batch, Guid userId, Basics basics, DateOnly today, DateOnly through, int back = 0, DateOnly? since = null)
    {
        var tree = basics.Tree();
        var items = new List<(Raw, Frame, ScopeSet)>();
        foreach (var raw in basics.Raws()) items.Add((raw, FrameOf(raw, today, back), Expand(raw.Fields.Scope, tree)));
        if (items.Count == 0) return new(items, tree, through, null);
        var until = new[] { through, items.Max(i => i.Item2.Current.End), items.Max(i => i.Item2.Cycle.Current(through).End) }.Max();
        // the rows reach back over the three closed periods a budget's rest is shared by, also where its figures need none
        var first = items.Min(i => ClosedFrom(i.Item1, i.Item2, i.Item3) is { } closed && closed < i.Item2.First ? closed : i.Item2.First);
        // the currencies of what is still to come: its rows are taken off a budget converted
        var ahead = batch.Add("select currency from contracts where user_id = $1 and currency <> 'EUR' union select currency from planned_payments where user_id = $1 and currency <> 'EUR'", r => r.GetString(0), userId);
        return new(items, tree, until, AddLedger(batch, userId, since is { } s && s < first ? s : first, until, [.. items.SelectMany(i => i.Item3.Collections).Distinct()], items.Select(i => i.Item1.Fields.Currency), ahead));
    }

    private const int ClosedPeriods = 3;

    /// <summary>The first day of the closed periods a budget's rest is shared by; null where nothing is to share (one account takes all) or a project has no period before.</summary>
    private static DateOnly? ClosedFrom(Raw raw, Frame frame, ScopeSet scope)
    {
        if (scope.Accounts.Length == 1 || raw.Fields.Period == "project") return null;
        var period = frame.Current;
        for (var i = 0; i < ClosedPeriods; i++) period = frame.Cycle.Previous(period.Start);
        return period.Start;
    }

    internal static async Task<Snapshot> FinishSnapshotAsync(SqlScope sql, SnapshotLedger asked, DateOnly today, CancellationToken ct) =>
        new(today, asked.Until, asked.Items, asked.Read is null ? new Ledger([], [], RateBook.Empty) : await asked.Read.FinishAsync(sql, ct)) { Tree = asked.Tree };

    /// <param name="through">The day the expected future is asked for; each budget is read to the end of its period that holds it.</param>
    public async Task<Snapshot> SnapshotAsync(SqlScope sql, Guid userId, DateOnly today, DateOnly through, CancellationToken ct = default)
    {
        var first = sql.Batch();
        var basics = AddSnapshot(first, userId, days.Zone);
        await first.RunAsync(ct);
        return await SnapshotOfAsync(sql, userId, basics, today, through, ct);
    }

    private static async Task<Snapshot> SnapshotOfAsync(SqlScope sql, Guid userId, Basics basics, DateOnly today, DateOnly through, CancellationToken ct, int back = 0)
    {
        var second = sql.Batch();
        var asked = AddSnapshotLedger(second, userId, basics, today, through, back);
        await second.RunAsync(ct);
        return await FinishSnapshotAsync(sql, asked, today, ct);
    }

    /// <summary><see cref="ViewAsync"/> for the day the snapshot was made for.</summary>
    public List<BudgetRow> Statuses(Snapshot s) =>
        [.. s.Items.OrderBy(i => Array.IndexOf(BudgetCycle.Periods, i.Raw.Fields.Period)).ThenBy(i => i.Raw.Fields.Name, StringComparer.CurrentCultureIgnoreCase).ThenBy(i => i.Raw.Id).Select(i => StatusOf(i.Raw, i.Frame, s.Today, false, i.Scope, s.Ledger))];

    /// <summary>What counted toward one budget from a day to a day, in its own currency: a calendar month, whatever the rhythm of its periods. Null when the budget did not run then. The snapshot's rows must reach back to <paramref name="from"/> (<see cref="AddSnapshotLedger"/>).</summary>
    public decimal? SpentBetween(Snapshot s, Guid budgetId, DateOnly from, DateOnly to)
    {
        var item = s.Items.FirstOrDefault(i => i.Raw.Id == budgetId);
        if (item.Raw is not { } raw) return null;
        var f = raw.Fields;
        if (f.StartsOn is { } start && start > to || f.EndsOn is { } end && end < from) return null;
        return Spend(s.Ledger.DaySums(item.Scope, f.Currency, from, to, false), new BudgetPeriod(from, to), f.StartsOn, f.EndsOn, f.Currency);
    }

    /// <summary>The plans of the expected future up to <see cref="Snapshot.Until"/>: the active budgets that have not ended.</summary>
    public List<PlanFigures> Plans(Snapshot s) => [.. s.Items.Where(i => i.Raw.Fields.IsActive && (i.Raw.Fields.EndsOn is not { } end || end >= s.Today)).Select(i => PlanOf(i.Raw, i.Frame, i.Scope, s.Ledger, s.Until))];

    private static PlanFigures PlanOf(Raw raw, Frame frame, ScopeSet scope, Ledger ledger, DateOnly until)
    {
        var (f, figures) = (raw.Fields, FiguresOf(raw, frame, scope, ledger, true, until));
        Guid? account = scope.Accounts.Length == 1 ? scope.Accounts[0] : null;
        Guid? category = f.Scope.Categories.Count == 1 && f.Scope.Merchants.Count == 0 && f.Scope.Collections.Count == 0 ? f.Scope.Categories[0].Id : null;
        var counted = ClosedFrom(raw, frame, scope) is { } from
            ? ledger.ByAccount(scope, f.Currency, f.StartsOn is { } s && s > from ? s : from, f.EndsOn is { } e && e < frame.Current.Start.AddDays(-1) ? e : frame.Current.Start.AddDays(-1))
            : null;
        return new PlanFigures(new BudgetPlan(raw.Id, f.Name, f.Currency, f.Amount, frame.Cycle, f.StartsOn, f.EndsOn, scope, account, category), figures.Current, figures.Effective, figures.Spent,
            period => Spend(figures.Days, period, f.StartsOn, f.EndsOn, f.Currency)) { Counted = counted ?? [] };
    }

    /// <summary>The budgets of the person with the status of the period that holds <paramref name="at"/> (default today), by period and name (a short list the page keeps whole, so it is not paged), and beside them the budgets shared with the person. Two trips.</summary>
    public async Task<BudgetsView> ViewAsync(SqlScope sql, SharedPlanning shared, Guid userId, DateOnly? at, CancellationToken ct = default, Guid[]? hidden = null, bool page = false)
    {
        var day = at ?? Today;
        var batch = sql.Batch();
        var basics = AddBasics(batch, userId, days.Zone, null, false);
        var verdicts = batch.Add(SharedPlanning.VerdictSql("shared_budgets"), SharedPlanning.ReadVerdict, userId, (object)(hidden ?? []));
        var signs = page ? AddSigns(batch, userId) : null;
        var faces = page ? Finance.Accounts.AccountFaces.Add(batch, userId) : null;
        await batch.RunAsync(ct);
        var snapshot = await SnapshotOfAsync(sql, userId, basics, day, day, ct, page ? PageHistory : 0);
        return new(Statuses(snapshot), await shared.BudgetsAsync(sql, this, verdicts.Items, at, ct)) { Look = signs is null ? null : LookOf(snapshot, signs.Items) with { Faces = faces!.Faces } };
    }

    /// <summary><see cref="ViewAsync"/> for a part that has not moved yet (the start page, the hints): the person's own budgets on a scope of their own.</summary>
    public async Task<List<BudgetRow>> ListAsync(Guid userId, DateOnly? at, CancellationToken ct = default)
    {
        await using var sql = new SqlScope(sources.Read);
        var day = at ?? Today;
        return Statuses(await SnapshotAsync(sql, userId, day, day, ct));
    }

    /// <summary>One budget with the spends of its last six periods for the small line. Two trips.</summary>
    public async Task<BudgetRow?> GetAsync(SqlScope sql, Guid userId, Guid id, DateOnly? at, CancellationToken ct = default) => (await DetailAsync(sql, userId, id, at, false, ct))?.Row;

    /// <summary>One budget with its figures and the names of its scope: the names are statements of the first trip, so they cost none of their own.</summary>
    public async Task<BudgetDetail?> DetailAsync(SqlScope sql, Guid userId, Guid id, DateOnly? at, bool withNames = true, CancellationToken ct = default, bool page = false)
    {
        var batch = sql.Batch();
        var basics = AddBasics(batch, userId, days.Zone, id, false);
        List<SqlBatch.Rows<string>> names = [];
        if (withNames)
            foreach (var (table, column, from) in new[] { ("budget_categories", "category_id", "categories"), ("budget_accounts", "account_id", "accounts"), ("budget_merchants", "merchant_id", "merchants"), ("budget_collections", "collection_id", "collections") })
                names.Add(batch.Add($"select x.name from {table} b join {from} x on x.user_id = b.user_id and x.id = b.{column} where b.user_id = $1 and b.budget_id = $2 order by lower(x.name), x.id", r => r.GetString(0), userId, id));
        var signs = page ? AddSigns(batch, userId) : null;
        var faces = page ? Finance.Accounts.AccountFaces.Add(batch, userId) : null;
        var goal = page ? batch.Add("select g.name from budgets b join savings_goals g on g.user_id = b.user_id and g.id = b.rest_goal_id where b.user_id = $1 and b.id = $2", r => r.GetString(0), userId, id) : null;
        var rests = page ? batch.Add("select period_start, amount from budget_rests where user_id = $1 and budget_id = $2 and amount > 0 and goal_id is not null order by period_start desc limit 6", r => new BudgetRest(r.GetFieldValue<DateOnly>(0), r.GetDecimal(1)), userId, id) : null;
        await batch.RunAsync(ct);
        if (basics.Raws() is not [var raw]) return null;
        var day = at ?? Today;
        var (items, ledger) = await LoadAsync(sql, userId, basics, day, page ? PageHistory : ApiHistory, ct);
        var row = StatusOf(raw, items[0].Frame, day, true, items[0].Scope, ledger);
        return new(row, withNames ? new(names[0].Items, names[1].Items, names[2].Items, names[3].Items) : new([], [], [], []))
        {
            GoalName = goal?.Items is [var name] ? name : null, Rests = rests?.Items ?? [],
            Look = signs is null ? null : await PeriodLookAsync(sql, userId, items[0].Raw, items[0].Frame, items[0].Scope, ledger, day, signs.Items, ct) with { Faces = faces!.Faces },
        };
    }

    public const int MaxChoices = 500;

    /// <summary>What a budget counts now and the rows of one kind (<c>categories</c>, <c>accounts</c>, <c>merchants</c>, <c>collections</c>) it could count: one trip. Null when the budget is not the person's, or the kind is none of the four.</summary>
    public async Task<BudgetScopeChoices?> ScopeChoicesAsync(SqlScope sql, Guid userId, Guid id, string kind, CancellationToken ct = default)
    {
        var statement = kind switch
        {
            "categories" => Choices("c.id", "case when p.name is null then c.name else p.name || ' › ' || c.name end", "categories c left join categories p on p.user_id = c.user_id and p.id = c.parent_id", "c.user_id", "c.archived_at is null", "budget_categories", "category_id", "label"),
            "accounts" => Choices("id", "name", "accounts", "user_id", "true", "budget_accounts", "account_id", "lower(label)"),
            "merchants" => Choices("id", "name", "merchants", "user_id", "true", "budget_merchants", "merchant_id", "lower(label)"),
            "collections" => Choices("id", "name", "collections", "user_id", "true", "budget_collections", "collection_id", "lower(label)"),
            _ => null,
        };
        if (statement is null) return null;
        var batch = sql.Batch();
        var basics = AddBasics(batch, userId, days.Zone, id, false);
        // what the budget counts now is always among the choices, even an archived category or a row past the cap: the form posts back what it shows, so a row that is left out here would be dropped by a save that never asked for it
        var choices = batch.Add(statement, r => new ChoiceName(r.GetGuid(0), r.GetString(1)), userId, id);
        await batch.RunAsync(ct);
        return basics.Raws() is [var raw] ? new(raw.Fields.Scope, choices.Items) : null;
    }

    private static string Choices(string idColumn, string label, string from, string ownerColumn, string live, string scopeTable, string scopeColumn, string order) =>
        $"""
        select id, label from (
          select id, label, selected, row_number() over (order by {order}, id) as place from (
            select {idColumn} as id, {label} as label, {idColumn} in (select {scopeColumn} from {scopeTable} where user_id = $1 and budget_id = $2) as selected, {live} as live
            from {from} where {ownerColumn} = $1
          ) x where live or selected
        ) n where selected or place <= {MaxChoices} order by {order}, id
        """;

    /// <summary>The ids of the bookings a budget counts in the period that holds <paramref name="at"/>, pending rows left out; null when it is not the person's.</summary>
    public async Task<Guid[]?> BookingIdsAsync(SqlScope sql, Guid userId, Guid id, DateOnly? at, CancellationToken ct = default)
    {
        var batch = sql.Batch();
        var basics = AddBasics(batch, userId, days.Zone, id, false);
        await batch.RunAsync(ct);
        if (basics.Raws() is not [var raw]) return null;
        var f = raw.Fields;
        var current = BudgetCycle.Resolve(f.Period, f.AnchorOn, f.LengthDays).Current(Held(f, at ?? Today));
        var scope = Expand(f.Scope, basics.Tree());
        var (from, to) = (f.StartsOn is { } s && s > current.Start ? s : current.Start, f.EndsOn is { } e && e < current.End ? e : current.End);
        return [.. (await LedgerAsync(sql, userId, from, to, scope.Collections, [f.Currency], ct)).Matching(scope, f.Currency, from, to, false).Select(r => r.BookingId).Distinct()];
    }

    // ---- one budget

    private static bool Owned(Exception e) => e is PostgresException { SqlState: PostgresErrorCodes.ForeignKeyViolation };

    private static async Task WriteScopeAsync(IWriteDb db, Guid userId, Guid id, BudgetScope s, CancellationToken ct)
    {
        foreach (var table in new[] { "budget_categories", "budget_accounts", "budget_merchants", "budget_collections" })
            await db.ExecAsync($"delete from {table} where user_id = $1 and budget_id = $2", ct, userId, id);
        foreach (var c in s.Categories.DistinctBy(c => c.Id)) await db.ExecAsync("insert into budget_categories (user_id, budget_id, category_id, include_children) values ($1, $2, $3, $4)", ct, userId, id, c.Id, c.IncludeChildren);
        foreach (var a in s.Accounts.Distinct()) await db.ExecAsync("insert into budget_accounts (user_id, budget_id, account_id) values ($1, $2, $3)", ct, userId, id, a);
        foreach (var m in s.Merchants.Distinct()) await db.ExecAsync("insert into budget_merchants (user_id, budget_id, merchant_id) values ($1, $2, $3)", ct, userId, id, m);
        foreach (var c in s.Collections.Distinct()) await db.ExecAsync("insert into budget_collections (user_id, budget_id, collection_id) values ($1, $2, $3)", ct, userId, id, c);
    }

    /// <summary>
    /// "From this period" is a day that is chosen once: the day of the save is stored in <c>carry_from</c>, as "from a date" stores its date, so the carry starts at that period for ever and not at the period of every later read (PW-2).
    /// Saving again with the same start keeps the day it already has.
    /// </summary>
    private async Task<BudgetFields> WithCarryDayAsync(IWriteDb db, Guid userId, Guid? id, BudgetFields f, CancellationToken ct)
    {
        if (f.CarryStart != "this_period") return f;
        if (id is { } own && (await db.QueryAsync("select carry_from from budgets where user_id = $1 and id = $2 and carry_start = 'this_period' and carry_from is not null", r => r.GetFieldValue<DateOnly>(0), ct, userId, own)).FirstOrDefault() is { } kept)
            return f with { CarryFrom = kept };
        return f with { CarryFrom = Today };
    }

    /// <summary>The goal the rest goes to is the person's own and in the budget's currency: nothing is converted into a goal.</summary>
    private static async Task<Error?> GoalAsync(IWriteDb db, Guid userId, BudgetFields f, CancellationToken ct)
    {
        if (f.RestGoalId is not { } goal) return null;
        var currency = (await db.QueryAsync("select currency from savings_goals where user_id = $1 and id = $2", r => r.GetString(0), ct, userId, goal)).FirstOrDefault();
        if (currency is null) return Error.NotFound();
        if (currency == f.Currency) return null;
        var v = new Validator();
        v.Fail("restGoalId", "budget.goal_currency");
        return v.Error;
    }

    /// <summary>Makes the budget in the call's transaction; the id of it, or "not found" for a scope that names a row of somebody else.</summary>
    /// <summary>Several at once, all with the same instant, which names them for <see cref="UndoManyAsync"/>. The first that is refused refuses all.</summary>
    public async Task<Result<long>> CreateManyAsync(IWriteDb db, Guid userId, IReadOnlyList<BudgetFields> many, CancellationToken ct = default)
    {
        var at = DateTimeOffset.UnixEpoch.AddTicks((time.GetUtcNow() - DateTimeOffset.UnixEpoch).Ticks / 10 * 10);      // what the database keeps: microseconds
        foreach (var f in many)
        {
            var made = await CreateAsync(db, userId, f, ct, at);
            if (!made.Ok) return made.Error!;
        }
        return (at - DateTimeOffset.UnixEpoch).Ticks / 10;
    }

    /// <summary>Takes back what was made at one instant of the last day, as long as nobody changed it since: a changed budget stays. Gives how many are gone.</summary>
    public async Task<int> UndoManyAsync(IWriteDb db, Guid userId, long made, CancellationToken ct = default)
    {
        var now = time.GetUtcNow();
        if (made <= 0 || made > (now - DateTimeOffset.UnixEpoch).Ticks / 10) return 0;
        var at = DateTimeOffset.UnixEpoch.AddTicks(made * 10);
        if (now - at > TimeSpan.FromDays(1)) return 0;
        var ids = await db.QueryAsync("delete from budgets where user_id = $1 and created_at = $2 and updated_at = $2 returning id", r => r.GetGuid(0), ct, userId, at);
        foreach (var id in ids) await audit.AddAsync(db, userId, "budget.deleted", id, null, ct);
        return ids.Count;
    }

    public async Task<Result<Guid>> CreateAsync(IWriteDb db, Guid userId, BudgetFields f, CancellationToken ct = default, DateTimeOffset? at = null)
    {
        var id = Ids.New();
        try
        {
            f = await WithCarryDayAsync(db, userId, null, f, ct);
            if (!await ScopeOwnedAsync(db, userId, f.Scope, ct)) return Error.NotFound();
            if (await GoalAsync(db, userId, f, ct) is { } no) return no;
            await PersonLock.TakeAsync(db, userId, ct);       // the cap is counted under the person's lock (ARCHITECTURE 13.11)
            if ((await db.QueryAsync("select count(*) from budgets where user_id = $1", r => r.GetInt64(0), ct, userId))[0] >= MaxBudgets) return Error.Conflict("budget.too_many", "There are too many budgets.");
            await db.ExecAsync(
                """
                insert into budgets (id, user_id, name, amount, currency, period, anchor_on, length_days, starts_on, ends_on, carry, carry_start, carry_from, is_active, created_at, updated_at, carry_cap, rest_goal_id, rest_since)
                values ($1, $2, $3, $4, $5, $6, $7, $8, $9, $10, $11, $12, $13, $14, $15, $15, $16, $17, $18)
                """, ct, id, userId, f.Name, f.Amount, f.Currency, f.Period, f.AnchorOn, f.LengthDays, f.StartsOn, f.EndsOn, f.Carry, f.CarryStart, f.CarryFrom, f.IsActive, at ?? time.GetUtcNow(), f.CarryCap, f.RestGoalId, f.RestGoalId is null ? null : Today);
            await WriteScopeAsync(db, userId, id, f.Scope, ct);
            await audit.AddAsync(db, userId, "budget.created", id, null, ct);
            return id;
        }
        catch (PostgresException e) when (Owned(e)) { return Error.NotFound(); }
    }

    public async Task<Result> UpdateAsync(IWriteDb db, Guid userId, Guid id, BudgetFields f, CancellationToken ct = default)
    {
        try
        {
            f = await WithCarryDayAsync(db, userId, id, f, ct);
            if (!await ScopeOwnedAsync(db, userId, f.Scope, ct)) return Error.NotFound();
            if (await GoalAsync(db, userId, f, ct) is { } no) return no;
            var changed = await db.ExecAsync(
                """
                update budgets set name = $3, amount = $4, currency = $5, period = $6, anchor_on = $7, length_days = $8, starts_on = $9, ends_on = $10, carry = $11, carry_start = $12, carry_from = $13,
                  is_active = $14, updated_at = $15, carry_cap = $16,
                  -- the goal holds from the period of the day it was chosen: a rest of before stays where it was
                  rest_since = case when $17::uuid is null then null when rest_goal_id is not null then rest_since else $18::date end, rest_goal_id = $17 where user_id = $1 and id = $2
                """, ct, userId, id, f.Name, f.Amount, f.Currency, f.Period, f.AnchorOn, f.LengthDays, f.StartsOn, f.EndsOn, f.Carry, f.CarryStart, f.CarryFrom, f.IsActive, time.GetUtcNow(), f.CarryCap, f.RestGoalId, Today);
            if (changed == 0) return Error.NotFound();
            await WriteScopeAsync(db, userId, id, f.Scope, ct);
            return Result.Success;
        }
        catch (PostgresException e) when (Owned(e)) { return Error.NotFound(); }
    }

    public async Task<Result> DeleteAsync(IWriteDb db, Guid userId, Guid id, CancellationToken ct = default)
    {
        if (await db.ExecAsync("delete from budgets where user_id = $1 and id = $2", ct, userId, id) == 0) return Error.NotFound();
        await audit.AddAsync(db, userId, "budget.deleted", id, null, ct);
        return Result.Success;
    }

    /// <summary>The statement that counts how many ids of a scope are the person's own, per kind: a scope that names another person's row is "not found" before anything is read or written with it.</summary>
    private const string OwnedSql =
        """
        select (select count(*) from categories where user_id = $1 and id = any($2)), (select count(*) from accounts where user_id = $1 and id = any($3)),
               (select count(*) from merchants where user_id = $1 and id = any($4)), (select count(*) from collections where user_id = $1 and id = any($5))
        """;

    private static object?[] OwnedArguments(Guid userId, BudgetScope s) =>
        [userId, s.Categories.Select(c => c.Id).Distinct().ToArray(), s.Accounts.Distinct().ToArray(), s.Merchants.Distinct().ToArray(), s.Collections.Distinct().ToArray()];

    private static bool AllOwned(BudgetScope s, (long Categories, long Accounts, long Merchants, long Collections) counts) =>
        counts.Categories == s.Categories.Select(c => c.Id).Distinct().Count() && counts.Accounts == s.Accounts.Distinct().Count()
        && counts.Merchants == s.Merchants.Distinct().Count() && counts.Collections == s.Collections.Distinct().Count();

    private static (long, long, long, long) Counts(NpgsqlDataReader r) => (r.GetInt64(0), r.GetInt64(1), r.GetInt64(2), r.GetInt64(3));

    public async Task<bool> ScopeOwnedAsync(IWriteDb db, Guid userId, BudgetScope s, CancellationToken ct = default) =>
        s.IsEmpty || AllOwned(s, (await db.QueryAsync(OwnedSql, Counts, ct, OwnedArguments(userId, s)))[0]);

    public async Task<bool> ScopeOwnedAsync(SqlScope sql, Guid userId, BudgetScope s, CancellationToken ct = default) =>
        s.IsEmpty || AllOwned(s, (await sql.QueryAsync(OwnedSql, Counts, ct, OwnedArguments(userId, s)))[0]);

    // ---- the suggestion

    /// <summary>
    /// The amount a budget could have, from the closed periods before today (ARCHITECTURE 14.2): only periods that begin after the person's first booking in that currency
    /// (the first one is a part), at most as many as the period's window says. The periods it used come back with their spends. Null when the scope is not the person's.
    /// </summary>
    public async Task<SuggestionRow?> SuggestAsync(SqlScope sql, Guid userId, string currency, string period, DateOnly? anchorOn, int? lengthDays, BudgetScope scope, CancellationToken ct = default)
    {
        if (!await ScopeOwnedAsync(sql, userId, scope, ct)) return null;
        var cycle = BudgetCycle.Resolve(period, anchorOn, lengthDays);
        var window = BudgetSuggestion.HistoryWindow(period);
        var batch = sql.Batch();
        var first = batch.Add("select min(day) from bookings where user_id = $1 and currency = $2 and day is not null", r => r.IsDBNull(0) ? (DateOnly?)null : r.GetFieldValue<DateOnly>(0), userId, currency);
        var tree = batch.Add("select id, parent_id from categories where user_id = $1 and parent_id is not null", r => (Id: r.GetGuid(0), Parent: r.GetGuid(1)), userId);
        await batch.RunAsync(ct);
        var firstDay = first.Items[0];
        var periods = new List<BudgetPeriod>();
        var cursor = cycle.Previous(Today);
        while (periods.Count < window && firstDay is { } begin && cursor.Start >= begin && periods.Count < 400) { periods.Insert(0, cursor); cursor = cycle.Previous(cursor.Start); }
        if (periods.Count == 0) return new(MoneyJson.Text(0m), MoneyJson.Text(0m), 0, 0, []);
        var set = Expand(scope, tree.Items.ToLookup(p => p.Parent, p => p.Id));
        var days = (await LedgerAsync(sql, userId, periods[0].Start, periods[^1].End, set.Collections, [currency], ct)).DaySums(set, currency, periods[0].Start, periods[^1].End, false);
        var spends = periods.Select(p => Spend(days, p, null, null, currency)).ToList();
        var proposal = BudgetSuggestion.Propose(spends, period);
        return new(MoneyJson.Text(proposal.Average), MoneyJson.Text(proposal.Suggested), proposal.PeriodsUsed, proposal.OutliersDamped, [.. periods.Select((p, i) => new PeriodSpend(p.Start, p.End, MoneyJson.Text(spends[i])))]);
    }

    // ---- the proposals of the Budgets page

    /// <summary>
    /// The budgets the app offers (<see cref="BudgetProposals"/>): one trip. The spend per category and closed month reads <c>counted_rows</c> as a budget does (transfers and ignored rows are not in it, a refund is taken off),
    /// with the part of it that belongs to contracts.
    /// An archived category stays out: nobody can choose it any more.
    /// </summary>
    public async Task<List<BudgetOffer>> ProposalsAsync(SqlScope sql, Guid userId, int less = BudgetProposals.Less, CancellationToken ct = default)
    {
        var months = BudgetProposals.ClosedMonths(Today);
        var (from, to) = (months[0], months[^1].AddMonths(1).AddDays(-1));
        var batch = sql.Batch();
        var rows = batch.Add(
            """
            select cr.category_id, c.name, cr.currency, date_trunc('month', cr.day)::date, -sum(cr.amount), coalesce(-sum(cr.amount) filter (where b.contract_id is not null), 0)
            from counted_rows cr
            join categories c on c.id = cr.category_id and c.user_id = cr.user_id
            join bookings b on b.id = cr.booking_id and b.user_id is not distinct from cr.user_id
            where cr.user_id = $1 and cr.status = 'booked' and cr.day between $2 and $3 and (cr.amount < 0 or cr.original_account_id is not null) and c.archived_at is null
            group by cr.category_id, c.name, cr.currency, date_trunc('month', cr.day)
            """, r => new CategorySpend(r.GetGuid(0), r.GetString(1), r.GetString(2), r.GetFieldValue<DateOnly>(3), r.GetDecimal(4), r.GetDecimal(5)), userId, from, to);
        var covered = batch.Add("select category_id, include_children from budget_categories where user_id = $1", r => new ScopeCategory(r.GetGuid(0), r.GetBoolean(1)), userId);
        var categories = batch.Add(
            "select c.id, c.name, c.parent_id, coalesce(c.icon, p.icon), coalesce(c.color, p.color) from categories c left join categories p on p.user_id = c.user_id and p.id = c.parent_id where c.user_id = $1",
            r => new CategoryNode(r.GetGuid(0), r.GetString(1), r.IsDBNull(2) ? null : r.GetGuid(2), new BudgetSign(r.IsDBNull(3) ? null : r.GetString(3), r.IsDBNull(4) ? null : r.GetInt16(4))), userId);
        var dismissed = batch.Add("select category_id from budget_proposal_dismissals where user_id = $1", r => r.GetGuid(0), userId);
        await batch.RunAsync(ct);
        var tree = categories.Items.Where(c => c.Parent is not null).ToLookup(c => c.Parent!.Value, c => c.Id);
        return BudgetProposals.All(rows.Items, categories.Items, Today, BudgetProposals.Covered(covered.Items, tree), dismissed.Items.ToHashSet(), less);
    }

    /// <summary>"Nein" to the proposal of one category; the same answer twice is the same answer, a category of somebody else is "not found".</summary>
    public async Task<Result> DismissProposalAsync(IWriteDb db, Guid userId, Guid categoryId, CancellationToken ct = default)
    {
        try
        {
            await db.ExecAsync("insert into budget_proposal_dismissals (user_id, category_id, dismissed_at) values ($1, $2, $3) on conflict do nothing", ct, userId, categoryId, time.GetUtcNow());
            return Result.Success;
        }
        catch (PostgresException e) when (Owned(e)) { return Error.NotFound(); }
    }

    // ---- what a booking counts toward

    /// <summary>The active budgets a booking counts toward, with the period that holds its day ("Zählt zu: Lebensmittel, Dezember 2026"); only a booked outgoing row or a refund counts. Two trips.</summary>
    public async Task<List<BudgetHit>> CountsTowardAsync(SqlScope sql, Guid userId, Guid bookingId, CancellationToken ct = default)
    {
        var batch = sql.Batch();
        var booking = batch.Add("select day, currency, status from bookings where user_id = $1 and id = $2", r => (Day: Day(r, 0), Currency: r.GetString(1), Status: r.GetString(2)), userId, bookingId);
        var basics = AddBasics(batch, userId, days.Zone, null, true);
        await batch.RunAsync(ct);
        if (booking.Items.Count == 0 || booking.Items[0].Day is not { } day || booking.Items[0].Status != "booked") return [];
        var tree = basics.Tree();
        // every active budget: a booking of another currency counts toward it when a rate for its day exists, as it does in the budget's spend (ARCHITECTURE 15.2)
        var sets = basics.Raws().Select(raw => (Raw: raw, Set: Expand(raw.Fields.Scope, tree))).ToList();
        var ledger = await LedgerAsync(sql, userId, day, day, [.. sets.SelectMany(x => x.Set.Collections).Distinct()], sets.Select(x => x.Raw.Fields.Currency), ct);
        var mine = ledger.Only(bookingId);
        var hits = new List<BudgetHit>();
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
}
