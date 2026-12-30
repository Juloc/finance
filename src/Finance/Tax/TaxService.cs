using System.Globalization;
using Base.Core;
using Finance.Jobs;
using Finance.Rates;

namespace Finance.Tax;

/// <summary>A tax figure: how many candidates, and what their eligible amounts add up to in euros (the tax return's currency), with the incomplete mark of 15.2 when a rate is missing.</summary>
public sealed record TaxFigure(long Count, TotalDto Total);

public sealed record TaxCodeFigures(string Code, string? Parent, TaxFigure Confirmed, TaxFigure Suggested);

/// <summary>One line of the year's checklist (ARCHITECTURE 20.5): a code with a text, how many it is about (0 for a yes/no line).</summary>
public sealed record TaxCheck(string Code, long Count);

public sealed record TaxOverview(int Year, string RuleVersion, string Currency, bool Over, TaxFigure Confirmed, TaxFigure Suggested, long ToCheck, long Strong, IReadOnlyList<TaxCodeFigures> Codes, IReadOnlyList<TaxCheck> Checklist);

/// <summary>
/// The cases of a year that are decided together: the same name (of the merchant, else of the booking), code and status. <paramref name="Key"/> names it in an address; <paramref name="NoReceipt"/> is null while Belege does not answer.
/// <paramref name="Percent"/> is the share all of them have, null when they differ.
/// </summary>
public sealed record TaxGroup(string Key, string Name, Guid? MerchantId, string Code, string Status, TaxFigure Figure, string Reason, bool Strong, DateOnly? First, DateOnly? Last, decimal? Percent, int? NoReceipt);

/// <summary>A group with its cases, the newest first (at most <see cref="TaxStore.MaxBulk"/>, what one decision takes).</summary>
public sealed record TaxGroupView(TaxGroup Group, IReadOnlyList<TaxCandidateDto> Items);

/// <summary>A candidate as the browser sees it. Amounts are strings (the money rules); <see cref="Euro"/> is the eligible amount at the booking's own day's rate, unrounded, null when the currency has no rate that day.</summary>
public sealed record TaxCandidateDto(Guid Id, Guid BookingId, Guid? LineId, int Year, DateOnly? Day, string Counterparty, string Purpose, Guid? MerchantId, string Merchant, string Amount, string Currency, string Code, string Status,
    string Percent, string Eligible, string? Euro, string Source, string? Score, string? Strength, string Reason, string Note, int Similar, string? Receipt, DateTimeOffset? ReviewedAt);

/// <summary>
/// The tax sorter's flows (ARCHITECTURE 20): the run over a year, the overview, the list and the exports. A candidate's eligible amount is its cost (the booking's net amount, its refunds taken off) <b>times its share, rounded once to the minor unit</b>
/// (<see cref="Money.Percent"/>); in euros it is converted at the booking's own day and added unrounded, so a missing rate makes the sum incomplete and never 1:1. Nothing here confirms a candidate or gives advice.
/// </summary>
public sealed class TaxService(TaxStore store, RateStore rates, IReceiptLookup receipts, ILogger<TaxService> log, PersonDay days)
{
    public const string Euro = "EUR";
    public static readonly string[] Statuses = ["suggested", "confirmed", "rejected"];

    private DateOnly Today => days.Today;

    // ---- the run

