using System.Net;
using System.Text;
using System.Text.Json;
using Base.Data;
using Finance.Banks.FinTs;
using Finance.Depot;
using Microsoft.Extensions.DependencyInjection;

namespace Finance.Tests;

/// <summary>
/// The depot on a real PostgreSQL (ARCHITECTURE 15.4): the ledger with its oversell rule, the snapshot job from a stored report of the fake FinTS bank, a position with its price, the value that is never the
/// entered balance beside positions, the proposals from the giro bookings, the free price source against a fake that records every request (nothing but the ISIN, the symbol and two timestamps leaves), and
/// everything of Anna's as "not found" for Ben. All data is invented (SEC-06); nothing real is called.
/// </summary>
public class DepotApiTests : IClassFixture<FinanceApp>
{
    private readonly FinanceApp app;
    private DateOnly _day;

    public DepotApiTests(FinanceApp app)
    {
        this.app = app;
        _day = app.Stand(2026, 12, 15);
    }

    private static readonly CancellationToken None = CancellationToken.None;
    private const string Etf = "XS0000000017", Other = "XS0000000025";
    private string Today => _day.ToString("yyyy-MM-dd");
    private string Ago(int days) => _day.AddDays(-days).ToString("yyyy-MM-dd");

    private async Task<Person> PersonAsync() => await app.NewPersonAsync("d" + Guid.NewGuid().ToString("N")[..8]);
    private static string Text(JsonElement e, string name) => e.GetProperty(name).GetString()!;
    private static async Task<Guid> DepotAsync(Person p, string name = "Depot Beispiel") => (await p.OkAsync(p.Post("/api/accounts", new { name, kind = "depot", currency = "EUR" }))).GetProperty("id").GetGuid();

    private static object Buy(string day, decimal quantity, decimal? amount = null, string isin = Etf, decimal fees = 0m) =>
        new { type = "buy", day, quantity, amount, fees, currency = "EUR", isin, name = "Beispiel-ETF" };

    private async Task<JsonElement> DetailAsync(Person p, Guid depot) => await p.OkAsync(p.Get($"/api/depots/{depot}?currency=EUR"));

    // ---- the ledger

    [Fact]
    public async Task A_trade_makes_its_security_and_a_sale_beyond_the_pieces_is_refused_on_any_day()
    {
        FinanceApp.SkipIfMissing();
        var p = await PersonAsync();
        var depot = await DepotAsync(p);
        var buy = await p.OkAsync(p.Post($"/api/depots/{depot}/trades", Buy(Ago(30), 10m, 1000m)));
        Assert.Equal(("10", "1000", "manual"), (Text(buy, "quantity"), Text(buy, "amount"), Text(buy, "source")));
        var securities = (await p.OkAsync(p.Get("/api/securities"))).GetProperty("items");
        Assert.Equal((Etf, "Beispiel-ETF"), (Text(securities[0], "isin"), Text(securities[0], "name")));
        // the same ISIN finds the same security
        await p.OkAsync(p.Post($"/api/depots/{depot}/trades", Buy(Ago(20), 5m, 600m)));
        Assert.Equal(1, (await p.OkAsync(p.Get("/api/securities"))).GetProperty("items").GetArrayLength());

        var (status, body) = await p.Post($"/api/depots/{depot}/trades", new { type = "sell", day = Ago(10), quantity = 16m, amount = 1500m, currency = "EUR", isin = Etf });
        Assert.Equal((HttpStatusCode.Conflict, "depot.oversell"), (status, body.GetProperty("error").GetString()));
        var sale = await p.OkAsync(p.Post($"/api/depots/{depot}/trades", new { type = "sell", day = Ago(10), quantity = 15m, amount = 1500m, currency = "EUR", isin = Etf }));
        // taking out the first buy would leave the sale without its pieces: refused, and nothing changed
        var first = (await p.OkAsync(p.Get($"/api/depots/{depot}/trades"))).GetProperty("items").EnumerateArray().Single(t => Text(t, "day") == Ago(30)).GetProperty("id").GetGuid();
        Assert.Equal(HttpStatusCode.Conflict, (await p.Delete($"/api/depots/{depot}/trades/{first}")).Status);
        Assert.Equal(3, (await p.OkAsync(p.Get($"/api/depots/{depot}/trades"))).GetProperty("items").GetArrayLength());
        Assert.Equal(HttpStatusCode.NoContent, (await p.Delete($"/api/depots/{depot}/trades/{sale.GetProperty("id").GetGuid()}")).Status);
        Assert.Equal(1, await app.Db.ScalarAsync<long>("select count(*) from app_audit where user_id = $1 and action = 'depot.trade_deleted'", None, p.Id));
    }

