using Base.Core;
using Finance.Accounts;
using Finance.Balances;
using Finance.Bookings;
using Finance.Depot;
using Finance.Loans;
using Finance.Rates;

namespace Finance.Wealth;

public sealed record HistoryStart(DateOnly Day, string Kind, Guid Id, string Name);
/// <summary><see cref="Missing"/> is why days are holes; <see cref="NoBalance"/> names the accounts left out of every day because they have booked rows and no balance figure at all (nothing to walk from).</summary>
public sealed record HistoryGaps(int Days, IReadOnlyList<string> Missing, IReadOnlyList<string> NoBalance);
/// <summary>A point with no figure is a gap: <see cref="Total"/> is null on a day a rate or a price was missing. It is never a smaller total.</summary>
public sealed record SeriesPoint(DateOnly Day, string? Total, bool Measured, IReadOnlyDictionary<string, string?>? Parts);
public sealed record HistoryAnswer(string Currency, string Step, IReadOnlyList<SeriesPoint> Points, IReadOnlyList<HistoryStart> Starts, HistoryGaps Gaps)
{
    /// <summary>The things and loans whose figures before their first entry, inside this series, are computed; the day is the one of that entry.</summary>
    public IReadOnlyList<HistoryStart> Computed { get; init; } = [];
    /// <summary>What each account or depot that is not known on the first point brought with it, on the first day it is: known money from then on, but no gain.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public IReadOnlyList<(DateOnly Day, decimal Amount)> Joins { get; init; } = [];
    /// <summary>What joined after a day: a change counted from that day leaves it out.</summary>
    public decimal JoinedAfter(DateOnly day) => Joins.Where(j => j.Day > day).Sum(j => j.Amount);
    /// <summary>Each thing that counts by itself, when asked for (an own card of the start page): the same figures the points add up.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public IReadOnlyDictionary<Guid, SourceCourse>? Sources { get; init; }
}
/// <summary>One thing by itself: its amount in the report currency on each day it was there; null on a day it could not be valued.</summary>
public sealed record SourceCourse(SourceValue Source, Dictionary<DateOnly, decimal?> Days);

/// <summary>
/// The net worth today and as a history (ARCHITECTURE 15.3). <b>Today</b> is <see cref="NetWorth.Today"/> over <see cref="WealthSources"/>. <b>The history</b> is a measurement kept and the rest computed:
/// for each source, a day takes the value the runner measured on that day when there is one, else the back-cast (the balance walk of an account, the values of an asset (<see cref="AssetData.At"/>), the loan's timeline, both from their beginning),
/// joined per source, not per day, so a late import fills the past and no measurement is ever overwritten by an estimate. Every day converts at <b>its own</b> day's rate; a day with a missing rate or an
/// unvalued part is a gap. The last point is today's figure itself (the headline is the last point, always).
/// </summary>
public sealed class WealthService(WealthSources sources, WealthStore store, AccountStore accounts, BalanceStore balances, BookingStore bookings, AssetStore assets, LoanStore loans, DepotService depots, RateStore rates, ReportCurrency report, PersonDay days)
{
    public const int DefaultMonths = 12, MaxPoints = 400;
    public static readonly string[] Steps = ["day", "week", "month"];

    private DateOnly Today => days.Today;

    /// <param name="list">What counts toward the net worth, when the caller has read it already (the start page).</param>
    public async Task<WealthToday> TodayAsync(Guid userId, string? requested, CancellationToken ct, IReadOnlyList<SourceValue>? list = null)
    {
        var currency = await report.ResolveAsync(userId, requested, ct);
        list ??= await sources.TodayAsync(userId, ct);
        var today = Today;
        return NetWorth.Today(list, await rates.LoadAsync(list.Select(s => s.Currency).Append(currency), today, today, ct), currency, today);
    }

    /// <summary>The runner's capture: today's parts of a person, exactly what <see cref="NetWorth.Today"/> adds up.</summary>
    public async Task CaptureAsync(Guid userId, CancellationToken ct)
    {
        using var zone = days.As(await days.ZoneOfAsync(userId, ct));
        await store.WriteTodayAsync(userId, await sources.TodayAsync(userId, ct), ct);
    }

