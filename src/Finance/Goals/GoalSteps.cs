using Base.Data;

namespace Finance.Goals;

/// <summary>From <see cref="At"/> on a goal held <see cref="Saved"/>.</summary>
public sealed record GoalStep(Guid GoalId, DateTimeOffset At, decimal Saved);

/// <summary>What was put aside (negative: taken out) with one step, on the person's day.</summary>
public sealed record GoalMove(Guid GoalId, DateOnly Day, DateTimeOffset At, decimal Amount);

/// <summary>
/// The course of a goal, worked out from its steps (oldest first): pure, so every rule of the page is tested without a database. Nothing is guessed: before the first step nothing is known.
/// </summary>
public static class GoalSteps
{
    public const int Months = 6, Closed = 3;

    public static SqlBatch.Rows<GoalStep> Add(SqlBatch batch, Guid userId, TimeZoneInfo zone) => batch.Add(
        "select goal_id, at, saved from savings_goal_steps where user_id = $1 order by goal_id, at, id",
        Read(zone), userId);

    // the time comes in as the person's wall clock, so the day of a step is theirs
    private static Func<Npgsql.NpgsqlDataReader, GoalStep> Read(TimeZoneInfo zone) => r => new(r.GetGuid(0), TimeZoneInfo.ConvertTime(r.GetFieldValue<DateTimeOffset>(1), zone), r.GetDecimal(2));

    /// <summary><see cref="Add"/> under a further condition of the caller's own, which may name <c>$1</c> (the owner).</summary>
    internal static SqlBatch.Rows<GoalStep> AddWhere(SqlBatch batch, Guid userId, TimeZoneInfo zone, string condition, params object[] more) => batch.Add(
        $"select goal_id, at, saved from savings_goal_steps where user_id = $1 and {condition} order by goal_id, at, id",
        Read(zone), [userId, .. more]);

    private static DateOnly DayOf(DateTimeOffset at) => DateOnly.FromDateTime(at.DateTime);

    private static DateOnly MonthOf(DateOnly day) => new(day.Year, day.Month, 1);

    /// <summary>What was saved at the end of a month (carried forward); null when the month lies before the first step.</summary>
    public static decimal? AtEndOf(IReadOnlyList<GoalStep> steps, DateOnly month)
    {
        var next = month.AddMonths(1);
        decimal? saved = null;
        foreach (var s in steps)
            if (DayOf(s.At) < next) saved = s.Saved;
        return saved;
    }

    /// <summary>The first days of the last <see cref="Months"/> months, the current one last.</summary>
    public static IReadOnlyList<DateOnly> LastMonths(DateOnly today) => [.. Enumerable.Range(0, Months).Select(i => MonthOf(today).AddMonths(i + 1 - Months))];

    /// <summary>Saved at the end of each of the <see cref="LastMonths"/>; null where the month lies before the first step.</summary>
    public static IReadOnlyList<decimal?> MonthEnds(IReadOnlyList<GoalStep> steps, DateOnly today) => [.. LastMonths(today).Select(m => AtEndOf(steps, m))];

    /// <summary>Every step after the first with its difference to the one before, the newest first; a step that changed nothing is left out.</summary>
    public static IReadOnlyList<GoalMove> Moves(IReadOnlyList<GoalStep> steps)
    {
        var moves = new List<GoalMove>();
        for (var i = steps.Count - 1; i > 0; i--)
            if (steps[i].Saved - steps[i - 1].Saved is var by && by != 0)
                moves.Add(new(steps[i].GoalId, DayOf(steps[i].At), steps[i].At, by));
        return moves;
    }

    /// <summary>
    /// What was put aside a month on average over the closed months after the month of the first step, at most <see cref="Closed"/>; null when no closed month lies after it (the first
    /// month is only part of one, so it is not counted).
    /// </summary>
    public static decimal? PerMonth(IReadOnlyList<GoalStep> steps, DateOnly today, int digits)
    {
        if (steps.Count == 0) return null;
        var current = MonthOf(today);
        var first = MonthOf(DayOf(steps[0].At));
        var months = Math.Min(Closed, (current.Year - first.Year) * 12 + current.Month - first.Month - 1);
        if (months <= 0) return null;
        var gained = AtEndOf(steps, current.AddMonths(-1))!.Value - AtEndOf(steps, current.AddMonths(-1 - months))!.Value;
        return Math.Round(gained / months, digits, MidpointRounding.AwayFromZero);
    }

    /// <summary>
    /// The first day of the month the goal was reached: that of the first step from which the saved figure stayed at or above the target. Null when it is not reached, and when that step is the
    /// first one (it was reached some time before, nobody knows when).
    /// </summary>
    public static DateOnly? Reached(IReadOnlyList<GoalStep> steps, decimal target)
    {
        var from = steps.Count;
        while (from > 0 && steps[from - 1].Saved >= target) from--;
        return from > 0 && from < steps.Count ? MonthOf(DayOf(steps[from].At)) : null;
    }
}
