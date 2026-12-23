using Finance.Budgets;
using Finance.Rates;

namespace Finance.Forecast;

/// <summary>One counted booking of the past as the behaviour reads it: its day, signed amount, currency, where it belongs, and the contract it was linked to. <see cref="Out"/> is spending (an expense, or a refund that reduces one).
/// The name, the category's key and its mark are for the picture, which says what was paid on a day.</summary>
public sealed record HistoryRow(DateOnly Day, decimal Amount, string Currency, Guid? CategoryId, Guid AccountId, Guid? MerchantId, Guid? ContractId, bool Out, string Label = "", string? CategoryKey = null, string? Icon = null, int? Color = null);

/// <summary>
/// What the person's own habits add to the plan (the "aktuelles Verhalten"): a daily rate of everyday spending and of other income, and how far a typical month strays from it (<see cref="LowMonth"/> is at most 0, <see cref="HighMonth"/> at least 0,
/// both per 30 days of net money). <see cref="Basis"/> says what was read: "none" (too little history), "days90" (three blocks of 30 days) or "months6" (six calendar months). Amounts are in the report currency.
/// </summary>
public sealed record Behaviour(string Basis, decimal SpendPerDay, decimal IncomePerDay, decimal LowMonth, decimal HighMonth, int Blocks, IReadOnlyCollection<string> Missing)
{
    public static readonly Behaviour None = new("none", 0, 0, 0, 0, 0, []);
    public bool Any => Basis != "none";
}

/// <summary>
/// The behaviour of the forecast, pure (no clock, no database): from the booked rows of the last months, leave out what something else already explains (a payment linked to a contract, spending a budget covers, a transfer between own accounts
/// never gets here), leave out single big one-offs (above the 95th percentile of its kind), and take the <b>median</b> of the daily rate of each block (30 days, or a calendar month): one odd month moves nothing. The spread of the blocks (the
/// 25th to 75th percentile of the net money) is the band. Nothing here is counted twice: a budget REPLACES the behaviour of what it covers, a contract replaces its own payments, and a proposal that is not accepted is no contract, so its past
/// payments are behaviour.
/// </summary>
public static class ForecastMath
{
    /// <summary>A pending row older than this many days is left out of the forecast: the bank has most likely dropped it.</summary>
    public const int StalePendingDays = 14;
    public static bool StalePending(DateOnly? day, DateOnly today) => day is { } d && d < today.AddDays(-StalePendingDays);

    public const int MinHistoryDays = 28, MinTrimRows = 20, MinBlockDays = 15, BlockDays = 30, BlockCount = 3, Months = 6;
    public const double TrimPercentile = 0.95;

    /// <summary>
    /// Whether a booked row is spending for the behaviour: an expense, a refund (linked to its original), or a positive row in a category outside the income tree (a reversal of an expense). A positive row that is uncategorised or sits in
    /// "income" (salary, benefits, interest) is income; the refunds category of the income tree is a refund, not income.
    /// </summary>
    public static bool IsOut(decimal amount, bool linkedRefund, string? categoryKey) =>
        amount < 0 || linkedRefund || categoryKey is not null && (categoryKey != "income" && !categoryKey.StartsWith("income.", StringComparison.Ordinal) || categoryKey == "income.refunds");

    /// <summary>The p-th percentile (0..1) by linear interpolation between the closest values; 0 for none.</summary>
    public static decimal Percentile(IReadOnlyList<decimal> values, double p)
    {
        if (values.Count == 0) return 0;
        var sorted = values.Order().ToArray();
        var at = p * (sorted.Length - 1);
        var (lo, hi) = ((int)Math.Floor(at), (int)Math.Ceiling(at));
        return sorted[lo] + (sorted[hi] - sorted[lo]) * (decimal)(at - lo);
    }

    public static decimal Median(IReadOnlyList<decimal> values) => Percentile(values, 0.5);

