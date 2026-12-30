using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Finance.Bookings;

namespace Finance.Imports;

/// <summary>A booking of the account as the plan compares it: its key, its meaning (day, amount, currency, normalised counterparty), whether it is split, and its purpose as <see cref="Ingest.PurposeNorm"/> writes it. For a pending one also whether nobody touched it and the format of the file that made it.</summary>
public sealed record StoredBooking(Guid Id, string Key, DateOnly? Day, decimal Amount, string Currency, string CounterpartyNorm, bool HasLines, string PurposeNorm = "", DateOnly? ValueDay = null, string Status = Candidate.Booked, bool Untouched = false, string? Format = null);

/// <summary>A balance of the account that came from a file.</summary>
public sealed record StoredBalance(decimal Amount, string Currency, DateOnly AsOf);

/// <summary>What is stored on the account, as far as the plan of these candidates needs it: the bookings with one of their keys or on one of their days, and the names of the person's accounts (a row naming one of them is a transfer between own accounts).</summary>
public sealed record IngestSnapshot(IReadOnlyList<StoredBooking> Bookings, IReadOnlyList<StoredBalance> Balances, IReadOnlyList<string>? OwnAccountNames = null);

/// <summary>What happens to one candidate. <see cref="Matches"/> names the stored bookings it is, enriches or probably is.</summary>
public sealed record PlanRow(int Row, string? Key, string Outcome, string? Reason, IReadOnlyList<Guid> Matches);

/// <summary>What happens to the reported balance of the file: the one of row <see cref="Row"/>, the newest it has.</summary>
public sealed record PlanBalance(int Row, string Outcome, string? Reason);

/// <summary>The numbers of a run, as the dry run shows them and <c>import_runs.counts</c> keeps them. Never an amount (ARCHITECTURE 8). <see cref="Booked"/> are pending bookings a row books (counted in <see cref="Same"/> too), <see cref="Dropped"/> pending ones that go.</summary>
public sealed record ImportCounts(int New, int Enriched, int Same, int ProbablySame, int Kept, int Balances, IReadOnlyDictionary<string, int> Refused, int Booked = 0, int Dropped = 0);

/// <summary>
/// The plan of one file for one account. It holds no amount and no text of the file, only keys, outcomes and ids, so its digest changes exactly when
/// an outcome does. <see cref="Unreadable"/> are the reasons of the rows the reader refused, in the order of the file: they count as refused too.
/// </summary>
public sealed record Plan(Guid AccountId, string Format, IReadOnlyList<PlanRow> Rows, PlanBalance? Balance, IReadOnlyList<string> Unreadable)
{
    /// <summary>The pending bookings of a file that this file, covering their day, no longer lists and nobody touched: they go with the apply.</summary>
    public IReadOnlyList<Guid> Drops { get; init; } = [];

    /// <summary>The counts, with <paramref name="kept"/> of the probably-same rows chosen by the person.</summary>
    public ImportCounts Counts(int kept = 0) => new(
        Rows.Count(r => r.Outcome == Ingest.New), Rows.Count(r => r.Outcome == Ingest.Enriches), Rows.Count(r => r.Outcome is Ingest.Same or Ingest.Books),
        Rows.Count(r => r.Outcome == Ingest.ProbablySame) - kept, kept, Balance is { Outcome: Ingest.New } ? 1 : 0,
        Rows.Where(r => r.Outcome == Ingest.Refused).Select(r => r.Reason!).Concat(Unreadable).GroupBy(r => r).ToDictionary(g => g.Key, g => g.Count()),
        Rows.Count(r => r.Outcome == Ingest.Books), Drops.Count);
}

/// <summary>
/// The one way a booking comes in (ARCHITECTURE 3): candidates are compared with what is stored and each gets an outcome. Pure: the snapshot is
/// read by the caller, nothing is written here, so the dry run and the apply inside the lock decide by the same code.
/// </summary>
public static class Ingest
{
    public const string New = "new", Same = "same", Enriches = "enriches", ProbablySame = "probably_same", Refused = "refused", Books = "books";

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
    public static string?[] Keys(Guid accountId, string format, IReadOnlyList<Candidate> candidates, DateOnly? statement = null)
    {
        if (format == Finanzguru) return [.. candidates.Select(c => string.IsNullOrWhiteSpace(c.SourceId) ? null : "finanzguru:" + c.SourceId.Trim())];
        // two statements of a card never hold the same purchase: each has its own keys, so a second equal purchase in the next month's statement is a second purchase
        if (format == ImportFile.Pdf) return [.. FileKeys(accountId, format, candidates).Select(k => CardPrefix + (statement is { } day ? day.ToString("yyyyMMdd", CultureInfo.InvariantCulture) : "") + ":" + k["file:".Length..])];
        return FileKeys(accountId, format, candidates);
    }

