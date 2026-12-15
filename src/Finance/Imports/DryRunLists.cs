using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Base.Core;

namespace Finance.Imports;

/// <summary>
/// A row of a dry run as the page shows it: what the file says and what will happen to it, never the raw row. <see cref="Row"/> is the row of the
/// plan (what an apply's "keep" names); a row the reader refused has none, and its <see cref="Line"/> and <see cref="Text"/> as the file had them.
/// </summary>
public sealed record ImportRowDto(
    Guid RunId, int? Row, int? Line, string Outcome, string? Reason, IReadOnlyList<Guid> Matches, DateOnly? Day, string? Amount, string? Currency,
    string Counterparty, string Purpose, int Lines, string? Text, bool Transfer = false);

/// <summary>Where a row stands in its list (<see cref="Rank"/>, then the run, then the row or line) and what the page shows of it.</summary>
public readonly record struct ListedRow(long Rank, int Run, int Row, ImportRowDto Dto);

/// <summary>
/// The three lists of a dry run (PAGES, Import: the coming bookings, the probably-same rows, the refused rows), each in its fixed order, made from
/// the open plans of an upload and valid as long as <see cref="Digest"/> is the one of those plans.
/// </summary>
public sealed class DryRunView
{
    public const string Coming = "coming", ProbablySame = "probably_same", Refused = "refused";
    public static readonly string[] Names = [Coming, ProbablySame, Refused];

    private readonly Dictionary<string, List<ListedRow>> _lists;

    /// <summary>What the plans of the upload are, as one value: it changes with any plan, and a cursor cut from other plans is refused by it.</summary>
    public string Digest { get; }

    private DryRunView(string digest, Dictionary<string, List<ListedRow>> lists) => (Digest, _lists) = (digest, lists);

    /// <summary>The lists of runs that are in memory with everything they hold (an upload that was just planned).</summary>
    public static DryRunView Of(IReadOnlyList<PlannedRun> runs)
    {
        var builder = new Builder([.. runs.Select(r => (r.Id, r.Digest))]);
        foreach (var run in runs)
        {
            builder.AddRefused(run.Id, run.Source.Refused);
            builder.Add(run.Id, 0, run.Source.Candidates, run.Plan.Rows);
        }
        return builder.Build();
    }

    /// <summary>
    /// Makes the lists from the runs of an upload piece by piece, so that a run read from the database is never held whole: the caller hands over the rows
    /// the reader refused of a run, then its plan rows with the candidates they are about, as far as it has them.
    /// </summary>
    /// <param name="runs">The open runs of the upload, with the digest of each plan.</param>
    public sealed class Builder(IReadOnlyList<(Guid Id, string Digest)> runs)
    {
        private readonly Guid[] _order = [.. runs.Select(r => r.Id).Order()];
        private readonly Dictionary<string, List<ListedRow>> _lists = Names.ToDictionary(name => name, _ => new List<ListedRow>());

        /// <summary>The rows the reader refused come before the rows the plan refused: they are what is wrong with the file itself.</summary>
        public void AddRefused(Guid runId, IReadOnlyList<RefusedRow> refused)
        {
            var run = Array.IndexOf(_order, runId);
            foreach (var r in refused)
                _lists[Refused].Add(new(0, run, r.Line, new(runId, null, r.Line, Ingest.Refused, r.Reason, [], null, null, null, "", "", 0, r.Text)));
        }

        /// <param name="offset">The number of the first of <paramref name="candidates"/> in its run: a plan row names its candidate by its number in the run.</param>
        public void Add(Guid runId, int offset, IReadOnlyList<Candidate> candidates, IReadOnlyList<PlanRow> rows)
        {
            var run = Array.IndexOf(_order, runId);
            foreach (var row in rows)
            {
                var c = candidates[row.Row - offset];
                var dto = new ImportRowDto(runId, row.Row, null, row.Outcome, row.Reason, row.Matches, c.Day, MoneyJson.Text(c.Money.Amount), c.Money.Currency, c.Counterparty, c.Purpose,
                    c.Lines?.Count ?? 0, null, c.IsTransfer);
                switch (row.Outcome)
                {
                    // the coming bookings are a timeline as on Buchungen: the newest day first, the days that are missing last
                    case Ingest.New or Ingest.Enriches: _lists[Coming].Add(new(c.Day is { } day ? DateOnly.MaxValue.DayNumber - day.DayNumber : long.MaxValue, run, row.Row, dto)); break;
                    case Ingest.ProbablySame: _lists[ProbablySame].Add(new(0, run, row.Row, dto)); break;
                    case Ingest.Refused: _lists[Refused].Add(new(1, run, row.Row, dto)); break;
                }
            }
        }

