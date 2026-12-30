using System.Net;
using System.Text;
using System.Text.Json;
using Base.Data;
using Finance.Accounts;
using Finance.Balances;
using Finance.Banks.FinTs;
using Finance.Depot;
using Finance.Rates;
using Finance.Wealth;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace Finance.Tests;

/// <summary>
/// The independent review of milestone 5 (ARCHITECTURE 15.11): each finding has a test that fails without its fix. Pure parts first (the walk, the percent bond, the chart, the rates, the cost), then the parts on a
/// real PostgreSQL (two unpriced positions, a depot whose report gave nothing, a loan without a figure, an unknown quantity, the dates, the caps, the locks, the rotation of the price job). All data is invented (SEC-06);
/// the fake answers every request and nothing real is called.
/// </summary>
public class ReviewE5Tests(FinanceApp app) : IClassFixture<FinanceApp>
{
    private static readonly CancellationToken None = CancellationToken.None;
    private const string Etf = "XS0000000017", Other = "XS0000000025", Bond = "DE000EXMPL09", Bond2 = "DE000EXMPL17";
    private static string Today => DateOnly.FromDateTime(DateTime.Now).ToString("yyyy-MM-dd");
    private static string Ago(int days) => DateOnly.FromDateTime(DateTime.Now).AddDays(-days).ToString("yyyy-MM-dd");
    private static DateOnly D(string s) => DateOnly.Parse(s);
    private static string Text(JsonElement e, string name) => e.GetProperty(name).GetString()!;

    private async Task<Person> PersonAsync() => await app.NewPersonAsync("e" + Guid.NewGuid().ToString("N")[..8]);
    private static async Task<Guid> DepotAsync(Person p, string name = "Depot Beispiel") => (await p.OkAsync(p.Post("/api/accounts", new { name, kind = "depot", currency = "EUR" }))).GetProperty("id").GetGuid();
    private static Task<JsonElement> BuyAsync(Person p, Guid depot, string isin, string name, decimal quantity, decimal? amount, int daysAgo = 10, string currency = "EUR") =>
        p.OkAsync(p.Post($"/api/depots/{depot}/trades", new { type = "buy", day = Ago(daysAgo), quantity, amount, currency, isin, name }));
    private static async Task<Guid> SecurityIdAsync(Person p, string isin) =>
        (await p.OkAsync(p.Get("/api/securities"))).GetProperty("items").EnumerateArray().Single(s => Text(s, "isin") == isin).GetProperty("id").GetGuid();

    private async Task ReadAsync() => await app.Services.GetRequiredService<DepotService>().ReadReportsAsync(None);
    private async Task StoreReportAsync(Person p, Guid depot, string body) => await app.Services.GetRequiredService<FinTsStore>().AddRawReportAsync(p.Id, depot, body, None);

    private static string Statement(DateOnly day, params string[] holdings) => string.Join("\r\n", [":16R:GENL", ":28E:1/ONLY", $":98A::STAT//{day:yyyyMMdd}", ":16S:GENL", .. holdings]);
    private static string Holding(string isin, string name, params string[] fields) => string.Join("\r\n", [":16R:FIN", $":35B:ISIN {isin}", name, .. fields, ":16S:FIN"]);

    /// <summary>An ISIN with a valid check digit, made by counting up: the person's own entry is held to it.</summary>
    private static string IsinOf(int n)
    {
        var body = "XS" + n.ToString("D9");
        for (var digit = 0; digit < 10; digit++) if (Isin.IsValid(body + digit)) return body + digit;
        throw new InvalidOperationException();
    }

    // ---- 2: the walk with no figure

    [Fact]
    public void A_walk_with_booked_rows_and_no_figure_has_no_balance_instead_of_an_exception()
    {
        var walk = new BalanceWalk([], [(D("2026-03-01"), 5m), (D("2026-03-02"), -2m)]);
        Assert.False(walk.Anchored);
        Assert.Null(walk.At(D("2026-03-02")));
        Assert.Null(walk.FirstDay);
    }

    // ---- 4: a bond is priced in percent of its nominal

    [Fact]
    public void A_price_in_percent_is_marked_and_the_unit_price_comes_from_the_market_value()
    {
        var statement = Statement(new DateOnly(2026, 11, 20), Holding(Bond, "BEISPIEL-ANLEIHE", ":93B::AGGR//FAMT/5000,", ":90A::MRKT//PRCT/101,5", ":19A::HOLD//EUR5075,"));
        var holding = Assert.Single(Mt535Parser.Parse(statement));
        Assert.Equal((5000m, 101.5m, true, null), (holding.Quantity, holding.Price, holding.PricePercent, holding.PriceCurrency));
        Assert.Equal((1.015m, "EUR"), DepotService.HoldingPrice(holding));                                                        // 5075 over 5000, never 101.5 euros a unit
        // without a market value the percentage needs a currency from somewhere: there is none, and none is guessed
        Assert.Equal((null, null), DepotService.HoldingPrice(holding with { MarketValue = null, MarketValueCurrency = null }));
        Assert.Equal((1.015m, "EUR"), DepotService.HoldingPrice(holding with { MarketValue = null }));                              // the currency of the value is all that is missing: the percentage over 100
        // a price in a currency is a price per unit as before, and a yield is no price
        var plain = Assert.Single(Mt535Parser.Parse(Statement(new DateOnly(2026, 11, 20), Holding(Bond, "EINS", ":93B::AGGR//UNIT/2,", ":90B::MRKT//ACTU/EUR20,"))));
        Assert.Equal((20m, "EUR", false), (plain.Price, plain.PriceCurrency, plain.PricePercent));
        var yield = Assert.Single(Mt535Parser.Parse(Statement(new DateOnly(2026, 11, 20), Holding(Bond, "EINS", ":93B::AGGR//FAMT/100,", ":90A::MRKT//YIEL/3,5"))));
        Assert.Null(yield.Price);
    }

