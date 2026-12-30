using System.Text.Json;
using Base.Data;
using Finance.Accounts;
using Finance.Balances;
using Finance.Bookings;
using Finance.Budgets;
using Finance.Expected;
using Finance.Goals;
using Finance.Planned;
using Finance.Services;
using Finance.Transfers;
using Finance.Rates;
using Finance.Wealth;

namespace Finance.Forecast;

/// <summary>What the person asks of the forecast: the horizon, the accounts (none means the liquid ones that count in the forecast), the contracts to leave out and the one-off payments (in the report currency): scenarios live in the request, never in the database.</summary>
/// <param name="Payments">The plan's <see cref="TransferOutlook.Expected"/> reaches past the horizon even when no stored plan keeps the contracts: for a plan that is not stored yet.</param>
/// <param name="AllLiquid">Every account money can lie on, also those the person took out of the forecast: what "Frei" is worked out from.</param>
public sealed record ForecastQuery(DateOnly? To, Guid[]? Accounts, Guid[]? Skip, IReadOnlyList<(DateOnly Day, decimal Amount)>? Extra, string? Step, string? Currency, bool Behaviour = false, bool AllLiquid = false, bool Payments = false);

public sealed record StartDto(Guid AccountId, string Amount, string Currency, string Kind);
/// <summary><see cref="Low"/> and <see cref="High"/> are the band of typical months around <see cref="Plan"/> (equal to it when the behaviour is not counted); <see cref="Fixed"/> is the plan with only contracts and income.</summary>
public sealed record PointDto(DateOnly Day, string Plan, string Fixed, string Low, string High);
public sealed record LowestDto(DateOnly Day, string Plan);
/// <summary><see cref="Name"/> is the name of the thing <see cref="Ref"/> points at when the page cannot find it itself (a budget: the page does not load them).</summary>
public sealed record AssumptionDto(string Code, string? Ref, string? Name = null);
/// <summary>What the person's habits add: <see cref="Basis"/> (none, days90, months6), the everyday spending and the other income <b>per 30 days</b> (positive amounts), the blocks it was read from and how far a typical month strays (net, per 30 days).</summary>
public sealed record BehaviourDto(string Basis, string SpendPerMonth, string IncomePerMonth, int Blocks, string LowMonth, string HighMonth);
public sealed record ForecastAnswer(string Currency, string StartTotal, DateOnly From, DateOnly To, string Step, IReadOnlyList<StartDto> Start, IReadOnlyList<PointDto> Points, LowestDto Lowest, LowestDto? FirstNegative,
    IReadOnlyList<string> Missing, IReadOnlyList<AssumptionDto> Assumptions, BehaviourDto? Behaviour = null);
public sealed record DayMove(string Source, Guid RefId, string Label, string Amount, string Currency, bool Late, bool Spread, bool InPlan, bool InFixed, Guid? AccountId);

/// <summary>The inputs of one forecast, worked out once: both the series and the moves of a day are made from the same.</summary>
/// <summary>What the start page has read before it asks for a forecast: <see cref="Coming"/> holds the rows of <b>all</b> accounts, the forecast keeps those of the accounts it looks at.</summary>
public sealed record ForecastShared(IReadOnlyList<Account> Accounts, string Currency, BudgetStore.Snapshot Budgets, List<BookingStore.Coming> Coming, ExpectedRows? Rows = null);

/// <param name="All">Every account of the person (the page names the accounts of its chips and its choice).</param>
/// <param name="Contracts">The contracts the future knows (active, counting as fixed costs): what a scenario may leave out.</param>
/// <param name="AccountsOwned">Whether every account the question names is the person's own (a stranger's account is "not found").</param>
public sealed record ForecastPlan(string Currency, DateOnly Today, DateOnly To, IReadOnlyList<StartFigure> Starts, IReadOnlyList<Move> Moves, RateBook Book, IReadOnlyList<AssumptionDto> Assumptions,
    IReadOnlyList<Account> All, IReadOnlyList<ExpectedContract> Contracts, bool AccountsOwned, Behaviour? Behaviour = null)
{
    /// <summary>Per budget, the accounts its rest goes off and the part of each (<see cref="BudgetShares"/>).</summary>
    public IReadOnlyDictionary<Guid, IReadOnlyList<BudgetShare>> Shares { get; init; } = new Dictionary<Guid, IReadOnlyList<BudgetShare>>();
    /// <summary>The expected rows of every account (contracts, planned payments, debits of cards), whichever accounts are looked at.</summary>
    public IReadOnlyList<ExpectedItem> Expected { get; init; } = [];
    /// <summary>The person's planned transfers with their runs (14.17); their open moves are among <see cref="Moves"/>.</summary>
    public TransferOutlook Transfers { get; init; } = TransferOutlook.Empty;
}

