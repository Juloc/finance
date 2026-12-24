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

    /// <summary>How many of the newest booked payments tell the usual day, and how many it takes.</summary>
    public const int UsualOf = 6, UsualNeeds = 3;

    /// <summary>
    /// The anchor the due days are counted from (ARCHITECTURE 14.2): the stored <paramref name="anchor"/>, unless the last payments came on another day of the rhythm. Of the newest <see cref="UsualOf"/> days of
    /// <paramref name="booked"/> (at least <see cref="UsualNeeds"/>, all but one close to it) the middle day is the usual one; a payment a weekend moved counts as on its day, a month end is a day past it
    /// (as <see cref="ContractCycle"/> counts), and a quarterly or yearly contract keeps its month. An anchor after the newest payment was set by the person and stays. Nothing is stored.
    /// </summary>
    public static DateOnly DueAnchor(DateOnly anchor, string cycle, int interval, IEnumerable<DateOnly> booked)
    {
        var days = booked.Distinct().OrderDescending().Take(UsualOf).ToList();
        if (days.Count < UsualNeeds || anchor > days[0]) return anchor;
        interval = Math.Max(1, interval);
        var needed = Math.Max(UsualNeeds, days.Count - 1);
        return cycle == "weekly" ? UsualWeekday(anchor, 7 * interval, interval == 1 ? 1 : interval == 2 ? 2 : 4, days, needed)
            : UsualDate(anchor, interval * (cycle switch { "quarterly" => 3, "yearly" => 12, _ => 1 }), days, needed);
    }

    /// <summary>A payment on the last working day before a weekend's due day, or on the first one after it.</summary>
    private static bool Weekend(DateOnly due, DateOnly paid)
    {
        var gap = paid.DayNumber - due.DayNumber;
        return due.DayOfWeek switch { DayOfWeek.Saturday => gap is -1 or 2, DayOfWeek.Sunday => gap is -2 or 1, _ => false };
    }

    private static DateOnly UsualWeekday(DateOnly anchor, int step, int close, List<DateOnly> days, int needed)
    {
        int Off(DateOnly from, DateOnly day)
        {
            var d = ((day.DayNumber - from.DayNumber) % step + step) % step;
            return d > step / 2 ? d - step : d;
        }
        var offsets = days.Select(d => Off(days[0], d)).Order().ToList();
        var usual = days[0].AddDays(offsets[offsets.Count / 2]);
        if (days.Count(d => Math.Abs(Off(usual, d)) <= close) < needed || Off(anchor, usual) == 0) return anchor;
        return days.All(d => Off(anchor, d) == 0 || Weekend(d.AddDays(-Off(anchor, d)), d)) ? anchor : usual;
    }

    /// <summary>For a rhythm of whole months: the day of the month the payments are nearest to, all together (the middle one), in the months the rhythm is due in.</summary>
    private static DateOnly UsualDate(DateOnly anchor, int months, List<DateOnly> days, int needed)
    {
        var start = anchor.Year * 12 + anchor.Month - 1;
        static int Length(int month) => DateTime.DaysInMonth(month / 12, month % 12 + 1);
        static DateOnly On(int month, int day) => new(month / 12, month % 12 + 1, Math.Min(day, Length(month)));
        (int Away, bool Exact) From(DateOnly paid, int day)
        {
            var k = (int)Math.Floor((paid.Year * 12 + paid.Month - 1 - start) / (double)months);
            var (away, exact) = (int.MaxValue, false);
            for (var j = k - 1; j <= k + 2; j++)
            {
                var due = On(start + j * months, day);
                var gap = Weekend(due, paid) ? 0 : Math.Abs(paid.DayNumber - due.DayNumber);
                if (gap < away || gap == away && due == paid) (away, exact) = (gap, due == paid);
            }
            return (away, exact);
        }
        var best = Enumerable.Range(1, 31).Select(day => (Day: day, Found: days.Select(p => From(p, day)).ToList()))
            .OrderBy(x => x.Found.Sum(f => f.Away)).ThenBy(x => x.Day == anchor.Day ? 0 : 1).ThenByDescending(x => x.Found.Count(f => f.Exact)).ThenBy(x => Math.Abs(x.Day - days[0].Day)).ThenByDescending(x => x.Day)
            .First();
        if (best.Day == anchor.Day || best.Found.Count(f => f.Away <= 4) < needed) return anchor;
        // a month too short for the day would pull every later one back (ContractCycle counts from the anchor): a monthly contract takes the nearest long one, a rarer one keeps its month where it can
        var fitting = new[] { 0, 1, -1, 2, -2, 3, -3, 4, -4 }.Select(j => start + j * months).Where(m => Length(m) >= best.Day).ToList();
        if (fitting.Count == 0) return On(start, best.Day);
        return months == 1 ? fitting.Select(m => On(m, best.Day)).MinBy(d => Math.Abs(d.DayNumber - anchor.DayNumber)) : On(fitting[0], best.Day);
    }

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

    /// <summary>
    /// The due days that have passed with no payment since the newest one, oldest first: what a contract whose payments stopped is behind by. Unlike <see cref="Unmet"/> it counts from the payments, not from the day the
    /// contract was made or a number of days back. A <paramref name="stored"/> anchor after the newest payment was set by the person: nothing before it is expected. As there, a day counts only once the account has been read past it.
    /// </summary>
    public static List<DateOnly> Gap(DateOnly anchor, DateOnly stored, string cycle, int interval, DateOnly? endsOn, IReadOnlyCollection<Payment> payments, DateOnly today, DateOnly readTo)
    {
        if (payments.Count == 0) return [];
        var window = Window(cycle, interval);
        var newest = payments.Max(p => p.Day);
        var (from, to) = (stored > newest ? stored : newest.AddDays(-window), today.AddDays(-window - 1));
        if (readTo.AddDays(-window) < to) to = readTo.AddDays(-window);
        if (endsOn is { } end && end < to) to = end;
        var due = ContractCycle.Between(anchor, cycle, interval, from, to).Select(o => o.Day).ToList();
        if (due.Count == 0) return [];
        var met = Meet(due, payments, window);
        return [.. due.Where(d => !met.ContainsKey(d))];
    }

    /// <summary>A due day of a half-yearly or rarer contract that nothing came for is enough after this many days: the next one is half a year away.</summary>
    public const int RareGraceDays = 60;

    /// <summary>Whether a <see cref="Gap"/> says the payments stopped, not that one is late: two due days in a row; for two payments a year or fewer, one more than <see cref="RareGraceDays"/> days ago.</summary>
    public static bool Stopped(string cycle, int interval, IReadOnlyList<DateOnly> gap, DateOnly today) =>
        gap.Count >= 2 || gap.Count == 1 && ContractCycle.PeriodsPerYear(cycle, interval) <= 2 && today.DayNumber - gap[0].DayNumber > RareGraceDays;
}