    // ---- 6, 10, 12, 14, 18: the chart

    private static byte[] Chart(string meta, string indicators, string stamps = "[1767225600,1767312000,1767398400]", string events = "") =>
        Encoding.UTF8.GetBytes(("{'chart':{'result':[{'meta':" + meta + ",'timestamp':" + stamps + "," + indicators + events + "}]}}").Replace('\'', '"'));

    [Fact]
    public void A_split_is_taken_back_so_a_past_price_is_the_one_quoted_on_its_day()
    {
        // 2026-01-01 .. 03 at 25, 26, 27 after a four-for-one split on 2026-01-03 (the source divides the days before it by four): they were 100, 104 on the 1st and 2nd and 27 on the 3rd
        var events = ",'events':{'splits':{'1767398400':{'date':1767398400,'numerator':4,'denominator':1,'splitRatio':'4:1'}}}";
        var (rows, dropped) = PriceFeed.ParseChart(Chart("{'currency':'EUR'}", "'indicators':{'quote':[{'close':[25,26,27]}]}", events: events), D("2025-12-01"), D("2026-12-31"));
        Assert.Equal([(D("2026-01-01"), 100m, "EUR"), (D("2026-01-02"), 104m, "EUR"), (D("2026-01-03"), 27m, "EUR")], rows);
        Assert.Equal(0, dropped);
        // a reverse split (one for ten) goes the other way; an absurd ratio is no split
        var reverse = ",'events':{'splits':{'1':{'date':1767398400,'numerator':1,'denominator':10}}}";
        Assert.Equal(2.5m, PriceFeed.ParseChart(Chart("{'currency':'EUR'}", "'indicators':{'quote':[{'close':[25,26,27]}]}", events: reverse), D("2025-12-01"), D("2026-12-31")).Rows[0].Price);
        var absurd = ",'events':{'splits':{'1':{'date':1767398400,'numerator':100000,'denominator':1}}}";
        Assert.Equal(25m, PriceFeed.ParseChart(Chart("{'currency':'EUR'}", "'indicators':{'quote':[{'close':[25,26,27]}]}", events: absurd), D("2025-12-01"), D("2026-12-31")).Rows[0].Price);
    }

    [Fact]
    public void The_plain_close_counts_and_the_day_is_the_exchanges_own()
    {
        // 2026-01-01 23:00 UTC is already the 2nd in a market 2 hours ahead
        var (rows, _) = PriceFeed.ParseChart(Chart("{'currency':'EUR','gmtoffset':7200}", "'indicators':{'adjclose':[{'adjclose':[1]}],'quote':[{'close':[10]}]}", "[1767308400]"), D("2025-12-01"), D("2026-12-31"));
        Assert.Equal([(D("2026-01-02"), 10m, "EUR")], rows);
        // an offset that cannot be real is ignored: the day stays the UTC day
        Assert.Equal(D("2026-01-01"), PriceFeed.ParseChart(Chart("{'currency':'EUR','gmtoffset':999999}", "'indicators':{'quote':[{'close':[10]}]}", "[1767308400]"), D("2025-12-01"), D("2026-12-31")).Rows[0].Day);
    }

    [Fact]
    public void A_hostile_answer_is_a_code_and_never_an_exception_and_an_implausible_price_is_dropped()
    {
        foreach (var hostile in new[]
        {
            "{\"chart\":{\"result\":[5]}}", "{\"chart\":{\"result\":\"x\"}}", "{\"chart\":5}", "[1,2]", "5",
            "{\"chart\":{\"result\":[{\"meta\":\"EUR\",\"timestamp\":[1],\"indicators\":{\"quote\":[{\"close\":[1]}]}}]}}",              // a meta that is no object has no currency
            "{\"chart\":{\"result\":[{\"meta\":{\"currency\":\"EUR\"},\"timestamp\":[1767225600],\"indicators\":{\"quote\":[5]}}]}}",
        })
            Assert.Contains(Assert.Throws<PriceException>(() => PriceFeed.ParseChart(Encoding.UTF8.GetBytes(hostile), D("2000-01-01"), D("2100-01-01"))).Code, new[] { "prices.unreadable", "prices.not_found", "prices.currency_unknown" });
        // a timestamp that is no date of ours is dropped (it used to throw out of the job), and so is a price outside 0 to 1e9
        var (rows, dropped) = PriceFeed.ParseChart(Chart("{'currency':'EUR'}", "'indicators':{'quote':[{'close':[10,20,1e12]}]}", "[99999999999999,1767312000,1767398400]"), D("2000-01-01"), D("2100-01-01"));
        Assert.Equal([(D("2026-01-02"), 20m, "EUR")], rows);
        Assert.Equal(2, dropped);
        Assert.Null(PriceFeed.ParseSymbol("""{"quotes":[5]}"""u8.ToArray()));                                                  // it used to throw an InvalidOperationException out of the job
        Assert.Null(PriceFeed.ParseSymbol("""{"quotes":[{"symbol":"A..B"}]}"""u8.ToArray()));                                    // a dot pair never goes into an address
        Assert.False(PriceFeed.IsSymbol("A..B"));
        Assert.False(PriceFeed.IsSymbol("A/B"));
        Assert.True(PriceFeed.IsSymbol("BRK-B"));
    }

