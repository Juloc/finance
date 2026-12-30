using System.Globalization;
using System.Text.Json;
using Base.Data;
using Finance.Accounts;
using Finance.Analysis;
using Finance.Balances;
using Finance.Bookings;
using Finance.Budgets;
using Finance.Categories;
using Finance.Pages;
using IconSprite = Base.Ui.IconSprite;
using Finance.Contracts;
using Finance.Depot;
using Finance.Expected;
using Finance.Forecast;
using Finance.Goals;
using Finance.Hints;
using Finance.Loans;
using Finance.Rates;
using Finance.Transfers;
using Finance.Wealth;
using Npgsql;

namespace Finance.Start;

/// <summary><see cref="Incomplete"/>: a family of hints could not be worked out (16.10); the page says so and does not show the list as a whole one.</summary>
public sealed record StartHints(IReadOnlyList<Hint> Items, int Total, bool Incomplete);
/// <summary><see cref="Before30"/> is the figure of 30 days ago (a gap has none): the page shows the change only when both ends are complete.</summary>
public sealed record WealthTile(WealthToday Today, string? Before30, IReadOnlyList<string> Spark);
public sealed record AvailableTile(string Currency, string Now, string? EndOfMonth, DateOnly MonthEnd, IReadOnlyList<string> Missing, IReadOnlyList<AssumptionDto> Assumptions, bool Incomplete);
public sealed record MonthTile(PeriodDto Period, FigureDto Figures, FigureDto? Previous, ChangeDto? Change, IncompleteDto Incomplete);
public sealed record BudgetTile(Guid Id, string Name, string State, decimal Percent, string Left, string Currency);
public sealed record NextTile(string Source, Guid RefId, DateOnly Day, string Amount, string Currency, string Label, bool Late, DateOnly? CancelBy);

/// <summary>One month of the chart of income and spending, in the report currency.</summary>
public sealed record StartMonthPoint(DateOnly Month, decimal Income, decimal Spending);
/// <summary>The net worth at the end of a month (today for the running one); null is a gap.</summary>
public sealed record StartWorthPoint(DateOnly Month, decimal? Total);
/// <summary>What one category (with its subcategories) took this month; <see cref="Name"/> null: bookings without a category.</summary>
public sealed record StartCategorySpend(Guid? Id, string? Name, string? Icon, int Colour, decimal Amount);
public sealed record StartBudgetLine(BudgetRow Row, string? Icon, int Colour);

/// <summary>
/// The figures of the cards of the draft "Zahlen zuerst": the net worth with the end of the month before, twelve months of income and spending, what the month before had spent by the same day, the net worth over
/// the months, the categories of this month, the active budgets, and what the lines of "Wichtig" take their words from.
/// </summary>
public sealed record StartBoard(string Currency, DateOnly Today, decimal? Worth, decimal? WorthBefore, IReadOnlyList<StartMonthPoint> Months, bool MonthsComplete, decimal SpendingBefore, DateOnly BeforeThrough,
    IReadOnlyList<StartWorthPoint> WorthLine, IReadOnlyList<StartCategorySpend> Categories, IReadOnlyList<StartBudgetLine> Budgets, IReadOnlyList<ContractRow> Contracts, IReadOnlyList<PriceChangeRow> Changes,
    IReadOnlyList<BudgetRow> AllBudgets)
{
    /// <summary>What "Kontostand" and "Konten" show: the sum of the accounts that count in it, per currency, and every account that is shown with its balance.</summary>
    public IReadOnlyList<Standing> Held { get; init; } = [];
    public IReadOnlyList<StartAccount> Accounts { get; init; } = [];
    /// <summary>"Ausgegeben seit Monatsanfang": what was spent from the first to each day, this month up to today and the month before as far as it went.</summary>
    public IReadOnlyList<decimal> SoFar { get; init; } = [];
    /// <summary>Some of the net worth's months are computed: a thing or a loan was taken back before its first entry.</summary>
    public bool WorthComputed { get; init; }
    /// <summary>The oldest day of an old price in the figures of today: what the accounts and the net worth say about it.</summary>
    public DateOnly? PriceOf { get; init; }
    public IReadOnlyList<decimal> SoFarBefore { get; init; } = [];
    public IReadOnlyList<GoalRow> Goals { get; init; } = [];
    /// <summary>What the sources of the person's own cards answer, by <see cref="OwnCard.What"/>; a source that could not be worked out is not in it.</summary>
    public IReadOnlyDictionary<string, OwnData> Own { get; init; } = new Dictionary<string, OwnData>();
}

/// <summary>One account on the card "Konten".</summary>
public sealed record StartAccount(Guid Id, string Kind, string Name, string Institution, decimal? Balance, string Currency)
{
    /// <summary>For a depot: the day of an old price in its value.</summary>
    public DateOnly? PriceOf { get; init; }
}

