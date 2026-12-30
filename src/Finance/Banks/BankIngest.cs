using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Finance.Banks.EnableBanking;
using Finance.Bookings;
using Finance.Imports;

namespace Finance.Banks;

/// <summary>A row of the bank with its key and, for a row with a reference, the key it had before the bank gave one.</summary>
public sealed record KeyedRow(BankRow Row, string Key, string? AltKey);

/// <summary>A stored booking as the plan compares it: the fields the bank owns, and what says whether a person has worked on it.</summary>
public sealed record StoredBankRow(
    Guid Id, string Key, string Status, DateOnly? BookingDay, DateOnly? ValueDay, decimal Amount, string Currency, string Counterparty, string Purpose, string? Mcc,
    byte[]? CounterIbanToken, bool HasLines, bool Untouched, DateTimeOffset? EndedAt, Guid? EndedById);

/// <summary>
/// What happens to one row of a page. <see cref="Stored"/> is the booking it is, updates or re-keys; <see cref="Copy"/> the second copy of the same
/// payment (a row stored under the old <c>fp:</c> key) that an <c>er:</c> row of the same read makes superfluous; <see cref="HeldBack"/> says the bank
/// reports another amount for a booking a person split, which is left as it is.
/// </summary>
public sealed record BankPlanItem(int Row, string Outcome, StoredBankRow? Stored, bool HeldBack, StoredBankRow? Copy);

/// <summary>
/// The plan of a bank read for one account (ARCHITECTURE 6.5.3): a pure function next to <see cref="Ingest.Plan"/>, and the one difference between
/// them is why it exists. A file only adds; a bank is the authority on what it reports, so a sync also <i>updates</i> the fields the bank owns of a row
/// it already knows. It never decides about an owner field: the store's statements do not name one (<c>BankSyncStore</c>, with a test that says so).
/// </summary>
public static class BankIngest
{
    public const string Insert = "insert", Update = "update", Same = "same", Upgrade = "upgrade", Skip = "skip", Duplicate = "duplicate";

    /// <summary>
    /// What one read remembers across its pages (review of phase B, findings 4 and 5): the number of identical rows of a day so far, every key it has
    /// planned (a key twice in a read is a duplicate even when the two rows are on different pages), and the <c>fp:</c> material of the rows that came
    /// without a reference (a stored <c>fp:</c> copy of such a material may be another payment, not the old key of a row that has a reference now).
    /// </summary>
    public sealed class ReadState
    {
        private readonly Dictionary<string, int> _seen = new(StringComparer.Ordinal);
        public int Next(string material) => _seen[material] = _seen.GetValueOrDefault(material) + 1;
        /// <summary>Every key planned so far, and whether its payment came as booked.</summary>
        public Dictionary<string, bool> Keys { get; } = new(StringComparer.Ordinal);
        /// <summary>The rows come from a kept answer of the past: what was pending then says nothing about today, so it adds no row and unbooks none.</summary>
        public bool Past { get; init; }
        public HashSet<string> UnreferencedMaterials { get; } = new(StringComparer.Ordinal);
    }

    /// <summary>The hash of an <c>fp:&lt;sha256&gt;#&lt;n&gt;</c> key, which says what the row is without which of its identical twins it is.</summary>
    private static string Material(string fpKey) => fpKey[3..fpKey.IndexOf('#')];