    [Fact]
    public void A_rate_outside_the_plausible_bounds_is_dropped_and_counted()
    {
        var body = """{"rates":{"2026-03-02":{"USD":1.1,"JPY":0.0000001,"XYZ":99999999,"GBP":0.85}}}"""u8.ToArray();
        var (rows, dropped) = RateFetcher.Parse(body, D("2026-03-01"), D("2026-03-03"));
        Assert.Equal(["GBP", "USD"], rows.Select(r => r.Currency).Order());
        Assert.Equal(2, dropped);
    }

    // ---- 7: the cost in the price's currency

    private static Trade Buy(string day, decimal quantity, decimal amount, string currency) =>
        new(Guid.NewGuid(), Guid.NewGuid(), Guid.Parse("00000000-0000-0000-0000-0000000000a1"), "buy", D(day), quantity, null, amount, 0m, 0m, currency, null, "manual", null, "", DateTimeOffset.UnixEpoch);

    [Fact]
    public void The_average_cost_converts_each_buy_at_its_own_day_and_without_a_rate_it_says_which_currency()
    {
        var book = new RateBook([(D("2026-01-02"), "USD", 2m), (D("2026-02-02"), "USD", 4m)]);
        var trades = new[] { Buy("2026-01-02", 10m, 200m, "USD"), Buy("2026-02-02", 10m, 400m, "USD") };
        var cost = DepotLedger.AverageCost(trades[0].SecurityId!.Value, D("2026-03-01"), trades, (a, from, d) => book.Convert(a, from, "EUR", d));
        Assert.Equal((10m, null), (cost.PerPiece, cost.MissingRate));                                   // (200 / 2 + 400 / 4) / 20 euros a piece, never (200 + 400) / 20 dollars
        var missing = DepotLedger.AverageCost(trades[0].SecurityId!.Value, D("2026-03-01"), trades, (a, from, d) => RateBook.Empty.Convert(a, from, "EUR", d));
        Assert.Equal((null, "USD"), (missing.PerPiece, missing.MissingRate));
    }

    // ---- 1 and 5: two unpriced positions in one depot

    [Fact]
    public async Task Two_unpriced_positions_in_one_depot_load_the_history_and_the_start_data()
    {
        FinanceApp.SkipIfMissing();
        await app.Db.ExecAsync("delete from fx_rates", None);
        var p = await PersonAsync();
        var depot = await DepotAsync(p);
        await BuyAsync(p, depot, Etf, "Eins", 10m, 1000m);
        await BuyAsync(p, depot, Other, "Zwei", 5m, 500m);
        var today = await p.OkAsync(p.Get("/api/wealth?currency=EUR"));
        Assert.False(today.GetProperty("total").GetProperty("complete").GetBoolean());
        Assert.Equal(["price:Eins", "price:Zwei"], today.GetProperty("total").GetProperty("missing").EnumerateObject().Select(m => m.Name));
        // what Start loads: the headline and a weekly history; the last point is the headline, a gap (it used to be a 500)
        var history = await p.OkAsync(p.Get($"/api/wealth/history?from={Ago(60)}&step=week"));
        Assert.False(history.GetProperty("points").EnumerateArray().Last().TryGetProperty("total", out _));
        Assert.Contains("price:Eins", history.GetProperty("gaps").GetProperty("missing").EnumerateArray().Select(m => m.GetString()));
    }

    [Fact]
    public async Task A_day_the_runner_measured_with_an_unpriced_part_is_stored_as_missing_and_never_as_the_priced_part()
    {
        FinanceApp.SkipIfMissing();
        var p = await PersonAsync();
        var depot = await DepotAsync(p);
        await BuyAsync(p, depot, Etf, "Eins", 10m, 1000m);
        await BuyAsync(p, depot, Other, "Zwei", 5m, 500m);
        await p.DoneAsync(p.Post($"/api/securities/{await SecurityIdAsync(p, Etf)}/prices", new { day = Today, price = 100m, currency = "EUR" }));
        await app.Services.GetRequiredService<WealthService>().CaptureAsync(p.Id, None);
        Assert.Equal((1L, 0L), (await app.Db.ScalarAsync<long>("select count(*) from net_worth_parts where user_id = $1 and kind = 'depot'", None, p.Id),
            await app.Db.ScalarAsync<long>("select count(amount) from net_worth_parts where user_id = $1 and kind = 'depot'", None, p.Id)));       // one row for the depot's currency, null: 1 000 would read complete and too low
    }