/// <summary>
/// The forecast (ARCHITECTURE 16.3): the booked balance of the accounts plus what is coming, as the one generator of 14.4 gives it. Nothing here is stored. The starting figure is the <b>booked</b> balance, never an
/// available one that already holds the pending rows (they would count twice); an account whose only figure is an available one starts from it and its pending rows are left out, and the answer says so.
/// </summary>
public sealed class ForecastService(ExpectedStore expected, DataSources sources, TimeProvider time)
{
    public static readonly string[] Steps = ["day", "week", "month"];
    public const int MaxExtra = 20;

    private DateOnly Today => DateOnly.FromDateTime(time.GetLocalNow().DateTime);
    public DateOnly Cap => Today.AddDays(ForecastSeries.MaxYears * 365);

    /// <summary>The accounts that are liquid by default: current, savings, cash and wallet accounts that are active and counted in the net worth. A credit card is settled by a transfer from the current account (it would count twice); depots and loans are no cash.</summary>
    public static bool Liquid(Account a) => WealthSources.Counts(a) && a.Kind is "current" or "savings" or "cash" or "wallet";

    // the balance each account has on a day, as the booked figures say (the rule of BalanceStore.BookedOnAsync), asked for every account of the person at once; $1 person, $2 the day, $3 the booked types
    private const string BookedSql =
        """
        with a as (
          select account_id, currency, min(as_of) as first_figure, coalesce(min(as_of) filter (where as_of >= $2), max(as_of)) as anchor_day
          from balances where user_id = $1 and type = any($3) group by account_id, currency)
        select b.id, b.account_id, b.amount, b.currency, b.type, b.source, b.as_of, b.captured_at,
          (select coalesce(sum(x.amount), 0) from bookings x where x.user_id = $1 and x.account_id = a.account_id and x.currency = a.currency and x.status = 'booked' and x.day is not null
             and x.day > least(a.anchor_day, $2) and x.day <= greatest(a.anchor_day, $2)),
          a.first_figure <= $2 or exists (select 1 from bookings y where y.user_id = $1 and y.account_id = a.account_id and y.currency = a.currency and y.status = 'booked' and y.day <= $2)
        from balances b join a on a.account_id = b.account_id and a.currency = b.currency and b.as_of = a.anchor_day
        where b.user_id = $1 and b.type = any($3)
        """;

    // the counted rows the behaviour reads (and the picture names): day, amount, currency, category, account, merchant, original account (a refund), the contract the booking is linked to, the category's key, whom it went to and the mark of its category; $1 person, $2 first day, $3 last day, $4 the accounts
    // "is not distinct from" keeps the booking to its person without offering that column as a way in: right after a large import the server knows nothing of the rows yet and would walk all
    // bookings of the person for each of them (107 s instead of 0.3 s, measured with 429 bookings)
    private const string HistorySql =
        """
        select c.day, c.amount, c.currency, c.category_id, c.account_id, c.merchant_id, c.original_account_id, b.contract_id, k.key,
          case when b.counterparty <> '' then b.counterparty else b.purpose end, m.name, coalesce(k.icon, p.icon), coalesce(k.color, p.color)
        from counted_rows c join bookings b on b.id = c.booking_id and b.user_id is not distinct from c.user_id
        left join categories k on k.id = c.category_id and k.user_id = c.user_id
        left join categories p on p.id = k.parent_id and p.user_id = c.user_id
        left join merchants m on m.id = b.merchant_id and m.user_id = b.user_id
        where c.user_id = $1 and c.status = 'booked' and c.day between $2 and $3 and c.account_id = any($4)
        """;