    [Fact]
    public async Task Two_sales_at_once_never_take_a_position_below_zero()
    {
        FinanceApp.SkipIfMissing();
        var p = await PersonAsync();
        var depot = await DepotAsync(p);
        await p.OkAsync(p.Post($"/api/depots/{depot}/trades", Buy(Ago(30), 10m, 100m)));
        var sells = await Task.WhenAll(Enumerable.Range(0, 2).Select(_ => p.Post($"/api/depots/{depot}/trades", new { type = "sell", day = Ago(5), quantity = 6m, amount = 60m, currency = "EUR", isin = Etf })));
        Assert.Equal([HttpStatusCode.OK, HttpStatusCode.Conflict], sells.Select(s => s.Status).Order());              // the account lock serialises them: one wins
    }

    [Fact]
    public async Task A_trade_is_checked_by_its_type_and_only_a_depot_takes_one()
    {
        FinanceApp.SkipIfMissing();
        var p = await PersonAsync();
        var depot = await DepotAsync(p);
        var giro = await p.AccountAsync();
        Assert.Equal(HttpStatusCode.NotFound, (await p.Post($"/api/depots/{giro}/trades", Buy(Ago(5), 1m, 1m))).Status);                       // a current account is no depot
        foreach (var bad in new object[]
        {
            new { type = "buy", day = Ago(5), quantity = 1m, currency = "EUR", isin = "XS0000000018" },                                         // a wrong check digit
            new { type = "buy", day = Ago(5), quantity = 0m, currency = "EUR", isin = Etf },
            new { type = "buy", day = "2999-01-01", quantity = 1m, currency = "EUR", isin = Etf },
            new { type = "buy", day = Ago(5), currency = "EUR", isin = Etf },                                                                   // no quantity
            new { type = "buy", day = Ago(5), quantity = 1m, currency = "EUR" },                                                                // no security
            new { type = "dividend", day = Ago(5), currency = "EUR", isin = Etf },                                                              // no amount
            new { type = "deposit", day = Ago(5), amount = 10m, currency = "EUR", isin = Etf },                                                 // a deposit names no security
            new { type = "buy", day = Ago(5), quantity = 1m, amount = 1.005m, currency = "EUR", isin = Etf },                                   // Money refuses, never rounds
            new { type = "gift", day = Ago(5), quantity = 1m, currency = "EUR", isin = Etf },
        }) Assert.Equal(HttpStatusCode.BadRequest, (await p.Post($"/api/depots/{depot}/trades", bad)).Status);
        Assert.Equal(HttpStatusCode.OK, (await p.Post($"/api/depots/{depot}/trades", new { type = "deposit", day = Ago(5), amount = 100m, currency = "EUR" })).Status);
        Assert.Equal(HttpStatusCode.OK, (await p.Post($"/api/depots/{depot}/trades", new { type = "buy", day = Ago(5), quantity = 0.125m, currency = "EUR", isin = Etf })).Status);   // a buy without a price or value: allowed, its cost is unknown
    }

    // ---- positions, prices and the net worth

    [Fact]
    public async Task A_position_with_a_manual_price_has_a_value_and_a_gain_and_one_without_says_so()
    {
        FinanceApp.SkipIfMissing();
        await app.Db.ExecAsync("delete from fx_rates", None);
        var p = await PersonAsync();
        var depot = await DepotAsync(p);
        await p.OkAsync(p.Post($"/api/depots/{depot}/trades", Buy(Ago(30), 10m, 1000m, fees: 10m)));
        var unpriced = await DetailAsync(p, depot);
        var position = unpriced.GetProperty("positions")[0];
        Assert.Equal(("10", "101"), (Text(position, "quantity"), Text(position, "costPrice")));                          // (1000 + 10) / 10
        Assert.False(position.TryGetProperty("price", out _));
        Assert.False(unpriced.GetProperty("value").GetProperty("complete").GetBoolean());                                // the value names what it leaves out
        Assert.Single(unpriced.GetProperty("value").GetProperty("missing").EnumerateObject());

        var security = (await p.OkAsync(p.Get("/api/securities"))).GetProperty("items")[0].GetProperty("id").GetGuid();
        await p.DoneAsync(p.Post($"/api/securities/{security}/prices", new { day = Ago(1), price = 120.5m, currency = "EUR" }));
        var priced = (await DetailAsync(p, depot)).GetProperty("positions")[0];
        Assert.Equal(("1205", "195", "manual"), (Text(priced, "value"), Text(priced, "gain"), Text(priced.GetProperty("price"), "source")));
        Assert.False(priced.GetProperty("price").GetProperty("stale").GetBoolean());
        Assert.Equal(HttpStatusCode.BadRequest, (await p.Post($"/api/securities/{security}/prices", new { day = Ago(1), price = 0m, currency = "EUR" })).Status);
        Assert.Equal(HttpStatusCode.BadRequest, (await p.Post($"/api/securities/{security}/prices", new { day = Ago(1), price = 1m, currency = "eur" })).Status);
    }

