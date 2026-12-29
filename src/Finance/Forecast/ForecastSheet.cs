using Base.Data;
using Finance.Accounts;
using Finance.Balances;
using Finance.Budgets;
using Finance.Contracts;
using Finance.Expected;
using Finance.Goals;
using Finance.Rates;
using Finance.Transfers;

namespace Finance.Forecast;

/// <summary>What the plan reads beside the forecast when the page asks for it (in the same trips), and the address it asks with.</summary>
internal sealed class ForecastGathered(ForecastAddress address)
{
    public ForecastAddress Address { get; } = address;
    public DateOnly From { get; set; }
    public DateOnly Until { get; set; }
    public DateOnly? Salary { get; set; }
    public Guid[] Chosen { get; set; } = [];
    public IReadOnlyList<ExpectedContract> Contracts { get; set; } = [];
    public ExpectedRows Rows { get; set; } = null!;
    /// <summary>Set when the address names accounts: each budget counts with their part.</summary>
    public IReadOnlyDictionary<Guid, IReadOnlyList<BudgetShare>>? Shares { get; set; }
    public IReadOnlyList<PlanFigures> Plans { get; set; } = [];
    public IReadOnlyList<HistoryRow> History { get; set; } = [];
    public SqlBatch.Rows<SavingsGoals.Raw>? GoalRows { get; set; }
    public SqlBatch.Rows<Balance>? Figures { get; set; }
    public SqlBatch.Rows<(Guid Account, string Currency, DateOnly Day, decimal Sum)>? Sums { get; set; }
}

/// <summary>One payment of a day, for the pointer and the signs. <see cref="Spread"/>: a share of a budget or of a habit, which has no day of its own. <see cref="Special"/>: it does not come every month.</summary>
public sealed record PictureEvent(DateOnly Day, string Kind, string Id, string Label, decimal Amount, bool Special = false, bool Rent = false, string? Icon = null, int? Color = null, bool Spread = false);

