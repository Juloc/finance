using System.Globalization;
using System.Net;
using System.Text.Json;
using Base.Data;
using Finance.Budgets;
using Finance.Expected;
using Finance.Forecast;
using Finance.Rates;
using Microsoft.Extensions.DependencyInjection;
using Finance.Start;

namespace Finance.Tests;

/// <summary>
/// The review of milestone 6 (ARCHITECTURE 16.10): each finding has a test that fails without its fix. The hints (a forecast with a missing rate says nothing, a month with a missing rate is no figure, a depot valued by
/// its positions has a balance, one window for the transfer hint and the offers), the drilldown of a bucket and a merchant (each list sums to a figure that is shown), the day of the forecast, the bounds of the requests,
/// the assumptions the forecast names, a late contract covered in the current budget period, and the start page's reads. Days relative to the clock of the run; invented data only (SEC-06).
/// </summary>
public class ReviewF4Tests(FinanceApp app) : IClassFixture<FinanceApp>
{
    private static readonly CancellationToken None = CancellationToken.None;
    private static DateOnly Today => DateOnly.FromDateTime(DateTime.Now);
    private static string Day(int ahead) => Today.AddDays(ahead).ToString("yyyy-MM-dd");
    private const string Etf = "XS0000000017";

    private async Task<Person> PersonAsync() => await app.NewPersonAsync("r" + Guid.NewGuid().ToString("N")[..8]);
    private static decimal Num(JsonElement e, string name) => decimal.Parse(e.GetProperty(name).GetString()!, CultureInfo.InvariantCulture);
    private static string[] Codes(JsonElement hints) => [.. hints.EnumerateArray().Select(h => h.GetProperty("code").GetString()!)];
    private static async Task<JsonElement> HintsAsync(Person p) => (await p.OkAsync(p.Get("/api/hints"))).GetProperty("items");
    private static async Task<Guid> FoodAsync(Person p) => (await p.OkAsync(p.Get("/api/categories"))).GetProperty("items").EnumerateArray().Single(c => c.GetProperty("key").GetString() == "food").GetProperty("id").GetGuid();

    // ---- the hints

    [Fact]
    public async Task A_forecast_with_a_missing_rate_gives_no_hint_that_the_balance_falls_below_zero()
    {
        FinanceApp.SkipIfMissing();
        var p = await PersonAsync();
        var (giro, franc) = (await p.AccountAsync("Giro"), await p.AccountAsync("Franken", "CHF"));
        await p.AccountAsync("Zweit");      // two accounts in euros: the report currency is the euro, not the larger holding in francs
        await p.OkAsync(p.Post($"/api/accounts/{giro}/balances", new { amount = 100m, currency = "EUR", asOf = Day(0) }));
        await p.OkAsync(p.Post($"/api/accounts/{franc}/balances", new { amount = 5000m, currency = "CHF", asOf = Day(0) }));
        await p.OkAsync(p.Post("/api/contracts", new { direction = "expense", name = "Miete Beispiel", amount = 500m, currency = "EUR", cycle = "monthly", interval = 1, anchorOn = Day(10), accountId = giro }));
        await app.Db.ExecAsync("delete from fx_rates where currency = 'CHF'", None);
        var forecast = await p.OkAsync(p.Get($"/api/forecast?to={Day(90)}"));
        Assert.Equal(["CHF"], forecast.GetProperty("missing").EnumerateArray().Select(m => m.GetString()).ToArray());
        Assert.True(forecast.TryGetProperty("firstNegative", out var negative) && negative.ValueKind == JsonValueKind.Object);      // the forecast itself says it, as a lower bound
        Assert.DoesNotContain("hint.forecast", Codes(await HintsAsync(p)));      // the hint would be a guess
        Assert.DoesNotContain("hint.forecast", Codes((await p.OkAsync(p.Get("/api/start"))).GetProperty("hints").GetProperty("items")));
    }

