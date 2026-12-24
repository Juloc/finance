using System.Globalization;

namespace Finance.Contracts;

/// <summary>Two contracts that are probably one under a new name: the older one, whose payments stopped, the newer one that goes on, and the due day of the older one nothing came for.</summary>
public sealed record ContractRename(ContractRow Old, ContractRow New, DateOnly Since)
{
    /// <summary>The key of the question: it names both, so "these are two" is about this pair.</summary>
    public string Key => $"rename:{Old.Id:N}:{New.Id:N}";
}

/// <summary>
/// The same contract under a new name (ARCHITECTURE 14.12), pure: two running contracts of one direction, currency, account and rhythm with amounts within <see cref="Near"/> and usual days at most <see cref="SameDay"/>
/// days apart, where the payments of one end and those of the other begin one rhythm later (within the window of the schedule). Each contract is in at most one question. Nothing is merged by itself.
/// </summary>
public static class ContractRenames
{
    public const decimal Near = 0.05m;
    public const int SameDay = 5;

    public static List<ContractRename> Pairs(IReadOnlyList<ContractRow> rows)
    {
        var running = rows.Where(c => !c.Ended && c.FirstPaid is not null && c.LastPaid is not null && c.UsualAccount is not null).ToList();
        var taken = new HashSet<Guid>();
        var pairs = new List<ContractRename>();
        foreach (var old in running.OrderBy(c => c.LastPaid).ThenBy(c => c.Id))
        {
            var (expected, window, amount) = (ContractCycle.Occurrence(old.LastPaid!.Value, old.Cycle, old.Interval, 1), ContractSchedule.Window(old.Cycle, old.Interval), Amount(old));
            var next = running.Where(n => n.Id != old.Id && !taken.Contains(n.Id) && n.Direction == old.Direction && n.Currency == old.Currency && n.UsualAccount == old.UsualAccount && n.Cycle == old.Cycle && n.Interval == old.Interval
                    && Math.Abs(Amount(n) - amount) <= amount * Near && n.FirstPaid > old.LastPaid && Math.Abs(n.FirstPaid!.Value.DayNumber - expected.DayNumber) <= window && Apart(old, n) <= SameDay)
                .OrderBy(n => Math.Abs(n.FirstPaid!.Value.DayNumber - expected.DayNumber)).ThenBy(n => n.Id).FirstOrDefault();
            if (next is null) continue;
            taken.Add(next.Id);
            pairs.Add(new(old, next, ContractCycle.Nearest(old.DueAnchor, old.Cycle, old.Interval, expected)));
        }
        return pairs;
    }

    /// <summary>The rows as they stand while questions are open: of an open pair only the newer one counts, so the older one reads as stopped.</summary>
    public static List<ContractRow> Open(List<ContractRow> rows, IReadOnlySet<string> answered)
    {
        var open = Pairs(rows).Where(p => !answered.Contains(p.Key)).ToDictionary(p => p.Old.Id);
        return open.Count == 0 ? rows : [.. rows.Select(c => open.TryGetValue(c.Id, out var p) ? c with { ReplacedBy = p.New.Id, StoppedSince = c.StoppedSince ?? p.Since, NextDay = null } : c)];
    }

    private static decimal Amount(ContractRow c) => ImportNumber.Parse(c.Amount, ImportNumber.ThreeDigitTail.Decimal);

    // the usual day is told by three payments or more; with fewer, the last one is all there is
    private static DateOnly Day(ContractRow c) => c.Payments >= ContractSchedule.UsualNeeds ? c.DueAnchor : c.LastPaid!.Value;

    private static int Apart(ContractRow old, ContractRow next) => Math.Abs(ContractCycle.Nearest(Day(old), old.Cycle, old.Interval, Day(next)).DayNumber - Day(next).DayNumber);
}
