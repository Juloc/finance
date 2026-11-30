using Base.Core;
using Finance.Accounts;
using Finance.Balances;
using Finance.Bookings;
using Finance.Depot;
using Finance.Loans;
using Finance.Rates;

namespace Finance.Wealth;

public sealed record HistoryStart(DateOnly Day, string Kind, Guid Id, string Name);
public sealed record HistoryGaps(int Days, IReadOnlyList<string> Missing);
/// <summary>A point with no figure is a gap: <see cref="Total"/> is null on a day a rate or a price was missing. It is never a smaller total.</summary>
public sealed record SeriesPoint(DateOnly Day, string? Total, bool Measured, IReadOnlyDictionary<string, string?>? Parts);
public sealed record HistoryAnswer(string Currency, string Step, IReadOnlyList<SeriesPoint> Points, IReadOnlyList<HistoryStart> Starts, HistoryGaps Gaps);

/// <summary>
/// The net worth today and as a history (ARCHITECTURE 15.3). <b>Today</b> is <see cref="NetWorth.Today"/> over <see cref="WealthSources"/>. <b>The history</b> is a measurement kept and the rest computed:
/// for each source, a day takes the value the runner measured on that day when there is one, else the back-cast (the balance walk of an account, the newest valuation of an asset, the loan's timeline),
/// joined per source, not per day, so a late import fills the past and no measurement is ever overwritten by an estimate. Every day converts at <b>its own</b> day's rate; a day with a missing rate or an
/// unvalued part is a gap. The last point is today's figure itself (the headline is the last point, always).
/// </summary>
public sealed class WealthService(WealthSources sources, WealthStore store, AccountStore accounts, BalanceStore balances, BookingStore bookings, AssetStore assets, LoanStore loans, DepotService depots, RateStore rates, ReportCurrency report, TimeProvider time)
{
    public const int DefaultMonths = 12, MaxPoints = 400;
    public static readonly string[] Steps = ["day", "week", "month"];

    private DateOnly Today => DateOnly.FromDateTime(time.GetLocalNow().DateTime);

    public async Task<WealthToday> TodayAsync(Guid userId, string? requested, CancellationToken ct)
    {
        var currency = await report.ResolveAsync(userId, requested, ct);
        var list = await sources.TodayAsync(userId, ct);
        var today = Today;
        return NetWorth.Today(list, await rates.LoadAsync(list.Select(s => s.Currency).Append(currency), today, today, ct), currency, today);
    }

    /// <summary>The runner's capture: today's parts of a person, exactly what <see cref="NetWorth.Today"/> adds up.</summary>
    public async Task CaptureAsync(Guid userId, CancellationToken ct) => await store.WriteTodayAsync(userId, await sources.TodayAsync(userId, ct), ct);

    /// <summary>The days of a series: the last day of each step (the Sunday of a week, the end of a month) inside the window, and the last day asked for.</summary>
    public static List<DateOnly> Days(DateOnly from, DateOnly to, string step)
    {
        var days = new List<DateOnly>();
        for (var d = from; d <= to; d = d.AddDays(1))
            if (step == "day" || (step == "week" && d.DayOfWeek == DayOfWeek.Sunday) || (step == "month" && d.AddDays(1).Day == 1) || d == to) days.Add(d);
        return days;
    }

    /// <summary>A request for years is thinned by the server so a chart never gets thousands of points.</summary>
    public static string StepFor(DateOnly from, DateOnly to, string? requested)
    {
        var span = to.DayNumber - from.DayNumber;
        var finest = span <= MaxPoints ? "day" : span <= MaxPoints * 7 ? "week" : "month";
        return requested is not null && Array.IndexOf(Steps, requested) > Array.IndexOf(Steps, finest) ? requested : finest;
    }

    /// <summary>What a source was worth on a day by the back-cast: an amount, nothing (it did not exist yet), or a part that could not be valued (named).</summary>
    private readonly record struct Cast(decimal? Amount, string? Unvalued = null)
    {
        public static Cast None => default;
        public static implicit operator Cast(decimal? amount) => new(amount);
    }

    private sealed record Series(SourceValue Source, Func<DateOnly, Cast> BackCast, DateOnly? First);

