using Finance.Accounts;
using Finance.Balances;
using Finance.Bookings;
using Finance.Expected;
using Finance.Rates;
using Finance.Wealth;

namespace Finance.Forecast;

/// <summary>What the person asks of the forecast: the horizon, the accounts (none means the liquid ones), the contracts to leave out and the one-off payments (in the report currency): scenarios live in the request, never in the database.</summary>
public sealed record ForecastQuery(DateOnly? To, Guid[]? Accounts, Guid[]? Skip, IReadOnlyList<(DateOnly Day, decimal Amount)>? Extra, string? Step, string? Currency);

public sealed record StartDto(Guid AccountId, string Amount, string Currency, string Kind);
public sealed record PointDto(DateOnly Day, string Plan, string Fixed);
public sealed record LowestDto(DateOnly Day, string Plan);
public sealed record AssumptionDto(string Code, string? Ref);
public sealed record ForecastAnswer(string Currency, string StartTotal, DateOnly From, DateOnly To, string Step, IReadOnlyList<StartDto> Start, IReadOnlyList<PointDto> Points, LowestDto Lowest, LowestDto? FirstNegative,
    IReadOnlyList<string> Missing, IReadOnlyList<AssumptionDto> Assumptions);
public sealed record DayMove(string Source, Guid RefId, string Label, string Amount, string Currency, bool Late, bool Spread, bool InPlan, bool InFixed, Guid? AccountId);