    [Fact]
    public async Task A_closed_month_with_a_missing_rate_is_no_figure_and_not_a_zero()
    {
        FinanceApp.SkipIfMissing();
        var p = await PersonAsync();
        var (giro, _, franc) = (await p.AccountAsync("Giro"), await p.AccountAsync("Zweit"), await p.AccountAsync("Franken", "CHF"));
        await app.Db.ExecAsync("delete from fx_rates where currency = 'CHF'", None);
        var food = await FoodAsync(p);
        var first = new DateOnly(Today.Year, Today.Month, 1);
        async Task SpendAsync(Guid account, DateOnly day, decimal amount, string currency)
        {
            var id = (await p.OkAsync(p.Post("/api/bookings", new { accountId = account, day = day.ToString("yyyy-MM-dd"), amount = -amount, currency, counterparty = "Markt Beispiel" }))).GetProperty("id").GetGuid();
            await p.OkAsync(p.Put($"/api/bookings/{id}/category", new { categoryId = food }));
        }
        await SpendAsync(giro, Today, 400m, "EUR");
        for (var i = 1; i <= 3; i++) await SpendAsync(giro, first.AddMonths(-i).AddDays(4), 100m, "EUR");
        for (var i = 4; i <= 6; i++) await SpendAsync(franc, first.AddMonths(-i).AddDays(4), 10m, "CHF");      // no rate: these three months are not known
        var hint = (await HintsAsync(p)).EnumerateArray().Single(h => h.GetProperty("code").GetString() == "hint.spending");
        Assert.Equal("100", hint.GetProperty("args").GetProperty("usual").GetString());      // the median of the three months that are known, not of six with three zeros (which is 50)
    }

    [Fact]
    public async Task A_depot_valued_by_its_positions_has_a_balance_and_an_account_with_none_is_named()
    {
        FinanceApp.SkipIfMissing();
        var p = await PersonAsync();
        var depot = (await p.OkAsync(p.Post("/api/accounts", new { name = "Depot Beispiel", kind = "depot", currency = "EUR" }))).GetProperty("id").GetGuid();
        var bare = await p.AccountAsync("Leer");
        await p.OkAsync(p.Post($"/api/depots/{depot}/trades", new { type = "buy", day = Day(-20), quantity = 10m, amount = 1000m, fees = 0m, currency = "EUR", isin = Etf, name = "Beispiel-ETF" }));
        var named = (await HintsAsync(p)).EnumerateArray().Where(h => h.GetProperty("code").GetString() == "hint.balance").Select(h => h.GetProperty("args").GetProperty("name").GetString()).ToArray();
        Assert.Equal(["Leer"], named);
        Assert.NotEqual(Guid.Empty, bare);
    }

    [Fact]
    public async Task Two_accounts_of_one_name_without_a_balance_are_told_apart_by_their_last_digits()
    {
        FinanceApp.SkipIfMissing();
        var p = await PersonAsync();
        await p.OkAsync(p.Post("/api/accounts", new { name = "Extra-Konto", kind = "savings", currency = "EUR", iban = "DE02120300000000201111" }));
        await p.OkAsync(p.Post("/api/accounts", new { name = "Extra-Konto", kind = "savings", currency = "EUR", iban = "DE02120300000000202222" }));
        var named = (await HintsAsync(p)).EnumerateArray().Where(h => h.GetProperty("code").GetString() == "hint.balance").Select(h => h.GetProperty("args").GetProperty("name").GetString()).Order().ToArray();
        Assert.Equal(["Extra-Konto …1111", "Extra-Konto …2222"], named);
    }