    // ---- 2: accounts with booked rows and no booked figure

    private async Task BalanceRowAsync(Person p, Guid account, string type, decimal amount, string asOf, string currency = "EUR") =>
        await app.Db.ExecAsync("insert into balances (id, user_id, account_id, amount, currency, type, source, as_of, captured_at) values (gen_random_uuid(), $1, $2, $3, $4, $5, 'manual', $6::date, now())", None, p.Id, account, amount, currency, type, DateOnly.Parse(asOf));

    [Fact]
    public async Task An_account_with_only_an_available_balance_walks_from_the_preferred_figure()
    {
        FinanceApp.SkipIfMissing();
        await app.Db.ExecAsync("delete from fx_rates", None);
        var p = await PersonAsync();
        var giro = await p.AccountAsync("Nur verfuegbar");
        await BalanceRowAsync(p, giro, "ITAV", 1000m, Today);
        await p.BookingAsync(giro, Ago(2), -50m);
        await p.BookingAsync(giro, Ago(3), 20m);
        var history = await p.OkAsync(p.Get($"/api/wealth/history?from={Ago(4)}&currency=EUR"));         // it used to be a 500: no booked figure to walk from
        var by = history.GetProperty("points").EnumerateArray().ToDictionary(x => Text(x, "day"), x => x.GetProperty("total").GetString());
        Assert.Equal(("1050", "1000", "1000"), (by[Ago(3)], by[Ago(2)], by[Today]));
    }

    [Fact]
    public async Task An_account_with_booked_rows_and_no_balance_at_all_is_named_and_a_booking_in_another_currency_moves_nothing()
    {
        FinanceApp.SkipIfMissing();
        await app.Db.ExecAsync("delete from fx_rates", None);
        var p = await PersonAsync();
        var csv = await p.AccountAsync("Ohne Stand");
        await p.BookingAsync(csv, Ago(3), 10m);
        var eur = await p.AccountAsync("Mit Stand");
        await p.OkAsync(p.Post($"/api/accounts/{eur}/balances", new { amount = 100m, currency = "EUR", asOf = Ago(2) }));
        await p.OkAsync(p.Post("/api/bookings", new { accountId = eur, day = Ago(3), amount = -5m, currency = "USD", counterparty = "Markthalle Beispiel" }));
        var history = await p.OkAsync(p.Get($"/api/wealth/history?from={Ago(4)}&currency=EUR"));
        Assert.Equal(["Ohne Stand"], history.GetProperty("gaps").GetProperty("noBalance").EnumerateArray().Select(n => n.GetString()));       // named, once: the other account has a figure
        var by = history.GetProperty("points").EnumerateArray().ToDictionary(x => Text(x, "day"), x => x.GetProperty("total").GetString());
        Assert.Equal("100", by[Ago(2)]);
    }

    [Fact]
    public async Task A_report_that_says_the_depot_holds_nothing_is_an_empty_depot_and_one_that_says_yes_without_a_holding_stays_missing()
    {
        FinanceApp.SkipIfMissing();
        await app.Db.ExecAsync("update bank_raw_reports set read_at = now() where read_at is null", None);
        var day = DateOnly.FromDateTime(DateTime.Now);
        string Flagged(string flag) => string.Join("\r\n", [":16R:GENL", ":28E:1/ONLY", $":98A::STAT//{day:yyyyMMdd}", $":17B::ACTI//{flag}", ":16S:GENL"]);
        Assert.True(Mt535Parser.StatesNoHoldings(Flagged("N")));
        Assert.False(Mt535Parser.StatesNoHoldings(Flagged("Y")));
        Assert.False(Mt535Parser.StatesNoHoldings(Statement(day)));
        Assert.False(Mt535Parser.StatesNoHoldings(Statement(day, Holding(Bond, "EINS", ":93B::AGGR//UNIT/1,")) + "\r\n:17B::ACTI//N"));      // a holding beside the flag: the holding wins

        var empty = await PersonAsync();
        var emptyDepot = await DepotAsync(empty);
        await StoreReportAsync(empty, emptyDepot, Flagged("N"));
        await ReadAsync();
        Assert.Equal(1L, await app.Db.ScalarAsync<long>("select count(*) from depot_snapshots where user_id = $1", None, empty.Id));
        Assert.Equal(0L, await app.Db.ScalarAsync<long>("select count(*) from depot_snapshot_positions where user_id = $1", None, empty.Id));
        Assert.Null(await app.Db.ScalarAsync<string>("select read_problem from bank_raw_reports where user_id = $1", None, empty.Id));
        var total = (await empty.OkAsync(empty.Get("/api/wealth?currency=EUR"))).GetProperty("total");
        Assert.True(total.GetProperty("complete").GetBoolean());                                                  // an empty depot is worth 0 and nothing is missing

        var claims = await PersonAsync();
        var claimsDepot = await DepotAsync(claims);
        await StoreReportAsync(claims, claimsDepot, Flagged("Y"));                                                // it says it holds something, and nothing can be read
        await ReadAsync();
        Assert.Equal(0L, await app.Db.ScalarAsync<long>("select count(*) from depot_snapshots where user_id = $1", None, claims.Id));
        Assert.Equal("empty", await app.Db.ScalarAsync<string>("select read_problem from bank_raw_reports where user_id = $1", None, claims.Id));
        Assert.Equal(["report:Depot Beispiel"], (await claims.OkAsync(claims.Get("/api/wealth?currency=EUR"))).GetProperty("total").GetProperty("missing").EnumerateObject().Select(m => m.Name));
    }