    /// <summary>What today's value and the history are made of, when the caller has read it already in its own batch (the start page): nothing of it is read again. Every list is one person's.</summary>
    public sealed record WealthRead(IReadOnlyList<Account> Accounts, List<Balance> Latest, List<Balance> Anchors, List<(Guid AccountId, string Currency, DateOnly Day, decimal Sum)> Sums, List<AssetData> Assets,
        List<LoanStore.Raw> Loans, List<(Guid LoanId, LoanFigure Figure, Guid Id, string Note)> Figures, List<MeasuredPart> Parts, RateBook Rates);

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

    /// <param name="First">The day it joins; null: unknown (it counts for all the time before its first entry).</param>
    /// <param name="Entry">The day of the first entry of a thing or a loan: what is before it is computed.</param>
    private sealed record Series(SourceValue Source, Func<DateOnly, Cast> BackCast, DateOnly? First, DateOnly? Entry = null);

    /// <param name="live">What counts toward the net worth today, when the caller has read it already (the start page).</param>
    public async Task<HistoryAnswer> HistoryAsync(Guid userId, DateOnly? from, DateOnly? to, string? step, string? requested, bool withParts, CancellationToken ct, IReadOnlyList<SourceValue>? live = null, DepotHoldings? held = null, WealthRead? read = null, bool withSources = false)
    {
        var (today, currency) = (Today, await report.ResolveAsync(userId, requested, ct));
        var end = to is { } t && t < today ? t : today;
        var start = from ?? end.AddMonths(-DefaultMonths);
        if (start > end) start = end;
        var chosen = StepFor(start, end, step);
        var days = Days(start, end, chosen);

        var mine = read?.Accounts ?? await accounts.AllAsync(userId, ct);
        if (held is null && mine.Any(a => a.Kind == "depot")) held = await depots.ReadAsync(userId, ct);      // once for today and for the past
        live ??= await sources.TodayAsync(userId, ct, held);
        var (series, noBalance) = await SeriesAsync(userId, mine, held, ct, read);
        var measured = (read?.Parts ?? await store.PartsAsync(userId, start, end, ct)).ToLookup(p => (p.Day, p.Kind, p.SourceId, p.Currency));
        var book = read?.Rates ?? await rates.LoadAsync(series.Select(s => s.Source.Currency).Concat(live.Select(s => s.Currency)).Append(currency), start, end, ct);

        // a source of an unknown beginning reaches back for ever, but no line starts for it alone: the history begins where something is known
        var since = series.Min(s => s.First ?? s.Entry);
        var courses = withSources ? new Dictionary<Guid, SourceCourse>() : null;
        var points = new List<SeriesPoint>();
        var (gapDays, missing) = (0, new SortedSet<string>(StringComparer.Ordinal));
        var (known, joins) = (new HashSet<(string Kind, Guid Id)>(), new List<(DateOnly Day, decimal Amount)>());
        foreach (var day in days)
        {
            if (day < since && day != today) continue;
            var all = new Sum(currency);
            var parts = withParts ? NetWorth.Groups.ToDictionary(g => g, _ => new Sum(currency)) : null;
            var (included, allMeasured) = (0, true);
            var fresh = new List<(string Kind, Guid Id)>();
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
                var converted = amount is { } a ? book.Convert(a, source.Currency, currency, day) : (Conversion?)null;
                foreach (var sum in parts is null ? [all] : new[] { all, parts[source.Group] })
                    if (converted is { } c) sum.Add(c); else sum.Leave(unvalued ?? source.Unvalued ?? source.Currency);
                if (converted?.Value is { } worth && !known.Contains(source.Key))
                {
                    fresh.Add(source.Key);
                    if (points.Count > 0 && source.Kind is "account" or "depot") joins.Add((day, worth.Amount));
                }
                if (courses is null) continue;
                if (!courses.TryGetValue(source.Key.Id, out var course)) courses[source.Key.Id] = course = new(source, []);
                // one thing with several currencies is one figure: a part that is missing leaves it unknown, never smaller
                course.Days[day] = course.Days.TryGetValue(day, out var sofar) ? sofar + converted?.Value?.Amount : converted?.Value?.Amount;
            }
            known.UnionWith(fresh);     // after the day: an account with two currencies joins with both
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
        // one line for an account, whatever the number of its currencies: it joins on its first day in any of them
        var starts = series.Where(s => s.First is not null).GroupBy(s => s.Source.Key).Select(g => g.MinBy(s => s.First)!).Where(s => s.First > start && s.First <= end)
            .Select(s => new HistoryStart(s.First!.Value, s.Source.Kind, s.Source.Key.Id, s.Source.Name)).OrderBy(s => s.Day).ToList();
        var computed = series.Where(s => s.Entry > start && !(s.First >= s.Entry)).Select(s => new HistoryStart(s.Entry!.Value, s.Source.Kind, s.Source.Key.Id, s.Source.Name)).OrderBy(s => s.Day).ToList();
        return new(currency, chosen, points, starts, new(gapDays, [.. missing], noBalance)) { Computed = computed, Sources = courses, Joins = joins };
    }