    /// <summary>What the key of a booking of a card's statement begins with; the last day of the statement follows.</summary>
    public const string CardPrefix = "card:";

    private static string[] FileKeys(Guid accountId, string format, IReadOnlyList<Candidate> candidates)
    {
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
        var keys = Keys(accountId, format, candidates, source.Card?.To);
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

        // a row of a card's statement is never one of another statement of the card, however alike they are
        var unclaimed = stored.Bookings.Where(b => !claimed.Contains(b.Id) && !(format == ImportFile.Pdf && b.Key.StartsWith(CardPrefix, StringComparison.Ordinal))).ToArray();
        var open = Enumerable.Range(0, candidates.Count).Where(i => rows[i] is null).ToArray();
        if (format == Finanzguru && unclaimed.Length == 0)
        {
            // nothing stored is left to match: every row is new, which is the whole of a first import (and needs no group per row)
            foreach (var i in open) rows[i] = new(i, keys[i], New, null, []);
        }
        else if (format == Finanzguru)
        {
            var own = (source.FileAccountNames ?? []).Concat(stored.OwnAccountNames ?? []).Select(Counterparty.Normalise).Where(n => n.Length >= 3).ToHashSet(StringComparer.Ordinal);
            Pair(candidates, keys, rows, open, unclaimed, own, false);
        }
        else
        {
            // every other file is a statement of one account (a bank's CSV, MT940, camt, a Revolut statement): the same one-to-one pass as Finanzguru, and since it
            // is the account's own statement, the same amount a day or two from a stored booking is the same payment whatever the names say (the sync names a card
            // payment by an order id, the statement by the shop; the statement gives the day it was completed, the sync the day it was made)
            Pair(candidates, keys, rows, open, unclaimed, [], true);
        }
        var planned = rows.Select(r => r!).ToArray();
        Book(candidates, planned, stored);
        return new(accountId, format, planned, Balance(source, planned, stored, today), [.. source.Refused.Select(r => r.Reason)]) { Drops = Drops(format, source, planned, stored) };
    }

    /// <summary>
    /// A booked row that is the same as a pending booking of a file books it (<see cref="Books"/>); so does a booked row nothing else matched that
    /// <see cref="Finance.Banks.PendingSupersession"/> pairs with such a booking, the rule of the bank side (the same amount to the cent, so another final amount is not one).
    /// </summary>
    private static void Book(IReadOnlyList<Candidate> candidates, PlanRow[] rows, IngestSnapshot stored)
    {
        var pending = stored.Bookings.Where(b => b.Status == Candidate.Pending && IsFileKey(b.Key)).ToDictionary(b => b.Id);
        if (pending.Count == 0) return;
        bool Booked(int i) => candidates[i].Status == Candidate.Booked;
        for (var i = 0; i < rows.Length; i++)
            if (rows[i] is { Outcome: Same, Matches: [var id] } && Booked(i) && pending.ContainsKey(id)) rows[i] = rows[i] with { Outcome = Books };
        var taken = rows.Where(r => r.Outcome is Same or Books or Enriches).SelectMany(r => r.Matches).ToHashSet();
        var open = Enumerable.Range(0, rows.Length).Where(i => rows[i].Outcome is New or ProbablySame && Booked(i) && candidates[i].Day is not null).ToDictionary(i => Guid.CreateVersion7());
        var pairs = Finance.Banks.PendingSupersession.Pair(
            [.. pending.Values.Where(b => !taken.Contains(b.Id) && b.Day is not null).Select(b => new Finance.Banks.PendingCandidate(b.Id, b.Amount, b.Currency, b.Day!.Value, b.CounterpartyNorm, default))],
            [.. open.Select(o => new Finance.Banks.BookedCandidate(o.Key, candidates[o.Value].Money.Amount, candidates[o.Value].Money.Currency, candidates[o.Value].Day!.Value, Counterparty.Normalise(candidates[o.Value].Counterparty), default))]);
        foreach (var (pendingId, rowId) in pairs) rows[open[rowId]] = rows[open[rowId]] with { Outcome = Books, Reason = null, Matches = [pendingId] };
    }

