using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Finance.Bookings;

namespace Finance.Imports;

/// <summary>A booking of the account as the plan compares it: its key, its meaning (day, amount, currency, normalised counterparty), whether it is split, and its purpose as <see cref="Ingest.PurposeNorm"/> writes it.</summary>
public sealed record StoredBooking(Guid Id, string Key, DateOnly? Day, decimal Amount, string Currency, string CounterpartyNorm, bool HasLines, string PurposeNorm = "", DateOnly? ValueDay = null);

/// <summary>A balance of the account that came from a file.</summary>
public sealed record StoredBalance(decimal Amount, string Currency, DateOnly AsOf);

/// <summary>What is stored on the account, as far as the plan of these candidates needs it: the bookings with one of their keys or on one of their days, and the names of the person's accounts (a row naming one of them is a transfer between own accounts).</summary>
public sealed record IngestSnapshot(IReadOnlyList<StoredBooking> Bookings, IReadOnlyList<StoredBalance> Balances, IReadOnlyList<string>? OwnAccountNames = null);

/// <summary>What happens to one candidate. <see cref="Matches"/> names the stored bookings it is, enriches or probably is.</summary>
public sealed record PlanRow(int Row, string? Key, string Outcome, string? Reason, IReadOnlyList<Guid> Matches);

/// <summary>What happens to the reported balance of the file: the one of row <see cref="Row"/>, the newest it has.</summary>
public sealed record PlanBalance(int Row, string Outcome, string? Reason);

/// <summary>The numbers of a run, as the dry run shows them and <c>import_runs.counts</c> keeps them. Never an amount (ARCHITECTURE 8).</summary>
public sealed record ImportCounts(int New, int Enriched, int Same, int ProbablySame, int Kept, int Balances, IReadOnlyDictionary<string, int> Refused);

/// <summary>
/// The plan of one file for one account. It holds no amount and no text of the file, only keys, outcomes and ids, so its digest changes exactly when
/// an outcome does. <see cref="Unreadable"/> are the reasons of the rows the reader refused, in the order of the file: they count as refused too.
/// </summary>
public sealed record Plan(Guid AccountId, string Format, IReadOnlyList<PlanRow> Rows, PlanBalance? Balance, IReadOnlyList<string> Unreadable)
{
    /// <summary>The counts, with <paramref name="kept"/> of the probably-same rows chosen by the person.</summary>
    public ImportCounts Counts(int kept = 0) => new(
        Rows.Count(r => r.Outcome == Ingest.New), Rows.Count(r => r.Outcome == Ingest.Enriches), Rows.Count(r => r.Outcome == Ingest.Same),
        Rows.Count(r => r.Outcome == Ingest.ProbablySame) - kept, kept, Balance is { Outcome: Ingest.New } ? 1 : 0,
        Rows.Where(r => r.Outcome == Ingest.Refused).Select(r => r.Reason!).Concat(Unreadable).GroupBy(r => r).ToDictionary(g => g.Key, g => g.Count()));
}

/// <summary>
/// The one way a booking comes in (ARCHITECTURE 3): candidates are compared with what is stored and each gets an outcome. Pure: the snapshot is
/// read by the caller, nothing is written here, so the dry run and the apply inside the lock decide by the same code.
/// </summary>
public static class Ingest
{
    public const string New = "new", Same = "same", Enriches = "enriches", ProbablySame = "probably_same", Refused = "refused";

    /// <summary>Why a row is refused or only probably the same; the page shows the text <c>import.reason.&lt;code&gt;</c>.</summary>
    public const string NoId = "no_id", DuplicateId = "duplicate_id", SplitMismatch = "split_mismatch", Ambiguous = "ambiguous", EdgeDay = "edge_day",
        NearDay = "near_day", BalanceMismatch = "balance_mismatch", BalanceSingle = "balance_single", BalanceFuture = "balance_future";

    public static readonly string[] Reasons = [NoId, DuplicateId, SplitMismatch, Ambiguous, EdgeDay, NearDay, BalanceMismatch, BalanceSingle, BalanceFuture];

    /// <summary>How far from a Finanzguru row's day (its purchase day) the bank's booking day may lie: a bank books up to <see cref="WindowAfter"/> days later, a value-day source a little earlier.</summary>
    public const int WindowBefore = 3, WindowAfter = 10;

