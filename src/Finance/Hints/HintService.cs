using System.Globalization;
using Base.Core;
using Base.Data;
using Finance.Accounts;
using Finance.Analysis;
using Finance.Banks;
using Finance.Budgets;
using Finance.Categories;
using Finance.Contracts;
using Finance.Forecast;
using Finance.Merges;
using Finance.Rates;
using Finance.Tax;
using Finance.Transfers;
using Finance.Wealth;

namespace Finance.Hints;

/// <summary>The hints of a person; <see cref="Incomplete"/> says that a family of them could not be worked out (it is logged, the others are here): the page then says so quietly, and never shows a short list as a whole one.</summary>
public sealed record HintList(IReadOnlyList<Hint> Items, bool Incomplete);

/// <summary>What the start page has read already, so the hints do not read it again: the forecast (still being made, so a task), the status of the budgets, the report currency, the accounts, what counts toward the net worth and the set-aside categories.</summary>
public sealed record HintShared(Task<ForecastAnswer?> Forecast, IReadOnlyList<BudgetRow> Budgets, string Currency, IReadOnlyList<Account> Accounts, IReadOnlyList<SourceValue> Sources, Guid[] Savings)
{
    /// <summary>Everything else the families read, when the caller has read it in its own batch: then no family asks the database.</summary>
    public HintPre? Pre { get; init; }

    /// <summary>The plan the forecast was made from; null when it could not be made.</summary>
    public ForecastPlan? Plan { get; init; }
}

/// <summary>What the families of the hints read, read already. <see cref="Spending"/> are the cells of the categories by month (the key <c>category|yyyy-MM-dd</c>) over the usual months and this one, with <see cref="Rates"/> for them.</summary>
public sealed record HintPre(IReadOnlyList<BankConnection> Banks, IReadOnlyList<ContractRow> Contracts, IReadOnlyList<PriceChangeRow> Changes, HintStore.Answered Answered, int Offers, int Tidy, HashSet<string> Covered,
    IReadOnlyList<string> Held, IReadOnlyList<AssetData> Assets, (bool Enabled, long Open)? Tax, IReadOnlyList<Cell> Spending, RateBook Rates)
{
    /// <summary>How many payees wait for a category ("Aufräumen").</summary>
    public long Waiting { get; init; }
    /// <summary>The bookings the question "the same payment?" looks at (<see cref="SamePaymentStore"/>).</summary>
    public IReadOnlyList<PaymentRow> Payments { get; init; } = [];

    /// <summary>The bookings and accounts the question "is it here twice?" looks at (<see cref="Finance.Merges.DoubleStore"/>).</summary>
    public (IReadOnlyList<Finance.Merges.DoubleRow> Rows, IReadOnlyList<Finance.Merges.DoubleAccount> Accounts) Doubles { get; init; } = ([], []);

    /// <summary>The planned payments that are open and the bookings that can be one of them (<see cref="Finance.Planned.PlannedRules"/>).</summary>
    public (IReadOnlyList<Finance.Planned.PlannedPayment> Open, IReadOnlyList<Finance.Planned.PlannedCandidate> Bookings) Planned { get; init; } = ([], []);
}

