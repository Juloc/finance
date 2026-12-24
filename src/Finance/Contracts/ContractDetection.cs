using Finance.Bookings;

namespace Finance.Contracts;

/// <summary>A booking as detection reads it: the day, the signed amount, the counterparty as the bank wrote it, its category and account.</summary>
public sealed record DetectionRow(Guid Id, DateOnly Day, decimal Amount, string Currency, string Counterparty, Guid? CategoryId, Guid AccountId);

/// <summary>A payment that comes back, found in the bookings: what the person is asked to confirm. Never stored (ARCHITECTURE 14.2).</summary>
public sealed record ContractProposal(string ProviderKey, string Name, string Direction, string Currency, string Cycle, int Interval, decimal Amount, decimal Confidence, int Payments,
    DateOnly FirstDay, DateOnly LastDay, DateOnly NextDay, Guid? CategoryId, Guid? AccountId);

/// <summary>
/// Which payments come back (ARCHITECTURE 14.2; the numbers are FullWorth's <c>ContractDetectionService</c>). Pure: rows in, proposals out. Grouped by provider and
/// currency; at least three payments and two gaps; the cycle is told by the median gap, the amount by its median and its largest deviation; the confidence is
/// <c>0.45 × gap + 0.35 × amount + 0.20 × sample</c> and kept from 0.68.
/// </summary>
public static class ContractDetection
{
    public const int LookbackDays = 450, MinPayments = 3, MinGaps = 2;
    public const decimal MaxVariation = 0.35m, MinConfidence = 0.68m, Sure = 0.85m;

    /// <summary>Income that comes monthly (a salary) is read by the day of the month, not by the gap in days: its amount may differ by this much from the median, and its day may lie this many days from the usual day, across the end of a month.</summary>
    public const decimal IncomeVariation = 0.15m;
    public const int IncomeDayWindow = 5;

    /// <summary>A salary in two months that follow each other is already proposed, as "likely" (never "sure"): a bank that gives 90 days holds only two or three, and a salary missing
    /// under Verträge is the first thing a person notices. Any other rhythm still needs <see cref="MinPayments"/>.</summary>
    public const int MinIncomePayments = 2;
    private const int MonthCircle = 31;

    /// <summary>The cycle and interval a median gap in days stands for, or null when it is none of the known rhythms.</summary>
    public static (string Cycle, int Interval)? CycleOf(int medianGap) => medianGap switch
    {
        >= 5 and <= 9 => ("weekly", 1),
        >= 12 and <= 16 => ("weekly", 2),
        >= 25 and <= 36 => ("monthly", 1),
        >= 55 and <= 70 => ("monthly", 2),
        >= 80 and <= 100 => ("quarterly", 1),
        >= 170 and <= 195 => ("monthly", 6),
        >= 340 and <= 385 => ("yearly", 1),
        _ => null,
    };

    /// <summary>The upper middle of the values (for an even count the larger of the two in the middle).</summary>
    public static T UpperMedian<T>(IEnumerable<T> values) where T : IComparable<T>
    {
        var sorted = values.Order().ToArray();
        return sorted[sorted.Length / 2];
    }

