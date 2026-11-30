using Base.Core;
using Finance.Accounts;
using Finance.Analysis;
using Finance.Balances;
using Finance.Banks;
using Finance.Budgets;
using Finance.Contracts;
using Finance.Forecast;
using Finance.Rates;
using Finance.Transfers;
using Finance.Wealth;
using Finance.Categories;

namespace Finance.Hints;

/// <summary>
/// The hints (ARCHITECTURE 16.4), computed when the page asks: a pure function of state that already exists, with no stored feed, no snooze and no read state. The same functions are what milestone 7 notifies from. A hint a
/// person hid is left out until the day of its dismissal has passed; the key names the specific thing, so the next period's overspend is a new hint.
/// </summary>
public sealed class HintService(BankStore banks, BudgetStore budgets, ContractStore contracts, TransferService transfers, ForecastService forecast, AnalysisStore analysis, CategoryStore categories,
    AccountStore accounts, BalanceStore balanceStore, AssetStore assets, RateStore rates, ReportCurrency report, HintStore store, TimeProvider time)
{
    private DateOnly Today => DateOnly.FromDateTime(time.GetLocalNow().DateTime);

    /// <param name="forecast">The forecast of the next <see cref="HintRules.ForecastDays"/> days when the caller has it already (the start page does): it is then not made twice.</param>
    public async Task<List<Hint>> AllAsync(Guid userId, CancellationToken ct, ForecastAnswer? forecast = null)
    {
        var today = Today;
        var hints = new List<Hint>();
        await BanksAsync(userId, hints, ct);
        await BudgetsAsync(userId, hints, ct);
        await ContractsAsync(userId, today, hints, ct);
        await TransfersAsync(userId, hints, ct);
        await ForecastAsync(userId, today, hints, forecast, ct);
        await SpendingAsync(userId, today, hints, ct);
        await DataAsync(userId, today, hints, ct);
        var hidden = await store.HiddenAsync(userId, today, ct);
        return [.. hints.Where(h => !hidden.Contains(h.Key)).OrderBy(h => h.Rank).ThenBy(h => h.Key, StringComparer.Ordinal)];
    }

    private async Task BanksAsync(Guid userId, List<Hint> hints, CancellationToken ct)
    {
        foreach (var c in (await banks.ListAsync(userId, PageRequest.From(PageRequest.MaxLimit, null), ct)).Items)
            if (c.State is "tan_needed" or "consent_ended" || c is { State: "failing", NextRunAt: null })
                hints.Add(new($"bank:{c.Id:N}:{c.State}", HintRules.Bank, "hint.bank." + c.State, HintRules.Args(("bank", c.Institution)), "#/settings/banks"));
    }

    private async Task BudgetsAsync(Guid userId, List<Hint> hints, CancellationToken ct)
    {
        foreach (var b in await budgets.ListAsync(userId, null, ct))
        {
            if (!b.IsActive || b.State is not ("near" or "over")) continue;      // an incomplete budget ("unknown") only speaks once its lower bound is over, which is "over"
            hints.Add(new($"budget:{b.Id:N}:{b.PeriodStart:yyyy-MM-dd}:{b.State}", b.State == "over" ? HintRules.Over : HintRules.Near, "hint.budget." + b.State,
                HintRules.Args(("name", b.Name), ("percent", decimal.Round(b.Percent).ToString("0"))), $"#/budgets/{b.Id}"));
        }
    }

    private async Task ContractsAsync(Guid userId, DateOnly today, List<Hint> hints, CancellationToken ct)
    {
        foreach (var c in await contracts.ListAsync(userId, null, ct))
        {
            if (c.Ended) continue;
            if (c.CancelBy is { } by && HintRules.DeadlineSoon(by, today) && c.CancelState is "none" or "planned")
                hints.Add(new($"contract:{c.Id:N}:{by:yyyy-MM-dd}:deadline", HintRules.Deadline, "hint.contract.deadline", HintRules.Args(("name", c.Name), ("day", by.ToString("yyyy-MM-dd"))), $"#/contracts/{c.Id}"));
            if (c.MissingSince is { } since)
                hints.Add(new($"contract:{c.Id:N}:{since:yyyy-MM-dd}:missing", HintRules.Deadline, "hint.contract.missing", HintRules.Args(("name", c.Name)), $"#/contracts/{c.Id}"));
        }
        foreach (var p in await contracts.PriceChangesAsync(userId, ct))
            hints.Add(new($"price:{p.Id:N}", HintRules.Deadline, "hint.contract.price", HintRules.Args(("name", p.ContractName), ("percent", decimal.Round(p.Percent, 1).ToString("0.#", System.Globalization.CultureInfo.InvariantCulture))), $"#/contracts/{p.ContractId}"));
    }

    private async Task TransfersAsync(Guid userId, List<Hint> hints, CancellationToken ct)
    {
        var (_, pairs) = await transfers.DetectAsync(userId, null, false, ct, Today.AddMonths(-6));
        if (pairs.Count(p => p.Confidence != TransferPair.Auto) is > 0 and var n)
            hints.Add(new("transfers:offers", HintRules.Transfers, "hint.transfers", HintRules.Args(("n", n.ToString())), "#/bookings/transfers"));
    }

    private async Task ForecastAsync(Guid userId, DateOnly today, List<Hint> hints, ForecastAnswer? given, CancellationToken ct)
    {
        var f = given ?? await forecast.ForecastAsync(userId, new(today.AddDays(HintRules.ForecastDays), null, null, null, "day", null), ct);
        if (f.FirstNegative is { } n && f.Start.Count > 0)
            hints.Add(new($"forecast:negative:{n.Day:yyyy-MM}", HintRules.Forecast, "hint.forecast", HintRules.Args(("day", n.Day.ToString("yyyy-MM-dd")), ("amount", n.Plan), ("currency", f.Currency)), "#/forecast"));
    }

    /// <summary>A category whose spending in the month so far is far above its usual (the median of its last six closed months).</summary>
    private async Task SpendingAsync(Guid userId, DateOnly today, List<Hint> hints, CancellationToken ct)
    {
        var currency = await report.ResolveAsync(userId, null, ct);
        var all = await categories.ListAsync(userId, ct);
        var savings = AnalysisService.SavingsTree(all).ToArray();
        var first = new DateOnly(today.Year, today.Month, 1);
        var months = Enumerable.Range(0, HintRules.UsualPeriods + 1).Select(i => first.AddMonths(-i)).ToList();      // this month first, then the closed ones
        // one pass over the seven months, split by month here
        var all7 = await analysis.CellsAsync(userId, AnalysisStore.ByCategoryMonth, months[^1], today, new(null, null), currency, savings, ct);
        var monthIndex = months.Select((m, i) => (m.ToString("yyyy-MM-dd"), i)).ToDictionary(x => x.Item1, x => x.i);
        var cells = Enumerable.Range(0, months.Count).Select(_ => new List<Cell>()).ToList();
        foreach (var c in all7)
        {
            var bar = c.Key!.IndexOf('|');
            if (monthIndex.TryGetValue(c.Key[(bar + 1)..], out var i)) cells[i].Add(c with { Key = bar == 0 ? null : c.Key[..bar] });
        }
        var book = await rates.LoadAsync(all7.Select(c => c.Currency).Append(currency), months[^1], today, ct);
        // each category's spending per month in the report currency; a month with a missing rate is not trusted and the category is left out of the comparison
        decimal? Spent(int month, string key)
        {
            var sum = new Sum(currency);
            foreach (var c in cells[month].Where(c => c.Key == key && c.Spend != 0)) sum.Add(book.Convert(-c.Spend, c.Currency, currency, c.RateDay ?? today));
            return sum.Total() is { Complete: true } t ? Math.Max(0, t.Amount) : null;
        }
        foreach (var key in cells[0].Where(c => c.Key is not null && c.Spend != 0).Select(c => c.Key!).Distinct())
        {
            if (Spent(0, key) is not { } current) continue;
            var closed = Enumerable.Range(1, HintRules.UsualPeriods).Select(i => Spent(i, key) ?? 0m).ToList();
            if (HintRules.SpendingAboveUsual(current, closed))
                hints.Add(new($"spending:{key.Replace("-", "")}:{first:yyyy-MM}", HintRules.Spending, "hint.spending", HintRules.Args(("categoryId", key), ("usual", MoneyJson.Text(decimal.Round(HintRules.Median(closed)))), ("currency", currency)), "#/analysis/period=month"));
        }
    }

    private async Task DataAsync(Guid userId, DateOnly today, List<Hint> hints, CancellationToken ct)
    {
        var covered = (await rates.CoveredAsync(today, ct)).ToHashSet();
        foreach (var c in await rates.HeldAsync(userId, ct))
            if (!covered.Contains(c)) hints.Add(new($"rate:{c}", HintRules.Data, "hint.rate", HintRules.Args(("currency", c)), "#/wealth"));
        var counted = (await accounts.AllAsync(userId, ct)).Where(WealthSources.Counts).ToList();
        var withBalance = (await balanceStore.LatestDayAsync(userId, [.. counted.Select(a => a.Id)], ct)).Select(b => b.AccountId).ToHashSet();
        foreach (var a in counted.Where(a => !withBalance.Contains(a.Id)))
            hints.Add(new($"balance:{a.Id:N}", HintRules.Data, "hint.balance", HintRules.Args(("name", a.Name)), "#/accounts"));
        foreach (var a in await assets.ListAsync(userId, ct))
            if (a.Fields.InNetWorth && a.Current is { } v && HintRules.ValuationOld(v.ValuedOn, today))
                hints.Add(new($"valuation:{a.Id:N}", HintRules.Data, "hint.valuation", HintRules.Args(("name", a.Fields.Name)), "#/wealth"));
    }
}
