using System.Net;
using System.Text;
using System.Text.Json;
using Base.Data;

namespace Finance.Tests;

/// <summary>
/// The comparison with an index as a person has it: another person's depot is not found, the fund's security is no holding anywhere, nothing is fetched before a choice and then back to the first trade, and the choice comes
/// back with a restore. The price source is the fake; all data is invented.
/// </summary>
public class IndexCompareApiTests(FinanceApp app) : IClassFixture<FinanceApp>
{
    private static readonly CancellationToken None = CancellationToken.None;
    private const string Etf = "XS0000000017", World = "IE00B4L5Y983";
    private static string Ago(int days) => DateOnly.FromDateTime(DateTime.Now).AddDays(-days).ToString("yyyy-MM-dd");

    private async Task<Person> PersonAsync() => await app.NewPersonAsync("x" + Guid.NewGuid().ToString("N")[..8]);

    private static async Task<Guid> DepotAsync(Person p)
    {
        var depot = (await p.OkAsync(p.Post("/api/accounts", new { name = "Depot Beispiel", kind = "depot", currency = "EUR" }))).GetProperty("id").GetGuid();
        await p.OkAsync(p.Post($"/api/depots/{depot}/trades", new { type = "buy", day = Ago(30), quantity = 10m, amount = 1000m, currency = "EUR", isin = Etf, name = "Beispiel-ETF" }));
        return depot;
    }

    private static async Task<(HttpStatusCode Status, string Html)> PageAsync(Person p, string url)
    {
        var r = await p.RawGetAsync(url, withCookie: true);
        return (r.StatusCode, WebUtility.HtmlDecode(await r.Content.ReadAsStringAsync(None)));
    }

    private static async Task<HttpStatusCode> ChooseAsync(Person p, Guid depot, string fund)
    {
        var request = Person.Request(HttpMethod.Post, $"/wealth/depots/{depot}/index", null, p.Cookie);
        request.Content = new FormUrlEncodedContent([new("fund", fund), new("_", "1")]);
        return (await p.SendRawAsync(request)).StatusCode;
    }

    /// <summary>A price a week for a security of the person, from today back 70 days.</summary>
    private async Task WeeklyAsync(Person p, string isin, decimal price) => await app.Db.ExecAsync(
        "insert into security_prices (user_id, security_id, day, source, price, currency) select $1, s.id, current_date - 7 * n, 'manual', $3, 'EUR' from securities s, generate_series(0, 10) n where s.user_id = $1 and s.isin = $2", None, p.Id, isin, price);