    [Fact]
    public async Task The_transfer_hint_and_the_offers_of_the_page_look_at_the_same_window()
    {
        FinanceApp.SkipIfMissing();
        var p = await PersonAsync();
        var (giro, sparen) = (await p.AccountAsync("Giro"), await p.AccountAsync("Sparen"));
        await p.BookingAsync(giro, Day(-200), -150m, "Dauerauftrag Sparen");
        await p.BookingAsync(sparen, Day(-199), 150m, "Von Giro");
        await p.BookingAsync(giro, Day(-10), -80m, "Dauerauftrag Sparen");
        await p.BookingAsync(sparen, Day(-9), 80m, "Von Giro");
        var offers = (await p.OkAsync(p.Get("/api/transfers/candidates"))).GetProperty("items").GetArrayLength();
        var hint = (await HintsAsync(p)).EnumerateArray().Single(h => h.GetProperty("code").GetString() == "hint.transfers");
        Assert.Equal(1, offers);      // the pair of 200 days ago is older than the six months
        Assert.Equal(offers.ToString(), hint.GetProperty("args").GetProperty("n").GetString());
    }

    // ---- what a figure opens

    [Fact]
    public async Task A_bucket_and_a_merchant_open_lists_that_sum_to_a_figure_that_is_shown()
    {
        FinanceApp.SkipIfMissing();
        var p = await PersonAsync();
        var account = await p.AccountAsync("Giro");
        var tree = (await p.OkAsync(p.Get("/api/categories"))).GetProperty("items").EnumerateArray().ToDictionary(c => c.GetProperty("key").GetString()!, c => c.GetProperty("id").GetGuid());
        var day = Day(-3);
        async Task SpendAsync(decimal amount, Guid? category)
        {
            var id = await p.BookingAsync(account, day, amount, "Markt Beispiel");
            await p.OkAsync(p.Put($"/api/bookings/{id}/category", new { categoryId = category }));
        }
        await SpendAsync(-40m, tree["food"]);
        await SpendAsync(-30m, tree["savings"]);      // set aside, not spent
        await SpendAsync(200m, null);
        var analysis = await p.OkAsync(p.Get($"/api/analysis?period=custom&from={Day(-10)}&to={Day(-1)}&compare=0"));
        var bucket = analysis.GetProperty("byMonth").EnumerateArray().Single(b => b.GetProperty("bucket").GetString() == day);
        Assert.Equal((200m, 40m), (Num(bucket.GetProperty("income"), "amount"), Num(bucket.GetProperty("spending"), "amount")));
        async Task<decimal> ListAsync(string query) => (await p.OkAsync(p.Get($"/api/bookings?counted=1&limit=100&from={day}&to={day}{query}"))).GetProperty("items").EnumerateArray().Sum(b => Num(b, "amount"));
        Assert.Equal(200m, await ListAsync("&direction=in"));
        Assert.Equal(-40m, await ListAsync("&direction=out&notSavings=1"));      // the spending the bucket shows, not the 30 set aside
        Assert.Equal(-70m, await ListAsync("&direction=out"));
        // a flag of the address of the page is 1 or 0: anything else is no filter (the page ignores it, it does not fail and it does not narrow)
        var ignored = await p.RawGetAsync("/bookings?notSavings=ja", withCookie: true);
        Assert.Equal(HttpStatusCode.OK, ignored.StatusCode);
        Assert.DoesNotContain("class=\"chip-x\"", await ignored.Content.ReadAsStringAsync());
    }

    // ---- the forecast