    /// <summary>The balance walk of one account in each currency it has a figure in, and every currency it has figures or booked rows in (an own card of the start page walks by the same rule).</summary>
    internal static (List<(string Currency, BalanceWalk Walk)> Walks, List<string> Currencies) Walks(Account a, IEnumerable<Balance> latest, ILookup<(Guid AccountId, string Currency), Balance> anchors,
        ILookup<(Guid AccountId, string Currency), (Guid AccountId, string Currency, DateOnly Day, decimal Sum)> sums)
    {
        // the anchors are the booked figures; an account that has none in a currency (an available balance only, a file without a balance) walks from the preferred one (ARCHITECTURE 15.3, the rule of 4)
        var preferred = CurrentBalance.Choose(latest, a.Currency).PerCurrency;
        var currencies = anchors.Where(g => g.Key.AccountId == a.Id).Select(g => g.Key.Currency).Concat(sums.Where(g => g.Key.AccountId == a.Id).Select(g => g.Key.Currency)).Concat(preferred.Select(b => b.Currency)).Distinct().Order(StringComparer.Ordinal).ToList();
        var walks = new List<(string Currency, BalanceWalk Walk)>();
        foreach (var currency in currencies)
        {
            var from = anchors[(a.Id, currency)].Select(b => (b.AsOf, b.Amount)).ToList();
            if (from.Count == 0 && preferred.FirstOrDefault(b => b.Currency == currency) is { } fallback) from.Add((fallback.AsOf, fallback.Amount));
            var walk = new BalanceWalk(from, sums[(a.Id, currency)].Select(s => (s.Day, s.Sum)));
            if (walk.Anchored) walks.Add((currency, walk));
        }
        return (walks, currencies);
    }