    // the rows that have not moved the booked balance yet (BookingStore.ComingAsync) for every account; $1 person, $2 today, $3 the most
    private const string ComingSql =
        """
        select id, account_id, day, amount, currency, label, pending, merchant from (
          (select b.id, b.account_id, b.day, b.amount, b.currency, case when b.counterparty <> '' then b.counterparty else b.purpose end as label, true as pending, m.name as merchant from bookings b
           left join merchants m on m.id = b.merchant_id and m.user_id = b.user_id
           where b.user_id = $1 and not b.is_ignored and b.status = 'pending' and b.ended_at is null)
          union all
          (select b.id, b.account_id, b.day, b.amount, b.currency, case when b.counterparty <> '' then b.counterparty else b.purpose end, false, m.name from bookings b
           left join merchants m on m.id = b.merchant_id and m.user_id = b.user_id
           where b.user_id = $1 and not b.is_ignored and b.status = 'booked' and b.day > $2)) c
        order by day nulls first, id limit $3
        """;

    /// <summary>
    /// <paramref name="shared"/>: what a caller that asks several things of the same person at once has read already (the start page): the accounts, the report currency, the budgets and the rows that are coming. Without it
    /// the forecast reads them itself: in two trips (the inputs and the contracts and budgets, then the rows the budgets count and the rates), and a third only when a row or a budget is in a currency other than EUR.
    /// </summary>
    internal async Task<ForecastPlan> PlanAsync(SqlScope sql, Guid userId, ForecastQuery q, CancellationToken ct, ForecastShared? shared = null, ForecastGathered? page = null)
    {
        var today = Today;
        var to = q.To is { } t ? (t < today ? today : t > Cap ? Cap : t) : today.AddDays(90);
        var assumptions = new List<AssumptionDto>();

        var first = sql.Batch();
        var accountRows = shared is null ? first.Add($"select {AccountStore.Columns} from accounts where user_id = $1 order by id", AccountStore.Read, userId) : null;
        var bookedRows = first.Add(BookedSql, r => (Balance: BalanceStore.Read(r), Moved: r.GetDecimal(8), Started: r.GetBoolean(9)), userId, today, BalanceStore.BookedTypes);
        var latestRows = first.Add($"select {BalanceStore.Columns} from balances b where b.user_id = $1 and (b.account_id, b.currency, b.as_of) in (select account_id, currency, max(as_of) from balances where user_id = $1 group by account_id, currency)", BalanceStore.Read, userId);
        var comingRows = shared?.Coming is null ? first.Add(ComingSql, r => new BookingStore.Coming(r.GetGuid(0), r.GetGuid(1), r.IsDBNull(2) ? null : r.GetFieldValue<DateOnly>(2), r.GetDecimal(3), r.GetString(4), CounterpartyName.Shown(r.IsDBNull(7) ? null : r.GetString(7), r.GetString(5)), r.GetBoolean(6)), userId, today, BookingStore.AheadLimit) : null;
        var setting = q.Currency is null && shared is null ? first.Add("select value::text from user_settings where user_id = $1 and key = $2", r => r.GetString(0), userId, RateSettings.ReportCurrency) : null;
        var needRows = !(shared?.Rows is not null && q.Skip is null);
        var contracts = needRows ? expected.AddContracts(first, userId, today) : null;
        var basics = needRows && shared?.Budgets is null ? BudgetStore.AddPlanSnapshot(first, userId, today) : null;
        var planned = TransferPlanStore.Add(first, userId, today, time.LocalTimeZone);
        if (page is not null) page.GoalRows = SavingsGoals.Add(first, userId);
        await first.RunAsync(ct);

        var all = shared?.Accounts ?? accountRows!.Items;
        var currency = q.Currency ?? shared?.Currency ?? ReportOf(setting!.Items, all, latestRows.Items);
        var chosen = (q.Accounts is { } ids ? all.Where(a => ids.Contains(a.Id)) : all.Where(q.AllLiquid ? Liquid : AccountCounting.InForecast)).ToList();
        var chosenIds = chosen.Select(a => a.Id).ToArray();

        if (page is not null)
        {
            // the span can end with the next salary, which only the contracts know
            page.Contracts = contracts!.Contracts();
            page.Salary = ForecastMath.NextSalary(ExpectedGenerator.Contracts(page.Contracts.Where(c => c.AccountId is not { } a || chosenIds.Contains(a)), today, today.AddDays(62)), today);
            to = !page.Address.UntilSalary ? page.Address.End(today) : page.Salary is { } pay && pay > today.AddDays(2) ? pay.AddDays(-1) : today.AddDays(page.Salary is null ? 30 : 1);
            page.From = page.Address.Start(today);
        }

        // the second trip: the counted rows of the budgets and the rates of today (every currency of the table: a few hundred rows, so no currency has to be known first)
        var second = sql.Batch();
        var asked = basics is null ? null : BudgetStore.AddSnapshotLedger(second, userId, basics, today, to);
        var fx = second.Add("select day, currency, rate from fx_rates where day between $1 and $2 and currency <> 'EUR'", r => (r.GetFieldValue<DateOnly>(0), r.GetString(1), r.GetDecimal(2)), today.AddDays(-RateBook.LookbackDays), today);
        // the behaviour reads the counted rows of the last 6 full months (and the 90 days, which they may not cover) of the accounts looked at: in this trip, no extra one
        var from = new[] { today.AddDays(-ForecastMath.BlockDays * ForecastMath.BlockCount), new DateOnly(today.Year, today.Month, 1).AddMonths(-ForecastMath.Months) }.Min();
        var history = q.Behaviour && chosenIds.Length > 0 ? second.Add(HistorySql, r => new HistoryRow(r.GetFieldValue<DateOnly>(0), r.GetDecimal(1), r.GetString(2), r.IsDBNull(3) ? null : r.GetGuid(3), r.GetGuid(4), r.IsDBNull(5) ? null : r.GetGuid(5),
            r.IsDBNull(7) ? null : r.GetGuid(7), ForecastMath.IsOut(r.GetDecimal(1), !r.IsDBNull(6), r.IsDBNull(8) ? null : r.GetString(8)), CounterpartyName.Shown(r.IsDBNull(10) ? null : r.GetString(10), r.GetString(9)), r.IsDBNull(8) ? null : r.GetString(8),
                r.IsDBNull(11) ? null : r.GetString(11), r.IsDBNull(12) ? null : r.GetInt32(12)), userId, page is not null && page.From < from ? page.From : from, today, chosenIds) : null;
        var firstDay = q.Behaviour && chosenIds.Length > 0 ? second.Add("select min(day) from bookings where user_id = $1 and status = 'booked' and day is not null and account_id = any($2)", r => r.IsDBNull(0) ? (DateOnly?)null : r.GetFieldValue<DateOnly>(0), userId, chosenIds) : null;
        if (page is not null)
        {
            // the balance of every past day of the picture: the figures the accounts have and what moved since, one walk per account and currency
            page.Figures = second.Add($"select {BalanceStore.Columns} from balances where user_id = $1 and account_id = any($2)", BalanceStore.Read, userId, chosenIds);
            page.Sums = second.Add("select account_id, currency, day, sum(amount) from bookings where user_id = $1 and account_id = any($2) and status = 'booked' and day is not null and day <= $3 group by account_id, currency, day",
                r => (r.GetGuid(0), r.GetString(1), r.GetFieldValue<DateOnly>(2), r.GetDecimal(3)), userId, chosenIds, today);
        }
        await second.RunAsync(ct);
        var snapshot = shared?.Budgets ?? (asked is null ? null : await BudgetStore.FinishSnapshotAsync(sql, asked, today, ct));

        var starts = new List<StartFigure>();
        var availableOnly = new HashSet<Guid>();
        var bookedList = bookedRows.Items.Where(x => x.Started && chosenIds.Contains(x.Balance.AccountId)).GroupBy(x => (x.Balance.AccountId, x.Balance.Currency))
            .Select(g =>
            {
                var anchor = CurrentBalance.Choose(g.Select(x => x.Balance), g.Key.Currency).Headline!;
                return (g.Key.AccountId, g.Key.Currency, Amount: anchor.AsOf >= today ? anchor.Amount - g.First().Moved : anchor.Amount + g.First().Moved, anchor.AsOf);
            }).ToLookup(b => b.AccountId);
        var latest = latestRows.Items.ToLookup(b => b.AccountId);
        foreach (var a in chosen)
        {
            if (bookedList.Contains(a.Id))
            {
                foreach (var b in bookedList[a.Id].OrderBy(b => b.Currency, StringComparer.Ordinal)) starts.Add(new(a.Id, b.Amount, b.Currency, false, b.AsOf));
                continue;
            }
            var current = CurrentBalance.Choose(latest[a.Id], a.Currency).PerCurrency;
            if (current.Count == 0) { assumptions.Add(new("account_no_balance", a.Id.ToString())); continue; }
            foreach (var b in current) starts.Add(new(a.Id, b.Amount, b.Currency, true, b.AsOf));
            availableOnly.Add(a.Id);
            assumptions.Add(new("account_available_only", a.Id.ToString()));
        }

        var rows = shared?.Rows is { } known && q.Skip is null ? known : expected.Compose(contracts!, snapshot!, q.Skip is { } s ? new HashSet<Guid>(s) : null, today);
        var moves = new List<Move>();
        // a contract with no account stays in, as the person's plan; the answer says so, and only when there is another account it could belong to
        var others = all.Any(a => a.IsActive && a.Kind is not ("depot" or "loan") && !chosenIds.Contains(a.Id));      // a depot and a loan account hold no spending
        foreach (var r in rows.Contracts)
        {
            if (r.AccountId is { } acc && !chosenIds.Contains(acc)) continue;
            // the debit of a card only moves money from one account to the other: with both looked at, the sum stays (14.15)
            if (r.Source == ExpectedGenerator.CardSource && chosenIds.Contains(r.RefId)) continue;
            // a payment the person planned themselves counts as they planned it, a late one too (14.13), and so does the debit of a card
            var chosenByHand = r.Source is ExpectedGenerator.PlannedSource or ExpectedGenerator.CardSource;
            if (!chosenByHand && r.AccountId is null && others && !assumptions.Any(a => a.Code == "unassigned_contracts")) assumptions.Add(new("unassigned_contracts", null));
            var lateIncome = !chosenByHand && r.Late && r.Amount > 0;      // a salary that did not arrive widens the band instead of being trusted
            if (lateIncome) assumptions.Add(new("late_income_not_trusted", r.RefId.ToString()));
            moves.Add(new(r.Source, r.RefId, r.Late ? today : r.Day, r.Label, r.Amount, r.Currency, r.Late, !lateIncome, true, null, r.AccountId));
        }
        if (page is not null) (page.Rows, page.Plans, page.Until, page.Chosen, page.History) = (rows, expected.Plans(snapshot!), snapshot!.Until, chosenIds, history?.Items ?? []);
        var none = new Dictionary<Guid, decimal>();
        var shares = rows.Scopes.ToDictionary(s => s.Key, s => BudgetShares.Of(s.Value.Accounts, all, rows.Counted.GetValueOrDefault(s.Key) ?? none));
        // accounts that are named take their part of each budget's rest; all of them together, as the usual forecast looks at them, hold it whole
        if (page is not null && q.Accounts is not null) page.Shares = shares;
        foreach (var r in rows.Budgets)
        {
            if (q.Accounts is not null) { if (BudgetShares.Part(BudgetMove(r), shares[r.RefId], chosenIds) is { } part) moves.Add(part); }
            else if (InScope(rows.Scopes[r.RefId].Accounts, chosenIds)) moves.Add(BudgetMove(r));
        }
        var stale = 0;
        foreach (var c in shared?.Coming ?? comingRows!.Items.Where(c => chosenIds.Contains(c.AccountId)).ToList())
        {
            if (!chosenIds.Contains(c.AccountId) || c.Pending && availableOnly.Contains(c.AccountId)) continue;
            if (c.Pending && ForecastMath.StalePending(c.Day, today)) { stale++; continue; }
            moves.Add(new(ExpectedGenerator.PendingSource, c.Id, c.Day is { } d && d > today ? d : today, c.Label, c.Amount, c.Currency, false, true, true, null, c.AccountId));
        }
        if (stale > 0) assumptions.Add(new("pending_dropped", null, stale.ToString(System.Globalization.CultureInfo.InvariantCulture)));
        // planned transfers: money that only changes accounts, so over all of them it adds up to nothing. What an account is expected to hold is worked out for every account, whichever are looked at
        var transfers = planned();
        // a plan that keeps the contracts counts them until the salary after its last run: the same generator, further than the rows of this forecast may reach
        var ahead = rows.Contracts;
        if (q.Payments || transfers.Plans.Any(p => p.KeepContracts))
        {
            // a caller that shares the rows has read no contracts: one trip more, only for such a plan
            var read = contracts;
            if (read is null)
            {
                var third = sql.Batch();
                read = expected.AddContracts(third, userId, today);
                await third.RunAsync(ct);
            }
            var far = to.AddDays(2 * TransferPlanMath.LongestPeriod);
            ahead = [.. ExpectedGenerator.Contracts(read.Contracts(), today, far).Concat(PlannedRules.Rows(read.Planned, today, far)).Concat(read.Cards(far)).Where(r => q.Skip?.Contains(r.RefId) != true)];
        }
        var outlook = TransferOutlook.Of(transfers, ahead, Expecting(today, bookedRows.Items, latestRows.Items, all, rows.Contracts, shared?.Coming ?? comingRows!.Items), today, to);
        moves.AddRange(outlook.Moves(chosenIds.ToHashSet(), today, to));
        foreach (var (day, amount) in q.Extra ?? [])
            moves.Add(new("extra", Guid.Empty, day, "", amount, currency, false, true, true));

        // the behaviour: what the contracts, the budgets and the transfers do not explain, as an even daily share of everyday spending and other income; a budget replaces what it covers, a contract its own payments
        Behaviour? behaviour = null;
        if (q.Behaviour)
        {
            var book = new RateBook(fx.Items);
            var contractIds = contracts?.Explained() ?? [];
            behaviour = history is null ? Behaviour.None : ForecastMath.Estimate(today, firstDay!.Items.FirstOrDefault(), history.Items.Where(h => h.Day >= from), rows.Scopes.Values, contractIds, book, currency);
            if (!behaviour.Any) assumptions.Add(new("behaviour_none", null));
            else
            {
                var days = to.DayNumber - today.DayNumber + 1;
                moves.Add(new(ForecastSeries.BehaviourSource, Guid.Empty, to, "", -behaviour.SpendPerDay * days, currency, false, true, false, today));
                moves.Add(new(ForecastSeries.BehaviourSource, Guid.Empty, to, "", behaviour.IncomePerDay * days, currency, false, true, false, today));
            }
            foreach (var m in behaviour.Missing) if (!assumptions.Any(a => a.Code == "behaviour_rate" && a.Ref == m)) assumptions.Add(new("behaviour_rate", m));
        }

        return new(currency, today, to, starts, moves, new RateBook(fx.Items), assumptions, all, contracts?.Contracts() ?? [], q.Accounts is not { } named || named.All(id => all.Any(a => a.Id == id)), behaviour) { Shares = shares, Transfers = outlook, Expected = rows.Contracts };
    }