        public DryRunView Build()
        {
            foreach (var list in _lists.Values) list.Sort((a, b) => (a.Rank, a.Run, a.Row).CompareTo((b.Rank, b.Run, b.Row)));
            return new(DigestOf(runs), _lists);
        }
    }

    /// <summary>The rows of one list from the place <paramref name="skip"/> on, at most <paramref name="take"/> (by position, as the decisions of the step Doppelte are kept), and how long the list is.</summary>
    public (int Total, IReadOnlyList<ImportRowDto> Rows) Slice(string list, int skip, int take) =>
        (_lists[list].Count, [.. _lists[list].Skip(skip).Take(take).Select(r => r.Dto)]);

    /// <summary>The rows of one list that belong to one run (one account of the file), from the place <paramref name="skip"/> on, at most <paramref name="take"/>, and how many the run has in the list.</summary>
    public (int Total, IReadOnlyList<ImportRowDto> Rows) SliceOfRun(string list, Guid runId, int skip, int take)
    {
        var own = _lists[list].Where(r => r.Dto.RunId == runId).ToArray();
        return (own.Length, [.. own.Skip(skip).Take(take).Select(r => r.Dto)]);
    }

    /// <summary>The digest of the plans of an upload: that of their ids and digests in the order of their ids.</summary>
    public static string DigestOf(IReadOnlyList<(Guid Id, string Digest)> runs) =>
        Convert.ToHexStringLower(SHA256.HashData(Encoding.ASCII.GetBytes(string.Concat(runs.OrderBy(r => r.Id).Select(r => r.Id.ToString("N") + r.Digest)))));

    /// <summary>
    /// A page of one list (LIST-01). The cursor is the place of the last row (its rank, run and row) and the digest of the plans it was cut from: the
    /// next page starts after that place, so it is the same list however often the page is read, and a cursor from before a new plan (another
    /// mapping, a refused apply) is refused, never read against a list it does not belong to. A cursor that is none of ours starts at the top.
    /// </summary>
    public Result<Page<ImportRowDto>> Page(string list, PageRequest page)
    {
        var rows = _lists[list];
        var from = 0;
        if (Cursor.TryDecode(page.Cursor, 4, out var parts))
        {
            if (parts[0] != Digest) return Error.Conflict("import.cursor_stale", "The preview changed since this page was read; start again from the top.");
            if (long.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out var rank) && int.TryParse(parts[2], NumberStyles.None, CultureInfo.InvariantCulture, out var run)
                && int.TryParse(parts[3], NumberStyles.None, CultureInfo.InvariantCulture, out var row))
                from = After(rows, (rank, run, row));
        }
        var items = rows.Skip(from).Take(page.Limit + 1).ToArray();
        return Page<ImportRowDto>.From([.. items.Select(i => i.Dto)], page.Limit, _ =>
        {
            var last = items[page.Limit - 1];
            return Cursor.Encode(Digest, last.Rank.ToString(CultureInfo.InvariantCulture), last.Run.ToString(CultureInfo.InvariantCulture), last.Row.ToString(CultureInfo.InvariantCulture));
        });
    }

    /// <summary>The index of the first row that stands after the place (the list is in order, so this is a binary search).</summary>
    private static int After(List<ListedRow> rows, (long Rank, int Run, int Row) place)
    {
        int low = 0, high = rows.Count;
        while (low < high)
        {
            var middle = (low + high) / 2;
            if ((rows[middle].Rank, rows[middle].Run, rows[middle].Row).CompareTo(place) <= 0) low = middle + 1;
            else high = middle;
        }
        return low;
    }
}