/// <summary>The preview of an own card: the report currency, today and what its source answers.</summary>
public sealed record OwnLook(string Currency, DateOnly Today, OwnData? Data);

/// <summary>What several own charts are drawn from: the sources of all of them, each read once; a source that could not be worked out is not in <see cref="Own"/>.</summary>
public sealed record OwnSources(string Currency, DateOnly Today, IReadOnlyDictionary<string, OwnData> Own, bool WorthComputed)
{
    /// <summary>The figures as the card's component takes them; nothing else of a start page is in it.</summary>
    public StartBoard Board() => new(Currency, Today, null, null, [], true, 0, Today, [], [], [], [], [], []) { Own = Own, WorthComputed = WorthComputed };
}

/// <summary>What the start page shows (ARCHITECTURE 16.4): <see cref="HasAccounts"/> false is the empty state; a tile with nothing to show is null, and <see cref="Failed"/> names a tile that could not be worked out (logged; the others are here). Every figure is the answer of the function that owns it, never a second sum.</summary>
public sealed record StartAnswer(bool HasAccounts, StartHints Hints, WealthTile? Wealth, AvailableTile? Available, MonthTile? ThisMonth, IReadOnlyList<BudgetTile> Budgets, IReadOnlyList<NextTile> Next, IReadOnlyList<string> Failed)
{
    public StartBoard? Board { get; init; }
    /// <summary>The person's cards on both devices.</summary>
    public BoardLayout Cards { get; init; } = BoardLayout.Default();
    public FillNotice? Fill { get; init; }
    /// <summary>"Frei bis zum Gehalt"; null when no account that counts has a balance or it could not be worked out.</summary>
    public Finance.Free.FreeMoney? Free { get; init; }
    /// <summary>What is bought and not paid yet; null when there is nothing.</summary>
    public Finance.Owed.OwedMoney? Owed { get; init; }
}

