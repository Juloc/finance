using Finance.Rates;

namespace Finance.Forecast;

/// <summary>
/// One move of money the forecast adds up (ARCHITECTURE 16.3), in its own currency and signed. <see cref="InPlan"/> and <see cref="InFixed"/> say which line it belongs to: the plan (the lower edge: contracts,
/// income, pending rows and budgets used up) and the fixed line (the upper edge: only what is fixed, no budget spending). A budget row is <see cref="SpreadFrom"/> its first day to <see cref="Day"/> an even share a day.
/// <see cref="Share"/> is set on a budget row that is cut to the accounts looked at: the part of the rest it holds (<see cref="BudgetShares"/>).
/// </summary>
public sealed record Move(string Source, Guid RefId, DateOnly Day, string Label, decimal Amount, string Currency, bool Late, bool InPlan, bool InFixed, DateOnly? SpreadFrom = null, Guid? AccountId = null, decimal? Share = null)
{
    /// <summary>A planned transfer whose two accounts are both looked at: its two moves add up to nothing, so a picture of the whole leaves them out.</summary>
    public bool Internal { get; init; }
}

/// <summary>The balance an account starts from: its booked one, or an available one (<see cref="Available"/>) when the bank gives no other, in the account's own currency, and the day it is from.</summary>
public sealed record StartFigure(Guid AccountId, decimal Amount, string Currency, bool Available, DateOnly? AsOf = null);

/// <summary><see cref="Low"/> and <see cref="High"/> are the band of the behaviour around <see cref="Plan"/> (equal to it when there is none).</summary>
public sealed record SeriesPoint(DateOnly Day, decimal Plan, decimal Fixed, decimal Low, decimal High);
public sealed record SeriesResult(decimal Start, IReadOnlyList<SeriesPoint> Points, SeriesPoint Lowest, SeriesPoint? FirstNegative, IReadOnlyCollection<string> Missing);

/// <summary>
/// The forecast as a day series (ARCHITECTURE 16.3), pure: the starting balances, the moves and the rates come in. Every figure converts at <b>today's</b> rate and a currency with no rate leaves its moves out and is named
/// (never 1:1, never 0), so the result is then a lower bound that says so. Several currencies are added only after conversion. <b>A late row counts on today</b>: a late expense in both lines, a late income in the fixed line only,
/// so a salary that did not arrive widens the band instead of being trusted.
/// </summary>
public static class ForecastSeries
{
    public const int SolidDays = 90, MaxYears = 10;
    public const string BehaviourSource = "behaviour";

    /// <summary>The days of the answer: every day up to a year, then the last day of each week, or of each month when asked for (the series itself is always daily).</summary>
    public static string StepFor(DateOnly from, DateOnly to, string? requested)
    {
        var finest = to.DayNumber - from.DayNumber <= 366 ? "day" : "week";
        return requested is "month" || requested is "week" && finest == "day" ? requested : finest;
    }

    public static SeriesResult Run(DateOnly today, DateOnly to, IReadOnlyList<StartFigure> starts, IReadOnlyList<Move> moves, RateBook book, string currency, string step, Behaviour? behaviour = null)
    {
        var missing = new SortedSet<string>(StringComparer.Ordinal);
        var count = to.DayNumber - today.DayNumber + 1;
        decimal start = 0;
        foreach (var s in starts)
        {
            var c = book.Convert(s.Amount, s.Currency, currency, today);
            if (c.Value is { } v) start += v.Amount; else missing.Add(c.MissingCurrency!);
        }
        var (plan, fixedLine) = (new decimal[count], new decimal[count]);
        void Add(int index, decimal amount, Move m) { if (m.InPlan) plan[index] += amount; if (m.InFixed) fixedLine[index] += amount; }
        foreach (var m in moves)
        {
            if (m.Day < today) continue;
            var c = book.Convert(m.Amount, m.Currency, currency, today);
            if (c.Value is not { } converted) { missing.Add(c.MissingCurrency!); continue; }
            if (m.SpreadFrom is { } from)
            {
                var first = from < today ? today : from;
                var days = m.Day.DayNumber - first.DayNumber + 1;
                for (var d = first; d <= m.Day && d <= to; d = d.AddDays(1)) Add(d.DayNumber - today.DayNumber, converted.Amount / days, m);
            }
            else if (m.Day <= to) Add(m.Day.DayNumber - today.DayNumber, converted.Amount, m);
        }
        var series = new List<SeriesPoint>(count);
        var (running, upper) = (start, start);
        for (var i = 0; i < count; i++)
        {
            running += plan[i]; upper += fixedLine[i];
            var (low, high) = behaviour is { Any: true } ? ForecastMath.Band(behaviour, i) : (0m, 0m);
            series.Add(new(today.AddDays(i), running, upper, running + low, running + high));
        }
        var lowest = series.MinBy(p => p.Plan)!;
        if (start < lowest.Plan) lowest = new SeriesPoint(today, start, start, start, start);      // today's own figure counts: the lowest is never above it
        return new(start, [.. series.Where(p => p.Day == today || p.Day == to || step == "day" || step == "week" && p.Day.DayOfWeek == DayOfWeek.Sunday || step == "month" && p.Day.AddDays(1).Day == 1)], lowest, series.FirstOrDefault(p => p.Plan < 0), missing);
    }

    /// <summary>The first day from today to <paramref name="to"/> on which a move happens (a budget's spread begins on its first day), or null: where the page opens its list of moves.</summary>
    public static DateOnly? FirstMoveDay(DateOnly today, DateOnly to, IReadOnlyList<Move> moves)
    {
        DateOnly? first = null;
        foreach (var m in moves)
        {
            if (m.Day < today) continue;
            if (m.Source == BehaviourSource) continue;      // an everyday share is on every day: it is no day that "has a move"
            var day = m.SpreadFrom is { } from && from > today ? from : m.SpreadFrom is not null ? today : m.Day;
            if (day <= to && (first is null || day < first)) first = day;
        }
        return first;
    }

    /// <summary>What happens on one day, each move with the amount it has that day (a budget's even share): every move names where it comes from (16.3).</summary>
    public static List<(Move Move, decimal Amount)> MovesOn(DateOnly day, DateOnly today, IReadOnlyList<Move> moves)
    {
        var result = new List<(Move, decimal)>();
        foreach (var m in moves)
        {
            if (m.SpreadFrom is { } from)
            {
                var first = from < today ? today : from;
                if (day >= first && day <= m.Day) result.Add((m, m.Amount / (m.Day.DayNumber - first.DayNumber + 1)));
            }
            else if (m.Day == day) result.Add((m, m.Amount));
        }
        return result;
    }
}