    /// <summary>
    /// "Jahr prüfen" and the daily job (ARCHITECTURE 20.3): the rules over the person's counted rows of the year, which are read by one streaming statement while only the matches are kept, then written in batches of <see cref="TaxStore.Batch"/>, each
    /// its own transaction, and what no longer matches is taken away at the end. <b>Idempotent</b>: a second run changes nothing. A person's own request is audited; the job's run is, when it changed anything.
    /// </summary>
    public async Task<Result<TaxApplied>> AnalyseAsync(Guid userId, int year, bool byPerson, CancellationToken ct, JobProgress? progress = null)
    {
        progress?.Step("year");
        if (!GermanyTax.Supports(year)) return Error.Invalid("tax.year_unsupported", "There are no rules for this tax year.");
        var mappings = await store.MappingsAsync(userId, ct);
        // only what a match needs is kept (the booking, its line, the match), and no more than a person may have: past that the year is "capped" and what was not seen cannot be pruned
        var found = new List<TaxStore.Found>();
        var capped = false;
        await store.ReadRowsAsync(userId, year, row =>
        {
            if (TaxRules.Evaluate(row, mappings) is not { } match) return;
            if (found.Count < TaxStore.MaxCandidates) found.Add(new(row.BookingId, row.LineId, match)); else capped = true;
        }, ct);
        foreach (var refund in await store.RefundCasesAsync(userId, year, ct))
            if (found.Count < TaxStore.MaxCandidates) found.Add(refund); else capped = true;
        var done = new TaxApplied(0, 0, 0, capped);
        var batches = found.Chunk(TaxStore.Batch).ToList();
        foreach (var batch in batches)
        {
            progress?.Step("saving", batches.IndexOf(batch) + 1, batches.Count);
            done += await store.ApplyAsync(userId, year, batch, ct);
        }
        if (!capped) done += new TaxApplied(0, 0, await store.PruneAsync(userId, year, [.. found.Select(f => (f.BookingId, f.LineId))], ct), false);
        if (byPerson || done.New + done.Refreshed + done.Removed > 0)
            await store.AuditAsync(userId, "tax.analysed", new Dictionary<string, string> { ["year"] = year.ToString(), ["new"] = done.New.ToString(), ["refreshed"] = done.Refreshed.ToString(), ["removed"] = done.Removed.ToString() }, ct);
        return done;
    }

    /// <summary>
    /// The daily job (ARCHITECTURE 20.3): for each person who left the suggestions on, the current and the previous tax year (the years that have rules). A person who fails does not stop the next, and a booking is never held up by it: the job throws
    /// at the end, so <c>runner.job_failed</c> is the only trace, and what it logs is a count and a type, never a name or an amount.
    /// </summary>
    public async Task RunAsync(CancellationToken ct)
    {
        var failed = 0;
        foreach (var person in await store.PeopleDueAsync(ct))
            try
            {
                // a person whose own run is going on is left for tomorrow
                await using var hold = await store.TryHoldAsync(person, ct);
                if (hold is null) continue;
                using var zone = days.As(await days.ZoneOfAsync(person, ct));
                var year = Today.Year;
                foreach (var y in new[] { year, year - 1 }.Where(GermanyTax.Supports)) await AnalyseAsync(person, y, false, ct);
            }
            catch (Exception e) when (e is not OperationCanceledException) { failed++; log.LogWarning("A tax run threw {Type}", e.GetType().Name); }
        if (failed > 0) throw new InvalidOperationException($"{failed} tax run(s) failed");
    }

    // ---- amounts

    /// <summary>What the candidate costs (the net amount of its booking, refunds off, never below zero) and what part of it counts (<see cref="Money.Percent"/>, rounded once).</summary>
    public static (Money Cost, Money Eligible) Amounts(TaxCandidate c)
    {
        // the case of a refund of an earlier year is a negative line: what was paid back lowers this year (20.10)
        var cost = Money.Of(c.Reason == RefundReason ? -c.Net : Math.Max(0m, -c.Net), c.Currency).Value;
        return (cost, Money.Percent(cost, c.Percent));
    }

    /// <summary>The reason of a case that is the refund of an expense of an earlier year.</summary>
    public const string RefundReason = "refund_other_year";

    private static DateOnly DayOf(TaxCandidate c) => c.Day ?? new DateOnly(c.Year, 12, 31);

    /// <summary>The rates of the days the candidates fall on.</summary>
    private async Task<RateBook> BookAsync(IReadOnlyCollection<TaxCandidate> cs, CancellationToken ct) =>
        cs.Count == 0 ? RateBook.Empty : await rates.LoadAsync(cs.Select(c => c.Currency), cs.Min(DayOf), cs.Max(DayOf), ct);

