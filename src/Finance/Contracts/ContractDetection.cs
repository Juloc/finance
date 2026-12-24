using Finance.Bookings;

namespace Finance.Contracts;

/// <summary>A booking as detection reads it: the day, the signed amount, the counterparty as the bank wrote it, its category (and that category's stable key) and account.</summary>
public sealed record DetectionRow(Guid Id, DateOnly Day, decimal Amount, string Currency, string Counterparty, Guid? CategoryId, Guid AccountId, string? CategoryKey = null);

/// <summary>A payment that comes back, found in the bookings: what the person is asked to confirm. Never stored (ARCHITECTURE 14.2).</summary>
public sealed record ContractProposal(string ProviderKey, string Name, string Direction, string Currency, string Cycle, int Interval, decimal Amount, decimal Confidence, int Payments,
    DateOnly FirstDay, DateOnly LastDay, DateOnly NextDay, Guid? CategoryId, Guid? AccountId, DateOnly? AnchorOn = null);

/// <summary>
/// Which payments come back (ARCHITECTURE 14.2; the numbers are FullWorth's <c>ContractDetectionService</c>). Pure: rows in, proposals out. Grouped by provider and
/// currency; at least three payments and two gaps; the cycle is told by the median gap, the amount by its median and its largest deviation; the confidence is
/// <c>0.45 × gap + 0.35 × amount + 0.20 × sample</c> and kept from 0.68. What stopped more than one rhythm ago is not proposed.
/// </summary>
public static class ContractDetection
{
    public const int LookbackDays = 450, MinPayments = 3, MinGaps = 2;
    public const decimal MaxVariation = 0.35m, MinConfidence = 0.68m, Sure = 0.85m;

    /// <summary>A yearly rhythm needs three payments, so it alone is looked for further back.</summary>
    public const int YearlyLookbackDays = 1200;
    /// <summary>Every four weeks is told from monthly by this many gaps at least, all of 27 to 29 days.</summary>
    public const int FourWeeklyGaps = 3;
    /// <summary>What a weekly or two-weekly payment may differ from the median: any shop is visited that often, a contract costs the same.</summary>
    public const decimal SteadyVariation = 0.05m;
    /// <summary>Two incoming payments not booked as salary are an income only from this amount on.</summary>
    public const decimal MinSalary = 500m;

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
    /// <param name="readTo">How far each account has been read: what is not there since then has not stopped. An account that is not named is read up to today.</param>
    public static List<ContractProposal> Find(IEnumerable<DetectionRow> rows, DateOnly today, IReadOnlyCollection<(string Key, string Currency, decimal Amount)> dismissed, IReadOnlyCollection<(string Key, string Currency, string Direction, decimal Amount)> existing,
        IReadOnlyCollection<(string Key, string Currency, string Direction, decimal Amount, DateOnly EndsOn)>? ended = null, IReadOnlyDictionary<Guid, DateOnly>? readTo = null)
    {
        var from = today.AddDays(-LookbackDays);
        var found = new List<ContractProposal>();
        bool Covered(ContractProposal p) => existing.Any(e => e.Currency == p.Currency && e.Direction == p.Direction && Counterparty.SameKey(e.Key, p.ProviderKey));
        // a second plan of a provider (one of two sizes paid side by side) is covered only by a contract of about its own size, so the other plan is still offered
        bool CoveredSize(ContractProposal p) => existing.Any(e => e.Currency == p.Currency && e.Direction == p.Direction && Counterparty.SameKey(e.Key, p.ProviderKey)
            && Math.Abs(Math.Abs(p.Amount) - Math.Abs(e.Amount)) <= Math.Abs(e.Amount) * MaxVariation);
        bool Dismissed(ContractProposal p) => dismissed.Any(d => Answers(p, d.Key, d.Currency, d.Amount));
        // more than one rhythm (and its window) without a payment, as far as the account of the last one has been read
        bool Stopped(ContractProposal p, List<DetectionRow> made)
        {
            var account = made.Last(r => r.Day == p.LastDay).AccountId;
            var read = readTo is not null && readTo.TryGetValue(account, out var until) && until < today ? until : today;
            return p.NextDay.AddDays(ContractSchedule.Window(p.Cycle, p.Interval)) < read;
        }
        var groups = rows.Where(r => r.Day >= today.AddDays(-YearlyLookbackDays) && r.Day <= today && r.Amount != 0 && Counterparty.ProviderKey(r.Counterparty).Length > 0)
            .GroupBy(r => (Key: Counterparty.ProviderKey(r.Counterparty), r.Currency, Income: r.Amount > 0));
        foreach (var group in groups)
        {
            var over = ended?.Where(e => e.Currency == group.Key.Currency && e.Direction == (group.Key.Income ? "income" : "expense") && Counterparty.SameKey(e.Key, group.Key.Key)).ToList() ?? [];
            var all = group.Where(r => !over.Any(e => r.Day <= e.EndsOn && Math.Abs(Math.Abs(r.Amount) - e.Amount) <= e.Amount * MaxVariation)).OrderBy(r => r.Day).ThenBy(r => r.Id).ToList();
            var plans = Plans(all.Where(r => r.Day >= from).ToList(), group.Key.Key, group.Key.Income, Stopped);
            // a year's rhythm is looked for further back, and only that one
            if (all.Count >= MinPayments && all[^1].Day.DayNumber - all[0].Day.DayNumber >= MinGaps * 340)
                plans.AddRange(Plans(all, group.Key.Key, group.Key.Income, Stopped).Where(p => p.Proposal.Cycle == "yearly"));
            foreach (var (p, whole) in plans)
            {
                // the only proposal of payments that come back as a whole is covered by any contract of the provider, a plan among others by one of its size
                var covered = whole && plans.Count == 1 ? Covered(p) : CoveredSize(p);
                if (!covered && !Dismissed(p)) found.Add(p);
            }
        }
        // one per provider, currency, cycle, interval and amount: the one with the higher confidence, then more payments
        return [.. found.GroupBy(p => (p.ProviderKey, p.Currency, p.Direction, p.Cycle, p.Interval, p.Amount))
            .Select(g => g.OrderByDescending(p => p.Confidence).ThenByDescending(p => p.Payments).First())
            .OrderByDescending(p => p.Confidence).ThenByDescending(p => p.Payments).ThenBy(p => p.ProviderKey, StringComparer.Ordinal)];
    }

