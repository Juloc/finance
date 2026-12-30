using System.Net;
using System.Text;
using Base.Core;
using Base.Data;
using Finance.Rates;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;

namespace Finance.Tests;

/// <summary>
/// The job <c>rates</c> (ARCHITECTURE 15.2) on a real PostgreSQL against a provider fake: the first fill in contiguous windows, a failed window that changes nothing, the daily part and
/// its <c>on conflict</c>, a redirect that ends the attempt, a body over 2 MB, an answer thinned to weeks, what leaves the machine (dates and <c>base=EUR</c>, nothing of a person), and
/// the places that convert: Konten's sums, a budget at its booking's day, a collection. Nothing real is ever called.
/// </summary>
public class RateJobTests(FinanceApp app) : IClassFixture<FinanceApp>
{
    private static readonly CancellationToken None = CancellationToken.None;
    private static readonly DateTimeOffset Start = new(2026, 11, 30, 10, 0, 0, TimeSpan.Zero);
    private const string Base = "https://api.frankfurter.dev/v1/";

    private (RateService Service, ManualTime Clock) Service(DateTimeOffset? at = null)
    {
        var clock = new ManualTime(at ?? Start);
        var config = app.Services.GetRequiredService<RatesConfig>();
        var fetcher = new RateFetcher(app.Logos.Http, config, clock, NullLogger<RateFetcher>.Instance);
        return (new RateService(new RateStore(app.Db), fetcher, config, new RatePace(TimeSpan.Zero), clock, NullLogger<RateService>.Instance, app.Days(clock)), clock);
    }

    private async Task ResetAsync()
    {
        app.Logos.Reset();
        await app.Db.ExecAsync("delete from fx_rates", None);
        // how far back the table must reach follows the earliest booking or balance of anybody in this schema: a test that fills the table starts from none
        await app.Db.ExecAsync("delete from bookings", None);
        await app.Db.ExecAsync("delete from balances", None);
        await app.Anna.Put("/api/instance-settings/rates.enabled", new { value = true });
    }