    /// <param name="dismissed">What the person said "no" to: a provider, a currency and the size of the proposal (0: every size of that provider).</param>
    /// <param name="existing">The provider keys that running contracts cover (a contract's own and its aliases, with the contract's currency and direction): a proposal of such a provider is not made again, whatever its amount (the amount of a contract changes, and "Gehört zu" gives it another provider).</param>
    /// <param name="ended">The same of contracts that have ended: each covers its provider's payments of about its size up to its end only, so what is paid after it is looked at again.</param>
    public static List<ContractProposal> Find(IEnumerable<DetectionRow> rows, DateOnly today, IReadOnlyCollection<(string Key, string Currency, decimal Amount)> dismissed, IReadOnlyCollection<(string Key, string Currency, string Direction, decimal Amount)> existing,
        IReadOnlyCollection<(string Key, string Currency, string Direction, decimal Amount, DateOnly EndsOn)>? ended = null)
    {
        var from = today.AddDays(-LookbackDays);
        var found = new List<ContractProposal>();
        bool Covered(ContractProposal p) => existing.Any(e => e.Currency == p.Currency && e.Direction == p.Direction && Counterparty.SameKey(e.Key, p.ProviderKey));
        // a second plan of a provider (one of two sizes paid side by side) is covered only by a contract of about its own size, so the other plan is still offered
        bool CoveredSize(ContractProposal p) => existing.Any(e => e.Currency == p.Currency && e.Direction == p.Direction && Counterparty.SameKey(e.Key, p.ProviderKey)
            && Math.Abs(Math.Abs(p.Amount) - Math.Abs(e.Amount)) <= Math.Abs(e.Amount) * MaxVariation);
        bool Dismissed(ContractProposal p) => dismissed.Any(d => Answers(p, d.Key, d.Currency, d.Amount));
        var groups = rows.Where(r => r.Day >= from && r.Day <= today && r.Amount != 0 && Counterparty.ProviderKey(r.Counterparty).Length > 0)
            .GroupBy(r => (Key: Counterparty.ProviderKey(r.Counterparty), r.Currency, Income: r.Amount > 0));
        foreach (var group in groups)
        {
            var over = ended?.Where(e => e.Currency == group.Key.Currency && e.Direction == (group.Key.Income ? "income" : "expense") && Counterparty.SameKey(e.Key, group.Key.Key)).ToList() ?? [];
            var all = group.Where(r => !over.Any(e => r.Day <= e.EndsOn && Math.Abs(Math.Abs(r.Amount) - e.Amount) <= e.Amount * MaxVariation)).OrderBy(r => r.Day).ThenBy(r => r.Id).ToList();
            var whole = Evaluate(all, group.Key.Key, group.Key.Income);
            // income that moves its day or has an odd payment between (a salary on the 25th, then on the 3rd; a bonus) is read by the day of the month
            whole ??= group.Key.Income ? EvaluateIncome(all, group.Key.Key, today) : null;
            if (whole is not null) { if (!Covered(whole) && !Dismissed(whole)) found.Add(whole); continue; }
            // one provider with two payments of different size (two plans): each size is looked at for itself, and is covered by a contract of its own size
            foreach (var cluster in Cluster(all))
                if (Evaluate(cluster, group.Key.Key, group.Key.Income) is { } p && !CoveredSize(p) && !Dismissed(p)) found.Add(p);
        }
        // one per provider, currency, cycle, interval and amount: the one with the higher confidence, then more payments
        return [.. found.GroupBy(p => (p.ProviderKey, p.Currency, p.Direction, p.Cycle, p.Interval, p.Amount))
            .Select(g => g.OrderByDescending(p => p.Confidence).ThenByDescending(p => p.Payments).First())
            .OrderByDescending(p => p.Confidence).ThenByDescending(p => p.Payments).ThenBy(p => p.ProviderKey, StringComparer.Ordinal)];
    }

    /// <summary>Whether an answer the person gave (a provider, a currency, a size; 0: every size) is about this proposal: a size within the allowed variation is the same one.</summary>
    public static bool Answers(ContractProposal p, string key, string currency, decimal amount) => currency == p.Currency && key == p.ProviderKey && (amount == 0 || Math.Abs(p.Amount - amount) <= amount * MaxVariation);

    /// <summary>Amounts that lie within the allowed variation of the first of their cluster; a cluster of fewer than three payments cannot be a contract.</summary>
    private static IEnumerable<List<DetectionRow>> Cluster(List<DetectionRow> rows)
    {
        var clusters = new List<List<DetectionRow>>();
        foreach (var row in rows.OrderBy(r => Math.Abs(r.Amount)))
        {
            var last = clusters.LastOrDefault();
            if (last is not null && Math.Abs(row.Amount) <= Math.Abs(last[0].Amount) * (1 + MaxVariation)) last.Add(row);
            else clusters.Add([row]);
        }
        return clusters.Where(c => c.Count >= MinPayments).Select(c => c.OrderBy(r => r.Day).ThenBy(r => r.Id).ToList());
    }