    [Fact]
    public async Task A_price_of_three_weeks_ago_counts_on_in_every_reader_and_says_its_day()
    {
        FinanceApp.SkipIfMissing();
        await app.Db.ExecAsync("delete from fx_rates", None);
        var p = await PersonAsync();
        var depot = await DepotAsync(p);
        await p.OkAsync(p.Post($"/api/depots/{depot}/trades", Buy(Ago(40), 10m, 1000m)));
        var security = (await p.OkAsync(p.Get("/api/securities"))).GetProperty("items")[0].GetProperty("id").GetGuid();
        await p.DoneAsync(p.Post($"/api/securities/{security}/prices", new { day = Ago(21), price = 120m, currency = "EUR" }));

        var today = await p.OkAsync(p.Get("/api/wealth?currency=EUR"));
        Assert.Equal(("1200", true, Ago(21)), (Text(today.GetProperty("total"), "amount"), today.GetProperty("total").GetProperty("complete").GetBoolean(), Text(today, "priceOf")));
        Assert.Equal(Ago(21), Text((await p.OkAsync(p.Get("/api/depots?currency=EUR"))).GetProperty("items")[0], "priceOf"));
        var position = (await DetailAsync(p, depot)).GetProperty("positions")[0];
        Assert.Equal((true, Ago(21)), (position.GetProperty("price").GetProperty("stale").GetBoolean(), Text(position.GetProperty("price"), "day")));
        var points = (await p.OkAsync(p.Get($"/api/wealth/history?from={Ago(30)}&step=day"))).GetProperty("points").EnumerateArray().ToDictionary(x => Text(x, "day"));
        Assert.Equal("1200", Text(points[Ago(2)], "total"));
    }

    [Fact]
    public async Task The_depot_is_valued_by_its_positions_and_never_also_by_the_entered_balance()
    {
        FinanceApp.SkipIfMissing();
        await app.Db.ExecAsync("delete from fx_rates", None);
        var p = await PersonAsync();
        var depot = await DepotAsync(p);
        await p.OkAsync(p.Post($"/api/accounts/{depot}/balances", new { amount = 5000m, currency = "EUR", asOf = Today }));
        var byHand = (await p.OkAsync(p.Get("/api/wealth?currency=EUR")));
        Assert.Equal("5000", Text(byHand.GetProperty("total"), "amount"));                                                // a depot kept by hand: its entered balance
        Assert.Equal("depots", Text(byHand.GetProperty("parts")[0], "group"));

        await p.OkAsync(p.Post($"/api/depots/{depot}/trades", Buy(Ago(30), 10m, 1000m)));
        var security = (await p.OkAsync(p.Get("/api/securities"))).GetProperty("items")[0].GetProperty("id").GetGuid();
        var unpriced = (await p.OkAsync(p.Get("/api/wealth?currency=EUR"))).GetProperty("total");
        Assert.Equal(("0", false), (Text(unpriced, "amount"), unpriced.GetProperty("complete").GetBoolean()));              // positions beat the balance, and the missing price is named: never 5000 + anything
        await p.DoneAsync(p.Post($"/api/securities/{security}/prices", new { day = Today, price = 120m, currency = "EUR" }));
        var priced = (await p.OkAsync(p.Get("/api/wealth?currency=EUR"))).GetProperty("total");
        Assert.Equal(("1200", true), (Text(priced, "amount"), priced.GetProperty("complete").GetBoolean()));
        var listed = (await p.OkAsync(p.Get("/api/depots?currency=EUR"))).GetProperty("items")[0];
        Assert.Equal(("1200", false), (Text(listed.GetProperty("value"), "amount"), listed.GetProperty("fromBalance").GetBoolean()));
    }

    // ---- the snapshot job

    private async Task ReadAsync() => await app.Services.GetRequiredService<DepotService>().ReadReportsAsync(None);

    private async Task StoreReportAsync(Person p, Guid depot, string body) => await app.Services.GetRequiredService<FinTsStore>().AddRawReportAsync(p.Id, depot, body, None);

    [Fact]
    public async Task A_report_of_the_bank_becomes_a_snapshot_a_position_and_a_bank_price_once()
    {
        FinanceApp.SkipIfMissing();
        await app.Db.ExecAsync("update bank_raw_reports set read_at = now() where read_at is null", None);
        var p = await PersonAsync();
        var depot = await DepotAsync(p);
        await StoreReportAsync(p, depot, FakeFinTsBank.Mt535(_day.AddDays(-1)));
        await ReadAsync();
        var view = await DetailAsync(p, depot);
        var position = view.GetProperty("positions")[0];
        Assert.Equal(("12.5", "bank", "DE000EXMPL01"), (Text(position, "quantity"), Text(position.GetProperty("price"), "source"), Text(position, "isin")));
        Assert.Equal("250", Text(position, "value"));
        Assert.False(position.TryGetProperty("costPrice", out _));                                                     // the fake report names no cost in the shape the parser reads: unknown, never 0 and never the price
        Assert.Equal("12.5", Text(position, "unexplained"));                                         // nothing in the ledger explains it
        Assert.Equal(1L, await app.Db.ScalarAsync<long>("select count(*) from depot_snapshots where user_id = $1", None, p.Id));
        Assert.Equal(1L, await app.Db.ScalarAsync<long>("select count(*) from bank_raw_reports where user_id = $1 and read_at is not null", None, p.Id));
        await ReadAsync();                                                                                             // nothing unread: nothing changes
        Assert.Equal(1L, await app.Db.ScalarAsync<long>("select count(*) from depot_snapshots where user_id = $1", None, p.Id));
        // "Kaufdatum und Preis eintragen": a buy that explains the part; the position stays the bank's figure
        var held = (await p.OkAsync(p.Get("/api/securities"))).GetProperty("items")[0].GetProperty("id").GetGuid();        // the bank's ISIN is trusted by its shape; a person's entry is held to the check digit
        await p.OkAsync(p.Post($"/api/depots/{depot}/trades", new { type = "buy", day = Ago(60), quantity = 12.5m, amount = 1500m, currency = "EUR", securityId = held }));
        Assert.Equal("0", Text((await DetailAsync(p, depot)).GetProperty("positions")[0], "unexplained"));
    }