    /// <summary>Weekdays of the asked range with a made-up USD and GBP rate; every second answer is of the shape the provider has.</summary>
    private static HttpResponseMessage Window(HttpRequestMessage request, Func<DateOnly, bool>? keep = null, decimal usd = 1.1m)
    {
        var range = request.RequestUri!.AbsolutePath.Split('/')[^1].Split("..");
        var (from, to) = (DateOnly.Parse(range[0]), DateOnly.Parse(range[1]));
        var days = new StringBuilder();
        for (var d = from; d <= to; d = d.AddDays(1))
            if (d.DayOfWeek is not (DayOfWeek.Saturday or DayOfWeek.Sunday) && (keep?.Invoke(d) ?? true))
                days.Append($"\"{d:yyyy-MM-dd}\":{{\"USD\":{usd.ToString(System.Globalization.CultureInfo.InvariantCulture)},\"GBP\":0.85}},");
        var json = $"{{\"amount\":1.0,\"base\":\"EUR\",\"rates\":{{{days.ToString().TrimEnd(',')}}}}}";
        return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(json, Encoding.UTF8, "application/json") };
    }

    private Task<(DateOnly? Oldest, DateOnly? Newest, DateTimeOffset? FetchedAt)> Bounds() => new RateStore(app.Db).BoundsAsync(None);

    [Fact]
    public async Task The_first_fill_walks_back_in_contiguous_windows_and_stops_at_the_need()
    {
        FinanceApp.SkipIfMissing();
        await ResetAsync();
        app.Logos.AnswerAll(r => Task.FromResult(Window(r)));
        var (service, _) = Service();
        await service.RunAsync(None);

        var today = new DateOnly(2026, 11, 30);
        var need = RateWindows.NeedFrom(today, null);
        var (oldest, newest, _) = await Bounds();
        Assert.True(oldest <= need.AddDays(7), $"{oldest} should reach {need}");
        Assert.Equal(today, newest);
        // the windows end where the one before began: the table has no hole in the middle
        var asked = app.Logos.Asked.Select(a => a.Split('/')[^1].Split('?')[0].Split("..")).Select(a => (From: DateOnly.Parse(a[0]), To: DateOnly.Parse(a[1]))).ToList();
        Assert.Equal(5 + 1, asked.Count);                                           // five windows of 90 days reach 400 days back, and the daily part
        // (a window that began on a weekend leaves the first stored day a little later, so the next one ends within a weekend of it)
        for (var i = 1; i < 5; i++) Assert.InRange(asked[i].To.DayNumber - asked[i - 1].From.DayNumber, 0, 3);
        var days = await app.Db.QueryAsync("select distinct day from fx_rates order by day", r => r.GetFieldValue<DateOnly>(0), None);
        Assert.True(days.Zip(days.Skip(1)).All(p => p.Second.DayNumber - p.First.DayNumber <= 3), "no gap longer than a weekend");

        // the next tick has nothing to do: covered and fresh
        app.Logos.Reset(); app.Logos.AnswerAll(r => Task.FromResult(Window(r)));
        await service.RunAsync(None);
        Assert.Empty(app.Logos.Asked);
    }

    [Fact]
    public async Task The_earliest_booking_of_anybody_drives_the_need_and_a_long_fill_takes_several_ticks()
    {
        FinanceApp.SkipIfMissing();
        await ResetAsync();
        var p = await app.NewPersonAsync("r" + Guid.NewGuid().ToString("N")[..8]);
        await p.BookingAsync(await p.AccountAsync("Alt"), "2024-01-10", -5m);
        app.Logos.AnswerAll(r => Task.FromResult(Window(r)));
        var (service, _) = Service();
        await service.RunAsync(None);
        var (oldest, _, _) = await Bounds();
        // 2024-01-10 is 1 055 days back: 12 windows of 90 days are needed, a tick asks for ten and then the daily part
        Assert.True(oldest > new DateOnly(2024, 1, 17));
        Assert.Equal(RateWindows.PerTick + 1, app.Logos.Asked.Count);
        await service.RunAsync(None);
        Assert.True((await Bounds()).Oldest <= new DateOnly(2024, 1, 17));
    }

    [Fact]
    public async Task A_failed_window_changes_nothing_and_the_next_tick_asks_for_the_same_one()
    {
        FinanceApp.SkipIfMissing();
        await ResetAsync();
        var calls = 0;
        app.Logos.AnswerAll(r => Task.FromResult(++calls == 2 ? new HttpResponseMessage(HttpStatusCode.ServiceUnavailable) : Window(r)));
        var (service, _) = Service();
        var failure = await Assert.ThrowsAsync<RateException>(() => service.RunAsync(None));
        Assert.Equal("rates.unreachable", failure.Code);
        var before = await Bounds();
        var second = app.Logos.Asked[1];
        app.Logos.Reset();
        app.Logos.AnswerAll(r => Task.FromResult(Window(r)));
        await service.RunAsync(None);
        Assert.Equal(second, app.Logos.Asked[0]);                                   // the window that failed is asked again
        Assert.True((await Bounds()).Oldest < before.Oldest);
    }

    [Fact]
    public async Task The_daily_part_replaces_a_revised_fixing_and_a_week_of_silence_is_caught_up()
    {
        FinanceApp.SkipIfMissing();
        await ResetAsync();
        app.Logos.AnswerAll(r => Task.FromResult(Window(r)));
        var (service, clock) = Service();
        await service.RunAsync(None);
        app.Logos.Reset();
        var last = await app.Db.ScalarAsync<DateOnly>("select max(day) from fx_rates", None);
        app.Logos.AnswerAll(r => Task.FromResult(Window(r, usd: 1.25m)));
        clock.Advance(TimeSpan.FromHours(13));                                       // due again after twelve hours
        await service.RunAsync(None);
        // a day later the need moved by a day too, so a backfill window may come first; the daily part is the last request
        Assert.Contains($"{last.AddDays(-14):yyyy-MM-dd}..{DateOnly.FromDateTime(clock.GetLocalNow().DateTime):yyyy-MM-dd}", app.Logos.Asked[^1]);
        Assert.Equal(1.25m, await app.Db.ScalarAsync<decimal>("select rate from fx_rates where day = $1 and currency = 'USD'", None, last));   // on conflict: replaced
        Assert.Equal(1.1m, await app.Db.ScalarAsync<decimal>("select rate from fx_rates where currency = 'USD' and day <= $1 order by day desc limit 1", None, last.AddDays(-30)));   // older than the overlap: untouched
    }

    [Fact]
    public async Task A_redirect_is_never_followed_and_ends_the_attempt()
    {
        FinanceApp.SkipIfMissing();
        await ResetAsync();
        app.Logos.AnswerAll(_ => Task.FromResult(new HttpResponseMessage(HttpStatusCode.Redirect) { Headers = { Location = new Uri("https://elsewhere.example.com/") } }));
        var (service, _) = Service();
        Assert.Equal("rates.unreachable", (await Assert.ThrowsAsync<RateException>(() => service.RunAsync(None))).Code);
        Assert.Single(app.Logos.Asked);
        Assert.Equal(0, await app.Db.ScalarAsync<long>("select count(*) from fx_rates", None));
    }

    [Fact]
    public async Task A_body_over_two_megabytes_and_a_body_that_is_no_table_are_unreadable_and_store_nothing()
    {
        FinanceApp.SkipIfMissing();
        await ResetAsync();
        var (service, _) = Service();
        app.Logos.AnswerAll(_ => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(new byte[RateFetcher.MaxBody + 1]) }));
        Assert.Equal("rates.unreadable", (await Assert.ThrowsAsync<RateException>(() => service.RunAsync(None))).Code);
        app.Logos.AnswerAll(_ => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("<html>captive portal</html>") }));
        Assert.Equal("rates.unreadable", (await Assert.ThrowsAsync<RateException>(() => service.RunAsync(None))).Code);
        Assert.Equal(0, await app.Db.ScalarAsync<long>("select count(*) from fx_rates", None));
    }

    [Fact]
    public async Task A_window_answered_weekly_still_makes_progress_and_a_window_with_nothing_older_stops_the_tick()
    {
        FinanceApp.SkipIfMissing();
        await ResetAsync();
        app.Logos.AnswerAll(r => Task.FromResult(Window(r, d => d.DayOfWeek == DayOfWeek.Monday)));
        var (service, _) = Service();
        await service.RunAsync(None);
        Assert.True((await Bounds()).Oldest <= RateWindows.NeedFrom(new DateOnly(2026, 11, 30), null).AddDays(7));

        await ResetAsync();
        app.Logos.AnswerAll(r => Task.FromResult(Window(r, d => d >= new DateOnly(2026, 11, 1))));     // the provider has nothing before November
        await service.RunAsync(None);
        Assert.True(app.Logos.Asked.Count <= 3, "a window that brings nothing older ends the tick instead of asking ten times");
    }

    [Fact]
    public async Task Only_dates_and_the_base_leave_the_machine_and_nothing_of_a_person()
    {
        FinanceApp.SkipIfMissing();
        await ResetAsync();
        var p = await app.NewPersonAsync("s" + Guid.NewGuid().ToString("N")[..8]);
        var usd = await p.AccountAsync("Dollar Beispiel", "USD");
        await p.BookingAsync(usd, "2026-11-01", -1m);
        app.Logos.AnswerAll(r => Task.FromResult(Window(r)));
        await Service().Service.RunAsync(None);
        Assert.All(app.Logos.Seen, line =>
        {
            Assert.StartsWith("GET https://api.frankfurter.dev/v1/", line);
            Assert.Matches(@"/\d{4}-\d{2}-\d{2}\.\.\d{4}-\d{2}-\d{2}\?base=EUR \|", line);       // no symbols: the provider is not told which currencies anybody holds
            Assert.DoesNotContain("symbols", line);
            Assert.Contains("User-Agent=Finanzen", line);
            Assert.DoesNotContain("Cookie", line);
            Assert.DoesNotContain("Authorization", line);
            Assert.EndsWith("body=none", line);
        });
    }

    [Fact]
    public async Task A_switched_off_fetch_asks_nothing_and_every_conversion_is_missing()
    {
        FinanceApp.SkipIfMissing();
        await ResetAsync();
        await app.Anna.Put("/api/instance-settings/rates.enabled", new { value = false });
        app.Logos.AnswerAll(r => Task.FromResult(Window(r)));
        await Service().Service.RunAsync(None);
        Assert.Empty(app.Logos.Asked);
        var status = await app.Anna.OkAsync(app.Anna.Get("/api/rates/status"));
        Assert.False(status.GetProperty("enabled").GetBoolean());
        await app.Anna.Put("/api/instance-settings/rates.enabled", new { value = true });
    }

    [Fact]
    public async Task The_provider_address_setting_refuses_what_is_no_address_of_a_provider()
    {
        FinanceApp.SkipIfMissing();
        foreach (var bad in new[] { "ftp://rates.example.com", "https://u@rates.example.com", "https://rates.example.com/v1?x=1", "nonsense" })
            Assert.NotEqual(HttpStatusCode.NoContent, (await app.Anna.Put("/api/instance-settings/rates.base_url", new { value = bad })).Status);
        Assert.Equal(HttpStatusCode.NoContent, (await app.Anna.Put("/api/instance-settings/rates.base_url", new { value = "" })).Status);
    }

    // ---- the places that convert

    private async Task StoreAsync(params (string Day, string Currency, decimal Rate)[] rows) =>
        await new RateStore(app.Db).StoreAsync([.. rows.Select(r => new RateRow(DateOnly.Parse(r.Day), r.Currency, r.Rate))], Start, None);

    private static string Text(System.Text.Json.JsonElement e, string name) => e.GetProperty(name).GetString()!;

    [Fact]
    public async Task Konten_sums_in_the_report_currency_and_say_what_a_missing_rate_leaves_out()
    {
        FinanceApp.SkipIfMissing();
        await ResetAsync();
        var p = await app.NewPersonAsync("k" + Guid.NewGuid().ToString("N")[..8]);
        var (eur, usd, yen) = (await p.AccountAsync("Euro"), await p.AccountAsync("Dollar", "USD"), await p.AccountAsync("Yen", "JPY"));
        await p.OkAsync(p.Post($"/api/accounts/{eur}/balances", new { amount = 100m, currency = "EUR", asOf = "2026-11-01" }));
        await p.OkAsync(p.Post($"/api/accounts/{usd}/balances", new { amount = 110m, currency = "USD", asOf = "2026-11-01" }));
        await p.OkAsync(p.Post($"/api/accounts/{yen}/balances", new { amount = 5000m, currency = "JPY", asOf = "2026-11-01" }));
        var today = DateOnly.FromDateTime(DateTime.Now);
        await StoreAsync((today.ToString("yyyy-MM-dd"), "USD", 1.1m));
        var totals = await p.OkAsync(p.Get("/api/accounts/totals?currency=EUR"));
        var all = totals.GetProperty("total");
        Assert.Equal(("200", false), (Text(all, "amount"), all.GetProperty("complete").GetBoolean()));      // 100 + 110 / 1.1; the yen is left out
        Assert.Equal(1, all.GetProperty("missing").GetProperty("JPY").GetInt32());
        Assert.Single(totals.GetProperty("groups").EnumerateArray());                                          // every account is in the default group
    }

    [Fact]
    public async Task The_report_currency_is_the_setting_then_the_most_common_account_currency_then_EUR()
    {
        FinanceApp.SkipIfMissing();
        var p = await app.NewPersonAsync("c" + Guid.NewGuid().ToString("N")[..8]);
        Assert.Equal("EUR", Text(await p.OkAsync(p.Get("/api/accounts/totals")), "currency"));                // no account: EUR
        await p.AccountAsync("A", "CHF"); await p.AccountAsync("B", "CHF"); await p.AccountAsync("C", "USD");
        Assert.Equal("CHF", Text(await p.OkAsync(p.Get("/api/accounts/totals")), "currency"));                // most accounts
        Assert.Equal(HttpStatusCode.NoContent, (await p.Put("/api/settings/report.currency", new { value = "USD" })).Status);
        Assert.Equal("USD", Text(await p.OkAsync(p.Get("/api/accounts/totals")), "currency"));                // the setting
        Assert.Equal("GBP", Text(await p.OkAsync(p.Get("/api/accounts/totals?currency=GBP")), "currency"));   // a request wins
        Assert.NotEqual(HttpStatusCode.NoContent, (await p.Put("/api/settings/report.currency", new { value = "usd" })).Status);
        Assert.Equal(HttpStatusCode.BadRequest, (await p.Get("/api/accounts/totals?currency=euro")).Status);
    }

    [Fact]
    public async Task A_budget_counts_a_foreign_booking_at_its_own_days_rate_and_names_what_has_no_rate()
    {
        FinanceApp.SkipIfMissing();
        await ResetAsync();
        var p = await app.NewPersonAsync("b" + Guid.NewGuid().ToString("N")[..8]);
        var (eur, usd, yen) = (await p.AccountAsync("Euro"), await p.AccountAsync("Dollar", "USD"), await p.AccountAsync("Yen", "JPY"));
        var small = (await p.OkAsync(p.Post("/api/budgets", new { name = "Klein", amount = 100m, currency = "EUR", period = "monthly" }))).GetProperty("id").GetGuid();
        var large = (await p.OkAsync(p.Post("/api/budgets", new { name = "Gross", amount = 500m, currency = "EUR", period = "monthly" }))).GetProperty("id").GetGuid();
        async Task Spend(string day, decimal amount, Guid account, string currency) =>
            await p.OkAsync(p.Post("/api/bookings", new { accountId = account, day, amount, currency, counterparty = "Posten Beispiel" }));
        await Spend("2026-11-03", -20m, eur, "EUR");
        await Spend("2026-11-04", -110m, usd, "USD");        // at 1.10: 100 EUR
        await Spend("2026-11-18", -55m, usd, "USD");         // at 1.25: 44 EUR: its own day's rate, not the other one's and not today's
        await Spend("2026-11-20", -1000m, yen, "JPY");       // no rate at all: left out and named
        await StoreAsync(("2026-11-03", "USD", 1.10m), ("2026-11-04", "USD", 1.10m), ("2026-11-18", "USD", 1.25m));

        var big = await p.OkAsync(p.Get($"/api/budgets/{large}?at=2026-11-15"));
        Assert.Equal("164", Text(big, "spent"));                                           // 20 + 100 + 44, rounded once
        var other = big.GetProperty("otherCurrencies").EnumerateArray().Single();
        Assert.Equal(("JPY", 1L), (Text(other, "currency"), other.GetProperty("bookings").GetInt64()));
        Assert.Equal("unknown", Text(big, "state"));                                          // a lower bound that proves nothing is never "ok"
        var small_ = await p.OkAsync(p.Get($"/api/budgets/{small}?at=2026-11-15"));
        Assert.Equal("over", Text(small_, "state"));                                          // a lower bound that already exceeds the amount is still exceeded

        // the same booking counts toward the budget in the booking's detail, and the list of a budget holds it
        var booked = await p.OkAsync(p.Get($"/api/budgets/{large}/bookings?at=2026-11-15"));
        Assert.Equal(3, booked.GetProperty("items").GetArrayLength());                         // the yen booking has no rate and is not in it
        var withoutRates = await p.OkAsync(p.Get($"/api/budgets/{large}?at=2026-10-15"));
        Assert.Equal("0", Text(withoutRates, "spent"));
    }

    [Fact]
    public async Task A_collection_converts_each_booking_at_its_own_day_and_a_missing_rate_is_named()
    {
        FinanceApp.SkipIfMissing();
        await ResetAsync();
        var p = await app.NewPersonAsync("o" + Guid.NewGuid().ToString("N")[..8]);
        var (eur, usd, yen) = (await p.AccountAsync("Euro"), await p.AccountAsync("Dollar", "USD"), await p.AccountAsync("Yen", "JPY"));
        await p.AccountAsync("Zweiter Euro");
        var collection = (await p.OkAsync(p.Post("/api/collections", new { name = "Reise Beispiel", status = "active" }))).GetProperty("id").GetGuid();
        var ids = new List<Guid>();
        foreach (var (account, day, amount, currency) in new[] { (eur, "2026-11-03", -20m, "EUR"), (usd, "2026-11-04", -110m, "USD"), (usd, "2026-11-18", 55m, "USD"), (yen, "2026-11-20", -1000m, "JPY") })
            ids.Add((await p.OkAsync(p.Post("/api/bookings", new { accountId = account, day, amount, currency, counterparty = "Posten Beispiel" }))).GetProperty("id").GetGuid());
        await p.OkAsync(p.Post($"/api/collections/{collection}/bookings", new { ids }));
        await StoreAsync(("2026-11-04", "USD", 1.10m), ("2026-11-18", "USD", 1.25m));
        var row = await p.OkAsync(p.Get($"/api/collections/{collection}"));
        var converted = row.GetProperty("converted");
        Assert.Equal("-120", Text(converted.GetProperty("out"), "amount"));                // 20 + 110 / 1.10; the yen is left out
        Assert.False(converted.GetProperty("out").GetProperty("complete").GetBoolean());
        Assert.Equal(1, converted.GetProperty("out").GetProperty("missing").GetProperty("JPY").GetInt32());
        Assert.Equal("44", Text(converted.GetProperty("in"), "amount"));                   // 55 / 1.25
        Assert.True(converted.GetProperty("in").GetProperty("complete").GetBoolean());
        Assert.Equal(3, row.GetProperty("sums").GetArrayLength());                            // the per-currency figures stay beside it
    }

    [Fact]
    public async Task The_rate_routes_answer_for_everybody_alike_and_show_a_person_only_their_own_missing_currencies()
    {
        FinanceApp.SkipIfMissing();
        await ResetAsync();
        var (a, b) = (await app.NewPersonAsync("x" + Guid.NewGuid().ToString("N")[..8]), await app.NewPersonAsync("y" + Guid.NewGuid().ToString("N")[..8]));
        await a.AccountAsync("Yen", "JPY");
        await StoreAsync((DateOnly.FromDateTime(DateTime.Now).ToString("yyyy-MM-dd"), "USD", 1.1m));
        var statusA = await a.OkAsync(a.Get("/api/rates/status"));
        var statusB = await b.OkAsync(b.Get("/api/rates/status"));
        Assert.Equal(["JPY"], statusA.GetProperty("missing").EnumerateArray().Select(e => e.GetString()));
        Assert.Empty(statusB.GetProperty("missing").EnumerateArray());                           // her currencies are not his business
        var found = await a.OkAsync(a.Get("/api/rates?currencies=USD,JPY,EUR"));
        var items = found.GetProperty("items").EnumerateArray().ToDictionary(e => Text(e, "currency"));
        Assert.Equal("1.1", Text(items["USD"], "rate"));
        Assert.False(items["JPY"].GetProperty("found").GetBoolean());
        Assert.True(items["EUR"].GetProperty("found").GetBoolean());
        Assert.Equal(HttpStatusCode.BadRequest, (await a.Get("/api/rates?currencies=us")).Status);
    }
}
