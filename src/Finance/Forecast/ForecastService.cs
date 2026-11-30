using Finance.Accounts;
using Finance.Balances;
using Finance.Bookings;
using Finance.Budgets;
using Finance.Expected;
using Finance.Rates;
using Finance.Wealth;

namespace Finance.Forecast;

/// <summary>What the person asks of the forecast: the horizon, the accounts (none means the liquid ones), the contracts to leave out and the one-off payments (in the report currency): scenarios live in the request, never in the database.</summary>
public sealed record ForecastQuery(DateOnly? To, Guid[]? Accounts, Guid[]? Skip, IReadOnlyList<(DateOnly Day, decimal Amount)>? Extra, string? Step, string? Currency);

public sealed record StartDto(Guid AccountId, string Amount, string Currency, string Kind);
public sealed record PointDto(DateOnly Day, string Plan, string Fixed);
public sealed record LowestDto(DateOnly Day, string Plan);
/// <summary><see cref="Name"/> is the name of the thing <see cref="Ref"/> points at when the page cannot find it itself (a budget: the page does not load them).</summary>
public sealed record AssumptionDto(string Code, string? Ref, string? Name = null);
public sealed record ForecastAnswer(string Currency, string StartTotal, DateOnly From, DateOnly To, string Step, IReadOnlyList<StartDto> Start, IReadOnlyList<PointDto> Points, LowestDto Lowest, LowestDto? FirstNegative,
    IReadOnlyList<string> Missing, IReadOnlyList<AssumptionDto> Assumptions);
public sealed record DayMove(string Source, Guid RefId, string Label, string Amount, string Currency, bool Late, bool Spread, bool InPlan, bool InFixed, Guid? AccountId);

/// <summary>The inputs of one forecast, worked out once: both the series and the moves of a day are made from the same.</summary>
/// <summary>What the start page has read before it asks for a forecast: <see cref="Coming"/> holds the rows of <b>all</b> accounts, the forecast keeps those of the accounts it looks at.</summary>
public sealed record ForecastShared(IReadOnlyList<Account> Accounts, string Currency, BudgetStore.Snapshot Budgets, List<BookingStore.Coming> Coming, ExpectedRows? Rows = null);

public sealed record ForecastPlan(string Currency, DateOnly Today, DateOnly To, IReadOnlyList<StartFigure> Starts, IReadOnlyList<Move> Moves, RateBook Book, IReadOnlyList<AssumptionDto> Assumptions);

/// <summary>
/// The forecast (ARCHITECTURE 16.3): the booked balance of the accounts plus what is coming, as the one generator of 14.4 gives it. Nothing here is stored. The starting figure is the <b>booked</b> balance, never an
/// available one that already holds the pending rows (they would count twice); an account whose only figure is an available one starts from it and its pending rows are left out, and the answer says so.
/// </summary>
public sealed class ForecastService(AccountStore accounts, BalanceStore balances, BookingStore bookings, ExpectedStore expected, RateStore rates, ReportCurrency report, TimeProvider time)
{
    public static readonly string[] Steps = ["day", "week", "month"];
    public const int MaxExtra = 20;

    private DateOnly Today => DateOnly.FromDateTime(time.GetLocalNow().DateTime);
    public DateOnly Cap => Today.AddDays(ForecastSeries.MaxYears * 365);

    /// <summary>The accounts that are liquid by default: current, savings, cash and wallet accounts that are active and counted in the net worth. A credit card is settled by a transfer from the current account (it would count twice); depots and loans are no cash.</summary>
    public static bool Liquid(Account a) => WealthSources.Counts(a) && a.Kind is "current" or "savings" or "cash" or "wallet";