    [Fact]
    public async Task A_holding_without_an_identifier_is_counted_and_an_unreadable_report_is_marked_read_and_never_retried()
    {
        FinanceApp.SkipIfMissing();
        await app.Db.ExecAsync("update bank_raw_reports set read_at = now() where read_at is null", None);
        var p = await PersonAsync();
        var depot = await DepotAsync(p);
        var noIdentifier = string.Join("\r\n", ":16R:GENL", ":28E:1/ONLY", ":98A::STAT//20260101", ":16S:GENL", ":16R:FIN", ":35B:NICHTS", "NAME OHNE KENNUNG", ":93B::AGGR//UNIT/3,", ":16S:FIN");
        await StoreReportAsync(p, depot, noIdentifier);
        await StoreReportAsync(p, depot, "this is not a statement at all");
        await ReadAsync();
        Assert.Equal(0, (await DetailAsync(p, depot)).GetProperty("positions").GetArrayLength());                       // dropped from the position, counted in the run
        Assert.Equal(2L, await app.Db.ScalarAsync<long>("select count(*) from bank_raw_reports where user_id = $1 and read_at is not null", None, p.Id));
        Assert.Equal(0L, await app.Db.ScalarAsync<long>("select count(*) from bank_raw_reports where user_id = $1 and read_at is null", None, p.Id));
    }

    [Fact]
    public async Task A_holding_the_bank_names_without_a_number_or_a_quantity_is_shown_counted_and_named_by_the_value_it_is_missing_from()
    {
        FinanceApp.SkipIfMissing();
        await app.Db.ExecAsync("update bank_raw_reports set read_at = now() where read_at is null", None);
        var p = await PersonAsync();
        var depot = await DepotAsync(p);
        static string Block(params string[] fields) => string.Join("\r\n", [":16R:FIN", .. fields, ":16S:FIN"]);
        string Report(params string[] blocks) => string.Join("\r\n", [":16R:GENL", ":28E:1/ONLY", ":98A::STAT//20260101", ":16S:GENL", .. blocks]);
        var known = Block(":35B:ISIN DE000EXMPL01", "FONDS BEISPIEL", ":93B::AGGR//UNIT/10,", ":90B::MRKT//ACTU/EUR20,", ":19A::HOLD//EUR200,");
        await StoreReportAsync(p, depot, Report(known,
            Block(":35B:SPARBRIEF BEISPIEL", ":93B::AGGR//UNIT/3,", ":19A::HOLD//EUR300,"),                             // no ISIN and no WKN
            Block(":35B:ISIN DE000EXMPL09", "ANLEIHE BEISPIEL", ":19A::HOLD//EUR50,"),                                   // no quantity
            Block(":93B::AGGR//UNIT/1,"),                                                                              // not even a name
            Block(":35B:ISIN DE000EXMPL17", "VERKAUFT BEISPIEL", ":93B::AGGR//UNIT/0,")));                               // the bank holds none of it: nothing is missing
        await ReadAsync();
        var view = await DetailAsync(p, depot);
        Assert.Equal(1, view.GetProperty("positions").GetArrayLength());
        var apart = view.GetProperty("unassigned").EnumerateArray().ToList();
        Assert.Equal(["", "ANLEIHE BEISPIEL", "SPARBRIEF BEISPIEL"], apart.Select(u => Text(u, "name")));
        Assert.Equal(("3", "300", "EUR"), (Text(apart[2], "quantity"), Text(apart[2], "value"), Text(apart[2], "valueCurrency")));
        Assert.False(apart[1].TryGetProperty("quantity", out _));                                                      // unknown, never 0
        var value = view.GetProperty("value");
        Assert.Equal(("200", false), (Text(value, "amount"), value.GetProperty("complete").GetBoolean()));
        Assert.Equal(["unassigned:Anleihe Beispiel", "unassigned:Sparbrief Beispiel", "unnamed:"], value.GetProperty("missing").EnumerateObject().Select(m => m.Name).Order(StringComparer.Ordinal));
        var page = await (await p.RawGetAsync($"/wealth/depots/{depot}", withCookie: true)).Content.ReadAsStringAsync(None);
        Assert.Contains("Sparbrief Beispiel", page);

        await StoreReportAsync(p, depot, Report(known));                                                               // the next report assigns everything
        await ReadAsync();
        view = await DetailAsync(p, depot);
        Assert.Equal((0, true), (view.GetProperty("unassigned").GetArrayLength(), view.GetProperty("value").GetProperty("complete").GetBoolean()));
    }