    /// <summary>
    /// The pending bookings this file no longer lists: nobody touched them, a file of the same format made them, and their day lies from the file's first day to before its last one (so the file is newer than the payment).
    /// A file with a row that could not be read says nothing about what is missing.
    /// </summary>
    private static IReadOnlyList<Guid> Drops(string format, SourceRows source, PlanRow[] rows, IngestSnapshot stored)
    {
        var days = source.Candidates.Select(c => c.Day).OfType<DateOnly>().ToArray();
        if (days.Length == 0 || source.Refused.Count > 0 || rows.Any(r => r.Outcome == Refused)) return [];
        var (from, to) = (days.Min(), days.Max());
        var listed = rows.SelectMany(r => r.Matches).ToHashSet();
        return [.. stored.Bookings.Where(b => b.Status == Candidate.Pending && b.Untouched && b.Format == format && IsFileKey(b.Key) && !listed.Contains(b.Id) && b.Day is { } d && d >= from && d < to)
            .Select(b => b.Id).Order()];
    }

    /// <summary>Whether a key is one a file made (never a bank's, never a hand's).</summary>
    public static bool IsFileKey(string key) =>
        key.StartsWith("file:", StringComparison.Ordinal) || key.StartsWith(CardPrefix, StringComparison.Ordinal) || key.StartsWith("finanzguru:", StringComparison.Ordinal);

    /// <summary>A purpose as the plan compares it: lower case, only letters and digits ("NR 1 KAUFUMSATZ" and "NR1  KAUF-UMSATZ" are one).</summary>
    public static string PurposeNorm(string purpose)
    {
        var s = new StringBuilder(purpose.Length);
        foreach (var c in purpose) if (char.IsLetterOrDigit(c)) s.Append(char.ToLowerInvariant(c));
        return s.ToString();
    }

    /// <summary>A row or a booking as the pairing compares it.</summary>
    public readonly record struct Meant(DateOnly? Day, DateOnly? BookingDay, DateOnly? ValueDay, decimal Amount, string Currency, string CounterpartyNorm, string PurposeNorm);

    /// <summary>A possible pair: a row and a booking of the same amount and currency, <see cref="Distance"/> days apart.</summary>
    public readonly record struct Possible(int Row, Guid Id, int Distance, int Rank, bool Strong);

    /// <summary>
    /// The one pairing rule, for a file onto what is stored and for the bank onto what a file brought (ARCHITECTURE 3.2). Every row against every booking of its amount and currency (indexed, so the cost is
    /// the rows times the few bookings of the same amount): a pair has an equal meaning, or its day lies in the window: the bank's day from <see cref="WindowBefore"/> days before to <see cref="WindowAfter"/> days after
    /// the file's (<paramref name="rowsAreBank"/> says which side is which). A pair is <b>strong</b> when the meaning is equal, or the counterparties are <see cref="Likeness.Similar"/>, or the purposes are alike
    /// (<see cref="Likeness.PurposeRank"/>), or the file's side is a transfer between own accounts (<paramref name="own"/>), or the two are at most <see cref="SameBankDays"/> days apart and
    /// <paramref name="amountAlone"/> allows the amount alone for them. <paramref name="exactOnly"/> names bookings that pair only with an equal meaning.
    /// </summary>
    public static List<Possible> Possibles(IEnumerable<(int Row, Meant Meant)> rows, IEnumerable<(Guid Id, Meant Meant)> stored, bool rowsAreBank, IReadOnlySet<string> own,
        Func<int, bool> amountAlone, IReadOnlySet<Guid>? exactOnly = null)
    {
        var index = stored.GroupBy(b => (b.Meant.Amount, b.Meant.Currency)).ToDictionary(g => g.Key, g => g.ToArray());
        var pairs = new List<Possible>();
        foreach (var (i, c) in rows)
        {
            if (!index.TryGetValue((c.Amount, c.Currency), out var same)) continue;
            foreach (var (id, b) in same)
            {
                // the distance is the smallest over every pair of known days (the booking day and the value day of each side), the window applies to that pair
                var near = int.MaxValue;
                foreach (var day in Days(c.BookingDay, c.ValueDay))
                    foreach (var bookDay in Days(b.BookingDay, b.ValueDay))
                    {
                        var gap = rowsAreBank ? day.DayNumber - bookDay.DayNumber : bookDay.DayNumber - day.DayNumber;
                        if (gap >= -WindowBefore && gap <= WindowAfter) near = Math.Min(near, Math.Abs(gap));
                    }
                var exact = (b.Day == c.Day || near == 0) && b.CounterpartyNorm == c.CounterpartyNorm;
                var distance = 0;
                if (!exact)
                {
                    if (near == int.MaxValue || exactOnly?.Contains(id) == true) continue;
                    distance = near;
                }
                var rank = Likeness.PurposeRank(c.PurposeNorm, b.PurposeNorm);
                var strong = exact || rank < 3 || own.Contains(rowsAreBank ? b.CounterpartyNorm : c.CounterpartyNorm) || Likeness.Similar(c.CounterpartyNorm, b.CounterpartyNorm) || distance <= SameBankDays && amountAlone(i);
                pairs.Add(new(i, id, distance, Math.Min(rank, 2), strong));   // the purpose decides between strong pairs of one day: an equal meaning alone says nothing about which of two equal payments is which
            }
        }
        return pairs;
    }