/// <summary>
/// The lists of the last few dry runs of each person, for a minute each. A list of 100 000 rows is built from every plan of the upload, which are stored encrypted
/// and in pieces; reading every page from the database would open them all again each time, so the page that was made is kept for the pages that
/// follow. Only a few, and only a minute: it holds the text of the rows. A new plan has a new digest, so an old list is never read for it.
/// </summary>
public sealed class DryRunLists(TimeProvider time)
{
    private const int Kept = 3;
    private static readonly TimeSpan SummaryLifetime = TimeSpan.FromMinutes(15);
    private static readonly TimeSpan Lifetime = TimeSpan.FromMinutes(1);

    private readonly Dictionary<(Guid User, Guid Upload), (DryRunView View, DateTimeOffset At)> _kept = [];
    private ITimer? _sweep;

    /// <summary>Keeps the lists of an upload.</summary>
    public DryRunView Keep(Guid userId, Guid uploadId, DryRunView view)
    {
        lock (_kept)
        {
            _kept[(userId, uploadId)] = (view, time.GetUtcNow());
            // the last few of each person: one busy person must not push another one's lists out
            DropOldest(_kept, userId, k => k.At);
            Arm();
        }
        return view;
    }

    /// <summary>
    /// Lets go of the lists of an upload: an apply or a rollback makes them stale, and they hold the text of every row of the file, which the apply of 100 000 rows needs the room of (the heap ceiling).
    /// </summary>
    public void Forget(Guid userId, Guid uploadId)
    {
        lock (_kept)
        {
            _summaries.Remove((userId, uploadId));
            _kept.Remove((userId, uploadId));
            Arm();
        }
    }

    /// <summary>The kept lists of the upload when they were cut from the plans with this digest.</summary>
    public DryRunView? Find(Guid userId, Guid uploadId, string digest)
    {
        lock (_kept) return _kept.TryGetValue((userId, uploadId), out var kept) && kept.View.Digest == digest && time.GetUtcNow() - kept.At < Lifetime ? kept.View : null;
    }

    private readonly Dictionary<(Guid User, Guid Upload), (string Digest, DryRunDto Dto, DateTimeOffset At)> _summaries = [];

    /// <summary>
    /// The dry run as the page shows it (the counts, the accounts, the first page of each list: a few kilobytes) while the plans are the ones it was made from, for a quarter of an hour: the page that follows the job needs no second opening
    /// of the stored plans (they are sealed in pieces and a plan of 100 000 rows is the largest thing the app holds). A new plan has a new digest.
    /// </summary>
    public void KeepSummary(Guid userId, Guid uploadId, string digest, DryRunDto dto)
    {
        lock (_kept)
        {
            _summaries[(userId, uploadId)] = (digest, dto, time.GetUtcNow());
            DropOldest(_summaries, userId, k => k.At);
            Arm();
        }
    }

    public DryRunDto? FindSummary(Guid userId, Guid uploadId, string digest)
    {
        lock (_kept)
        {
            if (!_summaries.TryGetValue((userId, uploadId), out var found)) return null;
            if (found.Digest != digest || time.GetUtcNow() - found.At > SummaryLifetime) { _summaries.Remove((userId, uploadId)); return null; }
            return found.Dto;
        }
    }

    /// <summary>One timer, only while something is kept: an idle app has none.</summary>
    private void Arm()
    {
        _sweep?.Dispose();
        _sweep = _kept.Count + _summaries.Count == 0 ? null : time.CreateTimer(_ => Sweep(), null, Lifetime, Timeout.InfiniteTimeSpan);
    }

    private void Sweep()
    {
        lock (_kept)
        {
            var limit = time.GetUtcNow() - Lifetime;
            foreach (var key in _kept.Where(k => k.Value.At <= limit).Select(k => k.Key).ToArray()) _kept.Remove(key);
            var summaryLimit = time.GetUtcNow() - SummaryLifetime;
            foreach (var key in _summaries.Where(k => k.Value.At <= summaryLimit).Select(k => k.Key).ToArray()) _summaries.Remove(key);
            Arm();
        }
    }

    /// <summary>Keeps the newest <see cref="Kept"/> entries of this person.</summary>
    private static void DropOldest<T>(Dictionary<(Guid User, Guid Upload), T> entries, Guid userId, Func<T, DateTimeOffset> at)
    {
        var own = entries.Where(e => e.Key.User == userId).ToArray();
        foreach (var old in own.OrderBy(e => at(e.Value)).Take(Math.Max(0, own.Length - Kept))) entries.Remove(old.Key);
    }
}