    // ---- 3: a report that gave nothing

    [Fact]
    public async Task A_report_that_gives_no_holding_makes_no_snapshot_and_names_the_depot_until_a_later_one_does()
    {
        FinanceApp.SkipIfMissing();
        await app.Db.ExecAsync("delete from fx_rates", None);
        await app.Db.ExecAsync("update bank_raw_reports set read_at = now() where read_at is null", None);
        var p = await PersonAsync();
        var depot = await DepotAsync(p);
        var good = (string name) => Statement(DateOnly.FromDateTime(DateTime.Now), Holding(Bond, name, ":93B::AGGR//UNIT/12,5", ":90B::MRKT//ACTU/EUR20,", ":19A::HOLD//EUR250,"));
        await StoreReportAsync(p, depot, good("BEISPIEL ETF"));
        await ReadAsync();
        await StoreReportAsync(p, depot, Statement(DateOnly.FromDateTime(DateTime.Now)));                       // a statement with no holding at all
        await StoreReportAsync(p, depot, "this is not a statement at all");
        await ReadAsync();
        Assert.Equal(1L, await app.Db.ScalarAsync<long>("select count(*) from depot_snapshots where user_id = $1", None, p.Id));
        Assert.Equal(1L, await app.Db.ScalarAsync<long>("select count(*) from depot_snapshot_positions where user_id = $1", None, p.Id));           // the old positions stay, no empty snapshot replaced them
        Assert.Equal(3L, await app.Db.ScalarAsync<long>("select count(*) from bank_raw_reports where user_id = $1 and read_at is not null", None, p.Id));
        var total = (await p.OkAsync(p.Get("/api/wealth?currency=EUR"))).GetProperty("total");
        Assert.Equal(("250.0", false), (Text(total, "amount"), total.GetProperty("complete").GetBoolean()));         // never 0 and never "complete"
        Assert.Equal(["report:Depot Beispiel"], total.GetProperty("missing").EnumerateObject().Select(m => m.Name));
        await Task.Delay(30);
        await StoreReportAsync(p, depot, good("BEISPIEL ETF ZWEI"));
        await ReadAsync();
        Assert.True((await p.OkAsync(p.Get("/api/wealth?currency=EUR"))).GetProperty("total").GetProperty("complete").GetBoolean());
    }

    [Fact]
    public async Task A_percent_priced_bond_is_worth_its_nominal_times_the_percentage()
    {
        FinanceApp.SkipIfMissing();
        await app.Db.ExecAsync("delete from fx_rates", None);
        await app.Db.ExecAsync("update bank_raw_reports set read_at = now() where read_at is null", None);
        var p = await PersonAsync();
        var depot = await DepotAsync(p);
        await StoreReportAsync(p, depot, Statement(DateOnly.FromDateTime(DateTime.Now),
            Holding(Bond, "ANLEIHE EINS", ":93B::AGGR//FAMT/5000,", ":90A::MRKT//PRCT/101,5", ":19A::HOLD//EUR5075,"),
            Holding(Bond2, "ANLEIHE ZWEI", ":93B::AGGR//FAMT/1000,", ":90A::MRKT//PRCT/99,5")));
        await ReadAsync();
        var positions = (await p.OkAsync(p.Get($"/api/depots/{depot}?currency=EUR"))).GetProperty("positions").EnumerateArray().ToDictionary(x => Text(x, "name"));
        Assert.Equal(("5000", "5075", "1.015"), (Text(positions["ANLEIHE EINS"], "quantity"), Text(positions["ANLEIHE EINS"], "value"), Text(positions["ANLEIHE EINS"].GetProperty("price"), "price")));      // it was 507 500
        Assert.False(positions["ANLEIHE ZWEI"].TryGetProperty("price", out _));                                  // a percentage with no currency of its own: unpriced, never a guess
    }

    // ---- 7: gain and cost in one currency

    [Fact]
    public async Task A_buy_in_dollars_against_a_price_in_euros_is_converted_and_without_a_rate_the_gain_is_left_out_and_says_why()
    {
        FinanceApp.SkipIfMissing();
        await app.Db.ExecAsync("delete from fx_rates", None);
        await new RateStore(app.Db).StoreAsync([new(D(Ago(30)), "USD", 2m), new(D(Today), "USD", 2m)], DateTimeOffset.UtcNow, None);
        var p = await PersonAsync();
        var depot = await DepotAsync(p);
        await BuyAsync(p, depot, Etf, "Dollar-ETF", 10m, 200m, 30, "USD");
        await p.DoneAsync(p.Post($"/api/securities/{await SecurityIdAsync(p, Etf)}/prices", new { day = Today, price = 12m, currency = "EUR" }));
        var position = (await p.OkAsync(p.Get($"/api/depots/{depot}?currency=EUR"))).GetProperty("positions")[0];
        Assert.Equal(("10", "20"), (Text(position, "costPrice"), Text(position, "gain")));                         // 100 euros paid over 10 pieces; it was 20 "euros" and a loss of 80
        await app.Db.ExecAsync("delete from fx_rates", None);
        position = (await p.OkAsync(p.Get($"/api/depots/{depot}?currency=EUR"))).GetProperty("positions")[0];
        Assert.False(position.TryGetProperty("costPrice", out _));
        Assert.False(position.TryGetProperty("gain", out _));
        Assert.Equal("USD", Text(position, "costMissing"));
    }