    private static Conversion InEuro(RateBook book, TaxCandidate c) => book.Convert(Amounts(c).Eligible, Euro, DayOf(c));

    private static TaxFigure Figure(RateBook book, IEnumerable<TaxCandidate> cs)
    {
        var (sum, count) = (new Sum(Euro), 0L);
        foreach (var c in cs) { sum.Add(InEuro(book, c)); count++; }
        return new(count, TotalDto.From(sum.Total()));
    }

    // ---- the overview

    public async Task<Result<TaxOverview>> OverviewAsync(Guid userId, int year, CancellationToken ct)
    {
        if (!GermanyTax.Supports(year)) return Error.Invalid("tax.year_unsupported", "There are no rules for this tax year.");
        var all = await store.AllAsync(userId, new TaxFilter(year, null, ["confirmed", "suggested"]), ct);
        var book = await BookAsync(all, ct);
        var codes = new List<TaxCodeFigures>();
        foreach (var entry in GermanyTax.Catalogue)
        {
            // a group's figure holds the codes below it, like the list it opens (the same code filter)
            var of = all.Where(c => c.Code == entry.Code || c.Code.StartsWith(entry.Code + ".", StringComparison.Ordinal)).ToList();
            if (of.Count > 0) codes.Add(new(entry.Code, entry.Parent, Figure(book, of.Where(c => c.Status == "confirmed")), Figure(book, of.Where(c => c.Status == "suggested"))));
        }
        var suggested = all.Where(c => c.Status == "suggested").ToList();
        var toCheck = suggested.Count(c => TaxRules.Strength(c.Confidence ?? 0) == "check");
        return new TaxOverview(year, GermanyTax.RuleVersion(year), Euro, Today > new DateOnly(year, 12, 31), Figure(book, all.Where(c => c.Status == "confirmed")), Figure(book, suggested), toCheck, suggested.Count - toCheck, codes,
            await ChecklistAsync(userId, year, all, ct));
    }

    /// <summary>"Steuerjahr prüfen" (ARCHITECTURE 20.5): a checklist, not a validation of a filing. A line is there only when it is true; a receipt line only when Belege answered. A confirmed case of a code that usually needs a share ("share_unchecked") is asked about while it still has the 100 % it started with.</summary>
    private async Task<List<TaxCheck>> ChecklistAsync(Guid userId, int year, List<TaxCandidate> all, CancellationToken ct)
    {
        var list = new List<TaxCheck>();
        var open = all.Count(c => c.Status == "suggested");
        if (open > 0) list.Add(new("open_suggestions", open));
        var shares = all.Count(c => c is { Status: "confirmed", Percent: 100m } && GermanyTax.Find(c.Code)?.NeedsShare == true);
        if (shares > 0) list.Add(new("share_unchecked", shares));
        var confirmed = all.Where(c => c.Status == "confirmed").ToList();
        if (confirmed.Count > 0 && await receipts.HaveAsync(userId, [.. confirmed.Select(c => c.BookingId).Distinct()], ct) is { } answers)
        {
            var missing = confirmed.Count(c => answers.TryGetValue(c.BookingId, out var have) && !have);
            if (missing > 0) list.Add(new("receipt_missing", missing));
        }
        // two candidates that look like one payment: the same merchant (else counterparty), the same day and the same amount
        var doubles = all.Where(c => c.Day is not null).GroupBy(c => (c.MerchantId?.ToString() ?? c.CounterpartyNorm, c.Day, c.Currency, c.Net)).Where(g => g.Count() > 1).Sum(g => g.Count());
        if (doubles > 0) list.Add(new("possible_doubles", doubles));
        var changed = await store.PriceChangedAsync(userId, year, ct);
        if (changed > 0) list.Add(new("price_changed", changed));
        var ignored = await store.DecidedButIgnoredAsync(userId, year, ct);
        if (ignored > 0) list.Add(new("decided_ignored", ignored));
        var refunds = await store.RefundsOfEarlierYearsAsync(userId, year, ct);
        if (refunds > 0) list.Add(new("refund_other_year", refunds));
        if (Today <= new DateOnly(year, 12, 31)) list.Add(new("year_not_over", 0));
        return list;
    }