    /// <summary>
    /// The sources that count now, each with its back-cast: the balance walk of every (account, currency) with a booked figure or a booked row, the valuations of an asset, the timeline of a loan that is no
    /// loan account's. The flags are the <b>current</b> ones: a person who says "this does not count" means it for all days.
    /// </summary>
    private async Task<(List<Series> Series, List<string> NoBalance)> SeriesAsync(Guid userId, IReadOnlyList<Account> all, DepotHoldings? held, CancellationToken ct, WealthRead? read = null)
    {
        var (result, noBalance) = (new List<Series>(), new List<string>());
        var (named, alone) = (AccountStore.Named(all), AccountStore.Alone(all));
        var counted = all.Where(WealthSources.Counts).ToList();
        var ids = counted.Select(a => a.Id).ToArray();
        var anchors = (read?.Anchors ?? await balances.BookedAnchorsAsync(userId, ids, ct)).ToLookup(b => (b.AccountId, b.Currency));
        var sums = (read?.Sums ?? await bookings.DailySumsAllAsync(userId, ids, ct)).ToLookup(s => (s.AccountId, s.Currency));
        var latest = (read?.Latest ?? await balances.LatestDayAsync(userId, ids, ct)).ToLookup(b => b.AccountId);
        var valuers = await depots.ValuersAsync(userId, [.. counted.Where(a => a.Kind == "depot")], ct, held);
        foreach (var a in counted)
        {
            if (valuers.TryGetValue(a.Id, out var valuer))
            {
                // a depot with positions: the positions of the day times the prices of the day, one series for each currency the prices are in; what could not be priced is named
                foreach (var c in valuer.Currencies)
                {
                    var currencyOfSeries = c;
                    result.Add(new(new("depot", "depots", a.Id, null, null, named(a), c, null), d =>
                    {
                        if (valuer.FirstDay is { } first && d < first) return Cast.None;      // before the depot's first trade or snapshot there is no depot, and no quantity to be unknown
                        var (values, unpriced) = valuer.At(d);
                        if (currencyOfSeries == valuer.AccountCurrency && unpriced.Count > 0) return new Cast(null, unpriced[0]);
                        return values.TryGetValue(currencyOfSeries, out var v) ? v : Cast.None;
                    }, valuer.FirstDay));
                }
                continue;
            }
            var (walks, currencies) = Walks(a, latest[a.Id], anchors, sums);
            // booked rows and not one figure in any currency: nothing to walk from, so the account is left out of the history by name (a booking in a currency the account holds no figure in moves nothing)
            if (walks.Count == 0 && currencies.Count > 0) noBalance.Add(alone(a));      // named in a sentence, so with its bank when the name alone does not say which
            var loan = a.Kind == "loan";
            foreach (var (currency, walk) in walks)
                result.Add(new(new(a.Kind == "depot" ? "depot" : "account", WealthSources.GroupOf(a.Kind), a.Id, null, null, named(a), currency, null),
                    d => walk.At(d) is { } v ? (loan ? -Math.Abs(v) : v) : Cast.None, walk.FirstDay));
        }
        var every = read?.Loans ?? await loans.RawsAsync(userId, ct);
        var figures = (read?.Figures ?? await loans.FiguresAsync(userId, [.. every.Select(r => r.Id)], ct)).ToLookup(f => f.LoanId, f => f.Figure);
        // a thing with no purchase date begins with a loan against it, so both start together
        var began = every.Where(r => r.Began(figures[r.Id]).Day is not null).ToDictionary(r => r.Id, r => r.Began(figures[r.Id]).Day!.Value);
        foreach (var a in read?.Assets ?? await assets.ListAsync(userId, ct))
        {
            if (!a.Fields.InNetWorth || a.Valuations.Count == 0) continue;
            var loanBegan = a.Debts.Where(d => began.ContainsKey(d.LoanId)).Min(d => (DateOnly?)began[d.LoanId]);
            var entry = a.Valuations.Min(v => v.ValuedOn);
            var from = a.Fields.AcquiredOn ?? loanBegan;
            result.Add(new(new("asset", "assets", null, a.Id, null, a.Fields.Name, a.Fields.Currency, null),
                d => a.At(d, loanBegan) is { } v ? v.Amount * a.Fields.SharePercent / 100m : Cast.None, from > entry ? entry : from, entry));
        }
        foreach (var raw in every.Where(r => r.Fields.InNetWorth && r.Fields.IsActive && r.Fields.AccountId is null))
        {
            // a loan with no figure at all is a debt nobody can state: named on every day, as today names it (WealthSources), never a silent skip
            if (!figures[raw.Id].Any())
            {
                result.Add(new(new("loan", "debts", null, null, raw.Id, raw.Fields.Name, raw.Fields.Currency, null, "loan:" + raw.Fields.Name), _ => new Cast(null, "loan:" + raw.Fields.Name), null));
                continue;
            }
            var timeline = raw.Timeline([.. figures[raw.Id]]);
            var entry = figures[raw.Id].Min(f => f.AsOf);
            var from = raw.Began(figures[raw.Id]).Day;
            result.Add(new(new("loan", "debts", null, null, raw.Id, raw.Fields.Name, raw.Fields.Currency, null), d => timeline.At(d) is { } at ? -at.Amount : Cast.None, from > entry ? entry : from, entry));
        }
        return (result, noBalance);
    }
}
