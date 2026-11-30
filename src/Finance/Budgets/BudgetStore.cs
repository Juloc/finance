using Base.Core;
using Base.Data;
using Finance.Accounts;
using Finance.Audit;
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

public sealed record BudgetHit(Guid Id, string Name, DateOnly PeriodStart, DateOnly PeriodEnd);

public sealed record SuggestionRow(string Average, string Suggested, int PeriodsUsed, int OutliersDamped, IReadOnlyList<PeriodSpend> Periods);

/// <summary>A budget in the form the expected future needs it (ARCHITECTURE 14.4).</summary>
public sealed record BudgetPlan(Guid Id, string Name, string Currency, decimal Amount, BudgetCycle Cycle, DateOnly? StartsOn, DateOnly? EndsOn, ScopeSet Scope, Guid? SingleAccount, Guid? SingleCategory);

/// <summary>
/// The budgets of a person (ARCHITECTURE 14.2). A budget reads <c>counted_rows</c> at the moment of the question (a booking that arrives, a category that is
/// corrected or a split is in the next answer; nothing is kept up to date): booked rows in the budget's currency, whose day lies in the period and that match the
/// scope; the spend of a period is <c>max(0, −Σ signed amounts)</c> of its outgoing and refund rows. Another currency is not counted and not guessed at 1:1: the
/// budget says how many bookings it left out. Carry-over is a calculation over the spends of the earlier periods, never written down. Every statement names the owner (DATA-03).
/// </summary>
public sealed class BudgetStore(NpgsqlDataSource db, AppAuditStore audit, TimeProvider time)
{
    public const int MaxBudgets = 200;

    private DateOnly Today => DateOnly.FromDateTime(time.GetLocalNow().DateTime);

    private sealed record Raw(Guid Id, BudgetFields Fields, DateTimeOffset CreatedAt);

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
    public async Task<ScopeSet> ExpandAsync(Guid userId, BudgetScope scope, CancellationToken ct)
    {
        var all = new HashSet<Guid>(scope.Categories.Select(c => c.Id));
        if (scope.Categories.Any(c => c.IncludeChildren))
        {
            var tree = await db.QueryAsync("select id, parent_id from categories where user_id = $1 and parent_id is not null", r => (Id: r.GetGuid(0), Parent: r.GetGuid(1)), ct, userId);
            var children = tree.ToLookup(p => p.Parent, p => p.Id);
            var queue = new Queue<Guid>(scope.Categories.Where(c => c.IncludeChildren).Select(c => c.Id));
            while (queue.Count > 0)
                foreach (var child in children[queue.Dequeue()])
                    if (all.Add(child)) queue.Enqueue(child);
        }
        return new([.. all], [.. scope.Accounts], [.. scope.Merchants], [.. scope.Collections]);
    }

    // ---- what counts

    /// <summary>
    /// The conditions of a counted row under <c>cr</c> (ARCHITECTURE 14.2). Parameters: <c>$1</c> person, <c>$2</c> currency, <c>$3</c> and <c>$4</c> the first and last day, <c>$5</c> whether
    /// a pending row counts, <c>$6</c> to <c>$9</c> the scope's categories (expanded), accounts, merchants and collections. A row counts when it is an outgoing booking or a refund
    /// (an incoming booking that is not a refund is no spending); a refund is judged by its original's account, never its own, so it does not widen a report.
    /// </summary>
    private const string Counts =
        """
        cr.user_id = $1 and cr.currency = $2 and cr.day between $3 and $4 and (cr.status = 'booked' or $5)
          and (cr.amount < 0 or cr.original_account_id is not null)
          and (cardinality($6::uuid[]) = 0 or cr.category_id = any($6))
          and (cardinality($7::uuid[]) = 0 or coalesce(cr.original_account_id, cr.account_id) = any($7))
          and (cardinality($8::uuid[]) = 0 or cr.merchant_id = any($8))
          and (cardinality($9::uuid[]) = 0 or exists (select 1 from booking_collections m where m.user_id = $1 and m.booking_id = cr.booking_id and m.collection_id = any($9)))
        """;

    /// <summary>The signed sum of the counted rows of each day in a range: the one question every figure of a budget is made from.</summary>
    private async Task<Dictionary<DateOnly, decimal>> DaySumsAsync(Guid userId, string currency, ScopeSet scope, DateOnly from, DateOnly to, bool pending, CancellationToken ct)
    {
        if (to < from) return [];
        var rows = await db.QueryAsync($"select cr.day, sum(cr.amount) from counted_rows cr where {Counts} group by cr.day", r => (r.GetFieldValue<DateOnly>(0), r.GetDecimal(1)), ct,
            userId, currency, from, to, pending, scope.Categories, scope.Accounts, scope.Merchants, scope.Collections);
        return rows.ToDictionary(r => r.Item1, r => r.Item2);
    }

