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
    /// <param name="existing">The contracts that already exist: a proposal of the same provider, currency and direction whose amount lies within 35 % of one of them is not made again; another size of the provider is.</param>
    public static List<ContractProposal> Find(IEnumerable<DetectionRow> rows, DateOnly today, IReadOnlyCollection<(string Key, string Currency, decimal Amount)> dismissed, IReadOnlyCollection<(string Key, string Currency, string Direction, decimal Amount)> existing)
    {
        var from = today.AddDays(-LookbackDays);
        var found = new List<ContractProposal>();
        bool Covered(ContractProposal p) => existing.Any(e => e.Currency == p.Currency && e.Direction == p.Direction && Counterparty.SameKey(e.Key, p.ProviderKey) && Math.Abs(p.Amount - e.Amount) <= e.Amount * MaxVariation);
        bool Dismissed(ContractProposal p)
        {
            var digits = Money.Digits(p.Currency);
            return dismissed.Any(d => d.Currency == p.Currency && d.Key == p.ProviderKey && (d.Amount == 0 || Math.Round(d.Amount, digits, MidpointRounding.AwayFromZero) == Math.Round(p.Amount, digits, MidpointRounding.AwayFromZero)));
        }
        var groups = rows.Where(r => r.Day >= from && r.Day <= today && r.Amount != 0 && Counterparty.ProviderKey(r.Counterparty).Length > 0)
            .GroupBy(r => (Key: Counterparty.ProviderKey(r.Counterparty), r.Currency, Income: r.Amount > 0));
        foreach (var group in groups)
        {
            var all = group.OrderBy(r => r.Day).ThenBy(r => r.Id).ToList();
            var whole = Evaluate(all, group.Key.Key, group.Key.Income);
            if (whole is not null) { if (!Covered(whole) && !Dismissed(whole)) found.Add(whole); continue; }
            // one provider with two payments of different size (two plans): each size is looked at for itself, and is covered by a contract of its own size
            foreach (var cluster in Cluster(all))
                if (Evaluate(cluster, group.Key.Key, group.Key.Income) is { } p && !Covered(p) && !Dismissed(p)) found.Add(p);
        }
        // one per provider, currency, cycle, interval and amount: the one with the higher confidence, then more payments
        return [.. found.GroupBy(p => (p.ProviderKey, p.Currency, p.Direction, p.Cycle, p.Interval, p.Amount))
            .Select(g => g.OrderByDescending(p => p.Confidence).ThenByDescending(p => p.Payments).First())
            .OrderByDescending(p => p.Confidence).ThenByDescending(p => p.Payments).ThenBy(p => p.ProviderKey, StringComparer.Ordinal)];
    }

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