    [Fact]
    public async Task The_banks_cost_in_its_own_currency_is_converted_too()
    {
        FinanceApp.SkipIfMissing();
        await app.Db.ExecAsync("delete from fx_rates", None);
        await app.Db.ExecAsync("update bank_raw_reports set read_at = now() where read_at is null", None);
        await new RateStore(app.Db).StoreAsync([new(D(Today), "USD", 2m)], DateTimeOffset.UtcNow, None);
        var p = await PersonAsync();
        var depot = await DepotAsync(p);
        await StoreReportAsync(p, depot, Statement(DateOnly.FromDateTime(DateTime.Now), Holding(Bond, "DOLLAR-KOSTEN", ":93B::AGGR//UNIT/10,", ":90B::MRKT//ACTU/EUR12,", ":70E::HOLD//1STK", "220,+USD")));
        await ReadAsync();
        var position = (await p.OkAsync(p.Get($"/api/depots/{depot}?currency=EUR"))).GetProperty("positions")[0];
        Assert.Equal(("10", "20"), (Text(position, "costPrice"), Text(position, "gain")));                         // 20 dollars a piece are 10 euros: a gain of 2 euros on 10 pieces
    }

    // ---- 8: a loan nobody can state

    [Fact]
    public async Task A_loan_with_no_figure_is_named_as_missing_and_the_total_reads_incomplete()
    {
        FinanceApp.SkipIfMissing();
        await app.Db.ExecAsync("delete from fx_rates", None);
        var p = await PersonAsync();
        var noBalance = (await p.OkAsync(p.Post("/api/accounts", new { name = "Darlehenskonto Leer", kind = "loan", currency = "EUR" }))).GetProperty("id").GetGuid();
        await p.OkAsync(p.Post("/api/loans", new { name = "Kredit Leer", kind = "private", currency = "EUR", accountId = noBalance }));
        var other = (await p.OkAsync(p.Post("/api/accounts", new { name = "Darlehenskonto Dollar", kind = "loan", currency = "EUR" }))).GetProperty("id").GetGuid();
        await BalanceRowAsync(p, other, "entered", 5000m, Today, "USD");
        await p.OkAsync(p.Post("/api/loans", new { name = "Kredit Dollar", kind = "private", currency = "EUR", accountId = other }));
        var total = (await p.OkAsync(p.Get("/api/wealth?currency=EUR"))).GetProperty("total");
        Assert.False(total.GetProperty("complete").GetBoolean());
        var missing = total.GetProperty("missing").EnumerateObject().Select(m => m.Name).ToList();
        Assert.Contains("loan:Kredit Leer", missing);
        Assert.Contains("loan:Kredit Dollar", missing);                                                            // the linked account holds no balance in the loan's currency
    }

    // ---- 9: an unknown quantity

    [Fact]
    public async Task A_position_whose_quantity_is_unknown_is_named_by_the_total_and_never_left_out()
    {
        FinanceApp.SkipIfMissing();
        await app.Db.ExecAsync("delete from fx_rates", None);
        await app.Db.ExecAsync("update bank_raw_reports set read_at = now() where read_at is null", None);
        var p = await PersonAsync();
        var depot = await DepotAsync(p);
        await BuyAsync(p, depot, Bond, "Alt-ETF", 20m, 2000m, 20);
        await StoreReportAsync(p, depot, Statement(DateOnly.FromDateTime(DateTime.Now), Holding(Bond, "ALT-ETF", ":93B::AGGR//UNIT/12,5", ":90B::MRKT//ACTU/EUR20,")));      // the bank holds fewer than the ledger bought
        await ReadAsync();
        var view = await p.OkAsync(p.Get($"/api/depots/{depot}?on={Ago(30)}&currency=EUR"));                      // 12.5 less the 20 bought after that day is below zero
        Assert.Equal(JsonValueKind.Null, view.GetProperty("positions")[0].TryGetProperty("quantity", out var q) ? q.ValueKind : JsonValueKind.Null);
        Assert.False(view.GetProperty("value").GetProperty("complete").GetBoolean());
        Assert.Equal(["quantity:Alt-ETF"], view.GetProperty("value").GetProperty("missing").EnumerateObject().Select(m => m.Name));
    }

    // ---- 10, 11: the price job

    private static HttpResponseMessage Json(string json) => new(HttpStatusCode.OK) { Content = new StringContent(json, Encoding.UTF8, "application/json") };

