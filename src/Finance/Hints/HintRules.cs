namespace Finance.Hints;

/// <summary>
/// One thing to look at (ARCHITECTURE 16.4): a stable <see cref="Key"/> (what <c>hint_dismissals</c> hides), a <see cref="Code"/> that has a text in both languages, its <see cref="Args"/> for that text and the
/// <see cref="Link"/> to where it is handled. <see cref="Rank"/> orders the list: a bank that needs the person first, then an account that will not hold, over, near, deadlines, forecast, data.
/// </summary>
public sealed record Hint(string Key, int Rank, string Code, IReadOnlyDictionary<string, string> Args, string Link)
{
    /// <summary>What the person did with it: <c>done</c> or <c>ignored</c> (until it is taken back), <c>hidden</c> (for some days), or null while it is open.</summary>
    public string? Answer { get; init; }
    public DateTimeOffset? AnsweredAt { get; init; }
}

/// <summary>The rules that need a number, pure and tested on both sides of it. Everything else in <see cref="HintService"/> only reads a state that already exists.</summary>
public static class HintRules
{
    public const int Bank = 0, Short = 1, Over = 2, Near = 3, Deadline = 4, Transfers = 5, Forecast = 6, Spending = 7, Data = 8;
    public const decimal SpendingFactor = 1.5m, SpendingMinimum = 50m, UsualMinimum = 10m;
    public const int MinHistory = 3, DeadlineMonths = 3, ValuationMonths = 12, ForecastDays = 90, UsualPeriods = 6;

    public static Dictionary<string, string> Args(params (string Name, string Value)[] args) => args.ToDictionary(a => a.Name, a => a.Value);

    public static decimal Median(IReadOnlyList<decimal> values)
    {
        if (values.Count == 0) return 0;
        var sorted = values.Order().ToArray();
        return sorted.Length % 2 == 1 ? sorted[sorted.Length / 2] : (sorted[sorted.Length / 2 - 1] + sorted[sorted.Length / 2]) / 2;
    }

    /// <summary>
    /// A category's spending this period is <b>above 150 % of the median of its last six closed periods and at least 50 above it</b>, in the report currency (FullWorth's "spending shift", with new numbers and no
    /// statistics beyond a median). <b>It needs history:</b> at least <see cref="MinHistory"/> of the closed periods with any spending, so a category the person has just begun to use is not "unusual". <b>And a usual of some size:</b> a median under <see cref="UsualMinimum"/> says nothing ("weit über dem Üblichen (üblich 2,00 €)" read as noise).
    /// </summary>
    public static bool SpendingAboveUsual(decimal current, IReadOnlyList<decimal> closed)
    {
        if (closed.Count(c => c > 0) < MinHistory) return false;
        var median = Median(closed);
        if (median < UsualMinimum) return false;
        return current > median * SpendingFactor && current - median >= SpendingMinimum;
    }

    /// <summary>A deadline within <see cref="DeadlineMonths"/> months that has not passed: leaving a contract needs time, so it is said early.</summary>
    public static bool DeadlineSoon(DateOnly deadline, DateOnly today) => deadline >= today && deadline.AddMonths(-DeadlineMonths) <= today;

    /// <summary>The tax year a hint asks to look at (ARCHITECTURE 20.6): in December the year that is ending, in January the year that has just ended; null in the other months.</summary>
    public static int? TaxYearToReview(DateOnly today) => today.Month == 12 ? today.Year : today.Month == 1 ? today.Year - 1 : null;

    /// <summary>A valuation older than <see cref="ValuationMonths"/> months.</summary>
    public static bool ValuationOld(DateOnly valuedOn, DateOnly today) => valuedOn < today.AddMonths(-ValuationMonths);
}