    public async Task<HistoryAnswer> HistoryAsync(Guid userId, DateOnly? from, DateOnly? to, string? step, string? requested, bool withParts, CancellationToken ct)
    {
        var (today, currency) = (Today, await report.ResolveAsync(userId, requested, ct));
        var end = to is { } t && t < today ? t : today;
        var start = from ?? end.AddMonths(-DefaultMonths);
        if (start > end) start = end;
        var chosen = StepFor(start, end, step);
        var days = Days(start, end, chosen);

        var live = await sources.TodayAsync(userId, ct);
        var series = await SeriesAsync(userId, ct);
        var measured = (await store.PartsAsync(userId, start, end, ct)).ToLookup(p => (p.Day, p.Kind, p.SourceId, p.Currency));
        var liveByKey = live.ToDictionary(s => (s.Kind, s.Key.Id, s.Currency));
        var book = await rates.LoadAsync(series.Select(s => s.Source.Currency).Concat(live.Select(s => s.Currency)).Append(currency), start, end, ct);

        var points = new List<SeriesPoint>();
        var (gapDays, missing) = (0, new SortedSet<string>(StringComparer.Ordinal));
        foreach (var day in days)
        {
            var all = new Sum(currency);
            var parts = withParts ? NetWorth.Groups.ToDictionary(g => g, _ => new Sum(currency)) : null;
            var (included, allMeasured) = (0, true);
            IEnumerable<(SourceValue Source, decimal? Amount, string? Unvalued, bool Measured, bool Present)> values = day == end && end == today
                ? live.Select(s => (s, s.Amount, s.Unvalued, true, true))
                : series.Select(s =>
                {
                    if (measured[(day, s.Source.Kind, s.Source.Key.Id, s.Source.Currency)].FirstOrDefault() is { } m) return (s.Source, m.Amount, (string?)null, true, true);
                    var c = s.BackCast(day);
                    return (s.Source, c.Amount, c.Unvalued, false, c.Amount is not null || c.Unvalued is not null);
                });
            foreach (var (source, amount, unvalued, isMeasured, present) in values)
            {
                if (!present) continue;
                included++;
                allMeasured &= isMeasured;
                foreach (var sum in parts is null ? [all] : new[] { all, parts[source.Group] })
                    if (amount is { } a) sum.Add(book.Convert(a, source.Currency, currency, day)); else sum.Leave(unvalued ?? source.Unvalued ?? source.Currency);
            }
            if (included == 0) continue;
            if (all.Point() is not { } point)
            {
                gapDays++;
                foreach (var m in all.Total().Missing.Keys) missing.Add(m);
                points.Add(new(day, null, allMeasured, null));
                continue;
            }
            points.Add(new(day, MoneyJson.Text(point.Rounded), allMeasured, parts?.ToDictionary(p => p.Key, p => p.Value.Point() is { } x ? MoneyJson.Text(x.Rounded) : null)));
        }
        var starts = series.Where(s => s.First is { } f && f > start && f <= end).Select(s => new HistoryStart(s.First!.Value, s.Source.Kind, s.Source.Key.Id, s.Source.Name)).OrderBy(s => s.Day).ToList();
        return new(currency, chosen, points, starts, new(gapDays, [.. missing]));
    }

    /// <summary>
    /// The sources that count now, each with its back-cast: the balance walk of every (account, currency) with a booked figure or a booked row, the valuations of an asset, the timeline of a loan that is no
    /// loan account's. The flags are the <b>current</b> ones: a person who says "this does not count" means it for all days.
    /// </summary>
    private async Task<List<Series>> SeriesAsync(Guid userId, CancellationToken ct)
    {
        var result = new List<Series>();
        var counted = (await accounts.AllAsync(userId, ct)).Where(WealthSources.Counts).ToList();
        var ids = counted.Select(a => a.Id).ToArray();
        var anchors = (await balances.BookedAnchorsAsync(userId, ids, ct)).ToLookup(b => (b.AccountId, b.Currency));
        var sums = (await bookings.DailySumsAllAsync(userId, ids, ct)).ToLookup(s => (s.AccountId, s.Currency));
        var valuers = await depots.ValuersAsync(userId, [.. counted.Where(a => a.Kind == "depot")], ct);
        foreach (var a in counted)
        {
            if (valuers.TryGetValue(a.Id, out var valuer))
            {
                // a depot with positions: the positions of the day times the prices of the day, one series for each currency the prices are in; what could not be priced is named
                foreach (var c in valuer.Currencies)
                {
                    var currencyOfSeries = c;
                    result.Add(new(new("depot", "depots", a.Id, null, null, a.Name, c, null), d =>
                    {
                        var (values, unpriced) = valuer.At(d);
                        if (currencyOfSeries == valuer.AccountCurrency && unpriced.Count > 0) return new Cast(null, unpriced[0]);
                        return values.TryGetValue(currencyOfSeries, out var v) ? v : Cast.None;
                    }, valuer.FirstDay));
                }
                continue;
            }
            var currencies = anchors.Where(g => g.Key.AccountId == a.Id).Select(g => g.Key.Currency).Concat(sums.Where(g => g.Key.AccountId == a.Id).Select(g => g.Key.Currency)).Distinct().Order(StringComparer.Ordinal);
            foreach (var currency in currencies)
            {
                var walk = new BalanceWalk(anchors[(a.Id, currency)].Select(b => (b.AsOf, b.Amount)), sums[(a.Id, currency)].Select(s => (s.Day, s.Sum)));
                var loan = a.Kind == "loan";
                result.Add(new(new(a.Kind == "depot" ? "depot" : "account", WealthSources.GroupOf(a.Kind), a.Id, null, null, a.Name, currency, null),
                    d => walk.At(d) is { } v ? (loan ? -Math.Abs(v) : v) : Cast.None, walk.FirstDay));
            }
        }
        foreach (var a in await assets.ListAsync(userId, ct))
        {
            if (!a.Fields.InNetWorth || a.Valuations.Count == 0) continue;
            var ordered = a.Valuations.OrderBy(v => v.ValuedOn).ThenBy(v => v.RecordedAt).ToArray();
            result.Add(new(new("asset", "assets", null, a.Id, null, a.Fields.Name, a.Fields.Currency, null),
                d => ordered.LastOrDefault(v => v.ValuedOn <= d) is { } v ? v.Amount * a.Fields.SharePercent / 100m : Cast.None, ordered[0].ValuedOn));
        }
        var raws = (await loans.RawsAsync(userId, ct)).Where(r => r.Fields.InNetWorth && r.Fields.IsActive && r.Fields.AccountId is null).ToList();
        var figures = (await loans.FiguresAsync(userId, [.. raws.Select(r => r.Id)], ct)).ToLookup(f => f.LoanId, f => f.Figure);
        foreach (var raw in raws)
        {
            if (!figures[raw.Id].Any()) continue;
            var timeline = new LoanTimeline(figures[raw.Id], raw.Plan, Money.Digits(raw.Fields.Currency));
            result.Add(new(new("loan", "debts", null, null, raw.Id, raw.Fields.Name, raw.Fields.Currency, null), d => timeline.At(d) is { } at ? -at.Amount : Cast.None, figures[raw.Id].Min(f => f.AsOf)));
        }
        return result;
    }
}