    [Fact]
    public async Task Without_a_day_the_forecast_names_the_first_day_with_a_move_under_the_scenario_and_the_accounts_of_the_chart()
    {
        FinanceApp.SkipIfMissing();
        var p = await PersonAsync();
        var (giro, spar) = (await p.AccountAsync("Giro"), await p.AccountAsync("Spar"));
        await p.OkAsync(p.Post($"/api/accounts/{giro}/balances", new { amount = 1000m, currency = "EUR", asOf = Day(0) }));
        await p.OkAsync(p.Post($"/api/accounts/{spar}/balances", new { amount = 1000m, currency = "EUR", asOf = Day(0) }));
        var early = (await p.OkAsync(p.Post("/api/contracts", new { direction = "expense", name = "Frueh Beispiel", amount = 10m, currency = "EUR", cycle = "monthly", interval = 1, anchorOn = Day(3), accountId = giro }))).GetProperty("id").GetGuid();
        await p.OkAsync(p.Post("/api/contracts", new { direction = "expense", name = "Spaet Beispiel", amount = 20m, currency = "EUR", cycle = "monthly", interval = 1, anchorOn = Day(12), accountId = spar }));
        var plain = await p.OkAsync(p.Get($"/api/forecast/day?to={Day(60)}"));
        var skipped = await p.OkAsync(p.Get($"/api/forecast/day?to={Day(60)}&skip={early}"));
        var narrowed = await p.OkAsync(p.Get($"/api/forecast/day?to={Day(60)}&accounts={spar}"));
        Assert.Equal((Day(3), Day(12), Day(12)), (plain.GetProperty("day").GetString(), skipped.GetProperty("day").GetString(), narrowed.GetProperty("day").GetString()));
        Assert.Equal("Frueh Beispiel", plain.GetProperty("items")[0].GetProperty("label").GetString());
        var empty = await PersonAsync();
        Assert.False((await empty.OkAsync(empty.Get("/api/forecast/day"))).TryGetProperty("day", out var none) && none.ValueKind != JsonValueKind.Null);      // nothing is coming
    }

    [Fact]
    public async Task A_day_beyond_the_horizon_widens_it_and_still_has_its_moves()
    {
        FinanceApp.SkipIfMissing();
        var p = await PersonAsync();
        var account = await p.AccountAsync("Giro");
        await p.OkAsync(p.Post($"/api/accounts/{account}/balances", new { amount = 1000m, currency = "EUR", asOf = Day(0) }));
        await p.OkAsync(p.Post("/api/contracts", new { direction = "expense", name = "Woche Beispiel", amount = 5m, currency = "EUR", cycle = "weekly", interval = 1, anchorOn = Day(4), accountId = account }));
        var moves = (await p.OkAsync(p.Get($"/api/forecast/day?day={Day(200)}"))).GetProperty("items");      // 4 + 7 * 28 = 200; no horizon in the request: the default is 90 days
        Assert.Equal(["Woche Beispiel"], moves.EnumerateArray().Select(m => m.GetProperty("label").GetString()).ToArray());
    }

    [Fact]
    public async Task The_bounds_of_a_request_are_refused_not_worked_out()
    {
        FinanceApp.SkipIfMissing();
        var p = await PersonAsync();
        await p.AccountAsync("Giro");
        foreach (var bad in new[] { "at=0001-01-01", "from=0001-01-01&to=2026-01-01&period=custom", "period=custom&from=2026-01-01&to=9999-12-31", "at=9999-12-31" })
            Assert.Equal(HttpStatusCode.BadRequest, (await p.Get("/api/analysis?" + bad)).Status);
        Assert.Equal(HttpStatusCode.OK, (await p.Get($"/api/analysis?period=month&at={Day(-400)}")).Status);
        Assert.Equal(HttpStatusCode.BadRequest, (await p.Get($"/api/forecast?extra={Day(-1)}:-5")).Status);      // a payment of the past is no forecast
        Assert.Equal(HttpStatusCode.BadRequest, (await p.Get($"/api/forecast?extra={Day(3)}:100000000000000000")).Status);      // no sum of money is a hundred quadrillion
        Assert.Equal(HttpStatusCode.OK, (await p.Get($"/api/forecast?extra={Day(0)}:-5")).Status);
    }