    /// <summary>
    /// Monthly income read by the day of the month (ARCHITECTURE 14.2, the salary rule): payments within <see cref="IncomeVariation"/> of the median amount (a bonus or an advance is left out), whose day of the month lies within
    /// <see cref="IncomeDayWindow"/> days of one usual day, counted round the end of the month (the 25th and the 3rd are 5 days from the 29th). One payment per month at most (the nearest to the median), at least three, and the months
    /// between the first and the last mostly there. Pure; null when it is no such income.
    /// </summary>
    private static ContractProposal? EvaluateIncome(List<DetectionRow> rows, string key, DateOnly today)
    {
        if (rows.Count < MinIncomePayments) return null;
        var median = UpperMedian(rows.Select(r => Math.Abs(r.Amount)));
        if (median <= 0) return null;
        var near = rows.Where(r => Math.Abs(Math.Abs(r.Amount) - median) <= median * IncomeVariation).ToList();
        if (near.Count < MinIncomePayments) return null;

        // the usual day: the one that keeps every payment closest (by the largest, then the mean distance), counted on a circle of 31 days
        static int Distance(int a, int b) => Math.Min(Math.Abs(a - b), MonthCircle - Math.Abs(a - b));
        var center = Enumerable.Range(1, MonthCircle).OrderBy(c => near.Max(r => Distance(r.Day.Day, c))).ThenBy(c => near.Average(r => Distance(r.Day.Day, c))).ThenBy(c => c).First();
        int Offset(DateOnly d) { var delta = d.Day - center; return delta > MonthCircle / 2 ? delta - MonthCircle : delta < -(MonthCircle / 2) ? delta + MonthCircle : delta; }
        var inWindow = near.Where(r => Math.Abs(Offset(r.Day)) <= IncomeDayWindow).ToList();

        // one payment per month of pay (a payment on the 3rd belongs to the month before it, when the usual day is the 29th): the one nearest the median
        // (a day far before the usual one in the month is paid after the month end: it belongs to the month before; a day far after it, paid early, to the month after)
        int PayMonth(DateOnly d) { var raw = d.Day - center; return d.Year * 12 + d.Month + (raw < -(MonthCircle / 2) ? -1 : raw > MonthCircle / 2 ? 1 : 0); }
        var perMonth = inWindow.GroupBy(r => PayMonth(r.Day))
            .Select(g => (Month: g.Key, Row: g.OrderBy(r => Math.Abs(Math.Abs(r.Amount) - median)).ThenByDescending(r => r.Day).ThenBy(r => r.Id).First()))
            .OrderBy(m => m.Month).ToList();
        if (perMonth.Count == 0) return null;                                                      // no payment near the usual day (amounts spread over the month)
        var span = perMonth[^1].Month - perMonth[0].Month + 1;
        // two payments only when they are in months that follow each other and the second is recent (a pay that has stopped is no proposal)
        if (perMonth.Count < MinIncomePayments || perMonth.Count < MinPayments && span != 2) return null;
        if (perMonth.Count < Math.Ceiling(span * 0.7)) return null;

        var kept = perMonth.Select(m => m.Row).OrderBy(r => r.Day).ThenBy(r => r.Id).ToList();
        var variation = kept.Max(r => Math.Abs(Math.Abs(r.Amount) - median)) / median;
        var dayScore = Math.Max(0m, 1m - (decimal)kept.Average(r => Math.Abs(Offset(r.Day))) / (IncomeDayWindow + 1));
        var confidence = Math.Round(0.45m * dayScore + 0.35m * Math.Max(0m, 1m - variation) + 0.20m * Math.Min(1m, kept.Count / 6m), 4, MidpointRounding.AwayFromZero);
        if (kept.Count < MinPayments) confidence = Math.Min(confidence, Sure - 0.01m);               // two payments are "likely", never "sure"
        if (confidence < MinConfidence) return null;

        var last = kept[^1].Day;
        if (kept.Count < MinPayments && today.DayNumber - last.DayNumber > 45) return null;
        var name = kept.GroupBy(r => r.Counterparty).OrderByDescending(g => g.Count()).ThenBy(g => g.Key, StringComparer.Ordinal).First().Key;
        Guid? Most(IEnumerable<Guid?> ids) => ids.Where(i => i is not null).GroupBy(i => i).OrderByDescending(g => g.Count()).ThenBy(g => g.Key).Select(g => g.Key).FirstOrDefault();
        return new ContractProposal(key, name, "income", kept[0].Currency, "monthly", 1, median, confidence, kept.Count, kept[0].Day, last, ContractCycle.Occurrence(last, "monthly", 1, 1),
            Most(kept.Select(r => r.CategoryId)), Most(kept.Select(r => (Guid?)r.AccountId)));
    }

    private static ContractProposal? Evaluate(List<DetectionRow> rows, string key, bool income)
    {
        if (rows.Count < MinPayments) return null;
        var gaps = new List<int>();
        for (var i = 1; i < rows.Count; i++)
            if (rows[i].Day.DayNumber - rows[i - 1].Day.DayNumber is > 0 and var gap) gaps.Add(gap);
        if (gaps.Count < MinGaps) return null;
        var medianGap = UpperMedian(gaps);
        if (CycleOf(medianGap) is not var (cycle, interval)) return null;

        var amounts = rows.Select(r => Math.Abs(r.Amount)).ToList();
        var median = UpperMedian(amounts);
        var variation = amounts.Max(a => Math.Abs(a - median)) / median;
        if (variation > MaxVariation) return null;

        var gapScore = Math.Max(0m, 1m - (decimal)gaps.Average(g => Math.Abs(g - medianGap)) / Math.Max(1, medianGap));
        var amountScore = Math.Max(0m, 1m - variation);
        var sampleScore = Math.Min(1m, rows.Count / 6m);
        var confidence = Math.Round(0.45m * gapScore + 0.35m * amountScore + 0.20m * sampleScore, 4, MidpointRounding.AwayFromZero);
        if (confidence < MinConfidence) return null;

        var last = rows[^1].Day;
        var name = rows.GroupBy(r => r.Counterparty).OrderByDescending(g => g.Count()).ThenBy(g => g.Key, StringComparer.Ordinal).First().Key;
        Guid? Most(IEnumerable<Guid?> ids) => ids.Where(i => i is not null).GroupBy(i => i).OrderByDescending(g => g.Count()).ThenBy(g => g.Key).Select(g => g.Key).FirstOrDefault();
        return new ContractProposal(key, name, income ? "income" : "expense", rows[0].Currency, cycle, interval, median, confidence, rows.Count, rows[0].Day, last,
            ContractCycle.Occurrence(last, cycle, interval, 1), Most(rows.Select(r => r.CategoryId)), Most(rows.Select(r => (Guid?)r.AccountId)));
    }
}
