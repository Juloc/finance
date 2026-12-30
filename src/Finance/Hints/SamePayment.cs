using System.Globalization;
using Finance.Imports;

namespace Finance.Hints;

/// <summary>
/// A booking as the question "is this the same payment?" reads it. <see cref="Seen"/> are the sources that listed it, one <c>kind:run</c> each from <c>booking_origins</c> (the run is empty when there is none; an edit is no listing).
/// </summary>
public sealed record PaymentRow(Guid Id, Guid AccountId, string Key, string Status, DateOnly? Day, decimal Amount, string Currency, string Counterparty, string CounterpartyNorm, string PurposeNorm,
    bool Ignored, bool Transfer, Guid? RefundOfId, Guid? ContractId, DateTimeOffset FirstSeen, bool CategoryByHand, bool HasNote, bool Split, IReadOnlyList<string> Seen);

/// <summary>Two bookings that are probably one payment; <see cref="Older"/> is the one the app has had longer.</summary>
public sealed record PaymentPair(PaymentRow Older, PaymentRow Younger);

/// <summary>Where a booking comes from, as its key says.</summary>
public enum PaymentOrigin { Unknown, Manual, File, Bank }

/// <summary>What a person has added to a booking themselves; the one that is hidden may have some the other lacks.</summary>
[Flags]
public enum OwnData { None = 0, Category = 1, Note = 2, Split = 4 }

/// <summary>
/// "Ist das dieselbe Zahlung?" (ARCHITECTURE 16.4), pure: two booked bookings of one account with the same signed amount and currency, at most <see cref="MaxDays"/> days apart (a file's and the bank's that are alike: as far as the pairing rule), with an alike counterparty
/// (<see cref="Likeness"/>), that came from <b>different sources</b>. A bank or a file that lists two payments one by one lists two (two tickets on one day), so those are never asked about.
/// </summary>
public static class SamePayment
{
    public const int MaxDays = 4, MaxMonths = 13, MaxPairs = 20, MostListed = 300;
    public const string Prefix = "double:";

    /// <summary>The mark beside the answer "the same payment": which of the two was hidden, so that taking the answer back shows that one and no other.</summary>
    public const string HiddenPrefix = "double-hid:";

    public static string Key(Guid older, Guid younger) => $"{Prefix}{older:N}:{younger:N}";

    public static string HiddenKey(Guid id) => $"{HiddenPrefix}{id:N}";

    /// <summary>The two ids a key names, or false when it is the key of another hint.</summary>
    public static bool TryKey(string? key, out Guid older, out Guid younger)
    {
        older = younger = Guid.Empty;
        return key?.Split(':') is [var prefix, var a, var b] && prefix + ":" == Prefix && Guid.TryParseExact(a, "N", out older) && Guid.TryParseExact(b, "N", out younger) && older != younger;
    }

    public static PaymentOrigin OriginOf(string key) =>
        key.StartsWith("manual:", StringComparison.Ordinal) ? PaymentOrigin.Manual
        : key.StartsWith("er:", StringComparison.Ordinal) || key.StartsWith("fp:", StringComparison.Ordinal) || key.StartsWith("fints:", StringComparison.Ordinal) ? PaymentOrigin.Bank
        : key.StartsWith("file:", StringComparison.Ordinal) || key.StartsWith(Imports.Ingest.CardPrefix, StringComparison.Ordinal) || key.StartsWith("finanzguru:", StringComparison.Ordinal) ? PaymentOrigin.File
        : PaymentOrigin.Unknown;

    /// <summary>
    /// Whether one source may have listed both: the bank, the hand, or a file (the same run). A booking of a file whose run is not known any more may be of any file; an origin that is unknown may be anything. Then nothing is asked.
    /// </summary>
    public static bool ShareASource(PaymentRow a, PaymentRow b)
    {
        var (x, y) = (Sources(a), Sources(b));
        if (x.Unknown || y.Unknown) return true;
        if (x.Bank && y.Bank || x.Manual && y.Manual) return true;
        return x.File && y.File && (x.FileUnknown || y.FileUnknown || x.Runs.Overlaps(y.Runs));
    }

    private readonly record struct Listed(bool Unknown, bool Manual, bool Bank, bool File, bool FileUnknown, HashSet<string> Runs);