    /// <summary>The spend of a period: <c>max(0, −Σ)</c> of the days inside it and inside the budget's own start and end.</summary>
    private static decimal Spend(Dictionary<DateOnly, decimal> days, BudgetPeriod period, DateOnly? startsOn, DateOnly? endsOn)
    {
        var (from, to) = (startsOn is { } s && s > period.Start ? s : period.Start, endsOn is { } e && e < period.End ? e : period.End);
        return Math.Max(0m, -days.Where(d => d.Key >= from && d.Key <= to).Sum(d => d.Value));
    }

    // ---- the status

    /// <summary>The figures of one budget in one period, before they are written as text.</summary>
    private sealed record Figures(BudgetPeriod Current, decimal Carried, decimal Effective, decimal Spent, List<(BudgetPeriod Period, decimal Spent)> History, ScopeSet Scope);

    private async Task<Figures> FiguresAsync(Guid userId, Raw raw, DateOnly at, bool withHistory, bool pending, CancellationToken ct)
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
        var scope = await ExpandAsync(userId, f.Scope, ct);
        var days = await DaySumsAsync(userId, f.Currency, scope, new[] { current.Start }.Concat(prior.Select(p => p.Start)).Concat(history.Select(p => p.Start)).Min(), current.End, pending, ct);
        var carried = BudgetCarryOver.CarriedIn(f.Carry, f.Amount, [.. prior.Select(p => Spend(days, p, f.StartsOn, f.EndsOn))]);
        return new(current, carried, f.Amount + carried, Spend(days, current, f.StartsOn, f.EndsOn), [.. history.Append(current).Select(p => (p, Spend(days, p, f.StartsOn, f.EndsOn)))], scope);
    }

    private async Task<BudgetRow> StatusOfAsync(Guid userId, Raw raw, DateOnly at, bool withHistory, CancellationToken ct)
    {
        var (f, figures) = (raw.Fields, await FiguresAsync(userId, raw, at, withHistory, false, ct));
        var (current, effective, spent) = (figures.Current, figures.Effective, figures.Spent);
        var percent = BudgetCarryOver.PercentUsed(effective, spent);
        var left = effective - spent;
        var daysLeft = at > current.End ? 0 : current.End.DayNumber - (at < current.Start ? current.Start : at).DayNumber + 1;
        var (scope, from, to) = (figures.Scope, f.StartsOn is { } s && s > current.Start ? s : current.Start, f.EndsOn is { } e && e < current.End ? e : current.End);
        var others = await db.QueryAsync(
            """
            select cr.currency, count(distinct cr.booking_id) from counted_rows cr
            where cr.user_id = $1 and cr.currency <> $2 and cr.day between $3 and $4 and cr.status = 'booked' and (cr.amount < 0 or cr.original_account_id is not null)
              and (cardinality($5::uuid[]) = 0 or cr.category_id = any($5))
              and (cardinality($6::uuid[]) = 0 or coalesce(cr.original_account_id, cr.account_id) = any($6))
              and (cardinality($7::uuid[]) = 0 or cr.merchant_id = any($7))
              and (cardinality($8::uuid[]) = 0 or exists (select 1 from booking_collections m where m.user_id = $1 and m.booking_id = cr.booking_id and m.collection_id = any($8)))
            group by cr.currency order by cr.currency
            """, r => new OtherCurrency(r.GetString(0), r.GetInt64(1)), ct, userId, f.Currency, from, to, scope.Categories, scope.Accounts, scope.Merchants, scope.Collections);
        return new(raw.Id, f.Name, MoneyJson.Text(f.Amount), f.Currency, f.Period, f.AnchorOn, f.LengthDays, f.StartsOn, f.EndsOn, f.Carry, f.CarryStart, f.CarryFrom, f.IsActive, f.Scope,
            current.Start, current.End, MoneyJson.Text(figures.Carried), MoneyJson.Text(effective), MoneyJson.Text(spent), MoneyJson.Text(left), percent, BudgetCarryOver.State(percent), daysLeft,
            left > 0 && daysLeft > 0 ? MoneyJson.Text(Math.Round(left / daysLeft, Money.Digits(f.Currency), MidpointRounding.AwayFromZero)) : null, others,
            withHistory ? [.. figures.History.Select(h => new PeriodSpend(h.Period.Start, h.Period.End, MoneyJson.Text(h.Spent)))] : null);
    }

    /// <summary>The budgets of the person with the status of the period that holds <paramref name="at"/> (default today), by period and name (a short list the page keeps whole, so it is not paged).</summary>
    public async Task<List<BudgetRow>> ListAsync(Guid userId, DateOnly? at, CancellationToken ct = default)
    {
        var scopes = await ScopesAsync(userId, null, ct);
        var raws = await db.QueryAsync($"select {Columns} from budgets where user_id = $1", r => ReadRaw(r, BudgetScope.Everything), ct, userId);
        var rows = new List<BudgetRow>();
        foreach (var raw in raws.OrderBy(r => Array.IndexOf(BudgetCycle.Periods, r.Fields.Period)).ThenBy(r => r.Fields.Name, StringComparer.CurrentCultureIgnoreCase).ThenBy(r => r.Id))
            rows.Add(await StatusOfAsync(userId, raw with { Fields = raw.Fields with { Scope = scopes.GetValueOrDefault(raw.Id, BudgetScope.Everything) } }, at ?? Today, false, ct));
        return rows;
    }

    private async Task<Raw?> FindRawAsync(Guid userId, Guid id, CancellationToken ct)
    {
        var raw = (await db.QueryAsync($"select {Columns} from budgets where user_id = $1 and id = $2", r => ReadRaw(r, BudgetScope.Everything), ct, userId, id)).FirstOrDefault();
        return raw is null ? null : raw with { Fields = raw.Fields with { Scope = (await ScopesAsync(userId, id, ct)).GetValueOrDefault(id, BudgetScope.Everything) } };
    }

    /// <summary>One budget with the spends of its last six periods for the small line.</summary>
    public async Task<BudgetRow?> GetAsync(Guid userId, Guid id, DateOnly? at, CancellationToken ct = default) =>
        await FindRawAsync(userId, id, ct) is { } raw ? await StatusOfAsync(userId, raw, at ?? Today, true, ct) : null;

    public async Task<bool> ExistsAsync(Guid userId, Guid id, CancellationToken ct = default) =>
        await db.ScalarAsync<bool>("select exists (select 1 from budgets where user_id = $1 and id = $2)", ct, userId, id);

    /// <summary>The ids of the bookings a budget counts in the period that holds <paramref name="at"/>, pending rows left out; null when it is not the person's.</summary>
    public async Task<Guid[]?> BookingIdsAsync(Guid userId, Guid id, DateOnly? at, CancellationToken ct = default)
    {
        if (await FindRawAsync(userId, id, ct) is not { } raw) return null;
        var f = raw.Fields;
        var current = BudgetCycle.Resolve(f.Period, f.AnchorOn, f.LengthDays).Current(f.EndsOn is { } end && (at ?? Today) > end ? end : at ?? Today);
        var scope = await ExpandAsync(userId, f.Scope, ct);
        return [.. await db.QueryAsync($"select distinct cr.booking_id from counted_rows cr where {Counts}", r => r.GetGuid(0), ct, userId, f.Currency,
            f.StartsOn is { } s && s > current.Start ? s : current.Start, f.EndsOn is { } e && e < current.End ? e : current.End, false, scope.Categories, scope.Accounts, scope.Merchants, scope.Collections)];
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
        var days = await DaySumsAsync(userId, currency, await ExpandAsync(userId, scope, ct), periods[0].Start, periods[^1].End, false, ct);
        var spends = periods.Select(p => Spend(days, p, null, null)).ToList();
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
        foreach (var raw in await db.QueryAsync($"select {Columns} from budgets where user_id = $1 and is_active and currency = $2", r => ReadRaw(r, BudgetScope.Everything), ct, userId, booking.Currency))
        {
            var f = raw.Fields;
            var period = BudgetCycle.Resolve(f.Period, f.AnchorOn, f.LengthDays).Current(day);
            if ((f.StartsOn is { } s && day < s) || (f.EndsOn is { } e && day > e)) continue;
            var scope = await ExpandAsync(userId, scopes.GetValueOrDefault(raw.Id, BudgetScope.Everything), ct);
            if (await db.ScalarAsync<bool>($"select exists (select 1 from counted_rows cr where {Counts} and cr.booking_id = $10)", ct, userId, f.Currency, day, day, false, scope.Categories, scope.Accounts, scope.Merchants, scope.Collections, bookingId))
                hits.Add(new(raw.Id, f.Name, period.Start, period.End));
        }
        return hits;
    }

    // ---- the expected future

    /// <summary>The active budgets in the form the expected future needs, and, for the current period of each, what has been spent including pending rows (they are on the list on their own days).</summary>
    public async Task<List<(BudgetPlan Plan, BudgetPeriod Current, decimal Effective, decimal Spent)>> PlansAsync(Guid userId, DateOnly today, CancellationToken ct = default)
    {
        var result = new List<(BudgetPlan, BudgetPeriod, decimal, decimal)>();
        var scopes = await ScopesAsync(userId, null, ct);
        foreach (var raw in await db.QueryAsync($"select {Columns} from budgets where user_id = $1 and is_active", r => ReadRaw(r, BudgetScope.Everything), ct, userId))
        {
            var f = raw.Fields with { Scope = scopes.GetValueOrDefault(raw.Id, BudgetScope.Everything) };
            var figures = await FiguresAsync(userId, raw with { Fields = f }, today, false, true, ct);
            var set = figures.Scope;
            Guid? account = set.Accounts.Length == 1 ? set.Accounts[0] : null;
            Guid? category = f.Scope.Categories.Count == 1 && f.Scope.Merchants.Count == 0 && f.Scope.Collections.Count == 0 ? f.Scope.Categories[0].Id : null;
            result.Add((new BudgetPlan(raw.Id, f.Name, f.Currency, f.Amount, BudgetCycle.Resolve(f.Period, f.AnchorOn, f.LengthDays), f.StartsOn, f.EndsOn, set, account, category), figures.Current, figures.Effective, figures.Spent));
        }
        return result;
    }
}
