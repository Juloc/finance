using System.Net;
using Base.Data;

namespace Finance.Tests;

/// <summary>"Was zählt wo" (ARCHITECTURE 16.13): the switch of an account for a figure, what it changes and what it leaves alone. Invented data only.</summary>
public class AccountCountingTests(FinanceApp app) : IClassFixture<FinanceApp>
{
    private static readonly CancellationToken None = CancellationToken.None;

    private static async Task<HttpResponseMessage> PostAsync(Person p, string url, params (string, string)[] fields)
    {
        var request = Person.Request(HttpMethod.Post, url, null, p.Cookie);
        request.Content = new FormUrlEncodedContent([.. fields.Select(f => new KeyValuePair<string, string>(f.Item1, f.Item2)), new("_", "1")]);
        return await p.SendRawAsync(request);
    }

    private static async Task<string> HtmlAsync(Person p, string url) =>
        WebUtility.HtmlDecode(await (await p.RawGetAsync(url, withCookie: true)).Content.ReadAsStringAsync(None)).Replace('\u00a0', ' ');

    private static Task<HttpResponseMessage> SetAsync(Person p, Guid account, string figure, bool on) =>
        PostAsync(p, "/accounts/counting", ("figure", figure), ("shown", account.ToString()), ("account", on ? account.ToString() : ""));

    private Task<Person> NewAsync() => app.NewPersonAsync("co" + Guid.NewGuid().ToString("N")[..8]);

    [Fact]
    public async Task Each_figure_has_its_own_switch_and_another_persons_account_or_an_unknown_figure_is_refused()
    {
        FinanceApp.SkipIfMissing();
        var (mine, other) = (await NewAsync(), await NewAsync());
        var (account, foreign) = (await mine.AccountAsync("Alltag"), await other.AccountAsync("Fremd"));
        Assert.Contains("Alltag", await HtmlAsync(mine, "/accounts/counting"));
        foreach (var (figure, column) in new[] { ("free", "in_free"), ("forecast", "in_forecast"), ("spending", "in_spending"), ("worth", "in_net_worth"), ("sum", "in_sum") })
        {
            Assert.Equal("/accounts/counting", (await SetAsync(mine, account, figure, false)).Headers.Location?.OriginalString);
            Assert.False(await app.Db.ScalarAsync<bool>($"select {column} from accounts where id = $1", None, account));
            await SetAsync(mine, account, figure, true);
            Assert.True(await app.Db.ScalarAsync<bool>($"select {column} from accounts where id = $1", None, account));
            Assert.Null((await SetAsync(mine, foreign, figure, false)).Headers.Location);
        }
        Assert.Null((await SetAsync(mine, account, "name", false)).Headers.Location);
        Assert.Equal(0L, await app.Db.ScalarAsync<long>("select count(*) from accounts where id = $1 and (in_free is not null or not in_forecast or not in_spending or not in_net_worth or not in_sum)", None, foreign));
    }

    [Fact]
    public async Task An_account_left_out_of_spending_is_in_no_sum_but_the_taxes_still_see_it()
    {
        FinanceApp.SkipIfMissing();
        var p = await NewAsync();
        var (daily, shop) = (await p.AccountAsync("Alltag"), await p.AccountAsync("Vereinskasse"));
        await p.BookingAsync(daily, "2026-11-05", -20m);
        await p.BookingAsync(shop, "2026-11-06", -300m);
        Task<decimal> Sum(string view) => app.Db.ScalarAsync<decimal>($"select sum(amount) from {view} where user_id = $1", None, p.Id);
        Assert.Equal((-320m, -320m), (await Sum("counted_rows"), await Sum("all_counted_rows")));
        await SetAsync(p, shop, "spending", false);
        Assert.Equal((-20m, -320m), (await Sum("counted_rows"), await Sum("all_counted_rows")));
    }

    [Fact]
    public async Task A_monthly_transfer_to_an_own_account_is_taken_off_and_one_left_out_of_the_forecast_can_still_be_free()
    {
        FinanceApp.SkipIfMissing();
        var p = await NewAsync();
        var (daily, saving) = (await p.AccountAsync("Alltag"), await p.AccountAsync("Rücklage"));
        await app.Db.ExecAsync("update accounts set kind = 'savings' where id = $1", None, saving);
        var today = DateOnly.FromDateTime(DateTime.Today);
        await p.OkAsync(p.Post($"/api/accounts/{daily}/balances", new { amount = 1000m, currency = "EUR", asOf = today.ToString("yyyy-MM-dd") }));
        // the next one is due today, whatever day the test runs on
        foreach (var months in new[] { 1, 2, 3 })
        {
            var (day, pair) = (today.AddMonths(-months).ToString("yyyy-MM-dd"), Guid.CreateVersion7());
            var (away, there) = (await p.BookingAsync(daily, day, -150m), await p.BookingAsync(saving, day, 150m));
            await app.Db.ExecAsync("update bookings set transfer_id = $1, is_transfer = true, transfer_source = 'manual' where id = any($2)", None, pair, new[] { away, there });
        }
        foreach (var page in new[] { "/", "/free" }) Assert.Matches("850( |[.,]00)", await HtmlAsync(p, page));
        Assert.Contains("/accounts/" + saving, await HtmlAsync(p, "/free"));
        await SetAsync(p, daily, "forecast", false);
        foreach (var page in new[] { "/", "/free" }) Assert.Matches("850( |[.,]00)", await HtmlAsync(p, page));
    }

    [Fact]
    public async Task The_person_says_what_a_banks_account_is_and_a_depot_stays_one()
    {
        FinanceApp.SkipIfMissing();
        var p = await NewAsync();
        var account = await p.AccountAsync("Bankkonto");
        await app.Db.ExecAsync("update accounts set source = 'fints' where id = $1", None, account);
        Task<string?> Kind() => app.Db.ScalarAsync<string>("select kind || ':' || kind_set from accounts where id = $1", None, account);
        await p.OkAsync(p.Put($"/api/accounts/{account}", new { name = "Bankkonto", kind = "savings" }));
        Assert.Equal("current:false", await Kind());                                                        // the field of a manual account changes nothing here
        await PostAsync(p, $"/accounts/{account}/edit", ("name", "Bankkonto"), ("ownKind", "savings"), ("inNetWorth", "1"));
        Assert.Equal("savings:true", await Kind());
        Assert.Null((await PostAsync(p, $"/accounts/{account}/edit", ("name", "Bankkonto"), ("ownKind", "depot"))).Headers.Location);
        await app.Db.ExecAsync("update accounts set kind = 'depot' where id = $1", None, account);
        await PostAsync(p, $"/accounts/{account}/edit", ("name", "Bankkonto"), ("ownKind", "current"), ("inNetWorth", "1"));
        Assert.Equal("depot:true", await Kind());
    }
}