    [Fact]
    public async Task The_page_compares_and_the_fund_is_no_holding_anywhere_and_Ben_finds_nothing()
    {
        FinanceApp.SkipIfMissing();
        var (anna, ben) = (await PersonAsync(), await PersonAsync());
        var depot = await DepotAsync(anna);
        await WeeklyAsync(anna, Etf, 100m);
        await app.Db.ExecAsync("update security_prices set price = 130 where user_id = $1 and day = current_date", None, anna.Id);
        var before = await anna.OkAsync(anna.Get("/api/wealth?currency=EUR"));
        var question = await PageAsync(anna, $"/wealth/depots/{depot}/index");
        Assert.Contains("Womit soll verglichen werden?", question.Html);
        Assert.Equal(0L, await app.Db.ScalarAsync<long>("select count(*) from securities where user_id = $1 and isin = $2", None, anna.Id, World));

        Assert.Equal(HttpStatusCode.SeeOther, await ChooseAsync(anna, depot, "world"));
        await WeeklyAsync(anna, World, 100m);
        foreach (var look in new[] { "", "?look=b", "?look=c", "?look=unknown" })
        {
            var page = await PageAsync(anna, $"/wealth/depots/{depot}/index{look}");
            Assert.Equal(HttpStatusCode.OK, page.Status);
            Assert.Contains(look is "?look=b" or "?look=c" ? "30 % vom Eingezahlten" : "300 € mehr als der Index", page.Html);   // 10 pieces at 130 beside 10 index pieces at 100

        }
        Assert.Contains("300 € mehr als der Index", (await PageAsync(anna, $"/wealth/depots/{depot}")).Html);

        // the fund is no position, adds nothing and no booking is read as its purchase
        Assert.Single((await anna.OkAsync(anna.Get($"/api/depots/{depot}"))).GetProperty("positions").EnumerateArray());
        Assert.Equal(before.GetProperty("total").GetProperty("amount").GetString(), (await anna.OkAsync(anna.Get("/api/wealth?currency=EUR"))).GetProperty("total").GetProperty("amount").GetString());
        var giro = await anna.AccountAsync();
        await anna.OkAsync(anna.Post("/api/bookings", new { accountId = giro, day = Ago(3), amount = -500m, currency = "EUR", counterparty = "Bank Beispiel", purpose = $"Kauf ISIN {World}" }));
        Assert.Empty((await anna.OkAsync(anna.Get($"/api/depots/{depot}/proposals"))).GetProperty("items").EnumerateArray());

        // Ben: not found, and his choice makes nothing of hers
        Assert.Equal(HttpStatusCode.NotFound, (await PageAsync(ben, $"/wealth/depots/{depot}/index")).Status);
        await ChooseAsync(ben, depot, "usa");
        Assert.Equal(1L, await app.Db.ScalarAsync<long>("select count(*) from user_settings where user_id = $1 and key = 'depot.index' and value = '\"world\"'", None, anna.Id));

        // none again: no figures, the fund's security stays with its prices and is still no holding
        Assert.Equal(HttpStatusCode.SeeOther, await ChooseAsync(anna, depot, "none"));
        Assert.Contains("Womit soll verglichen werden?", (await PageAsync(anna, $"/wealth/depots/{depot}/index")).Html);

        // the export stays valid: the choice and the security come back
        await ChooseAsync(anna, depot, "world");
        var file = await app.ExportAsync(anna);
        await app.EraseAsync(anna.Id);
        var other = await PersonAsync();
        await app.ApplyAsync(other, file);
        Assert.Equal("\"world\"", await app.Db.ScalarAsync<string>("select value::text from user_settings where user_id = $1 and key = 'depot.index'", None, other.Id));
        Assert.Equal(1L, await app.Db.ScalarAsync<long>("select count(*) from securities where user_id = $1 and isin = $2", None, other.Id, World));
    }

    [Fact]
    public async Task The_fund_is_fetched_only_after_a_choice_and_back_to_the_first_trade()
    {
        FinanceApp.SkipIfMissing();
        var p = await PersonAsync();
        var depot = await DepotAsync(p);
        await p.OkAsync(p.Post($"/api/depots/{depot}/trades", new { type = "sell", day = Ago(20), quantity = 10m, amount = 1000m, currency = "EUR", isin = Etf }));
        await app.Db.ExecAsync("update depot_trades set day = current_date - 600 where user_id = $1 and type = 'buy'", None, p.Id);
        await app.Db.ExecAsync("update depot_trades set day = current_date - 500 where user_id = $1 and type = 'sell'", None, p.Id);
        // chosen while the source is off (the default of development): the fund is there, nothing is asked
        app.Logos.Reset();
        var chart = "{\"chart\":{\"result\":[{\"meta\":{\"currency\":\"EUR\"},\"timestamp\":[" + DateTimeOffset.UtcNow.AddDays(-1).ToUnixTimeSeconds() + "],\"indicators\":{\"quote\":[{\"close\":[100]}]}}]}}";
        app.Logos.AnswerAll(r => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent(r.RequestUri!.AbsolutePath.StartsWith("/v1/finance/search") ? "{\"quotes\":[{\"symbol\":\"EUNL.DE\"}]}" : chart, Encoding.UTF8, "application/json"),
        }));
        await app.Anna.Put("/api/instance-settings/depot.price_source", new { value = "yahoo" });
        try
        {
            await p.OkAsync(p.Post("/api/depots/prices/refresh"));
            Assert.Empty(app.Logos.Seen);                                               // sold long ago and no choice: nothing is asked
            Assert.Equal(HttpStatusCode.NoContent, (await p.Put("/api/settings/depot.index", new { value = "world" })).Status);
            await p.OkAsync(p.Post("/api/depots/prices/refresh"));
            Assert.Equal(2, app.Logos.Seen.Count);
            Assert.Contains("search?q=" + World, app.Logos.Seen[0]);
            var from = new DateTimeOffset(DateOnly.FromDateTime(DateTime.Now).AddDays(-607).ToDateTime(TimeOnly.MinValue), TimeSpan.Zero).ToUnixTimeSeconds();
            Assert.Contains("period1=" + from + "&", app.Logos.Seen[1]);                 // past the 400 days of another security
        }
        finally { await app.Anna.Put("/api/instance-settings/depot.price_source", new { value = "none" }); }
    }
}