    /// <summary>
    /// The proposals of one provider's payments that still run, and whether all of them together come back. Outgoing payments of one exact amount that come in a full
    /// rhythm of their own are taken first: two plans of near amounts are not one plan of twice the rhythm. The rest is read as one, else size by size.
    /// </summary>
    private static List<(ContractProposal Proposal, bool Whole)> Plans(List<DetectionRow> all, string key, bool income, Func<ContractProposal, List<DetectionRow>, bool> stopped)
    {
        ContractProposal? Read(List<DetectionRow> rows) => Evaluate(rows, key, income) ?? (income ? EvaluateIncome(rows, key) : null);
        var plans = new List<(ContractProposal Proposal, List<DetectionRow> Rows)>();
        var rest = all;
        if (!income)
            foreach (var exact in all.GroupBy(r => Math.Abs(r.Amount)).Where(g => g.Count() >= MinPayments).OrderByDescending(g => g.Count()).ThenBy(g => g.Key).ToList())
            {
                var own = exact.ToList();
                // one that stopped, or that has holes, is an earlier price or a chance of equal amounts: it is read with the others
                if (Evaluate(own, key, income) is not { } plan || !Gaps(own).All(g => Fits(g, plan.Cycle, plan.Interval)) || stopped(plan, own)) continue;
                // of the other rhythms, monthly and yearly speak for themselves; a sparser one may be every other payment of a bill that varies
                if (plan.Cycle != "yearly" && (plan.Cycle, plan.Interval) != ("monthly", 1))
                {
                    var near = rest.Where(r => Math.Abs(r.Amount) != exact.Key && Math.Abs(Math.Abs(r.Amount) - exact.Key) <= exact.Key * MaxVariation).ToList();
                    if (near.Count > 0 && Evaluate([.. own.Concat(near).OrderBy(r => r.Day).ThenBy(r => r.Id)], key, income) is not null) continue;
                }
                plans.Add((plan, own));
                rest = [.. rest.Except(own)];
            }
        var whole = Read(all) is not null;
        if (rest.Count > 0)
        {
            // one provider with two payments of different size (two plans): each size is looked at for itself
            if (Read(rest) is { } joined) plans.Add((joined, rest));
            else foreach (var cluster in Cluster(rest)) if (Evaluate(cluster, key, income) is { } p) plans.Add((p, cluster));
        }
        return [.. plans.Where(p => !stopped(p.Proposal, p.Rows)).Select(p => (p.Proposal, whole))];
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
    private static ContractProposal? EvaluateIncome(List<DetectionRow> rows, string key)
    {
        if (rows.Count < MinIncomePayments) return null;
        var median = UpperMedian(rows.Select(r => Math.Abs(r.Amount)));
        if (median <= 0) return null;
        var near = rows.Where(r => Math.Abs(Math.Abs(r.Amount) - median) <= median * IncomeVariation).ToList();
        if (near.Count < MinIncomePayments) return null;

        // the usual day: the one that keeps every payment closest (by the largest, then the mean distance), counted on a circle of 31 days
        var center = Center([.. near.Select(r => r.Day.Day)]);
        var inWindow = near.Where(r => Math.Abs(Offset(r.Day.Day, center)) <= IncomeDayWindow).ToList();

        // one payment per month of pay (a payment on the 3rd belongs to the month before it, when the usual day is the 29th): the one nearest the median
        // (a day far before the usual one in the month is paid after the month end: it belongs to the month before; a day far after it, paid early, to the month after)
        int PayMonth(DateOnly d) { var raw = d.Day - center; return d.Year * 12 + d.Month + (raw < -(MonthCircle / 2) ? -1 : raw > MonthCircle / 2 ? 1 : 0); }
        var perMonth = inWindow.GroupBy(r => PayMonth(r.Day))
            .Select(g => (Month: g.Key, Row: g.OrderBy(r => Math.Abs(Math.Abs(r.Amount) - median)).ThenByDescending(r => r.Day).ThenBy(r => r.Id).First()))
            .OrderBy(m => m.Month).ToList();
        if (perMonth.Count == 0) return null;                                                      // no payment near the usual day (amounts spread over the month)
        var span = perMonth[^1].Month - perMonth[0].Month + 1;
        // two payments only when they are in months that follow each other
        if (perMonth.Count < MinIncomePayments || perMonth.Count < MinPayments && span != 2) return null;
        if (perMonth.Count < Math.Ceiling(span * 0.7)) return null;

        var kept = perMonth.Select(m => m.Row).OrderBy(r => r.Day).ThenBy(r => r.Id).ToList();
        var variation = kept.Max(r => Math.Abs(Math.Abs(r.Amount) - median)) / median;
        var dayScore = Math.Max(0m, 1m - (decimal)kept.Average(r => Math.Abs(Offset(r.Day.Day, center))) / (IncomeDayWindow + 1));
        var confidence = Math.Round(0.45m * dayScore + 0.35m * Math.Max(0m, 1m - variation) + 0.20m * Math.Min(1m, kept.Count / 6m), 4, MidpointRounding.AwayFromZero);
        if (kept.Count < MinPayments) confidence = Math.Min(confidence, Sure - 0.01m);               // two payments are "likely", never "sure"
        if (confidence < MinConfidence) return null;

        var last = kept[^1].Day;
        if (kept.Count < MinPayments && !SalaryLike(kept)) return null;
        var name = kept.GroupBy(r => r.Counterparty).OrderByDescending(g => g.Count()).ThenBy(g => g.Key, StringComparer.Ordinal).First().Key;
        Guid? Most(IEnumerable<Guid?> ids) => ids.Where(i => i is not null).GroupBy(i => i).OrderByDescending(g => g.Count()).ThenBy(g => g.Key).Select(g => g.Key).FirstOrDefault();
        return OnUsualDay(new ContractProposal(key, name, "income", kept[0].Currency, "monthly", 1, median, confidence, kept.Count, kept[0].Day, last, ContractCycle.Occurrence(last, "monthly", 1, 1),
            Most(kept.Select(r => r.CategoryId)), Most(kept.Select(r => (Guid?)r.AccountId))), kept);
    }

    /// <summary>Two payments are an income only when they look like pay: one of them is booked as salary, or both are sizeable and booked as no other kind of income.</summary>
    private static bool SalaryLike(List<DetectionRow> rows) =>
        rows.Any(r => r.CategoryKey == "income.salary") || rows.All(r => r.CategoryKey is null or "income" && r.Amount >= MinSalary);

    /// <summary>The day of the month that keeps every one of the days closest (by the largest, then the mean distance), counted on a circle of 31 days.</summary>
    private static int Center(List<int> days)
    {
        static int Distance(int a, int b) => Math.Min(Math.Abs(a - b), MonthCircle - Math.Abs(a - b));
        return Enumerable.Range(1, MonthCircle).OrderBy(c => days.Max(d => Distance(d, c))).ThenBy(c => days.Average(d => Distance(d, c))).ThenBy(c => c).First();
    }

    private static int Offset(int day, int center)
    {
        var delta = day - center;
        return delta > MonthCircle / 2 ? delta - MonthCircle : delta < -(MonthCircle / 2) ? delta + MonthCircle : delta;
    }

    /// <summary>
    /// A monthly income anchored on its usual day of the month (the middle one of the last six payments), not on the day of the last one, which a weekend or a holiday
    /// moved. The next day is the usual day after the one the last payment stands for.
    /// </summary>
    private static ContractProposal OnUsualDay(ContractProposal p, List<DetectionRow> rows)
    {
        var days = rows.TakeLast(6).Select(r => r.Day.Day).ToList();
        var center = Center(days);
        var usual = ((center - 1 + UpperMedian(days.Select(d => Offset(d, center)))) % MonthCircle + MonthCircle) % MonthCircle + 1;
        var month = new DateOnly(p.LastDay.Year, p.LastDay.Month, 1);
        DateOnly In(DateOnly m) => new(m.Year, m.Month, Math.Min(usual, DateTime.DaysInMonth(m.Year, m.Month)));
        var paidFor = new[] { month.AddMonths(-1), month, month.AddMonths(1) }.OrderBy(m => Math.Abs(In(m).DayNumber - p.LastDay.DayNumber)).First();
        // counted from a month that has the day, so a short month does not pull the later ones forward
        var from = paidFor;
        while (DateTime.DaysInMonth(from.Year, from.Month) < usual) from = from.AddMonths(-1);
        var anchor = In(from);
        var n = 0;
        while (ContractCycle.Occurrence(anchor, "monthly", 1, n) <= In(paidFor)) n++;
        return p with { AnchorOn = anchor, NextDay = ContractCycle.Occurrence(anchor, "monthly", 1, n) };
    }

    private static List<int> Gaps(List<DetectionRow> rows)
    {
        var gaps = new List<int>();
        for (var i = 1; i < rows.Count; i++)
            if (rows[i].Day.DayNumber - rows[i - 1].Day.DayNumber is > 0 and var gap) gaps.Add(gap);
        return gaps;
    }

    /// <summary>Whether a gap in days is one of this rhythm.</summary>
    private static bool Fits(int gap, string cycle, int interval) =>
        cycle == "weekly" && interval == 4 ? gap is >= 27 and <= 29 : CycleOf(gap) is { } of && of.Cycle == cycle && of.Interval == interval;

    private static ContractProposal? Evaluate(List<DetectionRow> rows, string key, bool income)
    {
        if (rows.Count < MinPayments) return null;
        var gaps = Gaps(rows);
        if (gaps.Count < MinGaps) return null;
        var medianGap = UpperMedian(gaps);
        var rhythm = gaps.Count >= FourWeeklyGaps && gaps.All(g => Fits(g, "weekly", 4)) ? ("weekly", 4) : CycleOf(medianGap);
        if (rhythm is not var (cycle, interval)) return null;
        // with three payments, and for a year's rhythm, every gap has to be one of it
        if ((gaps.Count == MinGaps || cycle == "yearly") && !gaps.All(g => Fits(g, cycle, interval))) return null;

        var amounts = rows.Select(r => Math.Abs(r.Amount)).ToList();
        var median = UpperMedian(amounts);
        var variation = amounts.Max(a => Math.Abs(a - median)) / median;
        if (variation > MaxVariation || cycle == "weekly" && interval <= 2 && variation > SteadyVariation) return null;

        var gapScore = Math.Max(0m, 1m - (decimal)gaps.Average(g => Math.Abs(g - medianGap)) / Math.Max(1, medianGap));
        var amountScore = Math.Max(0m, 1m - variation);
        var sampleScore = Math.Min(1m, rows.Count / 6m);
        var confidence = Math.Round(0.45m * gapScore + 0.35m * amountScore + 0.20m * sampleScore, 4, MidpointRounding.AwayFromZero);
        if (confidence < MinConfidence) return null;

        var last = rows[^1].Day;
        var name = rows.GroupBy(r => r.Counterparty).OrderByDescending(g => g.Count()).ThenBy(g => g.Key, StringComparer.Ordinal).First().Key;
        Guid? Most(IEnumerable<Guid?> ids) => ids.Where(i => i is not null).GroupBy(i => i).OrderByDescending(g => g.Count()).ThenBy(g => g.Key).Select(g => g.Key).FirstOrDefault();
        var proposal = new ContractProposal(key, name, income ? "income" : "expense", rows[0].Currency, cycle, interval, median, confidence, rows.Count, rows[0].Day, last,
            ContractCycle.Occurrence(last, cycle, interval, 1), Most(rows.Select(r => r.CategoryId)), Most(rows.Select(r => (Guid?)r.AccountId)));
        return income && (cycle, interval) == ("monthly", 1) ? OnUsualDay(proposal, rows) : proposal;
    }
}
