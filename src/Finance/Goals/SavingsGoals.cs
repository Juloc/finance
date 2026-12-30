using Base.Core;
using Base.Data;
using Finance.Categories;
using Finance.Logic;
using Npgsql;

namespace Finance.Goals;

/// <summary>What a person types for a savings goal (a page's form or a tool call). Nothing here moves money: "saved" is the figure the person says.</summary>
public sealed record GoalAdd(string? Name, decimal? Target, string? Currency, decimal? Saved, DateOnly? Due, string? Icon = null);

/// <summary>A change of a goal: a field left out stays as it is; <see cref="ClearDue"/> takes the day away.</summary>
public sealed record GoalChange(Guid Id, string? Name, decimal? Target, decimal? Saved, DateOnly? Due, bool? ClearDue, string? Icon = null);

/// <summary>A goal as the person sees it. <see cref="Percent"/> is saved / target in percent, exact to one digit and not capped (a bar caps it itself); <see cref="PerMonth"/> is what has to be put aside each month until <see cref="Due"/> (null without a day in the future or when the goal is reached).</summary>
public sealed record GoalRow(Guid Id, string Name, string Target, string Saved, string Currency, DateOnly? Due, decimal Percent, string? PerMonth, DateTimeOffset UpdatedAt)
{
    /// <summary>The sign of the goal, one of the symbols of a category; null shows the piggy bank.</summary>
    public string? Icon { get; init; }

    /// <summary>What is short of an even way from the day the goal was made to the day it is due (0: on the way); null without a day or when it is reached. For a page only.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public decimal? Behind { get; init; }
}

/// <summary>The savings goals of a person (docs/plans/AI-TOOLS-GOALS.md). Every statement names the person (DATA-03): another person's goal is "not found".</summary>
public static class SavingsGoals
{
    public const int MaxPerPerson = 200, MaxName = 80;

    private const string Columns = "id, name, target, saved, currency, due, updated_at, created_at, icon";

    public sealed record Raw(Guid Id, string Name, decimal Target, decimal Saved, string Currency, DateOnly? Due, DateTimeOffset UpdatedAt, DateTimeOffset CreatedAt = default, string? Icon = null);

    // the day a goal was made is the person's, so its time comes in as their wall clock
    private static Func<NpgsqlDataReader, Raw> Map(TimeZoneInfo zone) => r => new(r.GetGuid(0), r.GetString(1), r.GetDecimal(2), r.GetDecimal(3), r.GetString(4), r.IsDBNull(5) ? null : r.GetFieldValue<DateOnly>(5), r.GetFieldValue<DateTimeOffset>(6), TimeZoneInfo.ConvertTime(r.GetFieldValue<DateTimeOffset>(7), zone), r.IsDBNull(8) ? null : r.GetString(8));

    /// <summary>The whole months from today to the day, never fewer than one: the month a goal falls due in counts as the last one to put money aside.</summary>
    public static int MonthsLeft(DateOnly today, DateOnly due)
    {
        var months = (due.Year - today.Year) * 12 + due.Month - today.Month;
        if (due.Day < today.Day) months--;
        return Math.Max(1, months);
    }

    /// <summary>
    /// How much is short today of an even way to the target, from the day the goal was made (with nothing saved) to the day it is due: 0 when the saved figure is at or above that line.
    /// Null without a due day and when the goal is reached. The line starts at the day the goal was made, not at what was saved since (see <see cref="GoalSteps"/> for the course).
    /// </summary>
    public static decimal? Behind(decimal target, decimal saved, DateOnly made, DateOnly? due, DateOnly today, int digits)
    {
        if (due is not { } day || saved >= target) return null;
        var whole = day.DayNumber - made.DayNumber;
        var passed = Math.Clamp(today.DayNumber - made.DayNumber, 0, Math.Max(0, whole));
        var expected = whole <= 0 || today >= day ? target : target * passed / whole;
        return Math.Max(0, Math.Round(expected - saved, digits, MidpointRounding.AwayFromZero));
    }