    // on 1 January the page's window "since the start of the year" is one day: it says what is missing then too
    [Theory]
    [InlineData(2026, 12, 15)]
    [InlineData(2027, 1, 1)]
    public async Task Pieces_without_a_purchase_give_no_money_weighted_figure_and_the_page_names_them(int year, int month, int day)
    {
        FinanceApp.SkipIfMissing();
        _day = app.Stand(year, month, day);
        await app.Db.ExecAsync("update bank_raw_reports set read_at = now() where read_at is null", None);
        var p = await PersonAsync();
        var depot = await DepotAsync(p);
        await StoreReportAsync(p, depot, FakeFinTsBank.Mt535(_day.AddDays(-10)));      // the bank holds 12.5 pieces
        await ReadAsync();
        await app.Db.ExecAsync("update depot_snapshots set as_of = $2 where user_id = $1", None, p.Id, _day.AddDays(-10));
        var window = $"/api/depots/{depot}/performance?from={Ago(40)}&to={Today}";
        var result = await p.OkAsync(p.Get(window));
        Assert.Equal("performance.purchases", Text(result, "reason"));
        Assert.False(result.TryGetProperty("mwr", out _));
        Assert.Equal(12.5m, result.GetProperty("missing")[0].GetProperty("pieces").GetDecimal());
        var page = await (await p.RawGetAsync($"/wealth/depots/{depot}", withCookie: true)).Content.ReadAsStringAsync(None);
        Assert.Contains("Kauf von 12,5 Stück", page);
    }

    [Fact]
    public async Task A_row_of_a_position_names_its_pieces_and_folds_open_to_the_rest()
    {
        FinanceApp.SkipIfMissing();
        await app.Db.ExecAsync("update bank_raw_reports set read_at = now() where read_at is null", None);
        var p = await PersonAsync();
        var depot = await DepotAsync(p);
        await StoreReportAsync(p, depot, FakeFinTsBank.Mt535(_day.AddDays(-1)));
        await ReadAsync();
        var page = await (await p.RawGetAsync($"/wealth/depots/{depot}", withCookie: true)).Content.ReadAsStringAsync(None);
        page = System.Net.WebUtility.HtmlDecode(page);
        foreach (var word in new[] { "12,5 Stück", "ISIN", "Kurs vom" }) Assert.Contains(word, page);
    }

    // ---- the name as it is shown

    [Fact]
    public async Task The_banks_number_in_front_of_a_name_is_shown_nowhere_and_stays_stored()
    {
        FinanceApp.SkipIfMissing();
        var p = await PersonAsync();
        var depot = await DepotAsync(p);
        await p.OkAsync(p.Post($"/api/depots/{depot}/trades", new { type = "buy", day = Ago(10), quantity = 2m, amount = 100m, currency = "EUR", isin = Etf, name = "/DE/A0ABCD BEISPIELFONDS WELT" }));
        Assert.Equal(["price:Beispielfonds Welt"], (await DetailAsync(p, depot)).GetProperty("value").GetProperty("missing").EnumerateObject().Select(m => m.Name));
        foreach (var url in new[] { "/wealth", $"/wealth/depots/{depot}", $"/wealth/depots/{depot}/trades/new" })
        {
            var page = await (await p.RawGetAsync(url, withCookie: true)).Content.ReadAsStringAsync(None);
            Assert.Contains("Beispielfonds Welt", page);
            Assert.DoesNotContain("A0ABCD", page);
        }
        Assert.Equal("/DE/A0ABCD BEISPIELFONDS WELT", Text((await p.OkAsync(p.Get("/api/securities"))).GetProperty("items")[0], "name"));
    }

    // ---- proposals from the giro bookings