/// <summary>
/// The hints (ARCHITECTURE 16.4), computed when the page asks: a pure function of state that already exists, with no stored feed. The same functions are what milestone 7 notifies from. A hint a
/// person hid is left out until the day of its dismissal has passed, one they answered (done, ignored) until they take the answer back; the key names the reason, so the next period's overspend is a new hint. <b>One family of hints that fails does not take the others with it</b> (16.10).
/// </summary>
public sealed class HintService(BankStore banks, BudgetStore budgets, ContractStore contracts, TransferService transfers, ForecastService forecast, AnalysisStore analysis, CategoryStore categories,
    AccountStore accounts, WealthSources sources, AssetStore assets, RateStore rates, ReportCurrency report, HintStore store, TaxStore tax, Npgsql.NpgsqlDataSource db, ILogger<HintService> log, PersonDay days)
{
    private DateOnly Today => days.Today;

    /// <param name="shared">What the caller has read already (the start page does).</param>
    /// <param name="answered">The hints the person answered or hid whose reason still stands, instead of the open ones.</param>
    public async Task<HintList> AllAsync(Guid userId, CancellationToken ct, HintShared? shared = null, bool answered = false, ForecastPlan? plan = null)
    {
        var today = Today;
        // the families do not wait for each other: each reads on a connection of its own, and each fails alone (null: its kind of failure is in the log)
        async Task<List<Hint>?> Family(string name, Func<Task<List<Hint>>> run)
        {
            try { return await run(); }
            catch (Exception e) when (e is not OperationCanceledException)
            {
                log.LogWarning("The hints of the family {Family} could not be worked out: {Kind}", name, e.GetType().Name);
                return null;
            }
        }
        // read once and shared: the question about two payments needs the answers to know which pairs are done with
        var asked = shared?.Pre is { } known ? Task.FromResult(known.Answered) : store.AnsweredAsync(userId, today, ct);
        // one plan for the two that look ahead
        var ahead = plan is not null ? new(() => Task.FromResult<ForecastPlan?>(plan)) : shared is null ? new Lazy<Task<ForecastPlan?>>(async () => await forecast.PlanAsync(userId, new(today.AddDays(HintRules.ForecastDays), null, null, null, "day", null), ct)) : new(() => Task.FromResult(shared.Plan));
        var families = await Task.WhenAll(Family("banks", () => BanksAsync(userId, shared, ct)), Family("budgets", () => BudgetsAsync(userId, shared, ct)), Family("contracts", () => ContractsAsync(userId, today, shared, ct)),
            Family("transfers", () => TransfersAsync(userId, shared, ct)), Family("forecast", () => ForecastAsync(shared, ahead)), Family("short", () => ShortAsync(ahead)), Family("transfer_plans", () => TransferPlansAsync(today, ahead)), Family("spending", () => SpendingAsync(userId, today, shared, ct)),
            Family("data", () => DataAsync(userId, today, shared, ct)), Family("tax", () => TaxAsync(userId, today, shared, ct)), Family("payments", async () => await PaymentsAsync(userId, today, shared, await asked, ct)),
            Family("planned", async () => await PlannedAsync(userId, today, shared, await asked, ct)));
        var answers = await asked;
        return new([.. answers.Apply(families.SelectMany(f => f ?? [])).Where(h => h.Answer is not null == answered).OrderBy(h => h.Rank).ThenBy(h => h.Key, StringComparer.Ordinal)], families.Any(f => f is null));
    }

    /// <summary>
    /// "Ist das dieselbe Zahlung?" (<see cref="SamePayment"/>), and in one line the payments that are clearly here twice (<see cref="Finance.Merges.Doubles"/>), which lead to Aufräumen and are not asked about one by one.
    /// </summary>
    private async Task<List<Hint>> PaymentsAsync(Guid userId, DateOnly today, HintShared? shared, HintStore.Answered answered, CancellationToken ct)
    {
        var keys = answered.Keys();
        var (rows, held) = shared?.Pre is { } pre ? pre.Doubles : (await db.QueryAsync(DoubleStore.RowsSql, DoubleStore.ReadRow, ct, userId), []);
        if (shared?.Pre is null && rows.Count > 0) held = await db.QueryAsync(DoubleStore.AccountsSql, DoubleStore.ReadAccount, ct, userId);
        var twice = await DoubleStore.FindAsync(rows, held, keys, async (file, bank, from, to) => (await db.QueryAsync(DoubleStore.SpanSql, DoubleStore.ReadSpan, ct, userId, file, bank, from, to))[0]);
        List<Hint> hints = [.. SamePayment.Hints(shared?.Pre?.Payments ?? await SamePaymentStore.ReadAsync(db, userId, today, ct), keys, today, twice.Taken())];
        if (twice.Count > 0) hints.Add(new(DoubleStore.HintKey, HintRules.Transfers, "hint.doubles", HintRules.Args(("n", twice.Count.ToString(CultureInfo.InvariantCulture))), "/tidy/double"));
        return hints;
    }

    /// <summary>"Ist das die geplante Zahlung?" and "kam noch nicht" (ARCHITECTURE 14.13).</summary>
    private async Task<List<Hint>> PlannedAsync(Guid userId, DateOnly today, HintShared? shared, HintStore.Answered answered, CancellationToken ct)
    {
        var (open, bookings) = shared?.Pre is { } pre ? pre.Planned : await Finance.Planned.PlannedStore.ForHintsAsync(db, userId, ct);
        return [.. Finance.Planned.PlannedRules.Hints(open, bookings, answered.Keys(), today)];
    }

    /// <summary>"Steuerjahr prüfen" in December and January, while the assistant is on and suggestions of that year are open; the key names the year, so the next year's is a new hint (ARCHITECTURE 20.6).</summary>
    private async Task<List<Hint>> TaxAsync(Guid userId, DateOnly today, HintShared? shared, CancellationToken ct)
    {
        if (HintRules.TaxYearToReview(today) is not { } year || !GermanyTax.Supports(year) || !(shared?.Pre is { } pre ? pre.Tax?.Enabled == true : (await tax.SettingsAsync(userId, ct)).Enabled)) return [];
        var open = shared?.Pre is { } read ? read.Tax!.Value.Open : await tax.OpenSuggestionsAsync(userId, year, ct);
        return open == 0 ? [] : [new($"tax:{year}", HintRules.Deadline, "hint.tax.year", HintRules.Args(("year", year.ToString()), ("n", open.ToString())), $"/tax/{year}")];
    }

    private async Task<List<Hint>> BanksAsync(Guid userId, HintShared? shared, CancellationToken ct)
    {
        var hints = new List<Hint>();
        foreach (var c in shared?.Pre?.Banks ?? (await banks.ListAsync(userId, PageRequest.From(PageRequest.MaxLimit, null), ct)).Items)
            if (c.State is "tan_needed" or "consent_ended" || c is { State: "failing", NextRunAt: null })
                hints.Add(new($"bank:{c.Id:N}:{c.State}", HintRules.Bank, "hint.bank." + c.State, HintRules.Args(("bank", c.Institution)), $"/accounts/banks/{c.Id}"));
        return hints;
    }

    private async Task<List<Hint>> BudgetsAsync(Guid userId, HintShared? shared, CancellationToken ct)
    {
        var hints = new List<Hint>();
        foreach (var b in shared?.Budgets ?? await budgets.ListAsync(userId, null, ct))
        {
            if (!b.IsActive || b.State is not ("near" or "over")) continue;      // an incomplete budget ("unknown") only speaks once its lower bound is over, which is "over"
            hints.Add(new($"budget:{b.Id:N}:{b.PeriodStart:yyyy-MM-dd}:{b.State}", b.State == "over" ? HintRules.Over : HintRules.Near, "hint.budget." + b.State,
                HintRules.Args(("name", b.Name), ("percent", decimal.Round(b.Percent).ToString("0"))), $"/budgets/{b.Id}"));
        }
        return hints;
    }

    /// <summary>The deadlines, missing payments and price changes. The contracts that were found are only on Verträge: detection reads more than a year of bookings, which the start page does not pay for.</summary>
    private async Task<List<Hint>> ContractsAsync(Guid userId, DateOnly today, HintShared? shared, CancellationToken ct) =>
        [.. ContractHints.Of(shared?.Pre?.Contracts ?? await contracts.ListAsync(userId, null, ct), shared?.Pre?.Changes ?? await contracts.PriceChangesAsync(userId, ct), today)];

    private async Task<List<Hint>> TransfersAsync(Guid userId, HintShared? shared, CancellationToken ct)
    {
        return (shared?.Pre?.Offers ?? await transfers.OfferCountAsync(userId, ct)) is > 0 and var n ? [new("transfers:offers", HintRules.Transfers, "hint.transfers", HintRules.Args(("n", n.ToString())), "/bookings/transfers")] : [];
    }

    /// <summary>The balance goes below zero in the next days. Not when a currency had no rate: the forecast is then a lower bound that may be too low, and a hint on it would be a guess.</summary>
    private static async Task<List<Hint>> ForecastAsync(HintShared? shared, Lazy<Task<ForecastPlan?>> plan)
    {
        var f = (shared is null ? null : await shared.Forecast) ?? (await plan.Value is { } p ? ForecastService.Answer(p, "day") : null);
        return f is { FirstNegative: { } n, Start.Count: > 0, Missing.Count: 0 }
            ? [new($"forecast:negative:{n.Day:yyyy-MM}", HintRules.Forecast, "hint.forecast", HintRules.Args(("day", n.Day.ToString("yyyy-MM-dd")), ("amount", n.Plan), ("currency", f.Currency)), "/forecast")] : [];
    }

    /// <summary>An account that will not hold what goes off it in the next days (<see cref="Finance.Owed.ShortAccounts"/>). The key names the month, so a day that moves makes no new hint; the link is the forecast of this account, which shows what goes off.</summary>
    private static async Task<List<Hint>> ShortAsync(Lazy<Task<ForecastPlan?>> plan) => await plan.Value is not { } p ? [] :
        [.. Finance.Owed.ShortAccounts.Of(p).Select(s => new Hint($"short:{s.AccountId:N}:{s.Day:yyyy-MM}", HintRules.Short, "hint.short",
            HintRules.Args(("name", s.Name), ("day", s.Day.ToString("yyyy-MM-dd")), ("amount", MoneyJson.Text(s.Missing)), ("currency", s.Currency)), new ForecastAddress(30, Accounts: [s.AccountId]).Href()))];

    /// <summary>A planned transfer whose money did not move (14.17): one for each target and run.</summary>
    private static async Task<List<Hint>> TransferPlansAsync(DateOnly today, Lazy<Task<ForecastPlan?>> plan)
    {
        if (await plan.Value is not { } p) return [];
        var alone = AccountStore.Alone(p.All);
        return [.. p.Transfers.Missing(today).Select(m => new Hint(TransferOutlook.Key(m.Run.Plan.Id, m.Run.Day, m.Part.To), HintRules.Transfers, "hint.transfer_missing",
            HintRules.Args(("name", p.All.FirstOrDefault(a => a.Id == m.Part.To) is { } to ? alone(to) : m.Run.Plan.Name), ("day", m.Run.Day.ToString("yyyy-MM-dd"))), "/transfers"))];
    }

    /// <summary>A category whose spending in the month so far is far above its usual (the median of its last six closed months).</summary>
    private async Task<List<Hint>> SpendingAsync(Guid userId, DateOnly today, HintShared? shared, CancellationToken ct)
    {
        var hints = new List<Hint>();
        var currency = shared?.Currency ?? await report.ResolveAsync(userId, null, ct);
        var savings = shared?.Savings ?? [.. await categories.SavingsIdsAsync(userId, ct)];
        var first = new DateOnly(today.Year, today.Month, 1);
        var months = Enumerable.Range(0, HintRules.UsualPeriods + 1).Select(i => first.AddMonths(-i)).ToList();      // this month first, then the closed ones
        // one pass over the seven months, split by month here
        var all7 = shared?.Pre?.Spending ?? await analysis.CellsAsync(userId, AnalysisStore.ByCategoryMonth, months[^1], today, new(null, null), currency, savings, ct);
        var monthIndex = months.Select((m, i) => (m.ToString("yyyy-MM-dd"), i)).ToDictionary(x => x.Item1, x => x.i);
        var cells = Enumerable.Range(0, months.Count).Select(_ => new List<Cell>()).ToList();
        foreach (var c in all7)
        {
            var bar = c.Key!.IndexOf('|');
            if (monthIndex.TryGetValue(c.Key[(bar + 1)..], out var i)) cells[i].Add(c with { Key = bar == 0 ? null : c.Key[..bar] });
        }
        var book = shared?.Pre?.Rates ?? await rates.LoadAsync(all7.Select(c => c.Currency).Append(currency), months[^1], today, ct);
        // each category's spending per month in the report currency; a month with a missing rate is not trusted: it is no figure, not a 0
        decimal? Spent(int month, string key)
        {
            var sum = new Sum(currency);
            foreach (var c in cells[month].Where(c => c.Key == key && c.Spend != 0)) sum.Add(book.Convert(-c.Spend, c.Currency, currency, c.RateDay ?? today));
            return sum.Total() is { Complete: true } t ? Math.Max(0, t.Amount) : null;
        }
        foreach (var key in cells[0].Where(c => c.Key is not null && c.Spend != 0).Select(c => c.Key!).Distinct())
        {
            if (Spent(0, key) is not { } current) continue;
            // only the closed months that can be trusted; with fewer than the rule's three with spending, the category says nothing
            var closed = Enumerable.Range(1, HintRules.UsualPeriods).Select(i => Spent(i, key)).OfType<decimal>().ToList();
            if (HintRules.SpendingAboveUsual(current, closed))
                hints.Add(new($"spending:{key.Replace("-", "")}:{first:yyyy-MM}", HintRules.Spending, "hint.spending", HintRules.Args(("categoryId", key), ("usual", MoneyJson.Text(decimal.Round(HintRules.Median(closed)))), ("currency", currency)), "/analysis/period=month"));
        }
        return hints;
    }

    private async Task<List<Hint>> DataAsync(Guid userId, DateOnly today, HintShared? shared, CancellationToken ct)
    {
        var hints = new List<Hint>();
        // once a month: whoever puts it away is asked again when the next month has brought new payees
        if ((shared?.Pre?.Waiting ?? await categories.WaitingAsync(userId, ct)) is > 0 and var waiting)
            hints.Add(new($"waiting:{today:yyyy-MM}", HintRules.Data, "hint.waiting", HintRules.Args(("n", waiting.ToString(CultureInfo.InvariantCulture))), "/tidy"));
        if ((shared?.Pre?.Tidy ?? (await categories.ReadTidyAsync(userId, ct)).Count) is > 0 and var tidy)
            hints.Add(new("categories:tidy", HintRules.Data, "hint.tidy", HintRules.Args(("n", tidy.ToString())), "/categories/tidy"));
        var covered = shared?.Pre?.Covered ?? (await rates.CoveredAsync(today, ct)).ToHashSet();
        foreach (var c in shared?.Pre?.Held ?? await rates.HeldAsync(userId, ct))
            if (!covered.Contains(c)) hints.Add(new($"rate:{c}", HintRules.Data, "hint.rate", HintRules.Args(("currency", c)), "/wealth"));
        // an account has "no balance" when nothing of it counts toward the net worth: a depot valued by its positions has one though it has no entered figure
        var valued = (shared?.Sources ?? await sources.TodayAsync(userId, ct)).Where(s => s.AccountId is not null).Select(s => s.AccountId!.Value).ToHashSet();
        var all = shared?.Accounts ?? await accounts.AllAsync(userId, ct);
        var named = AccountStore.Alone(all);
        foreach (var a in all.Where(WealthSources.Counts).Where(a => !valued.Contains(a.Id)))
            hints.Add(new($"balance:{a.Id:N}", HintRules.Data, "hint.balance",
                HintRules.Args(("name", named(a))), "/accounts"));
        foreach (var a in shared?.Pre?.Assets ?? await assets.ListAsync(userId, ct))
            if (a.Fields.InNetWorth && a.Current is { } v && HintRules.ValuationOld(v.ValuedOn, today))
                hints.Add(new($"valuation:{a.Id:N}", HintRules.Data, "hint.valuation", HintRules.Args(("name", a.Fields.Name)), "/wealth"));
        return hints;
    }
}