    private static string ChartAt(int price) =>
        "{\"chart\":{\"result\":[{\"meta\":{\"currency\":\"EUR\"},\"timestamp\":[" + new DateTimeOffset(DateOnly.FromDateTime(DateTime.Now).AddDays(-1).ToDateTime(TimeOnly.MinValue), TimeSpan.Zero).ToUnixTimeSeconds() + "],\"indicators\":{\"quote\":[{\"close\":[" + price + "]}]}}]}}";

    private async Task EmptyTheDepotsAsync()
    {
        await app.Anna.Put("/api/instance-settings/depot.price_source", new { value = "yahoo" });
        await app.Db.ExecAsync("delete from depot_snapshots", None);
        await app.Db.ExecAsync("delete from depot_trades", None);
        await app.Db.ExecAsync("delete from securities", None);
    }

    [Fact]
    public async Task One_person_whose_fetch_throws_does_not_stop_the_job_for_the_others()
    {
        FinanceApp.SkipIfMissing();
        await EmptyTheDepotsAsync();
        var (a, b) = (await PersonAsync(), await PersonAsync());
        await BuyAsync(a, await DepotAsync(a), Etf, "Eins", 1m, 10m, 5);
        await BuyAsync(b, await DepotAsync(b), Other, "Zwei", 1m, 10m, 5);
        app.Logos.Reset();
        app.Logos.AnswerAll(r => r.RequestUri!.Query.Contains(Etf) ? throw new InvalidOperationException("an answer nobody expected")
            : Task.FromResult(r.RequestUri.AbsolutePath.StartsWith("/v1/finance/search") ? Json("{\"quotes\":[{\"symbol\":\"BSPL.AS\"}]}") : Json(ChartAt(7))));
        await app.Services.GetRequiredService<PriceService>().RunAsync(None);                                    // it used to throw out of the job
        Assert.Equal(1L, await app.Db.ScalarAsync<long>("select count(*) from security_prices where user_id = $1 and source = 'market'", None, b.Id));
    }

    [Fact]
    public async Task A_budget_that_ends_inside_a_person_never_leaves_the_same_securities_unserved()
    {
        FinanceApp.SkipIfMissing();
        await EmptyTheDepotsAsync();
        var people = new[] { await PersonAsync(), await PersonAsync() };
        var n = 1;
        foreach (var person in people)
        {
            var depot = await DepotAsync(person);
            for (var i = 0; i < 30; i++) await BuyAsync(person, depot, IsinOf(n++), "Wert " + n, 1m, 10m, 5);
        }
        var asked = new HashSet<string>();
        app.Logos.Reset();
        app.Logos.AnswerAll(r =>
        {
            if (r.RequestUri!.AbsolutePath.StartsWith("/v1/finance/search")) return Task.FromResult(Json("{\"quotes\":[{\"symbol\":\"S" + Uri.UnescapeDataString(r.RequestUri.Query.Split('=')[1].Split('&')[0]) + "\"}]}"));
            lock (asked) asked.Add(r.RequestUri.AbsolutePath);
            return Task.FromResult(Json(ChartAt(7)));
        });
        var job = app.Services.GetRequiredService<PriceService>();
        await job.RunAsync(None);
        Assert.Equal(PriceService.PerTick, asked.Count);                                                           // 60 securities, 50 a tick
        await job.RunAsync(None);
        Assert.Equal(60, asked.Count);                                                                             // the second tick reaches the ones the first left
    }

    // ---- 13, 17: the locks

    /// <summary>Holds a lock in a transaction of its own while <paramref name="work"/> runs; the work must not finish until the lock is let go.</summary>
    private async Task<bool> WaitsForAsync(Func<NpgsqlConnection, NpgsqlTransaction, Task> take, Func<Task> work)
    {
        var (taken, release) = (new TaskCompletionSource(), new TaskCompletionSource());
        var pid = 0;
        var holder = app.Db.InTransactionAsync(async (conn, tx) => { await take(conn, tx); pid = conn.ProcessID; taken.SetResult(); await release.Task; }, None);
        await taken.Task;
        var running = work();
        var waited = await LockWait.BlockedByAsync(app.Db, pid, running);
        release.SetResult();
        await holder;
        await running;
        return waited;
    }

    [Fact]
    public async Task The_snapshot_job_takes_the_lock_of_the_depot()
    {
        FinanceApp.SkipIfMissing();
        await app.Db.ExecAsync("update bank_raw_reports set read_at = now() where read_at is null", None);
        var p = await PersonAsync();
        var depot = await DepotAsync(p);
        await StoreReportAsync(p, depot, Statement(DateOnly.FromDateTime(DateTime.Now), Holding(Bond, "SPERRE", ":93B::AGGR//UNIT/1,", ":90B::MRKT//ACTU/EUR1,")));
        Assert.True(await WaitsForAsync((conn, tx) => conn.ExecAsync(tx, AccountLock.Sql, None, depot), ReadAsync));
        Assert.Equal(1L, await app.Db.ScalarAsync<long>("select count(*) from depot_snapshots where user_id = $1", None, p.Id));
    }