    [Fact]
    public async Task A_booking_with_an_isin_is_a_proposal_that_becomes_one_trade_only_on_a_yes_and_can_be_dismissed()
    {
        FinanceApp.SkipIfMissing();
        var p = await PersonAsync();
        var (depot, giro) = (await DepotAsync(p), await p.AccountAsync("Giro"));
        await p.OkAsync(p.Post($"/api/depots/{depot}/trades", Buy(Ago(90), 1m, 10m)));                                   // makes the security by its ISIN
        var buy = (await p.OkAsync(p.Post("/api/bookings", new { accountId = giro, day = Ago(20), amount = -500m, currency = "EUR", counterparty = "Bank Beispiel", purpose = $"Wertpapierkauf ISIN {Etf} Ausfuehrung" }))).GetProperty("id").GetGuid();
        var noise = (await p.OkAsync(p.Post("/api/bookings", new { accountId = giro, day = Ago(19), amount = -5m, currency = "EUR", counterparty = "Bäckerei Beispiel", purpose = "Brötchen" }))).GetProperty("id").GetGuid();
        var other = (await p.OkAsync(p.Post("/api/bookings", new { accountId = giro, day = Ago(18), amount = -70m, currency = "EUR", counterparty = "Bank Beispiel", purpose = $"Kauf ISIN {Other}" }))).GetProperty("id").GetGuid();
        var proposals = (await p.OkAsync(p.Get($"/api/depots/{depot}/proposals"))).GetProperty("items").EnumerateArray().ToList();
        Assert.Equal([buy], proposals.Select(x => x.GetProperty("bookingId").GetGuid()));                                // the other ISIN is no security of the person: nothing by itself
        Assert.Equal(("500", false), (Text(proposals[0], "gross"), proposals[0].GetProperty("confident").GetBoolean()));
        Assert.False(proposals[0].TryGetProperty("quantity", out _));                                                    // no price that day: the pieces are typed
        Assert.Equal(1, (await p.OkAsync(p.Get($"/api/depots/{depot}/trades"))).GetProperty("items").GetArrayLength());   // nothing happened by itself

        Assert.Equal(HttpStatusCode.BadRequest, (await p.Post($"/api/depots/{depot}/proposals/accept", new { items = new[] { new { bookingId = buy } } })).Status);     // no quantity
        // one of the chosen is no proposal: none of them is made
        Assert.Equal(HttpStatusCode.NotFound, (await p.Post($"/api/depots/{depot}/proposals/accept", new { items = new[] { new { bookingId = buy, quantity = 4m }, new { bookingId = Guid.NewGuid(), quantity = 1m } } })).Status);
        Assert.Equal(0, await app.Db.ScalarAsync<long>("select count(*) from depot_trades where user_id = $1 and source = 'booking'", CancellationToken.None, p.Id));
        var accepted = await p.OkAsync(p.Post($"/api/depots/{depot}/proposals/accept", new { items = new[] { new { bookingId = buy, quantity = 4m } } }));
        Assert.Equal(1, accepted.GetProperty("made").GetInt32());
        var trades = (await p.OkAsync(p.Get($"/api/depots/{depot}/trades"))).GetProperty("items").EnumerateArray().ToList();
        var made = trades.Single(t => Text(t, "source") == "booking");
        Assert.Equal((buy, "500", "4"), (made.GetProperty("bookingId").GetGuid(), Text(made, "amount"), Text(made, "quantity")));
        Assert.Empty((await p.OkAsync(p.Get($"/api/depots/{depot}/proposals"))).GetProperty("items").EnumerateArray());   // one trade per booking: it is not proposed again
        Assert.Equal(HttpStatusCode.NotFound, (await p.Post($"/api/depots/{depot}/proposals/accept", new { items = new[] { new { bookingId = buy, quantity = 4m } } })).Status);

        await p.OkAsync(p.Post($"/api/depots/{depot}/trades", Buy(Ago(60), 1m, 10m, isin: Other)));
        Assert.Equal(1, (await p.OkAsync(p.Get($"/api/depots/{depot}/proposals"))).GetProperty("items").GetArrayLength());
        Assert.Equal(HttpStatusCode.NoContent, (await p.Post($"/api/depots/{depot}/proposals/dismiss", new { bookingIds = new[] { other } })).Status);
        Assert.Empty((await p.OkAsync(p.Get($"/api/depots/{depot}/proposals"))).GetProperty("items").EnumerateArray());   // "Kein Wertpapierkauf"
        _ = noise;
    }

    // ---- the price source

    /// <summary>The price source is off by default in development (a plain development stack never calls the real one): the tests that fetch switch it on, and the fake answers.</summary>
    private async Task YahooOnAsync() => await app.Anna.Put("/api/instance-settings/depot.price_source", new { value = "yahoo" });

    private static HttpResponseMessage Json(string json) => new(HttpStatusCode.OK) { Content = new StringContent(json, Encoding.UTF8, "application/json") };

    private string ChartFor(string currency) =>
        "{\"chart\":{\"result\":[{\"meta\":{\"currency\":\"" + currency + "\"},\"timestamp\":[" + string.Join(",", Enumerable.Range(1, 3).Select(i => new DateTimeOffset(_day.AddDays(-i).ToDateTime(TimeOnly.MinValue), TimeSpan.Zero).ToUnixTimeSeconds())) + "],\"indicators\":{\"quote\":[{\"close\":[101,102,103]}]}}]}}";

