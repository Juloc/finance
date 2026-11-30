using Finance.Analysis;
using Finance.Budgets;
using Finance.Contracts;
using Finance.Expected;
using Finance.Forecast;
using Finance.Hints;
using Finance.Rates;
using Finance.Wealth;
using Finance.Accounts;
using Base.Core;

namespace Finance.Start;

public sealed record StartHints(IReadOnlyList<Hint> Items, int Total);
/// <summary><see cref="Before30"/> is the figure of 30 days ago (a gap has none): the page shows the change only when both ends are complete.</summary>
public sealed record WealthTile(WealthToday Today, string? Before30, IReadOnlyList<string> Spark);
public sealed record AvailableTile(string Currency, string Now, string? EndOfMonth, DateOnly MonthEnd, IReadOnlyList<string> Missing, IReadOnlyList<AssumptionDto> Assumptions, bool Incomplete);
public sealed record MonthTile(PeriodDto Period, FigureDto Figures, FigureDto? Previous, ChangeDto? Change, IncompleteDto Incomplete);
public sealed record BudgetTile(Guid Id, string Name, string State, decimal Percent, string Left, string Currency);
public sealed record NextTile(string Source, Guid RefId, DateOnly Day, string Amount, string Currency, string Label, bool Late, DateOnly? CancelBy);

/// <summary>What the start page shows (ARCHITECTURE 16.4): <see cref="HasAccounts"/> false is the empty state; a tile with nothing to show is null. Every figure is the answer of the function that owns it, never a second sum.</summary>
public sealed record StartAnswer(bool HasAccounts, StartHints Hints, WealthTile? Wealth, AvailableTile? Available, MonthTile? ThisMonth, IReadOnlyList<BudgetTile> Budgets, IReadOnlyList<NextTile> Next);

/// <summary>The five tiles and the hints in one call (ARCHITECTURE 16.4), so the page costs one round trip. Each part is the function of its own module.</summary>
public sealed class StartService(AccountStore accounts, WealthService wealth, ForecastService forecast, AnalysisService analysis, BudgetStore budgets, ExpectedStore expected, ContractStore contracts, HintService hints, TimeProvider time)
{
    public const int ShownHints = 5, ShownBudgets = 3, ShownNext = 5;

    public async Task<StartAnswer> AnswerAsync(Guid userId, CancellationToken ct)
    {
        var today = DateOnly.FromDateTime(time.GetLocalNow().DateTime);
        if ((await accounts.AllAsync(userId, ct)).Count == 0) return new(false, new([], (await hints.AllAsync(userId, ct)).Count), null, null, null, [], []);
        // one forecast serves the hint (the next 90 days) and the tile (to the end of the month, which lies inside them)
        var f = await forecast.ForecastAsync(userId, new(today.AddDays(HintRules.ForecastDays), null, null, null, "day", null), ct);
        var all = await hints.AllAsync(userId, ct, f);

        var now = await wealth.TodayAsync(userId, null, ct);
        WealthTile? wealthTile = null;
        if (now.Parts.Count > 0)
        {
            var history = await wealth.HistoryAsync(userId, today.AddDays(-90), today, "day", null, false, ct);
            var points = history.Points;
            var thirty = points.FirstOrDefault(p => p.Day == today.AddDays(-30))?.Total;
            wealthTile = new(now, now.Total.Complete ? thirty : null, [.. points.Where((p, i) => p.Total is not null && (i % 3 == 0 || i == points.Count - 1)).Select(p => p.Total!)]);
        }

        var monthEnd = new DateOnly(today.Year, today.Month, 1).AddMonths(1).AddDays(-1);
        var available = f.Start.Count == 0 ? null : new AvailableTile(f.Currency, f.StartTotal, f.Points.FirstOrDefault(p => p.Day == monthEnd)?.Plan, monthEnd, f.Missing, f.Assumptions, f.Missing.Count > 0);

        var month = await analysis.MonthFiguresAsync(userId, ct);
        var monthTile = (month.Figures.Income.Amount != "0" || month.Figures.Spending.Amount != "0" || month.Previous is { } p && (p.Income.Amount != "0" || p.Spending.Amount != "0"))
            ? new MonthTile(month.Period, month.Figures, month.Previous, month.Change, month.Incomplete) : null;

        var budgetTiles = (await budgets.ListAsync(userId, null, ct)).Where(b => b.IsActive && b.State is "near" or "over").OrderBy(b => b.State == "over" ? 0 : 1).ThenByDescending(b => b.Percent).Take(ShownBudgets)
            .Select(b => new BudgetTile(b.Id, b.Name, b.State, b.Percent, b.Left, b.Currency)).ToList();

        var cancelBy = (await contracts.ListAsync(userId, null, ct)).Where(c => c.CancelBy is { } d && HintRules.DeadlineSoon(d, today)).ToDictionary(c => c.Id, c => c.CancelBy);
        var ahead = await expected.AheadAsync(userId, null, new(), new(ShownNext, null), ct);
        var next = ahead.Items.Select(r => new NextTile(r.Source, r.RefId, r.Day, r.Amount, r.Currency, r.Label, r.Late, r.Source == ExpectedGenerator.ContractSource ? cancelBy.GetValueOrDefault(r.RefId) : null)).ToList();

        return new(true, new([.. all.Take(ShownHints)], all.Count), wealthTile, available, monthTile, budgetTiles, next);
    }
}