    /// <summary>Whether a budget of one of the scopes counts the row: every kind the scope names (categories, accounts, merchants) must match; a scope that names none counts all spending. Collections are not read here (a stopgap: that kind is ignored).</summary>
    public static bool BudgetCovers(IEnumerable<ScopeSet> scopes, HistoryRow r) => r.Out && scopes.Any(s =>
        (s.Categories.Length == 0 || r.CategoryId is { } c && s.Categories.Contains(c))
        && (s.Accounts.Length == 0 || s.Accounts.Contains(r.AccountId))
        && (s.Merchants.Length == 0 || r.MerchantId is { } m && s.Merchants.Contains(m)));

    /// <summary>The rows nothing else explains: not linked to a contract the forecast counts, and spending not covered by a budget. Several currencies are converted at today's rate; a currency without one leaves its rows out and is named.</summary>
    public static (List<(HistoryRow Row, decimal Amount)> Rows, SortedSet<string> Missing) Unexplained(IEnumerable<HistoryRow> history, IEnumerable<ScopeSet> budgets, ISet<Guid> contracts, RateBook book, string currency, DateOnly today)
    {
        var scopes = budgets.ToList();
        var (rows, missing) = (new List<(HistoryRow, decimal)>(), new SortedSet<string>(StringComparer.Ordinal));
        foreach (var r in history)
        {
            if (r.ContractId is { } id && contracts.Contains(id) || BudgetCovers(scopes, r)) continue;
            var c = book.Convert(r.Amount, r.Currency, currency, today);
            if (c.Value is { } v) rows.Add((r, v.Amount)); else missing.Add(c.MissingCurrency!);
        }
        return (rows, missing);
    }

    /// <summary>
    /// The behaviour as of <paramref name="today"/>. <paramref name="firstDay"/> is the day of the oldest booked row of the person (null for none): less than <see cref="MinHistoryDays"/> days of history gives <see cref="Behaviour.None"/>.
    /// Two readings are made, three blocks of 30 days and (when the history reaches back that far) the six last calendar months; the one whose spending strays less from block to block is taken.
    /// </summary>
    public static Behaviour Estimate(DateOnly today, DateOnly? firstDay, IEnumerable<HistoryRow> history, IEnumerable<ScopeSet> budgets, ISet<Guid> contracts, RateBook book, string currency)
    {
        var (rows, missing) = Unexplained(history, budgets, contracts, book, currency, today);
        if (firstDay is not { } first || today.DayNumber - first.DayNumber < MinHistoryDays) return Behaviour.None with { Missing = missing };

        // single big one-offs (above the 95th percentile of their kind) are left out, when there are enough rows to know what is big
        var spend = rows.Where(x => x.Row.Out).Select(x => -x.Amount).ToList();
        var income = rows.Where(x => !x.Row.Out && x.Amount > 0).Select(x => x.Amount).ToList();
        decimal Cap(List<decimal> v) => v.Count >= MinTrimRows ? Percentile(v, TrimPercentile) : decimal.MaxValue;
        var (spendCap, incomeCap) = (Cap(spend), Cap(income));
        var kept = rows.Where(x => x.Row.Out ? -x.Amount <= spendCap : x.Amount > 0 && x.Amount <= incomeCap).ToList();

        // the blocks of each reading: (first day, last day) each
        var days90 = Enumerable.Range(0, BlockCount).Select(i => (Start: today.AddDays(-BlockDays * (i + 1)), End: today.AddDays(-BlockDays * i - 1))).ToList();
        var monthStart = new DateOnly(today.Year, today.Month, 1);
        var months6 = Enumerable.Range(1, Months).Select(i => (Start: monthStart.AddMonths(-i), End: monthStart.AddMonths(-i + 1).AddDays(-1))).ToList();
        var a = Read(days90, first, kept);
        var b = first <= months6[^1].Start ? Read(months6, first, kept) : null;
        var (chosen, basis) = b is { Count: >= 3 } && Spread(b) <= Spread(a) ? (b, "months6") : (a, "days90");
        if (chosen.Count == 0) return Behaviour.None with { Missing = missing };

        var net = chosen.Select(x => x.Income - x.Spend).ToList();
        var med = Median(net);
        return new(basis, Median([.. chosen.Select(x => x.Spend)]), Median([.. chosen.Select(x => x.Income)]),
            Math.Min(0, Percentile(net, 0.25) - med) * BlockDays, Math.Max(0, Percentile(net, 0.75) - med) * BlockDays, chosen.Count, missing);
    }