    public static GoalRow Row(Raw raw, DateOnly today)
    {
        var left = raw.Target - raw.Saved;
        string? perMonth = null;
        if (raw.Due is { } due && due > today && left > 0)
        {
            var scale = (decimal)Math.Pow(10, Money.Digits(raw.Currency));
            perMonth = MoneyJson.Text(Math.Ceiling(left / MonthsLeft(today, due) * scale) / scale);
        }
        return new(raw.Id, raw.Name, MoneyJson.Text(raw.Target), MoneyJson.Text(raw.Saved), raw.Currency, raw.Due, decimal.Round(raw.Saved / raw.Target * 100, 1, MidpointRounding.AwayFromZero), perMonth, raw.UpdatedAt)
        {
            Icon = raw.Icon,
            Behind = Behind(raw.Target, raw.Saved, DateOnly.FromDateTime(raw.CreatedAt.DateTime), raw.Due, today, Money.Digits(raw.Currency)),
        };
    }

    /// <summary>The goals as a statement of the caller's batch (the forecast reads them beside the rest).</summary>
    public static SqlBatch.Rows<Raw> Add(SqlBatch batch, Guid userId, TimeZoneInfo zone) => batch.Add($"select {Columns} from savings_goals where user_id = $1 order by created_at desc, id", Map(zone), userId);

    /// <summary><see cref="Add"/> under a further condition of the caller's own, which may name <c>$1</c> (the owner).</summary>
    internal static SqlBatch.Rows<Raw> AddWhere(SqlBatch batch, Guid userId, TimeZoneInfo zone, string condition, params object[] more) => batch.Add($"select {Columns} from savings_goals where user_id = $1 and {condition} order by created_at desc, id", Map(zone), [userId, .. more]);

    public static async ValueTask<GoalRow?> GetAsync(SqlScope sql, Guid userId, Guid id, DateOnly today, TimeZoneInfo zone, CancellationToken ct) =>
        (await sql.QueryAsync($"select {Columns} from savings_goals where user_id = $1 and id = $2", Map(zone), ct, userId, id)).FirstOrDefault() is { } raw ? Row(raw, today) : null;

    /// <summary>The checked fields of a goal, or the error that names every wrong field (FORM-02).</summary>
    public static (string Name, decimal Target, string Currency, decimal Saved, DateOnly? Due)? Check(string? name, decimal? target, string? currency, decimal? saved, DateOnly? due, DateOnly today, out Error? error)
    {
        var v = new Validator();
        var text = v.Text("name", name, MaxName);
        var money = MoneyJson.Read(v, target, currency, "target");
        if (target is <= 0) v.Fail("target", Validator.OutOfRange);
        var kept = saved ?? 0m;
        if (kept < 0) v.Fail("saved", Validator.OutOfRange);
        else if (money is not null && !Money.Of(kept, money.Currency).Ok) v.Fail("saved", "money.too_many_digits");
        PlanDates.Check(v, "due", due, today);
        error = v.Error;
        return v.Ok ? (text, money!.Amount, money.Currency, kept, due) : null;
    }

    /// <summary>The sign to keep: null for none (an empty text takes it away); a name that is no symbol of the list is refused.</summary>
    private static string? Sign(string? icon, out Error? error)
    {
        error = null;
        if (string.IsNullOrWhiteSpace(icon)) return null;
        var name = icon.Trim();
        if (CategoryDefaults.Symbols.Contains(name)) return name;
        var v = new Validator();
        v.Fail("icon", Validator.NotValid);
        error = v.Error;
        return null;
    }

