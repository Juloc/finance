using Base.Core;
using Base.Service;
using Finance.Accounts;
using Finance.Banks;
using Finance.Loans;
using Finance.Rates;
using Finance.Wealth;

namespace Finance.Services;

// Vermögen (M6a): the net worth today and as a history, the rates it used, the assets and the loans. The reads are Op.Execute over the stores and services of 0.x: the net worth is made of accounts, balances, bookings and the depot,
// which open their own connections and are read by the start page, the hints and the runner as well (stopgap of the move: the accounts and balances become Logic with Start (M7), the depot with M6b; marked at each service). The writes
// of assets and loans are real Op.Write over the call's transaction (Wealth/AssetStore.cs, Loans/LoanStore.cs). A person's money is converted at the rate of each day; a missing rate marks the figure incomplete in words, never 1:1 and never 0.

public sealed record CurrencyQuery(string? Currency = null);
public sealed record HistoryQuery(DateOnly? From = null, DateOnly? To = null, string? Step = null, string? Currency = null, bool Parts = false);
public sealed record WealthQuery(string? Range = null, string? Currency = null, bool Parts = false, string? Step = null);
public sealed record RatesQuery(DateOnly? On = null, string? Currencies = null);
public sealed record RatesAnswer(DateOnly On, IReadOnlyList<RateAnswer> Items);

/// <summary>The net worth today, in the report currency or the one asked: the parts (accounts, depots, assets, debts) and the amounts per currency. A total that leaves something out says what (a rate or a price that is missing).</summary>
// stopgap (move to base 1.0): accounts, balances and the depot are read on their own connections; M7 (Start) and M6b (Depot) make this an Op.Read
[Tool(Main = true)]
public sealed class ReadNetWorth(WealthService wealth) : StoreRead<CurrencyQuery, WealthToday>
{
    public override ServiceInfo Info => new(Op.Read, FinanzenHost.Perm.Read) { ForeignText = true };

    protected override Error? Validate(CurrencyQuery input) => WealthInput.Currency(input.Currency);

    protected override async ValueTask<Result<WealthToday>> Run(Call<CurrencyQuery> c) => await wealth.TodayAsync(c.UserId, c.In.Currency, c.Ct);
}

/// <summary>The net worth day by day: the last day of each step inside the window (thinned for years), each point measured or back-cast, and a day with a missing rate or an unvalued part is a gap, never a smaller total.</summary>
// stopgap (move to base 1.0): see ReadNetWorth
[Tool]
public sealed class ReadNetWorthHistory(WealthService wealth, TimeProvider time) : StoreRead<HistoryQuery, HistoryAnswer>
{
    public override ServiceInfo Info => new(Op.Read, FinanzenHost.Perm.Read) { ForeignText = true };

    protected override Error? Validate(HistoryQuery input) => WealthInput.History(input.From, input.To, input.Step, input.Currency, DateOnly.FromDateTime(time.GetLocalNow().DateTime));

    protected override async ValueTask<Result<HistoryAnswer>> Run(Call<HistoryQuery> c) =>
        await wealth.HistoryAsync(c.UserId, c.In.From, c.In.To, c.In.Step, c.In.Currency, c.In.Parts, c.Ct);
}

/// <summary>Everything the page Vermögen shows, in one call: the net worth, its history over the chosen range, the assets and the loans (decision 7: a heavy page computes it for the request and shows it at once).</summary>
public sealed record WealthView(string Range, DateOnly From, WealthToday Today, HistoryAnswer History, IReadOnlyList<AssetRow> Assets, IReadOnlyList<LoanRow> Loans)
{
    /// <summary>The accounts and depots left out of the wealth, with what stands on them.</summary>
    public IReadOnlyList<SourceValue> Outside { get; init; } = [];

    /// <summary>The person's accounts as the app marks them (bank, digits), by id.</summary>
    public IReadOnlyDictionary<Guid, AccountFace> Faces { get; init; } = AccountFaces.None;
}

/// <summary>The page Vermögen as one read: the sources are read once and shared by the figure of today and the last point of the history, so the headline and the end of the line are one number.</summary>
// stopgap (move to base 1.0): see ReadNetWorth
[NoTool("feeds the page; the tools read the net worth, its history, the assets and the loans one by one")]
public sealed class ReadWealth(WealthService wealth, WealthSources sources, AccountStore accounts, AssetService assets, LoanStore loans, TimeProvider time) : StoreRead<WealthQuery, WealthView>
{
    public static readonly string[] Ranges = ["3m", "6m", "1y", "5y", "all"];