    /// <summary>
    /// What an account is expected to hold at the end of a day, in its own currency: its booked balance (or the available one) and what is known to go off or come in on it (contracts, planned payments, cards, noted bookings); null without a balance.
    /// </summary>
    private static Func<Guid, DateOnly, decimal?> Expecting(DateOnly today, IReadOnlyList<(Balance Balance, decimal Moved, bool Started)> booked, IReadOnlyList<Balance> latestRows, IReadOnlyList<Account> accounts,
        IReadOnlyList<ExpectedItem> rows, IReadOnlyList<BookingStore.Coming> coming)
    {
        var start = new Dictionary<Guid, (decimal Amount, string Currency, bool Available)>();
        var walked = booked.Where(x => x.Started).ToLookup(x => x.Balance.AccountId);
        var latest = latestRows.ToLookup(b => b.AccountId);
        foreach (var a in accounts)
        {
            var mine = walked[a.Id].Where(x => x.Balance.Currency == a.Currency).ToList();
            if (mine.Count > 0)
            {
                var anchor = CurrentBalance.Choose(mine.Select(x => x.Balance), a.Currency).Headline!;
                start[a.Id] = (anchor.AsOf >= today ? anchor.Amount - mine[0].Moved : anchor.Amount + mine[0].Moved, a.Currency, false);
            }
            else if (CurrentBalance.Choose(latest[a.Id], a.Currency).PerCurrency.FirstOrDefault(b => b.Currency == a.Currency) is { } b) start[a.Id] = (b.Amount, a.Currency, true);
        }
        return (account, day) =>
        {
            if (!start.TryGetValue(account, out var s)) return null;
            var sum = s.Amount;
            foreach (var r in rows) if (r.AccountId == account && r.Currency == s.Currency && (r.Late ? today : r.Day) <= day && !(r.Late && r.Amount > 0)) sum += r.Amount;
            foreach (var c in coming) if (c.AccountId == account && !(c.Pending && (s.Available || ForecastMath.StalePending(c.Day, today))) && (c.Day is { } d && d > today ? d : today) <= day) sum += c.Amount;
            return sum;
        };
    }

