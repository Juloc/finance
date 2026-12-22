using Finance.Analysis;
using Finance.Budgets;
using Finance.Contracts;
using Finance.Expected;
using Finance.Forecast;
using Finance.Hints;
using Finance.Rates;
using Finance.Wealth;
using Finance.Accounts;
using Finance.Bookings;
using Finance.Categories;
using Base.Core;
using Finance.Depot;

namespace Finance.Start;

/// <summary><see cref="Incomplete"/>: a family of hints could not be worked out (16.10); the page says so and does not show the list as a whole one.</summary>
public sealed record StartHints(IReadOnlyList<Hint> Items, int Total, bool Incomplete);
/// <summary><see cref="Before30"/> is the figure of 30 days ago (a gap has none): the page shows the change only when both ends are complete.</summary>
public sealed record WealthTile(WealthToday Today, string? Before30, IReadOnlyList<string> Spark);
public sealed record AvailableTile(string Currency, string Now, string? EndOfMonth, DateOnly MonthEnd, IReadOnlyList<string> Missing, IReadOnlyList<AssumptionDto> Assumptions, bool Incomplete);
public sealed record MonthTile(PeriodDto Period, FigureDto Figures, FigureDto? Previous, ChangeDto? Change, IncompleteDto Incomplete);
public sealed record BudgetTile(Guid Id, string Name, string State, decimal Percent, string Left, string Currency);
public sealed record NextTile(string Source, Guid RefId, DateOnly Day, string Amount, string Currency, string Label, bool Late, DateOnly? CancelBy);

/// <summary>What the start page shows (ARCHITECTURE 16.4): <see cref="HasAccounts"/> false is the empty state; a tile with nothing to show is null, and <see cref="Failed"/> names a tile that could not be worked out (logged; the others are here). Every figure is the answer of the function that owns it, never a second sum.</summary>
public sealed record StartAnswer(bool HasAccounts, StartHints Hints, WealthTile? Wealth, AvailableTile? Available, MonthTile? ThisMonth, IReadOnlyList<BudgetTile> Budgets, IReadOnlyList<NextTile> Next, IReadOnlyList<string> Failed);