    public static async ValueTask<Result<Guid>> AddAsync(IWriteDb db, Guid userId, GoalAdd a, DateOnly today, DateTimeOffset now, CancellationToken ct)
    {
        if (Check(a.Name, a.Target, a.Currency ?? "EUR", a.Saved, a.Due, today, out var error) is not { } f) return error!;
        var icon = Sign(a.Icon, out var wrong);
        if (wrong is not null) return wrong;
        var id = Ids.New();
        // the cap is part of the statement: a person has at most MaxPerPerson goals
        var made = await db.ExecAsync(
            "insert into savings_goals (id, user_id, name, target, currency, saved, due, created_at, updated_at, icon) select $1, $2, $3, $4, $5, $6, $7, $8, $8, $10 where (select count(*) from savings_goals where user_id = $2) < $9",
            ct, id, userId, f.Name, f.Target, f.Currency, f.Saved, f.Due, now, MaxPerPerson, icon);
        if (made == 0) return new Error(ErrorKind.Conflict, "goal.too_many", "There are too many savings goals.");
        await StepAsync(db, userId, id, f.Saved, now, ct);
        return id;
    }

    public static async ValueTask<Result<(GoalRow Before, GoalRow After)>> UpdateAsync(IWriteDb db, Guid userId, GoalChange c, DateOnly today, TimeZoneInfo zone, DateTimeOffset now, CancellationToken ct)
    {
        var rows = await db.QueryAsync($"select {Columns} from savings_goals where user_id = $1 and id = $2 for update", Map(zone), ct, userId, c.Id);
        if (rows.FirstOrDefault() is not { } old) return Error.NotFound();
        var due = c.ClearDue == true ? null : c.Due ?? old.Due;
        // the currency stays: a goal changes what it wants, never what it is counted in
        if (Check(c.Name ?? old.Name, c.Target ?? old.Target, old.Currency, c.Saved ?? old.Saved, due, today, out var error) is not { } f) return error!;
        // left out stays, an empty text takes the sign away
        Error? wrong = null;
        var icon = c.Icon is null ? old.Icon : Sign(c.Icon, out wrong);
        if (wrong is not null) return wrong;
        await db.ExecAsync("update savings_goals set name = $3, target = $4, saved = $5, due = $6, updated_at = $7, icon = $8 where user_id = $1 and id = $2", ct, userId, c.Id, f.Name, f.Target, f.Saved, f.Due, now, icon);
        if (f.Saved != old.Saved) await StepAsync(db, userId, c.Id, f.Saved, now, ct);
        return (Row(old, today), Row(new Raw(old.Id, f.Name, f.Target, f.Saved, old.Currency, f.Due, now, old.CreatedAt, icon), today));
    }

    /// <summary>Adds an amount to what a goal holds (or takes it back, never below 0), with its step: the rest of a budget.</summary>
    internal static async ValueTask PutAsideAsync(IWriteDb db, Guid userId, Guid id, decimal amount, DateTimeOffset now, CancellationToken ct)
    {
        var saved = await db.QueryAsync("update savings_goals set saved = greatest(saved + $3, 0), updated_at = $4 where user_id = $1 and id = $2 returning saved", r => r.GetDecimal(0), ct, userId, id, amount, now);
        if (saved is [var figure]) await StepAsync(db, userId, id, figure, now, ct);
    }

    /// <summary>The course of a goal (<see cref="GoalSteps"/>) grows by one; the steps go with their goal.</summary>
    private static async ValueTask StepAsync(IWriteDb db, Guid userId, Guid goalId, decimal saved, DateTimeOffset at, CancellationToken ct) =>
        await db.ExecAsync("insert into savings_goal_steps (id, user_id, goal_id, at, saved) values ($1, $2, $3, $4, $5)", ct, Ids.New(), userId, goalId, at, saved);

    public static async ValueTask<Result> DeleteAsync(IWriteDb db, Guid userId, Guid id, CancellationToken ct) =>
        await db.ExecAsync("delete from savings_goals where user_id = $1 and id = $2", ct, userId, id) == 0 ? Error.NotFound() : Result.Success;
}