    private static Listed Sources(PaymentRow row)
    {
        var origin = OriginOf(row.Key);
        bool manual = origin == PaymentOrigin.Manual, bank = origin == PaymentOrigin.Bank, file = origin == PaymentOrigin.File, unnamed = false;
        var runs = new HashSet<string>(StringComparer.Ordinal);
        foreach (var seen in row.Seen)
        {
            var colon = seen.IndexOf(':');
            var (kind, run) = colon < 0 ? (seen, "") : (seen[..colon], seen[(colon + 1)..]);
            if (kind is "bank" or "replay") bank = true;
            else if (kind == "manual") manual = true;
            else if (kind == "file") { file = true; if (run.Length > 0) runs.Add(run); else unnamed = true; }
        }
        return new(origin == PaymentOrigin.Unknown, manual, bank, file, file && (unnamed || runs.Count == 0), runs);
    }

    /// <summary>Whether the two may be one payment today.</summary>
    public static bool Fits(PaymentRow a, PaymentRow b, DateOnly today)
    {
        var oldest = today.AddMonths(-MaxMonths);
        return a.Id != b.Id && a.AccountId == b.AccountId && a.Amount == b.Amount && a.Currency == b.Currency
            && a.Status == "booked" && b.Status == "booked" && a.Day is { } first && b.Day is { } second && first >= oldest && second >= oldest && Near(a, b, first, second)
            && !a.Ignored && !b.Ignored && !a.Transfer && !b.Transfer
            && a.RefundOfId != b.Id && b.RefundOfId != a.Id
            && (a.ContractId is null || b.ContractId is null || a.ContractId == b.ContractId)
            && (Alike(a, b) || FileAndBank(a, b)) && !ShareASource(a, b);
    }

    // a file's and the bank's booking with an alike name or purpose are asked about as far as the pairing rule reaches (a day of the bank up to 3 before and 10 after the file's), so that no double stays without a word
    private static bool Near(PaymentRow a, PaymentRow b, DateOnly first, DateOnly second)
    {
        if (Math.Abs(first.DayNumber - second.DayNumber) <= MaxDays) return true;
        if (!FileAndBank(a, b) || !Alike(a, b)) return false;
        var late = Sources(a).Bank ? first.DayNumber - second.DayNumber : second.DayNumber - first.DayNumber;
        return late >= -Ingest.WindowBefore && late <= Ingest.WindowAfter;
    }

    // the bank's read takes a file's booking over only when the two are clearly the same, so that no double stays silent: one that only files listed and one that only the bank listed are asked about whatever the names say
    private static bool FileAndBank(PaymentRow a, PaymentRow b)
    {
        var (x, y) = (Sources(a), Sources(b));
        static bool Files(Listed s) => s is { File: true, Bank: false, Manual: false };
        static bool Banks(Listed s) => s is { Bank: true, File: false, Manual: false };
        return Files(x) && Banks(y) || Banks(x) && Files(y);
    }

    private static bool Alike(PaymentRow a, PaymentRow b) =>
        a.CounterpartyNorm.Length > 0 && a.CounterpartyNorm == b.CounterpartyNorm || Likeness.Similar(a.CounterpartyNorm, b.CounterpartyNorm) || Likeness.PurposeRank(a.PurposeNorm, b.PurposeNorm) < 3;

    private static PaymentPair Ordered(PaymentRow a, PaymentRow b) => a.FirstSeen < b.FirstSeen || a.FirstSeen == b.FirstSeen && a.Id.CompareTo(b.Id) < 0 ? new(a, b) : new(b, a);