/// <summary>
/// The five tiles and the hints in one call (ARCHITECTURE 16.4), so the page costs one round trip. Each part is the function of its own module, and <b>what two parts need is read once</b> and handed to both (16.10): the budgets
/// (four reads of every counted row before), the accounts, the report currency, what counts toward the net worth. The parts that do not wait for each other run side by side, each on a connection of its own.
/// <b>A part that fails does not take the page with it:</b> its tile is null, <see cref="StartAnswer.Failed"/> names it and the log has the kind of failure.
/// </summary>
public sealed class StartService(AccountStore accounts, ReportCurrency report, WealthService wealth, WealthSources wealthSources, ForecastService forecast, AnalysisService analysis, BudgetStore budgets, ExpectedStore expected,
    BookingStore bookings, CategoryStore categories, ContractStore contracts, HintService hints, DepotService depots, TimeProvider time, ILogger<StartService> log)
{
    public const int ShownHints = 10, ShownBudgets = 3, ShownNext = 10, NextDays = 364;

    public async Task<StartAnswer> AnswerAsync(Guid userId, CancellationToken ct)
    {
        var today = DateOnly.FromDateTime(time.GetLocalNow().DateTime);
        var all = await accounts.AllAsync(userId, ct);
        if (all.Count == 0)
        {
            var list = await hints.AllAsync(userId, ct);
            return new(false, new([], list.Items.Count, list.Incomplete), null, null, null, [], [], []);
        }
        var currency = await report.ResolveAsync(userId, null, ct);
        var failed = new List<string>();
        async Task<T?> Part<T>(string name, Func<Task<T>> run) where T : class?
        {
            try { return await run(); }
            catch (Exception e) when (e is not OperationCanceledException)
            {
                lock (failed) failed.Add(name);
                log.LogWarning("The part {Part} of the start page could not be worked out: {Kind}", name, e.GetType().Name);
                return null;
            }
        }

        // what several parts need, read side by side
        var heldTask = all.Any(a => a.Kind == "depot") ? depots.ReadAsync(userId, ct) : Task.FromResult<DepotHoldings>(null!);
        async Task<List<SourceValue>> SourcesAsync() => await wealthSources.TodayAsync(userId, ct, await heldTask);
        var (snapshotTask, comingTask, sourcesTask, savingsTask) = (budgets.SnapshotAsync(userId, today, today.AddDays(NextDays), ct), bookings.ComingAsync(userId, [.. all.Select(a => a.Id)], today, ct),
            SourcesAsync(), categories.SavingsIdsAsync(userId, ct));
        var snapshot = await Part("budgets", () => snapshotTask);
        var rowsTask = snapshot is null ? Task.FromResult<ExpectedRows?>(null) : Part("expected", async () => await expected.RowsAsync(userId, today, today.AddDays(NextDays), null, ct, snapshot));
        var sources = await Part("wealth", async () => (IReadOnlyList<SourceValue>)await sourcesTask);
        var savings = await Part("month", async () => (await savingsTask).ToArray());
        var budgetRows = snapshot is null ? null : await Part("budgets", () => Task.FromResult(budgets.Statuses(snapshot)));
        var coming = await Part("expected", () => comingTask);
        var expectedRows = await rowsTask;

        // one forecast serves the hint (the next 90 days) and the tile (to the end of the month, which lies inside them)
        var forecastTask = snapshot is null || coming is null ? Task.FromResult<ForecastAnswer?>(null)
            : Part("forecast", () => forecast.ForecastAsync(userId, new(today.AddDays(HintRules.ForecastDays), null, null, null, "day", null), ct, new(all, currency, snapshot, coming, expectedRows)));
        var hintsTask = Part("hints", () => hints.AllAsync(userId, ct, new(forecastTask, budgetRows ?? [], currency, all, sources ?? [], savings ?? [])));
        var wealthTask = sources is null ? Task.FromResult<WealthTile?>(null) : Part("wealth", async () => await WealthTileAsync(userId, today, currency, sources, await heldTask, ct));
        var monthTask = savings is null ? Task.FromResult<MonthTile?>(null) : Part("month", async () =>
        {
            var month = await analysis.MonthFiguresAsync(userId, ct, currency, savings);
            return month.Figures.Income.Amount != "0" || month.Figures.Spending.Amount != "0" || month.Previous is { } p && (p.Income.Amount != "0" || p.Spending.Amount != "0")
                ? new MonthTile(month.Period, month.Figures, month.Previous, month.Change, month.Incomplete) : null;
        });
        var nextTask = expectedRows is null || coming is null ? Task.FromResult<List<NextTile>?>(null) : Part("next", () => NextAsync(userId, today, expectedRows, coming, ct));
        await Task.WhenAll(forecastTask, hintsTask, wealthTask, monthTask, nextTask);

        var f = await forecastTask;
        var monthEnd = new DateOnly(today.Year, today.Month, 1).AddMonths(1).AddDays(-1);
        var available = f is null || f.Start.Count == 0 ? null : new AvailableTile(f.Currency, f.StartTotal, f.Points.FirstOrDefault(p => p.Day == monthEnd)?.Plan, monthEnd, f.Missing, f.Assumptions, f.Missing.Count > 0);
        var budgetTiles = (budgetRows ?? []).Where(b => b.IsActive && b.State is "near" or "over").OrderBy(b => b.State == "over" ? 0 : 1).ThenByDescending(b => b.Percent).Take(ShownBudgets)
            .Select(b => new BudgetTile(b.Id, b.Name, b.State, b.Percent, b.Left, b.Currency)).ToList();
        var shown = await hintsTask;
        return new(true, new([.. (shown?.Items ?? []).Take(ShownHints)], shown?.Items.Count ?? 0, shown is null || shown.Incomplete), await wealthTask, available, await monthTask, budgetTiles, await nextTask ?? [], [.. failed.Distinct()]);
    }

    /// <summary>The net worth today (from the sources the caller read) and its figure of 30 days ago with a sparkline of 90 days from the history, which holds today's figure itself as its last point.</summary>
    private async Task<WealthTile?> WealthTileAsync(Guid userId, DateOnly today, string currency, IReadOnlyList<SourceValue> sources, DepotHoldings? held, CancellationToken ct)
    {
        var now = await wealth.TodayAsync(userId, currency, ct, sources);
        if (now.Parts.Count == 0) return null;
        var points = (await wealth.HistoryAsync(userId, today.AddDays(-90), today, "day", currency, false, ct, sources, held)).Points;
        var thirty = points.FirstOrDefault(p => p.Day == today.AddDays(-30))?.Total;
        return new(now, now.Total.Complete ? thirty : null, [.. points.Where((p, i) => p.Total is not null && (i % 3 == 0 || i == points.Count - 1)).Select(p => p.Total!)]);
    }

    /// <summary>The next five rows of what is coming (14.4), from the rows the forecast reads too: the future-dated bookings (a pending payment already happened: it is a latest booking), the contracts' payments (the late ones first) and the rest of each budget, a year ahead.</summary>
    private async Task<List<NextTile>> NextAsync(Guid userId, DateOnly today, ExpectedRows rows, List<BookingStore.Coming> coming, CancellationToken ct)
    {
        var last = today.AddDays(NextDays);
        var cancelBy = (await contracts.ListAsync(userId, null, ct)).Where(c => c.CancelBy is { } d && HintRules.DeadlineSoon(d, today)).ToDictionary(c => c.Id, c => c.CancelBy);
        return [.. rows.Contracts.Concat(rows.Budgets).Where(r => r.Day <= last)
            .Select(r => (r.Day, Rank: ExpectedGenerator.Rank(r.Source), Id: r.RefId, Tile: new NextTile(r.Source, r.RefId, r.Day, MoneyJson.Text(r.Amount), r.Currency, r.Label, r.Late, r.Source == ExpectedGenerator.ContractSource ? cancelBy.GetValueOrDefault(r.RefId) : null)))
            .Concat(coming.Where(c => !c.Pending && c.Day is { } d && d >= today && d <= last).Select(c => (Day: c.Day!.Value, Rank: ExpectedGenerator.Rank(ExpectedGenerator.PendingSource), Id: c.Id,
                Tile: new NextTile(ExpectedGenerator.PendingSource, c.Id, c.Day!.Value, MoneyJson.Text(c.Amount), c.Currency, c.Label, false, null))))
            .OrderBy(r => r.Day).ThenBy(r => r.Rank).ThenBy(r => r.Id).Take(ShownNext).Select(r => r.Tile)];
    }
}
