namespace Finance.Contracts;

/// <summary>A booking of a contract as the schedule reads it: its id and its day.</summary>
public readonly record struct Payment(Guid Id, DateOnly Day);

/// <summary>
/// Expected against actual (ARCHITECTURE 14.2). An occurrence is <b>met</b> by a booking linked to the contract whose day lies within a window of it: 2 days for a
/// weekly cycle, 3 for every two weeks, else 7. Each booking meets at most one occurrence (the nearest) and each occurrence at most one booking. These windows are
/// new numbers, not ported.
/// </summary>
public static class ContractSchedule
{
    public static int Window(string cycle, int interval) => cycle == "weekly" ? (interval == 1 ? 2 : interval == 2 ? 3 : 7) : 7;

    /// <summary>The occurrences that a booking meets, with the booking: nearest pairs first, then the older occurrence, so the answer does not depend on the order of the input.</summary>
    public static Dictionary<DateOnly, Guid> Meet(IReadOnlyCollection<DateOnly> occurrences, IReadOnlyCollection<Payment> payments, int window)
    {
        var pairs = from o in occurrences from p in payments let gap = Math.Abs(o.DayNumber - p.Day.DayNumber) where gap <= window orderby gap, o, p.Day, p.Id select (o, p, gap);
        var met = new Dictionary<DateOnly, Guid>();
        var used = new HashSet<Guid>();
        foreach (var (o, p, _) in pairs)
        {
            if (met.ContainsKey(o) || !used.Add(p.Id)) continue;
            met[o] = p.Id;
        }
        return met;
    }

    /// <summary>
    /// The first unmet occurrence that is past by more than its window and that the contract was already expected to have (not before the day it was made, nor
    /// before its anchor, which is the first day it is known for): the contract says "Zahlung fehlt". Null when none. Looks back at most <paramref name="lookbackDays"/>.
    /// <b>No data is not "missing":</b> with <paramref name="readTo"/>, the day the contract's account has been read up to, an occurrence counts only when that day is
    /// past it by the window.
    /// </summary>
    public static DateOnly? Missing(DateOnly anchor, string cycle, int interval, DateOnly? endsOn, DateOnly madeOn, IReadOnlyCollection<Payment> payments, DateOnly today, int lookbackDays = 120, DateOnly? readTo = null) =>
        Unmet(anchor, cycle, interval, endsOn, madeOn, payments, today, lookbackDays, readTo) is [var first, ..] ? first : null;

    /// <summary>Every occurrence <see cref="Missing"/> looks at that no booking met, oldest first: the first is the day the contract is behind since, the last the newest payment that was missed.</summary>
    public static List<DateOnly> Unmet(DateOnly anchor, string cycle, int interval, DateOnly? endsOn, DateOnly madeOn, IReadOnlyCollection<Payment> payments, DateOnly today, int lookbackDays = 120, DateOnly? readTo = null)
    {
        var window = Window(cycle, interval);
        var (from, to) = (new[] { today.AddDays(-lookbackDays), madeOn, anchor }.Max(), today.AddDays(-window - 1));
        if (readTo is { } read && read.AddDays(-window) < to) to = read.AddDays(-window);
        if (endsOn is { } end && end < to) to = end;
        var due = ContractCycle.Between(anchor, cycle, interval, from, to).Select(o => o.Day).ToList();
        if (due.Count == 0) return [];
        var met = Meet(due, payments, window);
        return [.. due.Where(d => !met.ContainsKey(d))];
    }
}
