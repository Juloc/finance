namespace Finance.Budgets;

/// <summary>A window of a budget with its first and last day, both included. Days, not instants: a clock change never splits or doubles a day.</summary>
public readonly record struct BudgetPeriod(DateOnly Start, DateOnly End)
{
    public DateOnly EndExclusive => End.AddDays(1);
    public int Days => EndExclusive.DayNumber - Start.DayNumber;
    public bool Contains(DateOnly day) => day >= Start && day <= End;
}

/// <summary>
/// The window a budget is measured over (ARCHITECTURE 14.2; <c>BudgetCycleCalculator</c> of FullWorth, ported with its tests, <c>daily</c> dropped).
/// <c>monthly</c>, <c>quarterly</c> and <c>yearly</c> are calendar periods; <c>weekly</c> and <c>biweekly</c> are cycles of 7 and 14 days counted from the anchor
/// (none: Monday 2024-01-01); <c>custom</c> is its length in days from the anchor, <c>project</c> the same, once (the budget begins and ends with it); <c>pay_cycle</c> runs from the pay day of one month to the day before the next,
/// the anchor's day of the month clamped to the month's length (a 31 falls on 28 February). Pure: no clock, no I/O, so carry-over and forecasts are reproducible.
/// </summary>
public readonly record struct BudgetCycle
{
    public static readonly string[] Periods = ["weekly", "biweekly", "monthly", "quarterly", "yearly", "pay_cycle", "custom", "project"];
    private static readonly DateOnly Monday = new(2024, 1, 1);

    private BudgetCycle(string kind, int payDay, DateOnly anchor, int length) { Kind = kind; PayDay = payDay; Anchor = anchor; Length = length; }

    public string Kind { get; }
    public int PayDay { get; }
    public DateOnly Anchor { get; }
    public int Length { get; }

    /// <summary>The cycle of a stored budget: <paramref name="anchorOn"/> and <paramref name="lengthDays"/> are the row's fields.</summary>
    public static BudgetCycle Resolve(string period, DateOnly? anchorOn, int? lengthDays) => period switch
    {
        "weekly" => new("days", 0, anchorOn ?? Monday, 7),
        "biweekly" => new("days", 0, anchorOn ?? Monday, 14),
        "quarterly" => new("quarter", 0, default, 0),
        "yearly" => new("year", 0, default, 0),
        "pay_cycle" => new("pay", Math.Clamp(anchorOn?.Day ?? 1, 1, 31), default, 0),
        "custom" or "project" when anchorOn is { } start && lengthDays is >= 1 => new("days", 0, start, lengthDays.Value),
        _ => new("month", 0, default, 0),
    };

    /// <summary>What a figure of one window comes to in a month (a pay cycle is a month), rounded to two places.</summary>
    public decimal PerMonth(decimal amount) => Math.Round(Kind switch { "quarter" => amount / 3m, "year" => amount / 12m, "days" => amount * 365.25m / 12m / Length, _ => amount }, 2, MidpointRounding.AwayFromZero);

    /// <summary>The window that holds <paramref name="day"/>.</summary>
    public BudgetPeriod Current(DateOnly day)
    {
        switch (Kind)
        {
            case "quarter":
                var quarter = new DateOnly(day.Year, (day.Month - 1) / 3 * 3 + 1, 1);
                return new(quarter, quarter.AddMonths(3).AddDays(-1));
            case "year": return new(new DateOnly(day.Year, 1, 1), new DateOnly(day.Year, 12, 31));
            case "pay":
                var thisMonth = OnPayDay(day.Year, day.Month);
                var start = day >= thisMonth ? thisMonth : OnPayDay(day.AddMonths(-1).Year, day.AddMonths(-1).Month);
                var next = new DateOnly(start.Year, start.Month, 1).AddMonths(1);
                return new(start, OnPayDay(next.Year, next.Month).AddDays(-1));
            case "days":
                var offset = day.DayNumber - Anchor.DayNumber;
                var index = offset >= 0 || offset % Length == 0 ? offset / Length : offset / Length - 1;
                var first = Anchor.AddDays(index * Length);
                return new(first, first.AddDays(Length - 1));
            default:
                var month = new DateOnly(day.Year, day.Month, 1);
                return new(month, month.AddMonths(1).AddDays(-1));
        }
    }

    public BudgetPeriod Next(DateOnly day) => Current(Current(day).EndExclusive);

    public BudgetPeriod Previous(DateOnly day) => Current(Current(day).Start.AddDays(-1));

    private DateOnly OnPayDay(int year, int month) => new(year, month, Math.Min(PayDay, DateTime.DaysInMonth(year, month)));
}