    [Fact]
    public async Task Changing_the_currency_of_an_asset_waits_for_the_person_s_lock_like_a_valuation_does()
    {
        FinanceApp.SkipIfMissing();
        var p = await PersonAsync();
        var asset = (await p.OkAsync(p.Post("/api/assets", new { name = "Fahrrad Beispiel", kind = "vehicle", currency = "EUR" }))).GetProperty("id").GetGuid();
        Assert.True(await WaitsForAsync((conn, tx) => PersonLock.TakeAsync(conn, tx, p.Id, None), async () =>
            Assert.Equal(HttpStatusCode.OK, (await p.Put($"/api/assets/{asset}", new { name = "Fahrrad Beispiel", kind = "vehicle", currency = "USD" })).Status)));
    }

    // ---- 16: the dates and the cap

    [Fact]
    public async Task A_day_before_the_floor_is_refused_everywhere_a_person_states_one()
    {
        FinanceApp.SkipIfMissing();
        var p = await PersonAsync();
        var depot = await DepotAsync(p);
        await BuyAsync(p, depot, Etf, "Eins", 1m, 10m);
        var security = await SecurityIdAsync(p, Etf);
        var asset = (await p.OkAsync(p.Post("/api/assets", new { name = "Bild Beispiel", kind = "other", currency = "EUR" }))).GetProperty("id").GetGuid();
        Assert.Equal(HttpStatusCode.BadRequest, (await p.Post($"/api/securities/{security}/prices", new { day = "1999-12-31", price = 1m, currency = "EUR" })).Status);
        Assert.Equal(HttpStatusCode.BadRequest, (await p.Post($"/api/depots/{depot}/trades", new { type = "buy", day = "1999-12-31", quantity = 1m, currency = "EUR", isin = Etf })).Status);
        Assert.Equal(HttpStatusCode.BadRequest, (await p.Post($"/api/assets/{asset}/valuations", new { amount = 5m, valuedOn = "1999-12-31" })).Status);
        Assert.Equal(HttpStatusCode.BadRequest, (await p.Get("/api/wealth/history?from=0001-01-01")).Status);                  // it was centuries of days
        Assert.Equal(HttpStatusCode.BadRequest, (await p.Get($"/api/depots/{depot}/performance?from=1999-01-01")).Status);
        Assert.Equal(HttpStatusCode.OK, (await p.Get("/api/wealth/history?from=2000-01-01&step=month")).Status);
        Assert.Equal(HttpStatusCode.NoContent, (await p.Post($"/api/securities/{security}/prices", new { day = "2000-01-01", price = 1m, currency = "EUR" })).Status);
    }

    [Fact]
    public async Task A_person_can_type_only_so_many_prices_and_a_new_price_for_a_day_replaces_the_old_one()
    {
        FinanceApp.SkipIfMissing();
        var p = await PersonAsync();
        var depot = await DepotAsync(p);
        await BuyAsync(p, depot, Etf, "Eins", 1m, 10m);
        var security = await SecurityIdAsync(p, Etf);
        await app.Db.ExecAsync("insert into security_prices (user_id, security_id, day, source, price, currency) select $1, $2, date '1900-01-01' + g, 'manual', 1, 'EUR' from generate_series(0, $3 - 2) g", None, p.Id, security, SecurityStore.MaxManualPrices);
        await p.DoneAsync(p.Post($"/api/securities/{security}/prices", new { day = "2000-01-02", price = 1m, currency = "EUR" }));                // the cap is reached with this one
        var (status, body) = await p.Post($"/api/securities/{security}/prices", new { day = Today, price = 2m, currency = "EUR" });
        Assert.Equal((HttpStatusCode.Conflict, "security.too_many_prices"), (status, body.GetProperty("error").GetString()));
        Assert.Equal(HttpStatusCode.NoContent, (await p.Post($"/api/securities/{security}/prices", new { day = "2000-01-02", price = 3m, currency = "EUR" })).Status);       // a day that has one is a replacement
    }

    // ---- 15, 18: the defaults and the key

    [Fact]
    public async Task A_development_host_calls_neither_provider_until_a_person_switches_it_on()
    {
        FinanceApp.SkipIfMissing();
        await app.Db.ExecAsync("delete from instance_settings where key in ('rates.enabled', 'depot.price_source')", None);
        Assert.False(await app.Services.GetRequiredService<RatesConfig>().EnabledAsync(None));
        Assert.Equal(PriceSettings.None, await app.Services.GetRequiredService<PriceConfig>().SourceAsync(None));
    }

    [Fact]
    public async Task A_snapshot_cannot_name_the_report_of_another_person()
    {
        FinanceApp.SkipIfMissing();
        await app.Db.ExecAsync("update bank_raw_reports set read_at = now() where read_at is null", None);
        var (a, b) = (await PersonAsync(), await PersonAsync());
        var (depotA, depotB) = (await DepotAsync(a), await DepotAsync(b));
        await StoreReportAsync(b, depotB, "report of somebody else");
        var foreign = await app.Db.ScalarAsync<Guid>("select id from bank_raw_reports where user_id = $1", None, b.Id);
        await Assert.ThrowsAsync<PostgresException>(() => app.Db.ExecAsync("insert into depot_snapshots (id, user_id, account_id, as_of, report_id, captured_at) values (gen_random_uuid(), $1, $2, current_date, $3, now())", None, a.Id, depotA, foreign));
    }
}