/// <summary>What the page of the forecast shows (<see cref="ForecastService.SheetAsync"/>).</summary>
/// <param name="Before">The picture without what is played through, when something is.</param>
public sealed record ForecastSheet(ForecastAddress Address, string Currency, DateOnly Today, DateOnly To, decimal Start, decimal End, ForecastPicture Picture, ForecastPicture? Before, decimal? EndBefore, IReadOnlyList<PlayGroup> Groups,
    IReadOnlyList<PictureEvent> Events, DateOnly? Salary, bool Band, IReadOnlyList<string> Missing, IReadOnlyList<AssumptionDto> Assumptions, IReadOnlyList<ForecastAccount> Accounts, bool Empty)
{
    /// <summary>Set when the address names exactly one account.</summary>
    public AccountAhead? Ahead { get; init; }

    /// <summary>The sheet from the plan and what was read beside it, pure.</summary>
    internal static ForecastSheet Make(ForecastPlan plan, ForecastGathered page, DateOnly cap)
    {
        var (a, today, to, book, currency) = (page.Address, plan.Today, plan.To, plan.Book, plan.Currency);
        var goals = page.GoalRows!.Items.Select(g => (Raw: g, SavingsGoals.Row(g, today).PerMonth)).Where(g => g.PerMonth is not null).ToList();
        var saving = goals.SelectMany(g => ForecastPlay.Goal(g.Raw.Id, g.Raw.Name, ForecastPlay.Figure(g.PerMonth!) ?? 0, g.Raw.Currency, g.Raw.Due!.Value, today, to)).ToList();
        var months = (to.DayNumber - today.DayNumber + 1) / (decimal)ForecastMath.BlockDays;
        var budgets = a.Amounts is null ? plan.Moves.Where(m => m.Source == ExpectedGenerator.BudgetSource) : ForecastService.BudgetsWith(page, today);
        List<Move> moves = [.. plan.Moves.Where(m => m.Source != ExpectedGenerator.BudgetSource && !m.Internal).Concat(saving).Select(m => ForecastPlay.With(a, m, m.Source == ForecastSeries.BehaviourSource ? months : 1)), .. budgets, .. ForecastPlay.Extras(a, today, cap, currency)];
        var counted = moves.Where(m => ForecastPlay.Counts(a, m)).ToList();
        SeriesResult Run(IReadOnlyList<Move> of) => ForecastSeries.Run(today, to, plan.Starts, of, book, currency, "day", of.Any(m => m.Source == ForecastSeries.BehaviourSource) ? plan.Behaviour : null);

        var past = Past(page, book, currency, today);
        var monthly = past.Count + (to.DayNumber - today.DayNumber + 1) > ForecastPicture.DayLimit;
        ForecastPicture Draw(SeriesResult r) => new(Days(a.Hides("past") ? [] : past, r), today, monthly);
        var played = Run(counted);
        var alone = Finance.Accounts.AccountStore.Alone(plan.All);
        var before = a.Changed ? Run(plan.Moves) : null;
        var end = played.Points[^1].Plan;
        return new(a, currency, today, to, played.Start, end, Draw(played), before is null ? null : Draw(before), before?.Points[^1].Plan,
            ForecastPlay.Groups(a, Items(plan, page, goals, today), moves, today, to, book, currency, played.Start, end), Payments(page, counted, book, currency, today, to), page.Salary, plan.Behaviour is { Any: true } && counted.Any(m => m.Source == ForecastSeries.BehaviourSource),
            [.. played.Missing], plan.Assumptions, [.. plan.All.Select(x => new ForecastAccount(x.Id, alone(x), x.Kind, AccountCounting.InForecast(x), x.IsActive))], plan.Starts.Count == 0);
    }

    /// <summary>The days of the picture: the past, today with the figure the accounts have, and the days to come. What the forecast counts today (a noted booking, a late payment) has not happened yet, so it moves the line from tomorrow on.</summary>
    internal static List<DayFigure> Days(IReadOnlyList<DayFigure> past, SeriesResult r) =>
        [.. past, new(r.Points[0].Day, r.Start, r.Start, r.Start), .. r.Points.Skip(1).Select(p => new DayFigure(p.Day, p.Plan, p.Low, p.High))];

    /// <summary>The balance of the accounts together at the end of every day before today, from the first day any of them has one (none: an empty past). Before its own first day an account counts with what it held then (BalanceWalk.Opening), so the line does not jump where an account begins to be known; a currency without a rate is left out, as in the forecast.</summary>
    private static List<DayFigure> Past(ForecastGathered page, RateBook book, string currency, DateOnly today)
    {
        var sums = page.Sums!.Items.ToLookup(s => (s.Account, s.Currency), s => (s.Day, s.Sum));
        var walks = page.Figures!.Items.GroupBy(b => (b.AccountId, b.Currency)).Select(g =>
        {
            // an available figure already holds the noted bookings: an account that has booked figures is walked from those alone
            var booked = g.Where(b => BalanceStore.BookedTypes.Contains(b.Type)).ToList();
            var anchors = (booked.Count > 0 ? booked : [.. g]).GroupBy(b => b.AsOf).Select(d => (d.Key, CurrentBalance.Choose(d, g.Key.Currency).Headline!.Amount));
            return (g.Key.Currency, Walk: new BalanceWalk(anchors, sums[(g.Key.AccountId, g.Key.Currency)]));
        }).ToList();
        var days = new List<DayFigure>();
        if (walks.Min(w => w.Walk.FirstDay) is not { } known) return days;
        for (var day = known > page.From ? known : page.From; day < today; day = day.AddDays(1))
        {
            decimal? all = null;
            foreach (var (cur, walk) in walks) if ((walk.At(day) ?? walk.Opening) is { } amount && book.Convert(amount, cur, currency, today).Value is { } v) all = (all ?? 0) + v.Amount;
            if (all is { } sum) days.Add(new(day, sum, sum, sum)); else if (days.Count > 0) days.Clear();      // a day without any figure ends what is known: the picture never has a gap
        }
        return days;
    }

    private static List<PlayItem> Items(ForecastPlan plan, ForecastGathered page, List<(SavingsGoals.Raw Raw, string? PerMonth)> goals, DateOnly today)
    {
        var a = page.Address;
        var items = new List<PlayItem>();
        void Add(string id, string name, decimal was, string currency, bool income, DateOnly day, Func<PlayItem, PlayItem>? more = null)
        {
            var item = new PlayItem(id, name, !a.IsOff(id), ForecastPlay.Amount(a, id) ?? was, was, currency, income, day);
            items.Add(more is null ? item : more(item));
        }
        foreach (var m in plan.Moves.Where(m => m.Source == ExpectedGenerator.PendingSource).OrderBy(m => m.Day)) Add(ForecastPlay.Id(m), m.Label, Math.Abs(m.Amount), m.Currency, m.Amount > 0, m.Day);
        var next = plan.Moves.Where(m => m.Source == ExpectedGenerator.ContractSource).GroupBy(m => m.RefId).ToDictionary(g => g.Key, g => g.OrderBy(m => m.Late).ThenBy(m => m.Day).First());
        foreach (var c in page.Contracts.OrderByDescending(c => c.Amount))
            if (next.TryGetValue(c.Id, out var m)) Add(c.Id.ToString("D"), c.Name, c.Amount, c.Currency, c.Direction == "income", m.Day, i => i with { Cycle = c.Cycle, Interval = c.Interval, Late = m.Late && !m.InPlan, PerMonth = ContractCycle.PerMonth(i.Figure, c.Cycle, c.Interval) });
        foreach (var p in page.Plans.OrderByDescending(p => p.Plan.Amount))
        {
            var share = page.Shares is { } shares ? BudgetShares.Together(shares[p.Plan.Id], page.Chosen) : 1;
            var percent = (int)decimal.Round(share * 100, 0, MidpointRounding.AwayFromZero);
            Add(p.Plan.Id.ToString("D"), p.Plan.Name, p.Plan.Amount, p.Plan.Currency, false, today, i => i with { Left = p.Effective + i.Figure - i.Was - p.Spent, PerMonth = p.Plan.Cycle.PerMonth(i.Figure) * share, Share = percent < 100 ? percent : null });
        }
        if (plan.Behaviour is { Any: true } b)
        {
            if (b.SpendPerDay != 0) Add(ForecastPlay.Spend, "", decimal.Round(b.SpendPerDay * ForecastMath.BlockDays, 2), plan.Currency, false, today, i => i with { PerMonth = i.Figure });
            if (b.IncomePerDay != 0) Add(ForecastPlay.Income, "", decimal.Round(b.IncomePerDay * ForecastMath.BlockDays, 2), plan.Currency, true, today, i => i with { PerMonth = i.Figure });
        }
        foreach (var (raw, perMonth) in goals) Add(raw.Id.ToString("D"), raw.Name, ForecastPlay.Figure(perMonth!) ?? 0, raw.Currency, false, today, i => i with { Until = raw.Due, PerMonth = i.Figure });
        foreach (var m in plan.Moves.Where(m => m.Source == ExpectedGenerator.PlannedSource).OrderBy(m => m.Day)) Add(ForecastPlay.Id(m), m.Label, Math.Abs(m.Amount), m.Currency, m.Amount > 0, m.Day, i => i with { Planned = true });
        foreach (var m in plan.Moves.Where(m => m.Source == ExpectedGenerator.CardSource).GroupBy(m => m.RefId).Select(g => g.MinBy(m => m.Day)!)) Add(ForecastPlay.Id(m), m.Label, Math.Abs(m.Amount), m.Currency, false, m.Day, i => i with { Card = true });
        // planned transfers that leave or reach the accounts looked at: what the next run moves
        foreach (var g in plan.Moves.Where(m => m.Source == TransferOutlook.Source && !m.Internal).GroupBy(m => m.RefId))
        {
            var first = g.Where(m => m.Day == g.Min(x => x.Day)).ToList();
            var sum = first.Sum(m => m.Amount);
            Add(ForecastPlay.Id(first[0]), first[0].Label, Math.Abs(sum), first[0].Currency, sum > 0, first[0].Day);
        }
        foreach (var m in ForecastPlay.Extras(a, today, DateOnly.MaxValue, plan.Currency))
            items.Add(new(ForecastPlay.Id(m), m.Label, ForecastPlay.Counts(a with { Off = null }, m), Math.Abs(m.Amount), Math.Abs(m.Amount), m.Currency, m.Amount > 0, m.Day));
        return items;
    }

    /// <summary>The largest months without a payment of the same name that still make it a special one.</summary>
    private const int SpecialMonths = 2;

    /// <summary>What was paid and what is expected, with its day: the past from the bookings that count, the future from the moves that are counted in.</summary>
    private static List<PictureEvent> Payments(ForecastGathered page, IReadOnlyList<Move> counted, RateBook book, string currency, DateOnly today, DateOnly to)
    {
        var seen = page.History.GroupBy(h => h.Label, StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.Select(h => (h.Day.Year, h.Day.Month)).Distinct().Count(), StringComparer.OrdinalIgnoreCase);
        var contracts = page.Contracts.ToDictionary(c => c.Id);
        var events = new List<PictureEvent>();
        foreach (var h in page.History.Where(h => h.Day >= page.From))
            if (book.Convert(h.Amount, h.Currency, currency, today).Value is { } v)
                events.Add(new(h.Day, "", "", h.Label, v.Amount, h.CategoryKey != "income.salary" && seen[h.Label] <= SpecialMonths, h.CategoryKey == "housing.rent", h.Icon, h.Color));
        foreach (var m in counted)
        {
            var day = m.Day <= today ? today.AddDays(1) : m.Day;
            var kind = ForecastPlay.Kind(m);
            if (m.SpreadFrom is { } from)
            {
                // a share a day: what it takes in each month, for a picture that speaks of months
                var (first, last) = (from < today ? today : from, m.Day > to ? to : m.Day);
                var all = ForecastPlay.InSpan(m, today, to, book, currency) / Math.Max(1, last.DayNumber - first.DayNumber + 1);
                for (var start = first; start <= last && all != 0;)
                {
                    var end = new DateOnly(start.Year, start.Month, 1).AddMonths(1).AddDays(-1) is var close && close > last ? last : close;
                    events.Add(new(end <= today && end < to ? today.AddDays(1) : end, kind, ForecastPlay.Id(m), m.Label, all * (end.DayNumber - start.DayNumber + 1), Spread: true));
                    start = end.AddDays(1);
                }
                continue;
            }
            if (!m.InPlan || day > to || book.Convert(m.Amount, m.Currency, currency, today).Value is not { } v) continue;
            var often = contracts.GetValueOrDefault(m.RefId) is { } c ? c.Cycle is "weekly" or "monthly" && c.Interval == 1 : kind is ForecastPlay.Noted && seen.GetValueOrDefault(m.Label) > SpecialMonths;
            events.Add(new(day, kind, ForecastPlay.Id(m), m.Label, v.Amount, !often && kind != ForecastPlay.Salary));
        }
        return events;
    }
}