    /// <summary>The open questions: a booking is in one pair at most (the nearest in days first), a pair the person answered (<paramref name="answered"/>, by key) is left out, at most <paramref name="most"/>, the newest.</summary>
    /// <param name="taken">The bookings that are clearly here twice (<see cref="Finance.Merges.Doubles"/>): they are put together all at once, never asked about one by one.</param>
    public static IReadOnlyList<PaymentPair> Pairs(IEnumerable<PaymentRow> rows, IReadOnlySet<string> answered, DateOnly today, int most = MaxPairs, IReadOnlySet<Guid>? taken = null)
    {
        if (taken is { Count: > 0 }) rows = rows.Where(r => !taken.Contains(r.Id));
        var found = new List<(PaymentPair Pair, int Distance, bool Unalike, int Rank)>();
        foreach (var group in rows.GroupBy(r => (r.AccountId, r.Amount, r.Currency)))
        {
            var list = group.ToArray();
            for (var i = 0; i < list.Length; i++)
                for (var j = i + 1; j < list.Length; j++)
                {
                    if (!Fits(list[i], list[j], today)) continue;
                    var pair = Ordered(list[i], list[j]);
                    if (answered.Contains(Key(pair.Older.Id, pair.Younger.Id))) continue;
                    found.Add((pair, Math.Abs(list[i].Day!.Value.DayNumber - list[j].Day!.Value.DayNumber), !Alike(list[i], list[j]), Likeness.PurposeRank(list[i].PurposeNorm, list[j].PurposeNorm)));
                }
        }
        var used = new HashSet<Guid>();
        var pairs = new List<PaymentPair>();
        foreach (var f in found.OrderBy(f => f.Distance).ThenBy(f => f.Unalike).ThenBy(f => f.Rank).ThenBy(f => f.Pair.Older.Id).ThenBy(f => f.Pair.Younger.Id))
        {
            if (used.Contains(f.Pair.Older.Id) || used.Contains(f.Pair.Younger.Id)) continue;
            used.Add(f.Pair.Older.Id);
            used.Add(f.Pair.Younger.Id);
            pairs.Add(f.Pair);
        }
        return [.. pairs.OrderByDescending(p => p.Older.Day > p.Younger.Day ? p.Older.Day : p.Younger.Day).ThenBy(p => p.Older.Id).Take(most)];
    }

    /// <summary>The pair of the two bookings as the question names it (the older first), or null when they are not one that is asked about today.</summary>
    public static PaymentPair? Asked(PaymentRow older, PaymentRow younger, DateOnly today) =>
        Fits(older, younger, today) && Ordered(older, younger) is { } pair && pair.Older.Id == older.Id ? pair : null;

    public static OwnData Own(PaymentRow row) =>
        (row.CategoryByHand ? OwnData.Category : 0) | (row.HasNote ? OwnData.Note : 0) | (row.Split ? OwnData.Split : 0);

    /// <summary>Which of the two counts on: the bank's, else the one with more of the person's own, else the older.</summary>
    public static (PaymentRow Keep, PaymentRow Hide) Keep(PaymentPair pair)
    {
        var (a, b) = (pair.Older, pair.Younger);
        var (bankA, bankB) = (Sources(a).Bank, Sources(b).Bank);
        if (bankA != bankB) return bankA ? (a, b) : (b, a);
        return System.Numerics.BitOperations.PopCount((uint)Own(b)) > System.Numerics.BitOperations.PopCount((uint)Own(a)) ? (b, a) : (a, b);
    }

    /// <summary>The hint of a pair; its amount without sign, its days in order.</summary>
    public static Hint HintOf(PaymentPair pair)
    {
        var (keep, hide) = Keep(pair);
        var (first, second) = pair.Older.Day <= pair.Younger.Day ? (pair.Older, pair.Younger) : (pair.Younger, pair.Older);
        return new(Key(pair.Older.Id, pair.Younger.Id), HintRules.Transfers, "hint.double",
            HintRules.Args(("name", keep.Counterparty.Length > 0 ? keep.Counterparty : hide.Counterparty), ("amount", Math.Abs(keep.Amount).ToString(CultureInfo.InvariantCulture)), ("currency", keep.Currency),
                ("day", first.Day!.Value.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)), ("day2", second.Day!.Value.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture))),
            $"/bookings/same/{pair.Older.Id:D}/{pair.Younger.Id:D}");
    }

    /// <summary>The hints of the questions: the open ones, and the answered ones whose two bookings are still there, so that an answer can be found and taken back.</summary>
    public static IEnumerable<Hint> Hints(IReadOnlyList<PaymentRow> rows, IReadOnlySet<string> answered, DateOnly today, IReadOnlySet<Guid>? taken = null)
    {
        var byId = rows.ToDictionary(r => r.Id);
        foreach (var pair in Pairs(rows, answered, today, taken: taken)) yield return HintOf(pair);
        foreach (var key in answered)
            if (TryKey(key, out var a, out var b) && byId.TryGetValue(a, out var older) && byId.TryGetValue(b, out var younger) && older.Day is not null && younger.Day is not null)
                yield return HintOf(new(older, younger));
    }
}