    private static bool InScope(Guid[] scope, Guid[] chosen) => scope.Length == 0 || scope.Any(chosen.Contains);

    private static Move BudgetMove(ExpectedItem r) => new(r.Source, r.RefId, r.Day, r.Label, r.Amount, r.Currency, false, true, false, r.PeriodStart, r.AccountId);

    /// <summary>
    /// The page of the forecast from one plan: the picture (past and future), what it is made of, and the same without what is played through. It costs no trip more than the forecast itself. Null when an account of the address is not the person's.
    /// </summary>
    public async Task<ForecastSheet?> SheetAsync(SqlScope sql, Guid userId, ForecastAddress a, CancellationToken ct)
    {
        var page = new ForecastGathered(a);
        var plan = await PlanAsync(sql, userId, new ForecastQuery(null, a.Accounts, null, null, null, null, true), ct, null, page);
        if (!plan.AccountsOwned) return null;
        var sheet = ForecastSheet.Make(plan, page, Cap);
        return a.Accounts is [var one] ? sheet with { Ahead = AccountAhead.Of(plan, page.Rows.Contracts, one) } : sheet;
    }

    /// <summary>The rows of the budgets with the amounts a person plays through, for the accounts looked at; the rows of the contracts stay the ones of the plan.</summary>
    internal static IEnumerable<Move> BudgetsWith(ForecastGathered page, DateOnly today)
    {
        var rows = ExpectedGenerator.Budgets(page.Plans.Select(p => ForecastPlay.Amount(page.Address, p.Plan.Id.ToString("D")) is { } amount
            ? p with { Plan = p.Plan with { Amount = amount }, Effective = p.Effective + amount - p.Plan.Amount } : p), page.Rows.Contracts, today, page.Until);
        return page.Shares is { } shares
            ? rows.Select(r => BudgetShares.Part(BudgetMove(r), shares[r.RefId], page.Chosen)).OfType<Move>()
            : rows.Where(r => InScope(page.Rows.Scopes[r.RefId].Accounts, page.Chosen)).Select(BudgetMove);
    }