    /// <summary>
    /// The keys of a page (ARCHITECTURE 6.5.2). A row with an <c>entry_reference</c> is <c>er:&lt;reference&gt;</c> and its alternative key is its
    /// <c>fp:</c> key, the one it had while the bank gave none; any other row is <c>fp:&lt;sha256&gt;#&lt;n&gt;</c> over the account, the booking day,
    /// the amount, the currency and the normalised counterparty. No status and no purpose are in it: banks change both between pending and booked, and
    /// the same payment then keeps its key and is updated in place. <c>n</c> counts identical rows of a day, across the pages of a read, booked rows
    /// before the pending ones of the same page: identical rows are interchangeable, so a changed order moves no data.
    /// </summary>
    public static IReadOnlyList<KeyedRow> Keys(Guid accountId, IReadOnlyList<BankRow> rows, ReadState read)
    {
        var order = Enumerable.Range(0, rows.Count).OrderBy(i => rows[i].Row.Status == Candidate.Booked ? 0 : 1).ToArray();
        var fp = new string[rows.Count];
        foreach (var i in order)
        {
            var c = rows[i].Row;
            var material = string.Join('\n', accountId.ToString("D"), c.BookingDay?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) ?? "", Ingest.Plain(c.Money.Amount), c.Money.Currency, Counterparty.Normalise(c.Counterparty));
            fp[i] = $"fp:{Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(material)))}#{read.Next(material)}";
        }
        foreach (var (r, i) in rows.Select((r, i) => (r, i))) if (r.EntryReference is null) read.UnreferencedMaterials.Add(Material(fp[i]));
        return [.. rows.Select((r, i) => r.EntryReference is { } reference ? new KeyedRow(r, "er:" + reference, fp[i]) : new KeyedRow(r, fp[i], null))];
    }

    /// <summary>
    /// What happens to each row, against the stored rows named by key (the page's keys and alternative keys) and the pending keys a booking replaced
    /// in the last 90 days: <b>same</b> (nothing differs, so nothing is written), <b>update</b> (the bank's fields differ, or the row has a copy to
    /// merge), <b>upgrade</b> (an <c>er:</c> row whose <c>fp:</c> row is stored and no row has the <c>er:</c> key: the row is re-keyed in place and the
    /// id stays), <b>skip</b> (a pending key a booking replaced, or a row still listed as pending whose booking is in the same read), <b>duplicate</b> (a
    /// key twice in one read with the same status, on one page or on two), else <b>insert</b>. A key that was pending on an earlier page and is booked on
    /// this one is the booking of that row.
    /// </summary>
    public static IReadOnlyList<BankPlanItem> Plan(IReadOnlyList<KeyedRow> rows, IReadOnlyDictionary<string, StoredBankRow> stored, IReadOnlySet<string> remembered, ReadState read)
    {
        var claimed = new HashSet<Guid>();
        var items = new List<BankPlanItem>(rows.Count);
        // the booked ones first: a bank may list one payment as pending and as booked in the same read, under one reference, and then it is booked
        foreach (var i in Enumerable.Range(0, rows.Count).OrderBy(i => rows[i].Row.Row.Status == Candidate.Booked ? 0 : 1))
        {
            var (row, key, alt) = rows[i];
            var booked = row.Row.Status == Candidate.Booked;
            var again = read.Keys.TryGetValue(key, out var before);
            read.Keys[key] = before || booked;
            if (again && before && !booked) items.Add(new(i, Skip, null, false, null));
            else if (again && before == booked) items.Add(new(i, Duplicate, null, false, null));
            else if (read.Past && !booked && !(stored.TryGetValue(key, out var kept) && kept.Status == Candidate.Pending)) items.Add(new(i, Skip, null, false, null));
            else if (stored.TryGetValue(key, out var found))
            {
                claimed.Add(found.Id);
                // the same payment stored a second time under its old key: merged away unless it already is (a touched copy stays, ended by this row);
                // never when a row of the read without a reference has the same material: that copy may be this other payment, and which twin is which cannot be known
                var copy = alt is not null && !read.UnreferencedMaterials.Contains(Material(alt)) && stored.TryGetValue(alt, out var c) && c.Id != found.Id && c.EndedById != found.Id && claimed.Add(c.Id) ? c : null;
                var held = found.HasLines && (found.Amount != row.Row.Money.Amount || found.Currency != row.Row.Money.Currency);
                items.Add(new(i, copy is null && !Differs(found, row, held) ? Same : Update, found, held, copy));
            }
            else if (alt is not null && stored.TryGetValue(alt, out var old) && claimed.Add(old.Id))
                items.Add(new(i, Upgrade, old, old.HasLines && (old.Amount != row.Row.Money.Amount || old.Currency != row.Row.Money.Currency), null));
            else items.Add(new(i, row.Row.Status == Candidate.Pending && remembered.Contains(key) ? Skip : Insert, null, false, null));
        }
        return [.. items.OrderBy(x => x.Row)];
    }

    /// <summary>
    /// Which booking a file brought each new row of the bank takes over (ARCHITECTURE 3.2): the rule of <see cref="Ingest.Possibles"/>, the same as a file's onto the bank's rows, one-to-one. The amount alone counts only when the
    /// bank's name says nothing (empty or a code), because nobody sees a take-over before it happens. A booking of a file that a stored bank booking already stands for is not offered (it is stored twice already).
    /// A pending row of the bank takes only a pending one. Answers the row's number in <paramref name="fresh"/> and the booking it takes.
    /// </summary>
    public static IReadOnlyDictionary<int, Guid> TakeOver(IReadOnlyList<BankRow> fresh, IReadOnlyList<StoredBooking> files, IReadOnlyList<StoredBooking> bank, IReadOnlySet<string> own)
    {
        static Ingest.Meant Of(StoredBooking b) => new(b.Day, b.Day, b.ValueDay, b.Amount, b.Currency, b.CounterpartyNorm, b.PurposeNorm);
        var fileRows = files.Select(f => (f.Id, Of(f))).ToArray();
        var doubled = Ingest.OneToOne(Ingest.Possibles(bank.Select((b, i) => (i, Of(b))), fileRows, true, own, _ => true)).Select(p => p.Id).ToHashSet();
        var pending = files.Where(f => f.Status == Candidate.Pending).Select(f => f.Id).ToHashSet();
        var rows = fresh.Select((r, i) =>
        {
            var c = r.Row;
            return (i, new Ingest.Meant(c.Day, c.BookingDay, c.ValueDay, c.Money.Amount, c.Money.Currency, Counterparty.Normalise(c.Counterparty), Ingest.PurposeNorm(c.Purpose)));
        });
        var pairs = Ingest.Possibles(rows, fileRows.Where(f => !doubled.Contains(f.Id)), true, own, i => SaysNothing(fresh[i].Row.Counterparty));
        return Ingest.OneToOne(pairs.Where(p => fresh[p.Row].Row.Status == Candidate.Booked || pending.Contains(p.Id))).ToDictionary(p => p.Row, p => p.Id);
    }

    private static bool SaysNothing(string name) => name.Trim().Length == 0 || CounterpartyName.IsCode(CounterpartyName.Display(name.Trim()));

    /// <summary>
    /// Whether the bank's fields of a stored row differ from the row. A pending row that comes back after the bank had dropped it differs too: its
    /// mark is cleared. A held-back amount does not count as a difference, or every sync would write the same nothing again.
    /// </summary>
    public static bool Differs(StoredBankRow s, BankRow r, bool amountHeldBack)
    {
        var c = r.Row;
        return s.Status != c.Status || s.BookingDay != c.BookingDay || s.ValueDay != c.ValueDay || s.Counterparty != c.Counterparty || s.Purpose != c.Purpose || s.Mcc != r.Mcc
            || !(s.CounterIbanToken ?? []).AsSpan().SequenceEqual(r.CounterIbanToken ?? [])
            || (!amountHeldBack && (s.Amount != c.Money.Amount || s.Currency != c.Money.Currency))
            || (s.EndedAt is not null && s.EndedById is null);
    }
}