    /// <summary>The daily spending and income of each block that the history covers for at least <see cref="MinBlockDays"/> days (a block that is cut by the first day counts its covered days only; one block is kept when no other is).</summary>
    private static List<(decimal Spend, decimal Income)> Read(List<(DateOnly Start, DateOnly End)> blocks, DateOnly first, List<(HistoryRow Row, decimal Amount)> rows)
    {
        var result = new List<(decimal, decimal, int)>();
        foreach (var (start, end) in blocks)
        {
            var from = start < first ? first : start;
            var days = end.DayNumber - from.DayNumber + 1;
            if (days <= 0) continue;
            var inside = rows.Where(x => x.Row.Day >= from && x.Row.Day <= end).ToList();
            result.Add((inside.Where(x => x.Row.Out).Sum(x => -x.Amount) / days, inside.Where(x => !x.Row.Out).Sum(x => x.Amount) / days, days));
        }
        var enough = result.Where(x => x.Item3 >= MinBlockDays).ToList();
        return [.. (enough.Count > 0 ? enough : result.Take(1).ToList()).Select(x => (x.Item1, x.Item2))];
    }

    /// <summary>How much the daily spending strays from block to block: its standard deviation over its mean (0 for no spending).</summary>
    private static double Spread(List<(decimal Spend, decimal Income)> blocks)
    {
        var values = blocks.Select(x => (double)x.Spend).ToList();
        var mean = values.Average();
        return mean == 0 ? 0 : Math.Sqrt(values.Sum(v => (v - mean) * (v - mean)) / values.Count) / mean;
    }

    /// <summary>The band around the line <paramref name="days"/> days from today: a typical month strays by its quartile offset, and months add up as independent draws (the square root of the months), so the band widens, but not as fast as the line.</summary>
    public static (decimal Low, decimal High) Band(Behaviour b, int days)
    {
        var scale = (decimal)Math.Sqrt(Math.Max(0, days) / (double)BlockDays);
        return (b.LowMonth * scale, b.HighMonth * scale);
    }

    /// <summary>
    /// The figures of the rows in whole units so that they add up to <paramref name="total"/>, the whole figure that stands under them: each is rounded, and what rounding leaves over goes one by one to the rows it fits best.
    /// </summary>
    public static long[] WholeParts(IReadOnlyList<decimal> parts, long total)
    {
        var whole = parts.Select(p => (long)decimal.Round(p, 0, MidpointRounding.AwayFromZero)).ToArray();
        if (whole.Length == 0) return whole;
        for (var rest = total - whole.Sum(); rest != 0; rest -= Math.Sign(rest))
        {
            var (sign, best) = (Math.Sign(rest), 0);
            // a row that holds nothing stays empty while another can take the rest
            for (var i = 1; i < whole.Length; i++)
                if ((parts[i] != 0, (parts[i] - whole[i]) * sign).CompareTo((parts[best] != 0, (parts[best] - whole[best]) * sign)) > 0) best = i;
            whole[best] += sign;
        }
        return whole;
    }

    /// <summary>The day the next salary comes: of the incomes expected after today the largest one's first day; null when none is expected.</summary>
    public static DateOnly? NextSalary(IEnumerable<Finance.Expected.ExpectedItem> contracts, DateOnly today) =>
        contracts.Where(r => r.Amount > 0 && !r.Late && r.Day > today).OrderByDescending(r => r.Amount).ThenBy(r => r.Day).FirstOrDefault()?.Day;
}