    /// <summary>The report currency alone, for a page that has an amount of its own and no forecast, in one trip.</summary>
    internal static async Task<string> ReportCurrencyAsync(SqlScope sql, Guid userId, CancellationToken ct)
    {
        var batch = sql.Batch();
        var accounts = batch.Add($"select {AccountStore.Columns} from accounts where user_id = $1 order by id", AccountStore.Read, userId);
        var latest = batch.Add($"select {BalanceStore.Columns} from balances b where b.user_id = $1 and (b.account_id, b.currency, b.as_of) in (select account_id, currency, max(as_of) from balances where user_id = $1 group by account_id, currency)", BalanceStore.Read, userId);
        var setting = batch.Add("select value::text from user_settings where user_id = $1 and key = $2", r => r.GetString(0), userId, RateSettings.ReportCurrency);
        await batch.RunAsync(ct);
        return ReportOf(setting.Items, accounts.Items, latest.Items);
    }

    /// <summary>The currency the person's figures are reported in: the one they chose, else the one most of their accounts are in (ties by what they hold there), else EUR.</summary>
    private static string ReportOf(IReadOnlyList<string> chosen, IReadOnlyList<Account> all, IReadOnlyList<Balance> latestRows)
    {
        if (chosen.Count > 0 && JsonSerializer.Deserialize<string>(chosen[0]) is { Length: 3 } own) return own;
        if (all.Count == 0) return "EUR";
        var latest = latestRows.ToLookup(b => b.AccountId);
        var held = all.SelectMany(a => CurrentBalance.Choose(latest[a.Id], a.Currency).PerCurrency).GroupBy(b => b.Currency).ToDictionary(g => g.Key, g => g.Sum(b => b.Amount));
        return all.GroupBy(a => a.Currency).OrderByDescending(g => g.Count()).ThenByDescending(g => held.GetValueOrDefault(g.Key)).ThenBy(g => g.Key, StringComparer.Ordinal).First().Key;
    }