/// <summary>
/// Everything the start page shows, in few trips (ARCHITECTURE 16.4): what does not depend on anything else is read in one batch (<see cref="StartData"/>), then the rows the budgets count and the rates, and only a person with a depot, a
/// loan that splits or an empty forecast input costs a trip more. <b>What two parts need is read once</b> and handed to both (16.10). Every figure is the function of its own module over those rows.
/// <b>A part that fails does not take the page with it:</b> its tile is null, <see cref="StartAnswer.Failed"/> names it and the log has the kind of failure.
/// </summary>
public sealed class StartService(DataSources data, BudgetStore budgets, ExpectedStore expected, ForecastService forecast, AnalysisStore analysis, HintService hints, TransferService transfers, DepotService depots,
    WealthService wealth, RateStore rates, TimeProvider time, ILogger<StartService> log)
{
    public const int ShownHints = 10, ShownBudgets = 3, ShownNext = 10, NextDays = 364, ChartMonths = 12;

    /// <summary>
    /// What a choice of an own card shows: the parts of its source with today's figures and twelve months each, and the report currency. The window that puts a card together asks this for its preview after every choice,
    /// so it reads only what that source needs; the figures are worked out by the same code as the page's, so it is exactly what the card will show. No data: the source could not be worked out; no parts: the person has nothing of it.
    /// </summary>
    public async Task<OwnLook> OwnAsync(Guid userId, OwnCard choice, CancellationToken ct)
    {
        var all = await SourcesAsync(userId, [choice], ct);
        return new(all.Currency, all.Today, all.Own.GetValueOrDefault(choice.What));
    }

    /// <summary>The sources of several choices in the trips of one.</summary>
    public async Task<OwnSources> SourcesAsync(Guid userId, IReadOnlyList<OwnCard> choices, CancellationToken ct)
    {
        var answer = await AnswerAsync(userId, ct, choices, preview: true);
        return answer.Board is { } board ? new(board.Currency, board.Today, board.Own, board.WorthComputed)
            : new("EUR", DateOnly.FromDateTime(time.GetLocalNow().DateTime), choices.Select(c => c.What).Distinct().ToDictionary(w => w, OwnData.None), false);
    }

    /// <param name="preview">Only the sources of <paramref name="asked"/> are read and worked out; the rest of the answer is not to be used.</param>
    /// <param name="every">Every ready card has its figures, also one that is on no board (the store of "Anpassen").</param>
    public async Task<StartAnswer> AnswerAsync(Guid userId, CancellationToken ct, IReadOnlyList<OwnCard>? asked = null, bool preview = false, bool every = false)
    {
        var today = DateOnly.FromDateTime(time.GetLocalNow().DateTime);
        var thisMonth = new DateOnly(today.Year, today.Month, 1);
        var from = thisMonth.AddMonths(1 - ChartMonths);
        await using var sql = new SqlScope(data.Read);
        var d = await StartData.ReadAsync(sql, userId, today, from, time.LocalTimeZone, transfers, log, ct, asked?.Select(c => c.What).ToHashSet(), preview, every);

        var settings = d.Settings.Items.ToDictionary(x => x.Key, x => x.Json);
        var cards = BoardLayout.Read(settings.GetValueOrDefault(BoardLayout.Key), settings.GetValueOrDefault(StartLayout.Key));
        var fill = d.Fill.Items is [{ Count: > 0 } open] ? open : null;
        // the choices of the person's own cards on both devices: they say what else is worked out
        var choices = (preview ? [] : cards.Pc.Concat(cards.Phone)).Where(c => c.Kind == OwnCard.Kind).Select(c => OwnCard.Parse(c.Settings)).OfType<OwnCard>().ToList();
        choices.AddRange(asked ?? []);
        var shows = choices.Select(c => c.What).ToHashSet();
        var all = d.Accounts.Items;
        if (all.Count == 0) return new StartAnswer(false, new([], 0, false), null, null, null, [], [], []) { Cards = cards, Fill = fill };

        var failed = new List<string>(d.Broken);
        async Task<T?> Part<T>(string name, Func<Task<T>> run) where T : class?
        {
            try { return await run(); }
            catch (Exception e) when (e is not OperationCanceledException)
            {
                failed.Add(name);
                log.LogWarning("The part {Part} of the start page could not be worked out: {Kind}", name, e.GetType().Name);
                return null;
            }
        }

        var currency = settings.TryGetValue(RateSettings.ReportCurrency, out var json) && JsonSerializer.Deserialize<string>(json) is { Length: 3 } own ? own : ReportCurrency.Derived(all, d.Latest.Items);

        // the second trip: the rows the budgets count and the rates of every currency that is held or was spent
        var second = sql.Batch();
        var counted0 = !preview || shows.Contains(OwnCard.Budgets);
        var counting = counted0 ? BudgetStore.AddSnapshotLedger(second, userId, d.Basics, today, today.AddDays(NextDays), since: shows.Contains(OwnCard.Budgets) ? from : null) : default;
        var foreign = d.Latest.Items.Select(b => b.Currency).Concat(all.Select(a => a.Currency)).Concat(d.Cells.Items.Select(c => c.Currency)).Concat(d.Assets().Select(a => a.Fields.Currency))
            .Concat(d.Loans.Raws.Items.Select(l => l.Fields.Currency)).Concat(d.Goals.Items.Select(g => g.Currency)).Concat(d.Paid.Items.Select(p => p.Currency)).Append(currency).Where(c => c != "EUR").Distinct().ToArray();
        var fx = foreign.Length == 0 ? null : second.Add("select day, currency, rate from fx_rates where currency = any($1) and day between $2 and $3",
            r => (r.GetFieldValue<DateOnly>(0), r.GetString(1), r.GetDecimal(2)), foreign, from.AddDays(-RateBook.LookbackDays), today);
        var ledger = counted0 && !d.Broken.Contains("budgets");
        try { await second.RunAsync(ct); }
        catch (PostgresException e)
        {
            ledger = false;
            failed.Add("budgets");
            log.LogWarning("The part {Part} of the start page could not be read: {Code}", "budgets", e.SqlState);
        }
        var book = fx is null ? RateBook.Empty : new RateBook(fx.Items);

        var snapshot = ledger ? await Part("budgets", async () => await BudgetStore.FinishSnapshotAsync(sql, counting!, today, ct)) : null;
        var budgetRows = snapshot is null ? null : await Part("budgets", () => Task.FromResult(budgets.Statuses(snapshot)));
        var rows = snapshot is null || preview ? null : await Part("expected", () => Task.FromResult(expected.Compose(new ExpectedStore.ContractsRead(d.Contracts, d.Planned, d.Cards, today), snapshot, null, today)));
        var contractRows = await Part("contracts", () => Task.FromResult(d.Contracts.Rows())) ?? [];
        var coming = d.Coming.Items;

        var categories = d.Categories.Items.ToDictionary(c => c.Id);
        var savings = Savings(d.Categories.Items);
        var counted = all.Where(WealthSources.Counts).ToList();
        var countedIds = counted.Select(a => a.Id).ToHashSet();
        var latest = d.Latest.Items.Where(b => countedIds.Contains(b.AccountId)).ToList();

        // what counts toward the net worth; only a person with a depot pays the trips of its positions
        var depotAccounts = counted.Where(a => a.Kind == "depot").ToList();
        DepotHoldings? held = null;
        var sources = await Part("wealth", async () =>
        {
            IReadOnlyDictionary<Guid, List<SourceValue>> valued = new Dictionary<Guid, List<SourceValue>>();
            var gaps = new List<SourceValue>();
            if (depotAccounts.Count > 0 && (!preview || shows.Contains(OwnCard.Depot) || shows.Contains(OwnCard.Worth)))
            {
                held = await depots.ReadAsync(userId, ct);
                valued = await depots.SourcesAsync(userId, depotAccounts, ct, held);
                gaps = await depots.ReportGapsAsync(userId, depotAccounts, ct);
            }
            return (IReadOnlyList<SourceValue>)WealthSources.Compose(counted, latest, valued, d.Assets(), gaps, Debts(d, latest, today));
        });

        // a security priced in a currency nothing else is held in: its rates are read once more, and only for a card that shows the depot by month
        if (held is not null && (shows.Contains(OwnCard.Depot) || shows.Contains(OwnCard.Worth)))
        {
            var priced = held.Known.Keys.SelectMany(held.Book.CurrenciesOf).Where(c => c != "EUR").Distinct().ToArray();
            if (priced.Except(foreign).Any()) book = await Part("wealth", () => rates.LoadAsync([.. foreign.Union(priced)], from, today, ct)) ?? book;
        }

        var read = new WealthService.WealthRead(all, latest, BalanceStore.Anchors(d.Booked.Items.Where(b => countedIds.Contains(b.AccountId))), [.. d.Sums.Items.Where(s => countedIds.Contains(s.AccountId))],
            d.Assets(), d.Loans.Raws.Items, d.Loans.Figures.Items, d.Parts.Items, book);
        var now = sources is null ? null : await Part("wealth", () => Task.FromResult(NetWorth.Today(sources, book, currency, today)));
        var line = now is null || preview && !shows.Contains(OwnCard.Worth) ? null : await Part("wealth", async () => await wealth.HistoryAsync(userId, from, today, "month", currency, shows.Contains(OwnCard.Worth), ct, sources, held, read, withSources: shows.Contains(OwnCard.Worth)));
        var worth = now is { Parts.Count: > 0 } && now.Total.Complete ? PlanNum(now.Total.Amount) : (decimal?)null;
        var worthLine = (line?.Points ?? []).Select(p => new StartWorthPoint(new(p.Day.Year, p.Day.Month, 1), p.Total is { } t ? PlanNum(t) : null)).ToList();
        var worthBefore = line?.Points.FirstOrDefault(p => p.Day == thisMonth.AddDays(-1))?.Total is { } before ? PlanNum(before) + line.JoinedAfter(thisMonth.AddDays(-1)) : (decimal?)null;     // an account that joined since is no gain

        WealthTile? wealthTile = null;
        if (!preview && now is { Parts.Count: > 0 })
        {
            var days = await Part("wealth", async () => await wealth.HistoryAsync(userId, today.AddDays(-90), today, "day", currency, false, ct, sources, held, read));
            var points = days?.Points ?? [];
            var thirty = points.FirstOrDefault(p => p.Day == today.AddDays(-30))?.Total;
            wealthTile = new(now, now.Total.Complete ? thirty : null, [.. points.Where((p, i) => p.Total is not null && (i % 3 == 0 || i == points.Count - 1)).Select(p => p.Total!)]);
        }

        // the sums of the months from the days: what a loan payment repays is not spending (15.12)
        var principals = new List<(DateOnly Day, Guid? Category, string Currency, decimal Principal)>();
        if (LoanSettings.On(settings) && LoanStore.SplitBookOf(d.Loans.Raws.Items, d.Loans.Figures.Items) is { Any: true } split)
            principals = await Part("month", async () => await analysis.PrincipalsAsync(userId, from, today, [.. savings], split, ct)) ?? [];
        Cell CellOf(string? key, AnalysisStore.DayCell c, decimal principal)
        {
            var saved = c.Category is { } id && savings.Contains(id);
            return new(key, c.Currency, c.Currency == currency ? null : c.Day, saved ? 0 : c.Out + principal, saved ? c.Out : 0, c.In, c.N, principal);
        }
        var repaid = principals.GroupBy(p => (p.Day, p.Category, p.Currency)).ToDictionary(g => g.Key, g => g.Sum(p => p.Principal));
        var days0 = d.Cells.Items;
        List<Cell> Between(DateOnly a, DateOnly b) => [.. days0.Where(c => c.Day >= a && c.Day <= b).Select(c => CellOf(null, c, repaid.GetValueOrDefault((c.Day, c.Category, c.Currency))))];

        var range = Periods.Resolve("month", null, today)!;
        var month = d.Broken.Contains("month") ? null : await Part("month", () => Task.FromResult(Enumerable.Range(0, ChartMonths).Select(i =>
        {
            var start = from.AddMonths(i);
            var end = start.AddMonths(1).AddDays(-1);
            return (Start: start, Totals: AnalysisMath.Totals(Between(start, end < today ? end : today), book, currency, end < today ? end : today));
        }).ToList()));
        var current = d.Broken.Contains("month") ? null : await Part("month", () => Task.FromResult(AnalysisMath.Totals(Between(range.From, range.Through), book, currency, range.Through)));
        var previous = d.Broken.Contains("month") ? null : await Part("month", () => Task.FromResult(AnalysisMath.Totals(Between(range.PreviousFrom!.Value, range.PreviousThrough!.Value), book, currency, range.PreviousThrough!.Value)));
        MonthTile? monthTile = null;
        if (current is not null && previous is not null)
        {
            var (a, b) = (AnalysisMath.Dto(current), AnalysisMath.Dto(previous));
            if (a.Income.Amount != "0" || a.Spending.Amount != "0" || b.Income.Amount != "0" || b.Spending.Amount != "0")
                monthTile = new(new(range.Kind, range.From, range.To, range.Through, range.Partial), a, b, AnalysisMath.Change(current, previous),
                    new([.. current.Income.Missing.Keys.Concat(current.Spending.Missing.Keys).Distinct().Order(StringComparer.Ordinal)]));
        }
        var monthPoints = (month ?? []).Select(m => new StartMonthPoint(m.Start, m.Totals.Income.Amount, m.Totals.Spending.Amount)).ToList();
        var complete = (month ?? []).All(m => m.Totals.Income.Complete && m.Totals.Spending.Complete);

        // this month's spending by the category at the top of its tree
        var spent = await Part("month", () => Task.FromResult(days0.Where(c => c.Day >= thisMonth && c.Day <= today && !(c.Category is { } id && savings.Contains(id)))
            .GroupBy(c => c.Category is { } id ? Top(categories, id) : null)
            .Select(g =>
            {
                var sum = new Sum(currency);
                foreach (var c in g) sum.Add(book.Convert(-(c.Out + repaid.GetValueOrDefault((c.Day, c.Category, c.Currency))), c.Currency, currency, c.Day));
                var category = g.Key is { } top ? categories.GetValueOrDefault(top) : null;
                return new StartCategorySpend(category?.Id, category?.Name, category?.Icon, category?.Color ?? (category is null ? 9 : Colour(category.Id)), sum.Total().Amount);
            })
            .Where(x => x.Amount > 0).OrderByDescending(x => x.Amount).ThenBy(x => x.Name, StringComparer.CurrentCultureIgnoreCase).ToList())) ?? [];

        var signs = d.Signs.Items.ToDictionary(x => x.Id, x => x.Sign);
        var budgetLines = BudgetOrder.ByUrgency((budgetRows ?? []).Where(x => x.IsActive)).Select(x =>
        {
            var sign = BudgetStore.SignOf(x.Scope, signs);
            return new StartBudgetLine(x, sign.Icon, sign.Cat ?? Colour(x.Id));
        }).ToList();

        // one forecast serves the hint (the next 90 days) and the card (to the end of the month, which lies inside them)
        var expectedRows = rows;
        var plan = snapshot is null || expectedRows is null ? null
            : await Part("forecast", async () => await forecast.PlanAsync(sql, userId, new(today.AddDays(HintRules.ForecastDays), null, null, null, "day", null), ct, new(all, currency, snapshot, coming, expectedRows)));
        var f = plan is null ? null : await Part("forecast", () => Task.FromResult(ForecastService.Answer(plan, "day")));
        // the same plan says what is free until the next salary
        var free = plan is null || preview || d.Broken.Contains("free") ? null
            : await Part("free", async () => Finance.Free.FreeMoney.Of(
                // an account that is left out of the forecast can still count here: then the plan is made once more with all of them
                all.Any(a => ForecastService.Liquid(a) && !a.InForecast) ? await forecast.PlanAsync(sql, userId, new(today.AddDays(HintRules.ForecastDays), null, null, null, "day", null, AllLiquid: true), ct, new(all, currency, snapshot!, coming, expectedRows)) : plan,
                d.FreeGoals.Items(today), d.FreeGoals.Transfers(today), Finance.Free.FreeChoice.Read(settings.GetValueOrDefault(Finance.Free.FreeChoice.Key))));
        // what is owed for purchases, and whether the account it goes off will hold
        var owed = preview || d.Broken.Contains("owed") || d.Broken.Contains("contracts") ? null
            : await Part("owed", () => Task.FromResult(Finance.Owed.OwedMoney.Of(d.Cards.Cards(), d.Cards.Rows(today, today.AddDays(HintRules.ForecastDays)), d.Later.Items(today), plan is null ? [] : Finance.Owed.ShortAccounts.Of(plan), book, currency, today)));
        var monthEnd = thisMonth.AddMonths(1).AddDays(-1);
        var available = f is null || f.Start.Count == 0 ? null : new AvailableTile(f.Currency, f.StartTotal, f.Points.FirstOrDefault(p => p.Day == monthEnd)?.Plan, monthEnd, f.Missing, f.Assumptions, f.Missing.Count > 0);

        var usualFrom = thisMonth.AddMonths(-HintRules.UsualPeriods);
        var spending = days0.Where(c => c.Day >= usualFrom)
            .Select(c => CellOf((c.Category?.ToString("D") ?? "") + "|" + new DateOnly(c.Day.Year, c.Day.Month, 1).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture), c, 0)).ToList();
        var pre = preview ? null : new HintPre(d.Banks.Items, contractRows, d.Changes.Items, d.Answered, d.Offers(), FileCategoryMap.Propose(d.Tidy.Items).Count, [.. d.Covered.Items], d.Held.Items, d.Assets(), d.Tax?.Invoke(), spending, book) { Payments = d.Payments.Items, Doubles = (d.DoubleRows.Items, d.DoubleAccounts.Items), Planned = (d.Planned.Items, d.PlannedBookings.Items) };
        var shown = pre is null ? null : await Part("hints", () => hints.AllAsync(userId, ct, new(Task.FromResult(f), budgetRows ?? [], currency, all, sources ?? [], [.. savings]) { Pre = pre, Plan = plan }));
        // a part the hints are made of that could not be read makes the list an incomplete one
        var partial = d.Broken.Overlaps(["budgets", "contracts", "answers", "banks", "data", "tax", "transfers", "wealth", "month", "payments"]);
        var items = (shown?.Items ?? []).Take(ShownHints)
            .Select(h => h.Args.TryGetValue("categoryId", out var id) && Guid.TryParse(id, out var gid) && categories.TryGetValue(gid, out var c) ? h with { Args = new Dictionary<string, string>(h.Args) { ["category"] = c.Name } } : h).ToList();

        var next = expectedRows is null ? null : await Part("next", () => Task.FromResult(Next(today, expectedRows, coming, contractRows)));
        var budgetTiles = (budgetRows ?? []).Where(b => b.IsActive && b.State is "near" or "over").OrderBy(b => b.State == "over" ? 0 : 1).ThenByDescending(b => b.Percent).Take(ShownBudgets)
            .Select(b => new BudgetTile(b.Id, b.Name, b.State, b.Percent, b.Left, b.Currency)).ToList();

        // the accounts as Konten shows them: hidden ones are left out, the sum takes those that count in it, a depot with the value of its positions
        var waiting = d.Broken.Contains("balance") ? [] : d.Noted.Items;
        var latestOf = d.Latest.Items.ToLookup(b => b.AccountId);
        var depotValue = (sources ?? []).Where(v => v.AccountId is not null && v.Amount is not null).ToLookup(v => v.AccountId!.Value);
        var shownAccounts = all.Where(a => a.IsActive).Select(a =>
        {
            if (a.Kind == "depot" && depotValue[a.Id].FirstOrDefault() is { } value) return new StartAccount(a.Id, a.Kind, a.Name, a.Institution, value.Amount, value.Currency) { PriceOf = depotValue[a.Id].Min(v => v.PriceOf) };
            var head = CurrentBalance.Choose(latestOf[a.Id], a.Currency).Headline;
            return new StartAccount(a.Id, a.Kind, a.Name, a.Institution, head?.Amount, head?.Currency ?? a.Currency);
        }).ToList();
        var standing = Standing.Sum(all.Where(a => a.IsActive && a.InSum).SelectMany(a => a.Kind == "depot"
            ? depotValue[a.Id].Take(1).Select(v => new Standing(v.Currency, v.Amount!.Value, 0m, 0))
            : Standing.Of(latestOf[a.Id], a.Currency, waiting.Where(n => n.AccountId == a.Id))));

        List<decimal> Cumulated(DateOnly start, DateOnly through)
        {
            var perDay = days0.Where(c => c.Day >= start && c.Day <= through && !(c.Category is { } id && savings.Contains(id))).ToLookup(c => c.Day);
            var sum = new Sum(currency);
            var points = new List<decimal>();
            for (var day = start; day <= through; day = day.AddDays(1))
            {
                foreach (var c in perDay[day]) sum.Add(book.Convert(-(c.Out + repaid.GetValueOrDefault((c.Day, c.Category, c.Currency))), c.Currency, currency, c.Day));
                points.Add(sum.Total().Amount);
            }
            return points;
        }
        var goals = d.Broken.Contains("goals") ? [] : d.Goals.Items.Select(g => SavingsGoals.Row(g, today)).ToList();

        // ---- the sources of the own cards, each from what its own function above read
        var days1 = new OwnDays(today, from, currency, book);
        var known = days0.Count == 0 ? (DateOnly?)null : days0.Min(c => c.Day);
        Guid? TopOf(Guid? id) => id is { } i ? Top(categories, i) : null;
        (string? Name, string Icon, int Colour) LookOf(Guid? id) => id is { } i && categories.GetValueOrDefault(i) is { } c ? (c.Name, c.Icon is { } sign && IconSprite.Has(sign) ? sign : "tag", c.Color ?? Colour(i)) : (null, "tag", 9);
        (decimal, decimal)? TotalsOf(DateOnly a, DateOnly b)
        {
            if (known is not { } first || b < new DateOnly(first.Year, first.Month, 1)) return null;
            var t = AnalysisMath.Totals(Between(a, b), book, currency, b);
            return t.Income.Complete && t.Spending.Complete ? (t.Income.Amount, t.Spending.Amount) : null;
        }
        OwnData Categories(string what)
        {
            var spending = what == OwnCard.Spending;
            var rows = days0.Where(c => spending ? !(c.Category is { } id && savings.Contains(id)) : c.In != 0)
                .Select(c => new OwnFigures.CategoryAmount(c.Day, TopOf(c.Category), c.Currency, spending ? -(c.Out + repaid.GetValueOrDefault((c.Day, c.Category, c.Currency))) : c.In))
                .Where(r => r.Amount != 0).ToList();
            // a chosen category with nothing in these months is still there, with nothing
            rows.AddRange(choices.Where(c => c.What == what).SelectMany(c => c.Ids).Distinct().Select(x => Guid.TryParse(x, out var id) && categories.ContainsKey(id) ? id : (Guid?)null)
                .Where(id => id is not null).Select(id => new OwnFigures.CategoryAmount(today, TopOf(id), currency, 0m)));
            return OwnFigures.Categories(what, days1, rows, known, LookOf);
        }
        (string Icon, int Colour) ThingLook(SourceValue thing)
        {
            var id = thing.Key.Id;
            if (thing.AccountId is not null && all.FirstOrDefault(a => a.Id == id) is { } account) return (AccountRows.KindIcon(account.Kind), AccountRows.Colour(id));
            return thing.AssetId is not null && d.Assets().FirstOrDefault(a => a.Id == id) is { } asset ? (WealthText.KindIcon(asset.Fields.Kind), Colour(id)) : (Sym.Debt, Colour(id));
        }
        var sourced = new Dictionary<string, OwnData>();
        foreach (var what in shows)
        {
            // a source whose rows could not be read is not worked out: the card says so instead of showing less
            string[] needs = what switch
            {
                OwnCard.Accounts => ["wealth"], OwnCard.Worth or OwnCard.Depot => ["wealth"], OwnCard.InOut or OwnCard.Spending or OwnCard.Income => ["month"],
                OwnCard.Budgets => ["budgets", "month"], OwnCard.Contracts => ["contracts", "paid", "month"], _ => ["goals"],
            };
            if (d.Broken.Overlaps(needs) || (what == OwnCard.Budgets && (snapshot is null || budgetRows is null)) || (what is OwnCard.Worth or OwnCard.Depot && sources is null)) continue;
            var data = await Part("own", () => Task.FromResult(what switch
            {
                OwnCard.Accounts => OwnFigures.Accounts(days1, all, d.Latest.Items, BalanceStore.Anchors(d.Booked.Items), d.Sums.Items, a => (AccountRows.KindIcon(a.Kind), AccountRows.Colour(a.Id))),
                OwnCard.Worth => now is null || line is null ? OwnData.None(what) : OwnFigures.Worth(days1, now, line, sources!, ThingLook),
                OwnCard.InOut => known is null ? OwnData.None(what) : OwnFigures.InOut(days1, TotalsOf),
                OwnCard.Spending or OwnCard.Income => Categories(what),
                OwnCard.Budgets => OwnFigures.Budgets(days1, budgetLines, (id, a, b) => budgets.SpentBetween(snapshot!, id, a, b), known),
                OwnCard.Contracts => OwnFigures.Contracts(days1, contractRows, d.Paid.Items, known, TopOf, LookOf),
                OwnCard.Goals => OwnFigures.Goals(days1, goals, d.Steps.Items, GoalsScreen.Colours, sign => sign is not null && IconSprite.Has(sign) ? sign : "piggy"),
                _ => held is null ? OwnData.None(what) : OwnFigures.Depot(days1, held, [.. depotAccounts.Select(a => a.Id)]),
            }));
            if (data is not null) sourced[what] = data;
        }

        return new StartAnswer(true, new(items, shown?.Items.Count ?? 0, shown is null || shown.Incomplete || partial), wealthTile, available, monthTile, budgetTiles, next ?? [], [.. failed.Distinct()])
        {
            Cards = cards, Fill = fill, Owed = owed, Free = free,
            Board = new(currency, today, worth, worthBefore, monthPoints, complete, previous?.Spending.Amount ?? 0, range.PreviousThrough!.Value, worthLine, spent, budgetLines, contractRows, d.Changes.Items, budgetRows ?? [])
            { WorthComputed = line?.Computed.Count > 0, PriceOf = now?.PriceOf,
                Held = standing, Accounts = shownAccounts, Goals = goals, Own = sourced,
                SoFar = d.Broken.Contains("month") ? [] : Cumulated(thisMonth, today), SoFarBefore = d.Broken.Contains("month") ? [] : Cumulated(thisMonth.AddMonths(-1), thisMonth.AddDays(-1)),
            },
        };
    }

    private static decimal PlanNum(string text) => ImportNumber.Parse(text, ImportNumber.ThreeDigitTail.Decimal);

    private static int Colour(Guid id) => (id.GetHashCode() & 0x7fffffff) % 10;

    /// <summary>The tree <c>savings</c> (by key): set aside, not spent.</summary>
    private static HashSet<Guid> Savings(IReadOnlyList<StartCategory> all)
    {
        var tree = all.Where(c => c.Key == "savings").Select(c => c.Id).ToHashSet();
        for (var grown = true; grown;)
        {
            grown = false;
            foreach (var c in all) if (c.ParentId is { } p && tree.Contains(p) && tree.Add(c.Id)) grown = true;
        }
        return tree;
    }

    private static Guid? Top(IReadOnlyDictionary<Guid, StartCategory> all, Guid id)
    {
        if (!all.TryGetValue(id, out var c)) return null;
        for (var i = 0; i < 20 && c.ParentId is { } p && all.TryGetValue(p, out var parent); i++) c = parent;
        return c.Id;
    }

    /// <summary>The debt of each loan today, as <see cref="LoanStore"/> gives it: the linked account's balance, else the loan's timeline.</summary>
    private static IEnumerable<(Guid Id, string Name, string Currency, bool InNetWorth, bool IsActive, Guid? AccountId, decimal? DebtValue)> Debts(StartData d, IReadOnlyList<Balance> latest, DateOnly today)
    {
        var figures = d.Loans.Figures.Items.ToLookup(x => x.LoanId, x => x.Figure);
        foreach (var raw in d.Loans.Raws.Items)
        {
            var f = raw.Fields;
            decimal? debt = null;
            // the balance of an account that does not count is not among the latest ones read; the loan's own figures then say what is owed
            if (f.AccountId is { } account && CurrentBalance.Choose(d.Latest.Items.Where(b => b.AccountId == account), f.Currency).PerCurrency.FirstOrDefault(b => b.Currency == f.Currency) is { } balance) debt = Math.Abs(balance.Amount);
            else if (new LoanTimeline(figures[raw.Id], raw.Plan, Money.Digits(f.Currency)).At(today) is { } at) debt = at.Amount;
            yield return (raw.Id, f.Name, f.Currency, f.InNetWorth, f.IsActive, f.AccountId, debt);
        }
    }

    /// <summary>The next rows of what is coming (14.4), from the rows the forecast reads too: the future-dated bookings (a pending payment already happened: it is a latest booking), the contracts' payments (the late ones first) and the rest of each budget, a year ahead.</summary>
    private static List<NextTile> Next(DateOnly today, ExpectedRows rows, List<BookingStore.Coming> coming, IReadOnlyList<ContractRow> contracts)
    {
        var last = today.AddDays(NextDays);
        var cancelBy = contracts.Where(c => c.CancelBy is { } by && HintRules.DeadlineSoon(by, today)).ToDictionary(c => c.Id, c => c.CancelBy);
        return [.. rows.Contracts.Concat(rows.Budgets).Where(r => r.Day <= last)
            .Select(r => (r.Day, Rank: ExpectedGenerator.Rank(r.Source), Id: r.RefId, Tile: new NextTile(r.Source, r.RefId, r.Day, MoneyJson.Text(r.Amount), r.Currency, r.Label, r.Late, r.Source == ExpectedGenerator.ContractSource ? cancelBy.GetValueOrDefault(r.RefId) : null)))
            .Concat(coming.Where(c => !c.Pending && c.Day is { } day && day >= today && day <= last).Select(c => (Day: c.Day!.Value, Rank: ExpectedGenerator.Rank(ExpectedGenerator.PendingSource), Id: c.Id,
                Tile: new NextTile(ExpectedGenerator.PendingSource, c.Id, c.Day!.Value, MoneyJson.Text(c.Amount), c.Currency, c.Label, false, null))))
            .OrderBy(r => r.Day).ThenBy(r => r.Rank).ThenBy(r => r.Id).Take(ShownNext).Select(r => r.Tile)];
    }
}