    [Fact]
    public async Task A_contract_without_an_account_and_a_budget_for_other_accounts_stay_in_and_the_answer_names_them()
    {
        FinanceApp.SkipIfMissing();
        var p = await PersonAsync();
        var (giro, spar) = (await p.AccountAsync("Giro"), await p.AccountAsync("Spar"));
        await p.OkAsync(p.Post($"/api/accounts/{giro}/balances", new { amount = 1000m, currency = "EUR", asOf = Day(0) }));
        await p.OkAsync(p.Post("/api/contracts", new { direction = "expense", name = "Abo Beispiel", amount = 10m, currency = "EUR", cycle = "monthly", interval = 1, anchorOn = Day(5) }));
        var budget = (await p.OkAsync(p.Post("/api/budgets", new { name = "Alles Beispiel", amount = 300m, currency = "EUR", period = "monthly", carry = "off" }))).GetProperty("id").GetGuid();
        (string Code, string? Ref, string? Name)[] Assumptions(JsonElement f) => [.. f.GetProperty("assumptions").EnumerateArray().Select(a => (a.GetProperty("code").GetString()!, a.TryGetProperty("ref", out var r) && r.ValueKind == JsonValueKind.String ? r.GetString() : null,
            a.TryGetProperty("name", out var n) && n.ValueKind == JsonValueKind.String ? n.GetString() : null))];
        // both accounts are liquid: nothing is left out, nothing to say
        Assert.DoesNotContain(Assumptions(await p.OkAsync(p.Get($"/api/forecast?to={Day(40)}"))), a => a.Code is "unassigned_contracts" or "budget_other_accounts");
        var narrowed = Assumptions(await p.OkAsync(p.Get($"/api/forecast?to={Day(40)}&accounts={giro}")));
        Assert.Contains(("unassigned_contracts", (string?)null, (string?)null), narrowed);
        Assert.Contains(("budget_other_accounts", budget.ToString(), "Alles Beispiel"), narrowed);
        Assert.NotEqual(Guid.Empty, spar);
    }

    [Fact]
    public async Task The_forecast_reads_the_balance_from_the_newest_figure_and_the_rows_after_it()
    {
        FinanceApp.SkipIfMissing();
        var p = await PersonAsync();
        var account = await p.AccountAsync("Giro");
        await p.OkAsync(p.Post($"/api/accounts/{account}/balances", new { amount = 500m, currency = "EUR", asOf = Day(-20) }));
        await p.BookingAsync(account, Day(-10), -100m);
        await p.OkAsync(p.Post($"/api/accounts/{account}/balances", new { amount = 1000m, currency = "EUR", asOf = Day(-5) }));      // the newest figure: the rows before it are inside it
        await p.BookingAsync(account, Day(-3), 50m);
        await p.BookingAsync(account, Day(0), -10m);
        var f = await p.OkAsync(p.Get($"/api/forecast?to={Day(5)}"));
        Assert.Equal(1040m, Num(f, "startTotal"));
    }

    [Fact]
    public void The_first_day_with_a_move_counts_a_budgets_spread_from_its_first_day_and_not_a_move_of_the_past()
    {
        var today = new DateOnly(2026, 11, 30);
        Move M(DateOnly day, DateOnly? from = null) => new("contract", Guid.NewGuid(), day, "x", -1m, "EUR", false, true, true, from);
        Assert.Equal(new DateOnly(2026, 12, 4), ForecastSeries.FirstMoveDay(today, today.AddDays(30), [M(new(2026, 12, 9)), M(new(2026, 12, 4)), M(new(2026, 11, 20))]));
        Assert.Equal(today, ForecastSeries.FirstMoveDay(today, today.AddDays(30), [M(new(2026, 12, 31), new DateOnly(2026, 12, 1)), M(new(2026, 12, 31), new DateOnly(2026, 11, 1))]));      // a spread that began before today begins today
        Assert.Null(ForecastSeries.FirstMoveDay(today, today.AddDays(3), [M(new(2026, 12, 9))]));
    }

    // ---- the budgets