    /// <summary>The format whose rows carry their own id; every other file format is keyed by its content.</summary>
    public const string Finanzguru = "finanzguru";

    /// <summary>How many days apart a row of a bank's own statement and a booking of the bank sync of that account may lie and still be the same payment by amount alone (a card payment is shown on the day it was made, and booked up to two days later).</summary>
    public const int SameBankDays = 2;

    /// <summary>The type of a balance a file reports after a booked row: ISO 20022 "closing booked".</summary>
    public const string FileBalanceType = "CLBD";

    /// <summary>How a plan is written for its digest and its storage; the same options every time, so the same plan is the same bytes.</summary>
    public static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    /// <summary>
    /// The keys of a file (ARCHITECTURE 3.2), null for a Finanzguru row without its id. A Finanzguru row is <c>finanzguru:&lt;Buchungs-ID&gt;</c>. Any
    /// other row is <c>file:&lt;sha256&gt;#&lt;n&gt;</c> over the account, the day, the amount, the currency, the counterparty and the purpose, and
    /// <c>n</c> counts identical rows of that day in this file: two real equal payments stay two bookings, and a newer file holding the whole day
    /// reaches the same numbers.
    /// </summary>
    public static string?[] Keys(Guid accountId, string format, IReadOnlyList<Candidate> candidates)
    {
        if (format == Finanzguru) return [.. candidates.Select(c => string.IsNullOrWhiteSpace(c.SourceId) ? null : "finanzguru:" + c.SourceId.Trim())];
        var seen = new Dictionary<string, int>(StringComparer.Ordinal);
        return [.. candidates.Select(c =>
        {
            // a Revolut row is keyed by its completed day, as before its booking day became the started one (a file already imported stays the same)
            var hash = ContentHash(accountId, c, format == ImportFile.Revolut ? c.ValueDay ?? c.Day : c.Day);
            var n = seen[hash] = seen.GetValueOrDefault(hash) + 1;
            return $"file:{hash}#{n}";
        })];
    }

