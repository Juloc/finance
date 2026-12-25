using System.Globalization;
using Finance.Bookings;

namespace Finance.Contracts;

/// <summary>
/// Two contracts that are probably one: the older one, the newer one that goes on, and the due day of the older one nothing came for (null: the older one is not overdue, so it stays counted).
/// <see cref="SameProvider"/>: found by the provider or the name, not by the amount and the day.
/// </summary>
public sealed record ContractRename(ContractRow Old, ContractRow New, DateOnly? Since, bool SameProvider = false)
{
    /// <summary>The key of the question: it names both, so "these are two" is about this pair.</summary>
    public string Key => $"rename:{Old.Id:N}:{New.Id:N}";
}

/// <summary>
/// The same contract under a new name (ARCHITECTURE 14.12), pure: two running contracts of one direction, currency, account and rhythm with amounts within <see cref="Near"/> and usual days at most <see cref="SameDay"/>
/// days apart, where the payments of one end and those of the other begin one rhythm later (within the window of the schedule). After those, two running contracts of one provider (or one name), direction and currency
/// whose payments do not overlap, or of which one has none, whatever their amounts; two paid side by side are two, unless they have one name and nothing comes for one of them any more. Each contract is in at most one question. Nothing is merged by itself.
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
            if (taken.Contains(old.Id)) continue;
            var (expected, window, amount) = (ContractCycle.Occurrence(old.LastPaid!.Value, old.Cycle, old.Interval, 1), ContractSchedule.Window(old.Cycle, old.Interval), Amount(old));
            var next = running.Where(n => n.Id != old.Id && !taken.Contains(n.Id) && n.Direction == old.Direction && n.Currency == old.Currency && n.UsualAccount == old.UsualAccount && n.Cycle == old.Cycle && n.Interval == old.Interval
                    && Math.Abs(Amount(n) - amount) <= amount * Near && n.FirstPaid > old.LastPaid && Math.Abs(n.FirstPaid!.Value.DayNumber - expected.DayNumber) <= window && Apart(old, n) <= SameDay)
                .OrderBy(n => Math.Abs(n.FirstPaid!.Value.DayNumber - expected.DayNumber)).ThenBy(n => n.Id).FirstOrDefault();
            if (next is null) continue;
            taken.Add(old.Id);
            taken.Add(next.Id);
            pairs.Add(new(old, next, ContractCycle.Nearest(old.DueAnchor, old.Cycle, old.Interval, expected)));
        }
        pairs.AddRange(OfOneProvider(rows, taken));
        return pairs;
    }

    private static IEnumerable<ContractRename> OfOneProvider(IReadOnlyList<ContractRow> rows, HashSet<Guid> taken)
    {
        var free = rows.Where(c => !c.Ended && !taken.Contains(c.Id)).Select(c => (Row: c, Name: Counterparty.ProviderKey(c.Name), Key: Counterparty.ProviderKey(c.MatchText.Length > 0 ? c.MatchText : c.Name))).ToList();
        var found = new List<(bool OtherName, decimal Apart, ContractRow Old, ContractRow New)>();
        for (var i = 0; i < free.Count; i++)
            for (var k = i + 1; k < free.Count; k++)
            {
                var (a, b) = (free[i], free[k]);
                var named = a.Name.Length > 0 && a.Name == b.Name;
                if (a.Row.Direction != b.Row.Direction || a.Row.Currency != b.Row.Currency || !(named || Counterparty.SameKey(a.Key, b.Key)) || SideBySide(a.Row, b.Row) && !(named && OneStopped(a.Row, b.Row))) continue;
                var (old, next) = Older(a.Row, b.Row) ? (a.Row, b.Row) : (b.Row, a.Row);
                found.Add((!named, Math.Abs(Amount(old) - Amount(next)), old, next));
            }
        foreach (var (_, _, old, next) in found.OrderBy(f => f.OtherName).ThenBy(f => f.Apart).ThenBy(f => f.Old.Id).ThenBy(f => f.New.Id))
        {
            if (taken.Contains(old.Id) || taken.Contains(next.Id)) continue;
            taken.Add(old.Id);
            taken.Add(next.Id);
            yield return new(old, next, old.LastPaid is not null && next.LastPaid is not null ? old.StoppedSince ?? old.MissingSince : null, true);
        }
    }

    private static bool SideBySide(ContractRow a, ContractRow b) => a.FirstPaid <= b.LastPaid && b.FirstPaid <= a.LastPaid;

    // of two with one name, nothing comes for one any more and the other goes on. Their times may still overlap: a merged contract reaches from the first payment of the one to the last of the other, over a third that was paid between them
    private static bool OneStopped(ContractRow a, ContractRow b) => a.StoppedSince is not null && b.StoppedSince is null && b.LastPaid > a.LastPaid || b.StoppedSince is not null && a.StoppedSince is null && a.LastPaid > b.LastPaid;

    // one without a payment is the older one; else the one paid longer ago
    private static bool Older(ContractRow a, ContractRow b) => a.LastPaid is null ? b.LastPaid is not null || a.Id.CompareTo(b.Id) < 0 : b.LastPaid is not null && a.LastPaid < b.LastPaid;

    /// <summary>The rows as they stand while questions are open: both of a pair are <see cref="ContractRow.InQuestion"/>; of a pair whose older one is overdue only the newer one counts, so the older one reads as stopped.</summary>
    public static List<ContractRow> Open(List<ContractRow> rows, IReadOnlySet<string> answered)
    {
        var open = Pairs(rows).Where(p => !answered.Contains(p.Key)).ToList();
        if (open.Count == 0) return rows;
        var asked = open.SelectMany(p => new[] { p.Old.Id, p.New.Id }).ToHashSet();
        var replaced = open.Where(p => p.Since is not null).ToDictionary(p => p.Old.Id);
        return [.. rows.Select(c => replaced.TryGetValue(c.Id, out var p) ? c with { ReplacedBy = p.New.Id, StoppedSince = c.StoppedSince ?? p.Since, NextDay = null, InQuestion = true }
            : asked.Contains(c.Id) ? c with { InQuestion = true } : c)];
    }

    private static decimal Amount(ContractRow c) => ImportNumber.Parse(c.Amount, ImportNumber.ThreeDigitTail.Decimal);

    // the usual day is told by three payments or more; with fewer, the last one is all there is
    private static DateOnly Day(ContractRow c) => c.Payments >= ContractSchedule.UsualNeeds ? c.DueAnchor : c.LastPaid!.Value;

    private static int Apart(ContractRow old, ContractRow next) => Math.Abs(ContractCycle.Nearest(Day(old), old.Cycle, old.Interval, Day(next)).DayNumber - Day(next).DayNumber);
}