    [Fact]
    public void A_late_contract_row_is_covered_in_the_current_budget_period_wherever_its_own_day_lies()
    {
        var today = new DateOnly(2026, 11, 10);
        var plan = new BudgetPlan(Guid.NewGuid(), "Alles", "EUR", 200m, BudgetCycle.Resolve("monthly", null, null), null, null, new([], [], [], []), null, null);
        var figures = new PlanFigures(plan, plan.Cycle.Current(today), 200m, 0m, _ => 0m);
        var late = new ExpectedItem(ExpectedGenerator.ContractSource, Guid.NewGuid(), new DateOnly(2026, 10, 28), -50m, "EUR", null, null, "Versicherung Beispiel", true);      // last month's, not paid yet
        var row = ExpectedGenerator.Budgets([figures], [late], today, new DateOnly(2026, 11, 30)).Single();
        Assert.Equal(-150m, row.Amount);      // the forecast counts the 50 today, so the budget does not count them again
    }

    // ---- the reads of the start page

    [Fact]
    public async Task The_balance_of_today_in_one_statement_is_the_walk_of_the_figures_and_the_booked_rows()
    {
        FinanceApp.SkipIfMissing();
        var p = await PersonAsync();
        var (a, b) = (await p.AccountAsync("A"), await p.AccountAsync("B", "USD"));
        await p.OkAsync(p.Post($"/api/accounts/{a}/balances", new { amount = 300m, currency = "EUR", asOf = Day(-8) }));
        await p.BookingAsync(a, Day(-6), -20m);
        await p.BookingAsync(a, Day(-1), 7m);
        await p.OkAsync(p.Post($"/api/accounts/{b}/balances", new { amount = 40m, currency = "USD", asOf = Day(-2) }));
        await p.OkAsync(p.Post("/api/bookings", new { accountId = b, day = Day(-12), amount = 999m, currency = "USD", counterparty = "Alt" }));      // before the figure: inside it
        var balances = app.Services.GetRequiredService<Balances.BalanceStore>();
        var today = await balances.BookedOnAsync(p.Id, [a, b], Today, None);
        Assert.Equal([(a, "EUR", 287m), (b, "USD", 40m)], today.OrderBy(x => x.AccountId == a ? 0 : 1).ToArray());
        // an account with no figure at all is not in the answer: a booked row alone says what moved, never where it started
        var none = await p.AccountAsync("C");
        await p.BookingAsync(none, Day(-1), -5m);
        Assert.DoesNotContain(await balances.BookedOnAsync(p.Id, [none], Today, None), x => x.AccountId == none);
    }

    [Fact]
    public async Task The_currencies_a_person_booked_are_found_one_by_one()
    {
        FinanceApp.SkipIfMissing();
        var p = await PersonAsync();
        var (eur, usd, chf) = (await p.AccountAsync("A"), await p.AccountAsync("B", "USD"), await p.AccountAsync("C", "CHF"));
        await p.BookingAsync(eur, Day(-1), -1m);
        await p.BookingAsync(eur, Day(-2), -1m);
        await p.OkAsync(p.Post("/api/bookings", new { accountId = usd, day = Day(-1), amount = -1m, currency = "USD", counterparty = "x" }));
        await p.OkAsync(p.Post("/api/bookings", new { accountId = chf, day = Day(-1), amount = -1m, currency = "CHF", counterparty = "x" }));
        Assert.Equal(["CHF", "USD"], await app.Services.GetRequiredService<RateStore>().HeldAsync(p.Id, None));
    }

    [Fact]
    public async Task The_start_page_has_the_next_rows_of_the_list_of_the_future()
    {
        FinanceApp.SkipIfMissing();
        var p = await PersonAsync();
        var account = await p.AccountAsync("Giro");
        await p.OkAsync(p.Post($"/api/accounts/{account}/balances", new { amount = 1000m, currency = "EUR", asOf = Day(0) }));
        for (var i = 1; i <= 7; i++)
            await p.OkAsync(p.Post("/api/contracts", new { direction = "expense", name = $"Vertrag {i} Beispiel", amount = 10m + i, currency = "EUR", cycle = "monthly", interval = 1, anchorOn = Day(i * 3), accountId = account }));
        var next = (await p.OkAsync(p.Get("/api/start"))).GetProperty("next").EnumerateArray().Select(r => (r.GetProperty("day").GetString(), r.GetProperty("label").GetString(), r.GetProperty("amount").GetString())).ToArray();
        var list = (await p.OkAsync(p.Get("/api/bookings/ahead?limit=10"))).GetProperty("items").EnumerateArray().Select(r => (r.GetProperty("day").GetString(), r.GetProperty("label").GetString(), r.GetProperty("amount").GetString())).ToArray();
        Assert.Equal(StartService.ShownNext, next.Length);
        Assert.Equal(list, next);
    }
}