    /// <summary>The strong pairs taken one-to-one: the nearest day first, then the better purpose, then the id; each row and each booking once.</summary>
    public static IEnumerable<Possible> OneToOne(IEnumerable<Possible> pairs)
    {
        var used = new HashSet<Guid>();
        var done = new HashSet<int>();
        foreach (var p in pairs.Where(p => p.Strong).OrderBy(p => p.Distance).ThenBy(p => p.Rank).ThenBy(p => p.Id).ThenBy(p => p.Row))
        {
            if (done.Contains(p.Row) || used.Contains(p.Id)) continue;
            done.Add(p.Row);
            used.Add(p.Id);
            yield return p;
        }
    }

    /// <summary>The pass over the open rows of a file (see <see cref="Plan"/>): <paramref name="free"/> are the stored bookings nothing has claimed. The rows left keep their weak candidates among the bookings left.</summary>
    private static void Pair(IReadOnlyList<Candidate> candidates, string?[] keys, PlanRow?[] rows, int[] open, IEnumerable<StoredBooking> free, HashSet<string> own, bool sameBank)
    {
        var stored = free.ToArray();
        var split = stored.Where(b => b.HasLines).Select(b => b.Id).ToHashSet();
        var pairs = Possibles(
            open.Select(i => (i, candidates[i] is var c ? new Meant(c.Day, c.BookingDay, c.ValueDay, c.Money.Amount, c.Money.Currency, Counterparty.Normalise(c.Counterparty), PurposeNorm(c.Purpose)) : default)),
            stored.Select(b => (b.Id, new Meant(b.Day, b.Day, b.ValueDay, b.Amount, b.Currency, b.CounterpartyNorm, b.PurposeNorm))),
            false, own, _ => sameBank, stored.Where(b => b.Key.StartsWith("finanzguru:", StringComparison.Ordinal)).Select(b => b.Id).ToHashSet());
        var used = new HashSet<Guid>();
        var done = new HashSet<int>();
        foreach (var p in OneToOne(pairs))
        {
            done.Add(p.Row);
            used.Add(p.Id);
            rows[p.Row] = new(p.Row, keys[p.Row], candidates[p.Row].Lines is { Count: > 0 } && !split.Contains(p.Id) ? Enriches : Same, null, [p.Id]);
        }
        var left = pairs.Where(p => !done.Contains(p.Row) && !used.Contains(p.Id)).GroupBy(p => p.Row)
            .ToDictionary(g => g.Key, g => g.OrderBy(p => p.Distance).ThenBy(p => p.Id).Select(p => p.Id).ToArray());
        var rowsOf = left.Values.SelectMany(v => v).GroupBy(id => id).ToDictionary(g => g.Key, g => g.Count());
        foreach (var i in open.Where(i => rows[i] is null))
            rows[i] = !left.TryGetValue(i, out var near) ? new(i, keys[i], New, null, [])
                : near.Length == 1 && rowsOf[near[0]] == 1 ? new(i, keys[i], ProbablySame, NearDay, near)
                : new(i, keys[i], ProbablySame, Ambiguous, near);
    }

    private static IEnumerable<DateOnly> Days(DateOnly? first, DateOnly? second) => new[] { first, second }.OfType<DateOnly>().Distinct();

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