    /// <summary>
    /// <paramref name="shared"/>: what a caller that asks several things of the same person at once has read already (the start page): the accounts, the report currency, the budgets and the rows that are coming. Without it
    /// the forecast reads them itself.
    /// </summary>
    public async Task<ForecastPlan> PlanAsync(Guid userId, ForecastQuery q, CancellationToken ct, ForecastShared? shared = null)
    {
        var today = Today;
        var to = q.To is { } t ? (t < today ? today : t > Cap ? Cap : t) : today.AddDays(90);
        var currency = q.Currency is null && shared is not null ? shared.Currency : await report.ResolveAsync(userId, q.Currency, ct);
        var all = shared?.Accounts ?? await accounts.AllAsync(userId, ct);
        var chosen = (q.Accounts is { } ids ? all.Where(a => ids.Contains(a.Id)) : all.Where(Liquid)).ToList();
        var chosenIds = chosen.Select(a => a.Id).ToArray();
        var assumptions = new List<AssumptionDto>();

        // the three reads do not depend on each other: each takes a connection of its own
        var booked = balances.BookedOnAsync(userId, chosenIds, today, ct);
        var rowsTask = shared?.Rows is { } known && q.Skip is null ? Task.FromResult(known) : expected.RowsAsync(userId, today, to, q.Skip is { } s ? new HashSet<Guid>(s) : null, ct, shared?.Budgets);
        var comingTask = shared?.Coming is { } given ? Task.FromResult(given) : bookings.ComingAsync(userId, chosenIds, today, ct);
        var starts = new List<StartFigure>();
        var availableOnly = new HashSet<Guid>();
        var bookedList = (await booked).ToLookup(b => b.AccountId);
        var unbooked = chosen.Where(a => !bookedList.Contains(a.Id)).ToList();
        var latest = unbooked.Count == 0 ? Enumerable.Empty<Balance>().ToLookup(b => b.AccountId) : (await balances.LatestDayAsync(userId, [.. unbooked.Select(a => a.Id)], ct)).ToLookup(b => b.AccountId);
        foreach (var a in chosen)
        {
            if (bookedList.Contains(a.Id))
            {
                foreach (var b in bookedList[a.Id].OrderBy(b => b.Currency, StringComparer.Ordinal)) starts.Add(new(a.Id, b.Amount, b.Currency, false));
                continue;
            }
            var current = CurrentBalance.Choose(latest[a.Id], a.Currency).PerCurrency;
            if (current.Count == 0) { assumptions.Add(new("account_no_balance", a.Id.ToString())); continue; }
            foreach (var b in current) starts.Add(new(a.Id, b.Amount, b.Currency, true));
            availableOnly.Add(a.Id);
            assumptions.Add(new("account_available_only", a.Id.ToString()));
        }

        var rows = await rowsTask;
        var moves = new List<Move>();
        // a contract with no account and a budget that covers accounts that are not chosen stay in, as the person's plan; the answer says so, and only when there is another account they could belong to
        var others = all.Any(a => a.IsActive && a.Kind is not ("depot" or "loan") && !chosenIds.Contains(a.Id));      // a depot and a loan account hold no spending
        foreach (var r in rows.Contracts)
        {
            if (r.AccountId is { } acc && !chosenIds.Contains(acc)) continue;
            if (r.AccountId is null && others && !assumptions.Any(a => a.Code == "unassigned_contracts")) assumptions.Add(new("unassigned_contracts", null));
            var lateIncome = r.Late && r.Amount > 0;      // a salary that did not arrive widens the band instead of being trusted
            if (lateIncome) assumptions.Add(new("late_income_not_trusted", r.RefId.ToString()));
            moves.Add(new(r.Source, r.RefId, r.Late ? today : r.Day, r.Label, r.Amount, r.Currency, r.Late, !lateIncome, true, null, r.AccountId));
        }
        foreach (var r in rows.Budgets)
        {
            var scope = rows.Scopes[r.RefId].Accounts;
            if (scope.Length > 0 && !scope.Any(chosenIds.Contains)) continue;
            if (others && (scope.Length == 0 || scope.Any(a => !chosenIds.Contains(a))) && !assumptions.Any(a => a.Code == "budget_other_accounts" && a.Ref == r.RefId.ToString()))
                assumptions.Add(new("budget_other_accounts", r.RefId.ToString(), r.Label));
            moves.Add(new(r.Source, r.RefId, r.Day, r.Label, r.Amount, r.Currency, false, true, false, r.PeriodStart, r.AccountId));
        }
        foreach (var c in await comingTask)
        {
            if (!chosenIds.Contains(c.AccountId) || c.Pending && availableOnly.Contains(c.AccountId)) continue;
            moves.Add(new(ExpectedGenerator.PendingSource, c.Id, c.Day is { } d && d > today ? d : today, c.Label, c.Amount, c.Currency, false, true, true, null, c.AccountId));
        }
        foreach (var (day, amount) in q.Extra ?? [])
            moves.Add(new("extra", Guid.Empty, day, "", amount, currency, false, true, true));

        var book = await rates.LoadAsync(starts.Select(x => x.Currency).Concat(moves.Select(m => m.Currency)).Append(currency), today, today, ct);
        return new(currency, today, to, starts, moves, book, assumptions);
    }

    public async Task<ForecastAnswer> ForecastAsync(Guid userId, ForecastQuery q, CancellationToken ct, ForecastShared? shared = null)
    {
        var plan = await PlanAsync(userId, q, ct, shared);
        var step = ForecastSeries.StepFor(plan.Today, plan.To, q.Step);
        var result = ForecastSeries.Run(plan.Today, plan.To, plan.Starts, plan.Moves, plan.Book, plan.Currency, step);
        string Text(decimal v) => MoneyJson.Text(new Derived(v, plan.Currency).Rounded);
        var start = plan.Starts.Select(s => new StartDto(s.AccountId, MoneyJson.Text(s.Amount), s.Currency, s.Available ? "available" : "booked")).ToList();
        return new(plan.Currency, Text(result.Start), plan.Today, plan.To, step, start, [.. result.Points.Select(p => new PointDto(p.Day, Text(p.Plan), Text(p.Fixed)))], new(result.Lowest.Day, Text(result.Lowest.Plan)),
            result.FirstNegative is { } n ? new(n.Day, Text(n.Plan)) : null, [.. result.Missing], plan.Assumptions);
    }

    /// <summary>
    /// The moves of <paramref name="day"/>, or, without one, of the first day that has any (the page opens on it): under the same accounts and scenario as the chart, and a horizon of at least that day. <c>Day</c> is
    /// null when nothing is coming.
    /// </summary>
    public async Task<(DateOnly? Day, List<DayMove> Moves)> DayAsync(Guid userId, DateOnly? day, ForecastQuery q, CancellationToken ct)
    {
        var plan = await PlanAsync(userId, day is { } d && d > (q.To ?? Today.AddDays(90)) ? q with { To = d } : q, ct);
        if ((day ?? ForecastSeries.FirstMoveDay(plan.Today, plan.To, plan.Moves)) is not { } chosen) return (null, []);
        return (chosen, [.. ForecastSeries.MovesOn(chosen, plan.Today, plan.Moves).OrderBy(m => m.Move.Source, StringComparer.Ordinal).ThenBy(m => m.Move.RefId)
            .Select(m => new DayMove(m.Move.Source, m.Move.RefId, m.Move.Label, MoneyJson.Text(m.Move.SpreadFrom is null ? m.Amount : new Derived(m.Amount, m.Move.Currency).Rounded), m.Move.Currency, m.Move.Late, m.Move.SpreadFrom is not null, m.Move.InPlan, m.Move.InFixed, m.Move.AccountId))]);
    }
}