/// <summary>The inputs of one forecast, worked out once: both the series and the moves of a day are made from the same.</summary>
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

    public async Task<ForecastPlan> PlanAsync(Guid userId, ForecastQuery q, CancellationToken ct)
    {
        var today = Today;
        var to = q.To is { } t ? (t < today ? today : t > Cap ? Cap : t) : today.AddDays(90);
        var currency = await report.ResolveAsync(userId, q.Currency, ct);
        var all = await accounts.AllAsync(userId, ct);
        var chosen = (q.Accounts is { } ids ? all.Where(a => ids.Contains(a.Id)) : all.Where(Liquid)).ToList();
        var chosenIds = chosen.Select(a => a.Id).ToArray();
        var assumptions = new List<AssumptionDto>();

        var anchorList = await balances.BookedAnchorsAsync(userId, chosenIds, ct);
        var anchors = anchorList.ToLookup(b => (b.AccountId, b.Currency));
        // a balance of today needs the booked rows only from the oldest of the newest figures on: the walk's differences cancel everything before
        var since = anchorList.Count == 0 ? (DateOnly?)null : anchorList.GroupBy(b => (b.AccountId, b.Currency)).Min(g => g.Max(b => b.AsOf));
        var sums = (await bookings.DailySumsAllAsync(userId, chosenIds, ct, since)).ToLookup(s => (s.AccountId, s.Currency));
        var latest = (await balances.LatestDayAsync(userId, chosenIds, ct)).ToLookup(b => b.AccountId);
        var (starts, availableOnly) = (new List<StartFigure>(), new HashSet<Guid>());
        foreach (var a in chosen)
        {
            var booked = anchors.Where(g => g.Key.AccountId == a.Id).Select(g => g.Key.Currency).Order(StringComparer.Ordinal).ToList();
            foreach (var c in booked)
                if (new BalanceWalk(anchors[(a.Id, c)].Select(b => (b.AsOf, b.Amount)), sums[(a.Id, c)].Select(s => (s.Day, s.Sum))).At(today) is { } v) starts.Add(new(a.Id, v, c, false));
            if (booked.Count > 0) continue;
            var current = CurrentBalance.Choose(latest[a.Id], a.Currency).PerCurrency;
            if (current.Count == 0) { assumptions.Add(new("account_no_balance", a.Id.ToString())); continue; }
            foreach (var b in current) starts.Add(new(a.Id, b.Amount, b.Currency, true));
            availableOnly.Add(a.Id);
            assumptions.Add(new("account_available_only", a.Id.ToString()));
        }

        var rows = await expected.RowsAsync(userId, today, to.AddDays(366) < Cap ? to.AddDays(366) : Cap, q.Skip is { } s ? new HashSet<Guid>(s) : null, ct);
        var moves = new List<Move>();
        foreach (var r in rows.Contracts)
        {
            if (r.AccountId is { } acc && !chosenIds.Contains(acc)) continue;
            var lateIncome = r.Late && r.Amount > 0;      // a salary that did not arrive widens the band instead of being trusted
            if (lateIncome) assumptions.Add(new("late_income_not_trusted", r.RefId.ToString()));
            moves.Add(new(r.Source, r.RefId, r.Late ? today : r.Day, r.Label, r.Amount, r.Currency, r.Late, !lateIncome, true, null, r.AccountId));
        }
        foreach (var r in rows.Budgets)
            if (rows.Scopes[r.RefId].Accounts is { Length: > 0 } scope ? scope.Any(chosenIds.Contains) : true)
                moves.Add(new(r.Source, r.RefId, r.Day, r.Label, r.Amount, r.Currency, false, true, false, r.PeriodStart, r.AccountId));
        foreach (var c in await bookings.ComingAsync(userId, chosenIds, today, ct))
        {
            if (c.Pending && availableOnly.Contains(c.AccountId)) continue;
            moves.Add(new(ExpectedGenerator.PendingSource, c.Id, c.Day is { } d && d > today ? d : today, c.Label, c.Amount, c.Currency, false, true, true, null, c.AccountId));
        }
        foreach (var (day, amount) in q.Extra ?? [])
            moves.Add(new("extra", Guid.Empty, day, "", amount, currency, false, true, true));

        var book = await rates.LoadAsync(starts.Select(x => x.Currency).Concat(moves.Select(m => m.Currency)).Append(currency), today, today, ct);
        return new(currency, today, to, starts, moves, book, assumptions);
    }

    public async Task<ForecastAnswer> ForecastAsync(Guid userId, ForecastQuery q, CancellationToken ct)
    {
        var plan = await PlanAsync(userId, q, ct);
        var step = ForecastSeries.StepFor(plan.Today, plan.To, q.Step);
        var result = ForecastSeries.Run(plan.Today, plan.To, plan.Starts, plan.Moves, plan.Book, plan.Currency, step);
        string Text(decimal v) => MoneyJson.Text(new Derived(v, plan.Currency).Rounded);
        var start = plan.Starts.Select(s => new StartDto(s.AccountId, MoneyJson.Text(s.Amount), s.Currency, s.Available ? "available" : "booked")).ToList();
        return new(plan.Currency, Text(result.Start), plan.Today, plan.To, step, start, [.. result.Points.Select(p => new PointDto(p.Day, Text(p.Plan), Text(p.Fixed)))], new(result.Lowest.Day, Text(result.Lowest.Plan)),
            result.FirstNegative is { } n ? new(n.Day, Text(n.Plan)) : null, [.. result.Missing], plan.Assumptions);
    }

    public async Task<List<DayMove>> DayAsync(Guid userId, DateOnly day, ForecastQuery q, CancellationToken ct)
    {
        var plan = await PlanAsync(userId, q, ct);
        return [.. ForecastSeries.MovesOn(day, plan.Today, plan.Moves).OrderBy(m => m.Move.Source, StringComparer.Ordinal).ThenBy(m => m.Move.RefId)
            .Select(m => new DayMove(m.Move.Source, m.Move.RefId, m.Move.Label, MoneyJson.Text(m.Move.SpreadFrom is null ? m.Amount : new Derived(m.Amount, m.Move.Currency).Rounded), m.Move.Currency, m.Move.Late, m.Move.SpreadFrom is not null, m.Move.InPlan, m.Move.InFixed, m.Move.AccountId))];
    }
}