/// <summary>A part of the page that cannot be worked out does not take the page with it (ARCHITECTURE 16.10). Its own fixture: the tests break a table of their own database.</summary>
public class ReviewF4IsolationTests(FinanceApp app) : IClassFixture<FinanceApp>
{
    private static readonly CancellationToken None = CancellationToken.None;
    private static DateOnly Today => DateOnly.FromDateTime(DateTime.Now);
    private static string Day(int ahead) => Today.AddDays(ahead).ToString("yyyy-MM-dd");

    private async Task<Person> OverBudgetAsync()
    {
        var p = await app.NewPersonAsync("i" + Guid.NewGuid().ToString("N")[..8]);
        var account = await p.AccountAsync("Giro");
        await p.OkAsync(p.Post($"/api/accounts/{account}/balances", new { amount = 5000m, currency = "EUR", asOf = Day(0) }));
        var food = (await p.OkAsync(p.Get("/api/categories"))).GetProperty("items").EnumerateArray().Single(c => c.GetProperty("key").GetString() == "food").GetProperty("id").GetGuid();
        await p.OkAsync(p.Post("/api/budgets", new { name = "Essen", amount = 100m, currency = "EUR", period = "monthly", carry = "off", categories = new[] { new { id = food, includeChildren = true } } }));
        var booking = await p.BookingAsync(account, Day(0), -150m, "Markt Beispiel");
        await p.OkAsync(p.Put($"/api/bookings/{booking}/category", new { categoryId = food }));
        return p;
    }

    [Fact]
    public async Task A_family_of_hints_that_fails_is_marked_and_the_others_are_still_there()
    {
        FinanceApp.SkipIfMissing();
        var p = await OverBudgetAsync();
        await app.Db.ExecAsync("alter table bank_connections rename to bank_connections_away", None);
        try
        {
            var hints = await p.OkAsync(p.Get("/api/hints"));
            Assert.True(hints.GetProperty("incomplete").GetBoolean());
            Assert.Contains("hint.budget.over", hints.GetProperty("items").EnumerateArray().Select(h => h.GetProperty("code").GetString()));
            var start = await p.OkAsync(p.Get("/api/start"));
            Assert.True(start.GetProperty("hints").GetProperty("incomplete").GetBoolean());
            Assert.Equal("Essen", start.GetProperty("budgets")[0].GetProperty("name").GetString());
        }
        finally { await app.Db.ExecAsync("alter table bank_connections_away rename to bank_connections", None); }
        Assert.False((await p.OkAsync(p.Get("/api/hints"))).GetProperty("incomplete").GetBoolean());
    }

    [Fact]
    public async Task A_tile_of_the_start_page_that_fails_is_named_and_the_others_are_still_there()
    {
        FinanceApp.SkipIfMissing();
        var p = await OverBudgetAsync();
        Assert.Empty((await p.OkAsync(p.Get("/api/start"))).GetProperty("failed").EnumerateArray());
        await app.Db.ExecAsync("alter view counted_rows rename to counted_rows_away", None);
        try
        {
            var start = await p.OkAsync(p.Get("/api/start"));
            Assert.True(start.GetProperty("hasAccounts").GetBoolean());
            Assert.NotEmpty(start.GetProperty("failed").EnumerateArray());
            Assert.Equal("5000", start.GetProperty("wealth").GetProperty("today").GetProperty("total").GetProperty("amount").GetString());      // the net worth reads no counted row
        }
        finally { await app.Db.ExecAsync("alter view counted_rows_away rename to counted_rows", None); }
    }
}