    /// <summary>
    /// The material of a file key, fixed once (FullWorth's history doubled when a newline in it changed, inv. bank 5): the counterparty normalised,
    /// the purpose with every run of white space as one space, the amount without trailing zeros (a file writing 1,50 and one writing 1,5 mean the
    /// same), one field per line. Pinned by a test.
    /// </summary>
    private static string ContentHash(Guid accountId, Candidate c, DateOnly? day)
    {
        string[] material =
        [
            accountId.ToString("D"), day?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) ?? "", Plain(c.Money.Amount), c.Money.Currency,
            Counterparty.Normalise(c.Counterparty), string.Join(' ', c.Purpose.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)),
        ];
        return Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(string.Join('\n', material))));
    }

    /// <summary>An amount as key material: without trailing zeros, so a source writing 1,50 and one writing 1,5 mean the same.</summary>
    public static string Plain(decimal amount)
    {
        var text = amount.ToString(CultureInfo.InvariantCulture);
        return text.Contains('.') ? text.TrimEnd('0').TrimEnd('.') : text;
    }

    private readonly record struct Meaning(DateOnly? Day, decimal Amount, string Currency, string Counterparty);

    private static Meaning MeaningOf(Candidate c) => new(c.Day, c.Money.Amount, c.Money.Currency, Counterparty.Normalise(c.Counterparty));

    /// <summary>
    /// The plan of the candidates of <paramref name="source"/> for the account against what is stored (<paramref name="today"/> is the day of the person):
    /// <list type="bullet">
    /// <item><b>refused</b>: a Finanzguru row without its id or with an id the file already had; split lines that do not add up.</item>
    /// <item><b>same</b>: the key is stored.</item>
    /// <item>Finanzguru rows the keys did not recognise are paired with the stored bookings no key claimed (<see cref="Pair"/>), one-to-one: a pair is the
    /// same amount and currency with an equal meaning (day, counterparty), or a booking that did not come from Finanzguru with its day from
    /// <see cref="WindowBefore"/> days before to <see cref="WindowAfter"/> days after the row's day (Finanzguru gives the purchase day, the bank the booking
    /// day; the names differ too: "PENNY" and "Penny Musterstadt"). A pair is <b>strong</b> when the meaning is equal, or the counterparties are alike (one
    /// contains the other, or the first words of at least 3 letters are equal), or the purposes are equal or one holds the other (at least 12 characters)
    /// once case, spaces and punctuation are ignored, or the row names one of the person's own accounts (a transfer between own accounts: the other
    /// account of the file, or an account in Finanzen). Strong pairs are taken nearest day first, then the better purpose, then by id, each row and each
    /// booking once; the row is then the <b>same</b>, or <b>enriches</b> the booking with its split lines. A row left with bookings in the window that
    /// are not a strong pair is <b>probably the same</b> (<see cref="Ambiguous"/> when several rows or bookings meet, <see cref="NearDay"/> when the pair
    /// is alone but the names are not alike), so nothing is imported twice unless the person keeps it. No booking left in the window: <b>new</b>.</item>
    /// <item>Other file rows on the file's first or last day are <b>probably the same</b> when a booking of the same meaning is stored: such a day may be
    /// cut off at the edge of the file, so its count <c>n</c> may not be the one of the file that had the whole day.</item>
    /// <item>Everything else is <b>new</b>.</item>
    /// </list>
    /// </summary>
    public static Plan Plan(Guid accountId, string format, SourceRows source, IngestSnapshot stored, DateOnly today)
    {
        var candidates = source.Candidates;
        var keys = Keys(accountId, format, candidates);
        var byKey = stored.Bookings.ToDictionary(b => b.Key, StringComparer.Ordinal);
        var rows = new PlanRow?[candidates.Count];
        var inFile = new HashSet<string>(StringComparer.Ordinal);
        var claimed = new HashSet<Guid>();
        for (var i = 0; i < candidates.Count; i++)
        {
            var c = candidates[i];
            var refusal = keys[i] is not { } key ? NoId
                : !inFile.Add(key) ? DuplicateId
                : c.Lines is { Count: > 0 } lines && lines.Sum(l => l.Amount) != c.Money.Amount ? SplitMismatch
                : null;
            if (refusal is not null) rows[i] = new(i, keys[i], Refused, refusal, []);
            else if (byKey.TryGetValue(keys[i]!, out var same))
            {
                rows[i] = new(i, keys[i], Same, null, [same.Id]);
                claimed.Add(same.Id);
            }
        }

        var unclaimed = stored.Bookings.Where(b => !claimed.Contains(b.Id)).ToArray();
        var open = Enumerable.Range(0, candidates.Count).Where(i => rows[i] is null).ToArray();
        if (format == Finanzguru && unclaimed.Length == 0)
        {
            // nothing stored is left to match: every row is new, which is the whole of a first import (and needs no group per row)
            foreach (var i in open) rows[i] = new(i, keys[i], New, null, []);
        }
        else if (format == Finanzguru)
        {
            var own = (source.FileAccountNames ?? []).Concat(stored.OwnAccountNames ?? []).Select(Counterparty.Normalise).Where(n => n.Length >= 3).ToHashSet(StringComparer.Ordinal);
            Pair(candidates, keys, rows, open, unclaimed, own);
        }
        else
        {
            // every other file is a statement of one account (a bank's CSV, MT940, camt, a Revolut statement): the same one-to-one pass as Finanzguru, and since it
            // is the account's own statement, the same amount a day or two from a stored booking is the same payment whatever the names say (the sync names a card
            // payment by an order id, the statement by the shop; the statement gives the day it was completed, the sync the day it was made)
            Pair(candidates, keys, rows, open, unclaimed, [], SameBankDays);
        }
        var planned = rows.Select(r => r!).ToArray();
        return new(accountId, format, planned, Balance(source, planned, stored, today), [.. source.Refused.Select(r => r.Reason)]);
    }

    /// <summary>A purpose as the plan compares it: lower case, only letters and digits ("NR 1 KAUFUMSATZ" and "NR1  KAUF-UMSATZ" are one).</summary>
    public static string PurposeNorm(string purpose)
    {
        var s = new StringBuilder(purpose.Length);
        foreach (var c in purpose) if (char.IsLetterOrDigit(c)) s.Append(char.ToLowerInvariant(c));
        return s.ToString();
    }

    /// <summary>How well two normalised purposes agree: 0 equal, 1 one holds the other (the shorter has at least 12 characters), 3 neither.</summary>
    private static int PurposeRank(string a, string b)
    {
        if (a.Length == 0 || b.Length == 0) return 3;
        if (a == b) return 0;
        return Math.Min(a.Length, b.Length) >= 12 && (a.Contains(b, StringComparison.Ordinal) || b.Contains(a, StringComparison.Ordinal)) ? 1 : 3;
    }

    private readonly record struct Pair2(int Row, StoredBooking Booking, int Distance, int Rank, bool Strong);

    /// <summary>
    /// The pass over the open rows of a Finanzguru file (see <see cref="Plan"/>): <paramref name="free"/> are the stored bookings nothing has claimed. They are
    /// indexed by amount and currency, so the cost is the rows times the few bookings of the same amount. A pair is a row and a booking of the same amount
    /// and currency whose meaning is equal, or (a booking that did not come from Finanzguru) whose day lies in the window. It is <b>strong</b> when the
    /// meaning is equal, or the counterparties are <see cref="Similar"/>, or the purposes are alike (<see cref="PurposeRank"/>), or the row is a transfer
    /// between own accounts (its counterparty is one of <paramref name="own"/>). Strong pairs are taken one-to-one: the nearest day first, then the better
    /// purpose, then the id; each row and each booking once. The rows left keep their weak candidates among the bookings left.
    /// </summary>
    private static void Pair(IReadOnlyList<Candidate> candidates, string?[] keys, PlanRow?[] rows, int[] open, IEnumerable<StoredBooking> free, HashSet<string> own, int sameBankDays = -1)
    {
        var index = free.GroupBy(b => (b.Amount, b.Currency)).ToDictionary(g => g.Key, g => g.ToArray());
        var pairs = new List<Pair2>();
        foreach (var i in open)
        {
            var c = candidates[i];
            if (!index.TryGetValue((c.Money.Amount, c.Money.Currency), out var same)) continue;
            var (cp, purpose) = (Counterparty.Normalise(c.Counterparty), PurposeNorm(c.Purpose));
            var isOwn = own.Contains(cp);
            foreach (var b in same)
            {
                // the distance is the smallest over every pair of known days (the booking day and the value day of each side), the window applies to that pair
                var near = int.MaxValue;
                foreach (var day in Days(c.BookingDay, c.ValueDay))
                    foreach (var bookDay in Days(b.Day, b.ValueDay))
                    {
                        var gap = bookDay.DayNumber - day.DayNumber;
                        if (gap >= -WindowBefore && gap <= WindowAfter) near = Math.Min(near, Math.Abs(gap));
                    }
                var exact = (b.Day == c.Day || near == 0) && b.CounterpartyNorm == cp;
                var distance = 0;
                if (!exact)
                {
                    if (near == int.MaxValue || b.Key.StartsWith("finanzguru:", StringComparison.Ordinal)) continue;
                    distance = near;
                }
                var rank = PurposeRank(purpose, b.PurposeNorm);
                var strong = exact || rank < 3 || isOwn || Similar(cp, b.CounterpartyNorm) || distance <= sameBankDays;
                pairs.Add(new(i, b, distance, Math.Min(rank, 2), strong));   // the purpose decides between strong pairs of one day: an equal meaning alone says nothing about which of two equal payments is which
            }
        }
        var used = new HashSet<Guid>();
        var done = new HashSet<int>();
        foreach (var p in pairs.Where(p => p.Strong).OrderBy(p => p.Distance).ThenBy(p => p.Rank).ThenBy(p => p.Booking.Id).ThenBy(p => p.Row))
        {
            if (done.Contains(p.Row) || used.Contains(p.Booking.Id)) continue;
            done.Add(p.Row);
            used.Add(p.Booking.Id);
            rows[p.Row] = new(p.Row, keys[p.Row], candidates[p.Row].Lines is { Count: > 0 } && !p.Booking.HasLines ? Enriches : Same, null, [p.Booking.Id]);
        }
        var left = pairs.Where(p => !done.Contains(p.Row) && !used.Contains(p.Booking.Id)).GroupBy(p => p.Row)
            .ToDictionary(g => g.Key, g => g.OrderBy(p => p.Distance).ThenBy(p => p.Booking.Id).Select(p => p.Booking.Id).ToArray());
        var rowsOf = left.Values.SelectMany(v => v).GroupBy(id => id).ToDictionary(g => g.Key, g => g.Count());
        foreach (var i in open.Where(i => rows[i] is null))
            rows[i] = !left.TryGetValue(i, out var near) ? new(i, keys[i], New, null, [])
                : near.Length == 1 && rowsOf[near[0]] == 1 ? new(i, keys[i], ProbablySame, NearDay, near)
                : new(i, keys[i], ProbablySame, Ambiguous, near);
    }

    private static IEnumerable<DateOnly> Days(DateOnly? first, DateOnly? second) => new[] { first, second }.OfType<DateOnly>().Distinct();

    /// <summary>Two normalised counterparties are alike when one contains the other (at least 3 characters) or their first words of at least 3 letters are equal.</summary>
    private static bool Similar(string a, string b)
    {
        if (a.Length == 0 || b.Length == 0) return false;
        if (Math.Min(a.Length, b.Length) >= 3 && (a.Contains(b, StringComparison.Ordinal) || b.Contains(a, StringComparison.Ordinal))) return true;
        var (first, second) = (a.Split(' ')[0], b.Split(' ')[0]);
        return first.Length >= 3 && first.All(char.IsLetter) && first == second;
    }

    /// <summary>
    /// The newest reported balance becomes an anchor only if the file recomputes (ARCHITECTURE 4): every reported balance is the one before it plus
    /// the amounts of the rows between, in its currency, <b>and every one of those rows is written</b>: a row that is refused is not in the account,
    /// so a figure that counts it would not be the account's. A statement's opening balance is the first figure, before the first row, and its closing
    /// balance the one after its last row, so a statement is believed only when opening + rows = closing to the cent. One figure alone has nothing to
    /// be checked against, so it is not believed either; the account then has no figure from this file and says so, instead of showing a wrong one.
    /// A figure of a day that has not come is no figure of the account either.
    /// </summary>
    private static PlanBalance? Balance(SourceRows source, PlanRow[] rows, IngestSnapshot stored, DateOnly today)
    {
        var candidates = source.Candidates;
        // each figure at the row it follows; the opening follows no row (-1)
        var figures = new List<(int Row, ReportedBalance Balance)>();
        if (source.Opening is { } opening) figures.Add((-1, opening));
        figures.AddRange(Enumerable.Range(0, candidates.Count).Where(i => candidates[i].Balance is not null).Select(i => (i, candidates[i].Balance!)));
        if (figures.Count == 0 || figures[^1].Row < 0) return null;
        var newest = figures[^1].Row;
        if (figures.Any(f => f.Balance.AsOf > today)) return new(newest, Refused, BalanceFuture);
        if (figures.Count == 1) return new(newest, Refused, BalanceSingle);
        for (var k = 1; k < figures.Count; k++)
        {
            var (before, after) = (figures[k - 1].Balance.Money, figures[k].Balance.Money);
            var between = Enumerable.Range(figures[k - 1].Row + 1, figures[k].Row - figures[k - 1].Row).ToArray();
            if (after.Currency != before.Currency || between.Any(i => candidates[i].Money.Currency != before.Currency || rows[i].Outcome == Refused)
                || before.Amount + between.Sum(i => candidates[i].Money.Amount) != after.Amount)
                return new(newest, Refused, BalanceMismatch);
        }
        var b = candidates[newest].Balance!;
        return stored.Balances.Any(s => s.AsOf == b.AsOf && s.Currency == b.Money.Currency && s.Amount == b.Money.Amount)
            ? new(newest, Same, null) : new(newest, New, null);
    }

    /// <summary>The digest a person's apply must name (ARCHITECTURE 3.1): SHA-256 of the plan as <see cref="Json"/> writes it.</summary>
    public static byte[] Digest(Plan plan)
    {
        // written straight into the hash: the plan of 100 000 rows is 8 MB of JSON that nothing else needs
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        using (var stream = new HashStream(hash)) JsonSerializer.Serialize(stream, plan, Json);
        return hash.GetHashAndReset();
    }

    private sealed class HashStream(IncrementalHash hash) : Stream
    {
        public override void Write(byte[] buffer, int offset, int count) => hash.AppendData(buffer, offset, count);
        public override void Write(ReadOnlySpan<byte> buffer) => hash.AppendData(buffer);
        public override bool CanWrite => true;
        public override bool CanRead => false;
        public override bool CanSeek => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override void Flush() { }
        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
    }
}