    [Fact]
    public async Task The_price_fetch_finds_the_symbol_by_the_isin_and_sends_nothing_but_the_isin_the_symbol_and_two_timestamps()
    {
        FinanceApp.SkipIfMissing();
        await YahooOnAsync();
        app.Logos.Reset();
        var p = await PersonAsync();
        var depot = await DepotAsync(p);
        await p.OkAsync(p.Post($"/api/depots/{depot}/trades", Buy(Ago(10), 7m, 700m)));
        app.Logos.AnswerAll(r => Task.FromResult(r.RequestUri!.AbsolutePath.StartsWith("/v1/finance/search") ? Json("{\"quotes\":[{\"symbol\":\"BSPL.AS\"}]}") : Json(ChartFor("GBp"))));
        var done = await p.OkAsync(p.Post("/api/depots/prices/refresh"));
        Assert.Equal(1, done.GetProperty("asked").GetInt32());
        Assert.Equal(2, app.Logos.Seen.Count);
        Assert.Matches(@"^GET https://query1\.finance\.yahoo\.com/v1/finance/search\?q=XS0000000017&quotesCount=1 \| User-Agent=Finanzen; Accept=application/json \| body=none$", app.Logos.Seen[0]);
        Assert.Matches(@"^GET https://query1\.finance\.yahoo\.com/v8/finance/chart/BSPL\.AS\?period1=\d+&period2=\d+&interval=1d&events=split \| User-Agent=Finanzen; Accept=application/json \| body=none$", app.Logos.Seen[1]);
        Assert.All(app.Logos.Seen, line => { Assert.DoesNotContain("700", line); Assert.DoesNotContain("Beispiel", line); Assert.DoesNotContain(p.Id.ToString(), line); Assert.DoesNotContain("Cookie", line); });
        var security = (await p.OkAsync(p.Get("/api/securities"))).GetProperty("items")[0];
        Assert.Equal("BSPL.AS", Text(security, "priceSymbol"));
        var position = (await DetailAsync(p, depot)).GetProperty("positions")[0];
        Assert.Equal(("market", "1.01"), (Text(position.GetProperty("price"), "source"), Text(position.GetProperty("price"), "price") is var s ? s : ""));       // 101 pence is 1.01 pounds
        Assert.Equal("GBP", Text(position.GetProperty("price"), "currency"));

        // the symbol is kept: a second refresh asks only for the chart, from the newest day less five
        app.Logos.Reset();
        app.Logos.AnswerAll(_ => Task.FromResult(Json(ChartFor("GBp"))));
        await p.OkAsync(p.Post("/api/depots/prices/refresh"));
        Assert.Single(app.Logos.Seen);
        Assert.Contains("/v8/finance/chart/BSPL.AS", app.Logos.Seen[0]);
    }

    [Fact]
    public async Task A_source_that_does_not_know_the_isin_leaves_a_code_on_the_security_and_a_switched_off_person_asks_nothing()
    {
        FinanceApp.SkipIfMissing();
        await YahooOnAsync();
        app.Logos.Reset();
        var p = await PersonAsync();
        var depot = await DepotAsync(p);
        await p.OkAsync(p.Post($"/api/depots/{depot}/trades", Buy(Ago(10), 1m, 10m)));
        app.Logos.AnswerAll(_ => Task.FromResult(Json("{\"quotes\":[]}")));
        await p.OkAsync(p.Post("/api/depots/prices/refresh"));
        Assert.Equal("prices.not_found", Text((await p.OkAsync(p.Get("/api/securities"))).GetProperty("items")[0], "priceError"));
        Assert.Equal("prices.not_found", Text((await DetailAsync(p, depot)).GetProperty("positions")[0], "priceError"));      // shown beside the holding, never an exception text

        Assert.Equal(HttpStatusCode.NoContent, (await p.Put("/api/settings/depot.prices", new { value = false })).Status);
        app.Logos.Reset();
        var (status, body) = await p.Post("/api/depots/prices/refresh");
        Assert.Equal((HttpStatusCode.BadRequest, "prices.source_off"), (status, body.GetProperty("error").GetString()));
        Assert.Empty(app.Logos.Seen);
    }

    [Fact]
    public async Task A_price_source_that_refuses_is_unreachable_and_a_redirect_is_not_followed()
    {
        FinanceApp.SkipIfMissing();
        await YahooOnAsync();
        var p = await PersonAsync();
        var depot = await DepotAsync(p);
        await p.OkAsync(p.Post($"/api/depots/{depot}/trades", Buy(Ago(10), 1m, 10m)));
        app.Logos.Reset();
        app.Logos.AnswerAll(_ => Task.FromResult(new HttpResponseMessage(HttpStatusCode.Redirect) { Headers = { Location = new Uri("https://elsewhere.example.com/") } }));
        await p.OkAsync(p.Post("/api/depots/prices/refresh"));
        Assert.Single(app.Logos.Seen);
        Assert.Equal("prices.unreachable", Text((await p.OkAsync(p.Get("/api/securities"))).GetProperty("items")[0], "priceError"));
    }