    /// <summary><see cref="ForecastAsync(SqlScope, Guid, ForecastQuery, CancellationToken, ForecastShared?)"/> for a part that has not moved yet (the start page, the hints): on a scope of its own.</summary>
    public async Task<ForecastAnswer> ForecastAsync(Guid userId, ForecastQuery q, CancellationToken ct, ForecastShared? shared = null)
    {
        await using var sql = new SqlScope(sources.Read);
        return await ForecastAsync(sql, userId, q, ct, shared);
    }

    /// <summary>The plan itself, for a part that asks two things of it (the hints), on a scope of its own.</summary>
    public async Task<ForecastPlan> PlanAsync(Guid userId, ForecastQuery q, CancellationToken ct)
    {
        await using var sql = new SqlScope(sources.Read);
        return await PlanAsync(sql, userId, q, ct);
    }

    public async Task<ForecastAnswer> ForecastAsync(SqlScope sql, Guid userId, ForecastQuery q, CancellationToken ct, ForecastShared? shared = null) =>
        Answer(await PlanAsync(sql, userId, q, ct, shared), q.Step);

    /// <summary>
    /// What the page of the forecast shows, from one plan: the series, the moves of the day (<paramref name="day"/>, or the first day that has any) and the names of the accounts and contracts a chip or a choice speaks of. The horizon grows to the day asked for.
    /// </summary>
    public async Task<ForecastView> ViewAsync(SqlScope sql, Guid userId, ForecastQuery q, DateOnly? day, CancellationToken ct)
    {
        var plan = await PlanAsync(sql, userId, day is { } d && d > (q.To ?? Today.AddDays(90)) ? q with { To = d } : q, ct);
        if (!plan.AccountsOwned) return new(null, null, [], [], []);
        var answer = Answer(plan, q.Step);
        var (chosen, moves) = Moves(plan, day);
        return new(answer, chosen, moves, [.. plan.All.Select(a => new ForecastAccount(a.Id, a.Name, a.Kind, AccountCounting.InForecast(a), a.IsActive))], [.. plan.Contracts.Select(c => new ChoiceName(c.Id, c.Name))]);
    }