    public static DateOnly Start(string range, DateOnly today) => range switch
    {
        "3m" => today.AddMonths(-3),
        "6m" => today.AddMonths(-6),
        "5y" => today.AddYears(-5),
        "all" => PlanDates.Earliest,
        _ => today.AddMonths(-12),
    };

    protected override Error? Validate(WealthQuery input) => WealthInput.Currency(input.Currency);

    protected override async ValueTask<Result<WealthView>> Run(Call<WealthQuery> c)
    {
        var range = c.In.Range is { } r && Ranges.Contains(r) ? r : "1y";
        var today = DateOnly.FromDateTime(time.GetLocalNow().DateTime);
        var from = Start(range, today);
        var live = await sources.TodayAsync(c.UserId, c.Ct);
        var now = await wealth.TodayAsync(c.UserId, c.In.Currency, c.Ct, live);
        var history = await wealth.HistoryAsync(c.UserId, from, today, c.In.Step, now.Currency, c.In.Parts, c.Ct, live);
        return new WealthView(range, from, now, history, await assets.ListAsync(c.UserId, c.Ct), await loans.ListAsync(c.UserId, c.Ct)) {
            Outside = await sources.OutsideAsync(c.UserId, c.Ct),
            Faces = AccountFaces.Of((await accounts.AllAsync(c.UserId, c.Ct)).Select(a => (a.Id, new AccountFace(a.Name, a.Institution, a.Kind, a.IbanLast4)))),
        };
    }
}

/// <summary>The fixings the app has: for a day (today when it is left out) and some currencies, the rate of each (units per euro), the day of the fixing and whether it is old. A currency with no rate is "not found", never 1:1.</summary>
[Tool]
public sealed class ReadRates(RateStore rates, TimeProvider time) : Service<RatesQuery, RatesAnswer>
{
    public override ServiceInfo Info => new(Op.Read, FinanzenHost.Perm.Read);

    private static string[] List(string? currencies) => (currencies ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Distinct().ToArray();

    protected override Error? Validate(RatesQuery input)
    {
        var v = new Validator();
        var list = List(input.Currencies);
        if (list.Length is 0 or > 40 || list.Any(c => c.Length != 3 || !c.All(char.IsAsciiLetterUpper))) v.Fail("currencies", Validator.NotValid);
        return v.Error;
    }

    protected override async ValueTask<Result<RatesAnswer>> Run(Call<RatesQuery> c)
    {
        var list = List(c.In.Currencies);
        var day = c.In.On ?? DateOnly.FromDateTime(time.GetLocalNow().DateTime);
        var book = await rates.LoadAsync(c.Sql, list, day, day, c.Ct);
        return new RatesAnswer(day, [.. list.Select(code => book.Fixing(code, day) is { } f ? new RateAnswer(code, f.Rate.ToString("0.####", System.Globalization.CultureInfo.InvariantCulture), f.Day, f.Stale, true) : new RateAnswer(code, null, null, false, code == "EUR"))]);
    }
}

/// <summary>Why a total may be incomplete: whether the fetch of the rates is on, how far the table reaches, the last failure, and which of the person's currencies have no rate near today.</summary>
// stopgap (move to base 1.0): the setting of the fetch and the state of its job are read on their own connections
[Tool]
public sealed class ReadRateStatus(RateStore rates, RatesConfig config, JobStateStore jobs, TimeProvider time) : StoreRead<None, RateStatus>
{
    protected override async ValueTask<Result<RateStatus>> Run(Call<None> c)
    {
        var (oldest, newest, fetched) = await rates.BoundsAsync(c.Ct);
        var covered = (await rates.CoveredAsync(DateOnly.FromDateTime(time.GetLocalNow().DateTime), c.Ct)).ToHashSet();
        var held = await rates.HeldAsync(c.UserId, c.Ct);
        return new RateStatus(await config.EnabledAsync(c.Ct), oldest, newest, fetched, await jobs.IsFailingAsync("rates", c.Ct), [.. held.Where(code => !covered.Contains(code))]);
    }
}