    [Fact]
    public async Task A_security_that_is_named_cannot_be_deleted_and_a_corrected_symbol_is_checked()
    {
        FinanceApp.SkipIfMissing();
        var p = await PersonAsync();
        var depot = await DepotAsync(p);
        await p.OkAsync(p.Post($"/api/depots/{depot}/trades", Buy(Ago(10), 1m, 10m)));
        var id = (await p.OkAsync(p.Get("/api/securities"))).GetProperty("items")[0].GetProperty("id").GetGuid();
        Assert.Equal(HttpStatusCode.Conflict, (await p.Delete($"/api/securities/{id}")).Status);
        Assert.Equal(HttpStatusCode.BadRequest, (await p.Put($"/api/securities/{id}", new { name = "X", priceSymbol = "../../x" })).Status);
        Assert.Equal("IWDA.AS", Text(await p.OkAsync(p.Put($"/api/securities/{id}", new { name = "Welt-ETF", priceSymbol = "IWDA.AS" })), "priceSymbol"));
        var tradeId = (await p.OkAsync(p.Get($"/api/depots/{depot}/trades"))).GetProperty("items")[0].GetProperty("id").GetGuid();
        await p.DoneAsync(p.Delete($"/api/depots/{depot}/trades/{tradeId}"));
        Assert.Equal(HttpStatusCode.NoContent, (await p.Delete($"/api/securities/{id}")).Status);                        // nothing names it any more
    }

    // ---- the performance

    [Fact]
    public async Task The_performance_is_a_figure_or_null_with_a_reason_never_a_percentage_from_half_the_data()
    {
        FinanceApp.SkipIfMissing();
        await app.Db.ExecAsync("delete from fx_rates", None);
        var p = await PersonAsync();
        var depot = await DepotAsync(p);
        await p.OkAsync(p.Post($"/api/depots/{depot}/trades", Buy(Ago(60), 10m, 1000m)));
        var security = (await p.OkAsync(p.Get("/api/securities"))).GetProperty("items")[0].GetProperty("id").GetGuid();
        var unpriced = await p.OkAsync(p.Get($"/api/depots/{depot}/performance?from={Ago(40)}&to={Today}"));
        Assert.Equal("performance.incomplete", Text(unpriced, "reason"));
        Assert.False(unpriced.TryGetProperty("twr", out _));
        await p.DoneAsync(p.Post($"/api/securities/{security}/prices", new { day = Ago(41), price = 100m, currency = "EUR" }));
        await p.DoneAsync(p.Post($"/api/securities/{security}/prices", new { day = Today, price = 110m, currency = "EUR" }));
        var priced = await p.OkAsync(p.Get($"/api/depots/{depot}/performance?from={Ago(40)}&to={Today}"));
        Assert.Equal("0.1", Text(priced, "twr"));
        Assert.True(priced.TryGetProperty("mwr", out _));
        Assert.Equal(HttpStatusCode.BadRequest, (await p.Get($"/api/depots/{depot}/performance?from={Today}&to={Ago(3)}")).Status);
    }

    // ---- Anna's and Ben's

    [Fact]
    public async Task Ben_gets_not_found_for_everything_of_Anna_s_depot_and_sees_none_of_her_securities()
    {
        FinanceApp.SkipIfMissing();
        var (anna, ben) = (await PersonAsync(), await PersonAsync());
        var depot = await DepotAsync(anna);
        var trade = (await anna.OkAsync(anna.Post($"/api/depots/{depot}/trades", Buy(Ago(10), 1m, 10m)))).GetProperty("id").GetGuid();
        var security = (await anna.OkAsync(anna.Get("/api/securities"))).GetProperty("items")[0].GetProperty("id").GetGuid();
        var bensDepot = await DepotAsync(ben);
        foreach (var (status, _) in new[]
        {
            await ben.Get($"/api/depots/{depot}"), await ben.Get($"/api/depots/{depot}/trades"), await ben.Post($"/api/depots/{depot}/trades", Buy(Ago(5), 1m, 1m)),
            await ben.Put($"/api/depots/{depot}/trades/{trade}", Buy(Ago(5), 1m, 1m)), await ben.Delete($"/api/depots/{depot}/trades/{trade}"),
            await ben.Put($"/api/depots/{bensDepot}/trades/{trade}", Buy(Ago(5), 1m, 1m)),                                       // her trade through his depot
            await ben.Get($"/api/depots/{depot}/proposals"), await ben.Post($"/api/depots/{depot}/proposals/accept", new { items = new[] { new { bookingId = Guid.NewGuid(), quantity = 1m } } }),
            await ben.Post($"/api/depots/{depot}/proposals/dismiss", new { bookingIds = new[] { Guid.NewGuid() } }), await ben.Get($"/api/depots/{depot}/performance"),
            await ben.Put($"/api/securities/{security}", new { name = "x" }), await ben.Delete($"/api/securities/{security}"), await ben.Post($"/api/securities/{security}/prices", new { day = Ago(1), price = 1m, currency = "EUR" }),
            await ben.Post($"/api/depots/{bensDepot}/trades", new { securityId = security, type = "buy", day = Ago(5), quantity = 1m, currency = "EUR" }),            // her security in his trade: the composite key
        }) Assert.Equal(HttpStatusCode.NotFound, status);
        Assert.Empty((await ben.OkAsync(ben.Get("/api/securities"))).GetProperty("items").EnumerateArray());
        Assert.Single((await ben.OkAsync(ben.Get("/api/depots"))).GetProperty("items").EnumerateArray());
        Assert.Equal(1L, await app.Db.ScalarAsync<long>("select count(*) from depot_trades where user_id = $1", None, anna.Id));
    }
}