    // ---- the groups

    private static string NameOf(TaxCandidate c) => c.MerchantName.Length > 0 ? c.MerchantName : c.Counterparty;

    // by the name the person reads: a merchant and a booking that says the same name without one are one row
    private static string GroupKey(TaxCandidate c) =>
        Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes($"{NameOf(c).Trim().ToUpperInvariant()}\n{c.Code}\n{c.Status}")))[..12];

    /// <summary>Every case of the year in its groups, the largest sum first.</summary>
    public async Task<List<TaxGroup>> GroupsAsync(Guid userId, int year, CancellationToken ct)
    {
        var all = await store.AllAsync(userId, new TaxFilter(year), ct);
        var book = await BookAsync(all, ct);
        var confirmed = all.Where(c => c.Status == "confirmed").Select(c => c.BookingId).Distinct().ToList();
        var answers = confirmed.Count == 0 ? null : await receipts.HaveAsync(userId, confirmed, ct);
        return [.. all.GroupBy(GroupKey).OrderByDescending(g => g.Sum(c => InEuro(book, c).Value?.Amount ?? 0m)).Select(g => Group(g.Key, [.. g], book, answers))];
    }

    /// <summary>One group with its cases; null when the year has none of that key (it was decided meanwhile).</summary>
    public async Task<TaxGroupView?> GroupAsync(Guid userId, int year, string key, CancellationToken ct)
    {
        var of = (await store.AllAsync(userId, new TaxFilter(year), ct)).Where(c => GroupKey(c) == key).ToList();
        if (of.Count == 0) return null;
        var book = await BookAsync(of, ct);
        var answers = of[0].Status == "confirmed" ? await receipts.HaveAsync(userId, [.. of.Select(c => c.BookingId).Distinct()], ct) : null;
        return new(Group(key, of, book, answers), [.. Enumerable.Reverse(of).Take(TaxStore.MaxBulk).Select(c => Dto(c, book, 0, answers))]);
    }

    private static TaxGroup Group(string key, List<TaxCandidate> of, RateBook book, IReadOnlyDictionary<Guid, bool>? answers)
    {
        var last = of[^1];
        return new(key, NameOf(last), last.MerchantId, last.Code, last.Status, Figure(book, of), last.Reason, of.All(c => c.Source != "mapping" && c.Confidence is { } s && TaxRules.Strength(s) == "strong"),
            of[0].Day, last.Day, of.All(c => c.Percent == last.Percent) ? last.Percent : null, last.Status == "confirmed" && answers is not null ? of.Count(c => answers.TryGetValue(c.BookingId, out var have) && !have) : null);
    }

    // ---- the list

    public async Task<Page<TaxCandidateDto>> ListAsync(Guid userId, TaxFilter f, string? cursor, int limit, CancellationToken ct, bool withSimilar = true)
    {
        (DateOnly, Guid)? after = null;
        if (Cursor.TryDecode(cursor, 2, out var parts) && DateOnly.TryParseExact(parts[0], "yyyy-MM-dd", out var day) && Guid.TryParseExact(parts[1], "N", out var id)) after = (day, id);
        var rows = await store.ListAsync(userId, f, after, limit + 1, ct);
        var page = Page<TaxCandidate>.From(rows, limit, c => Cursor.Encode((c.Day ?? DateOnly.MinValue).ToString("yyyy-MM-dd"), c.Id.ToString("N")));
        var similar = withSimilar ? await store.SimilarAsync(userId, [.. page.Items.Select(c => c.Id)], ct) : [];
        var book = await BookAsync(page.Items.ToList(), ct);
        var answers = page.Items.Count == 0 ? null : await receipts.HaveAsync(userId, [.. page.Items.Where(c => c.Status == "confirmed").Select(c => c.BookingId).Distinct()], ct);
        return new([.. page.Items.Select(c => Dto(c, book, similar.GetValueOrDefault(c.Id), answers))], page.Next);
    }

    /// <param name="w">The transaction that just changed the case, so the count of similar ones sees it.</param>
    public async Task<TaxCandidateDto> DtoAsync(Guid userId, TaxCandidate c, CancellationToken ct, bool withSimilar = true, Finance.Logic.IWriteDb? w = null)
    {
        var similar = !withSimilar ? [] : w is null ? await store.SimilarAsync(userId, [c.Id], ct) : await store.SimilarAsync(w, userId, [c.Id], ct);
        var answers = c.Status == "confirmed" ? await receipts.HaveAsync(userId, [c.BookingId], ct) : null;
        return Dto(c, await BookAsync([c], ct), similar.GetValueOrDefault(c.Id), answers);
    }

    private static TaxCandidateDto Dto(TaxCandidate c, RateBook book, int similar, IReadOnlyDictionary<Guid, bool>? answers)
    {
        var (cost, eligible) = Amounts(c);
        var euro = InEuro(book, c).Value;
        return new(c.Id, c.BookingId, c.LineId, c.Year, c.Day, c.Counterparty, c.Purpose, c.MerchantId, c.MerchantName, MoneyJson.Text(cost.Amount), c.Currency, c.Code, c.Status, MoneyJson.Text(c.Percent), MoneyJson.Text(eligible.Amount),
            euro is { } e ? MoneyJson.Text(e.Amount) : null, c.Source, c.Confidence is { } s ? MoneyJson.Text(s) : null, c.Confidence is { } s2 && c.Source != "mapping" ? TaxRules.Strength(s2) : null, c.Reason, c.Note, similar,
            answers is not null && answers.TryGetValue(c.BookingId, out var have) ? (have ? "yes" : "no") : null, c.ReviewedAt);
    }

    // ---- the exports

    /// <summary>One line of an export: the facts a tax return needs and nothing of the raw row, the notes or an IBAN (free texts are masked by <see cref="Secrets.IbanMask"/>).</summary>
    public sealed record Line(DateOnly? Day, string Who, string Purpose, string Code, string Name, Money Cost, decimal Percent, Money Eligible, string Receipt, string Status);

    public async Task<(IReadOnlyList<Line> Lines, TaxFigure Confirmed, TaxFigure Suggested)> ExportLinesAsync(Guid userId, int year, bool withSuggestions, CancellationToken ct)
    {
        var all = await store.AllAsync(userId, new TaxFilter(year, null, withSuggestions ? ["confirmed", "suggested"] : ["confirmed"]), ct);
        var book = await BookAsync(all, ct);
        var answers = all.Count == 0 ? null : await receipts.HaveAsync(userId, [.. all.Where(c => c.Status == "confirmed").Select(c => c.BookingId).Distinct()], ct);
        var lines = all.OrderBy(c => c.Day).ThenBy(c => c.Id).Select(c =>
        {
            var (cost, eligible) = Amounts(c);
            var receipt = answers is not null && c.Status == "confirmed" && answers.TryGetValue(c.BookingId, out var have) ? (have ? "ja" : "nein") : "unbekannt";
            return new Line(c.Day, Secrets.IbanMask.Mask(c.MerchantName.Length > 0 ? c.MerchantName : c.Counterparty), Secrets.IbanMask.Mask(c.Purpose), c.Code, GermanyTax.Find(c.Code)?.Name ?? c.Code, cost, c.Percent, eligible, receipt,
                c.Status == "confirmed" ? "bestätigt" : "vorgeschlagen");
        }).ToList();
        return (lines, Figure(book, all.Where(c => c.Status == "confirmed")), Figure(book, all.Where(c => c.Status == "suggested")));
    }
}