    internal static ForecastAnswer Answer(ForecastPlan plan, string? step)
    {
        var granularity = ForecastSeries.StepFor(plan.Today, plan.To, step);
        var result = ForecastSeries.Run(plan.Today, plan.To, plan.Starts, plan.Moves, plan.Book, plan.Currency, granularity, plan.Behaviour);
        string Text(decimal v) => MoneyJson.Text(new Derived(v, plan.Currency).Rounded);
        var start = plan.Starts.Select(s => new StartDto(s.AccountId, MoneyJson.Text(s.Amount), s.Currency, s.Available ? "available" : "booked")).ToList();
        return new(plan.Currency, Text(result.Start), plan.Today, plan.To, granularity, start, [.. result.Points.Select(p => new PointDto(p.Day, Text(p.Plan), Text(p.Fixed), Text(p.Low), Text(p.High)))], new(result.Lowest.Day, Text(result.Lowest.Plan)),
            result.FirstNegative is { } n ? new(n.Day, Text(n.Plan)) : null, [.. result.Missing], plan.Assumptions,
            plan.Behaviour is { } b ? new(b.Basis, Text(b.SpendPerDay * ForecastMath.BlockDays), Text(b.IncomePerDay * ForecastMath.BlockDays), b.Blocks, Text(b.LowMonth), Text(b.HighMonth)) : null);
    }

    private static (DateOnly? Day, List<DayMove> Moves) Moves(ForecastPlan plan, DateOnly? day)
    {
        if ((day ?? ForecastSeries.FirstMoveDay(plan.Today, plan.To, plan.Moves)) is not { } chosen) return (null, []);
        return (chosen, [.. ForecastSeries.MovesOn(chosen, plan.Today, plan.Moves).OrderBy(m => m.Move.Source, StringComparer.Ordinal).ThenBy(m => m.Move.RefId)
            .Select(m => new DayMove(m.Move.Source, m.Move.RefId, m.Move.Label, MoneyJson.Text(m.Move.SpreadFrom is null ? m.Amount : new Derived(m.Amount, m.Move.Currency).Rounded), m.Move.Currency, m.Move.Late, m.Move.SpreadFrom is not null, m.Move.InPlan, m.Move.InFixed, m.Move.AccountId))]);
    }
}

public sealed record ForecastAccount(Guid Id, string Name, string Kind, bool Liquid, bool Active);

/// <summary>The forecast for a page: the answer (null when an account of the question is not the person's), the day whose moves are listed and its moves, the accounts and the contracts that can be named.</summary>
public sealed record ForecastView(ForecastAnswer? Answer, DateOnly? Day, IReadOnlyList<DayMove> Moves, IReadOnlyList<ForecastAccount> Accounts, IReadOnlyList<Services.ChoiceName> Contracts);
