using Base.Data;
using System.Globalization;
using System.Net;
using System.Text.Json;

namespace Finance.Tests;

/// <summary>"What counts for the wealth", for every kind: an account, a depot, a thing of value and a loan are left out and counted again by the keys of the pages, the sum and the course follow, and another person's row is refused. All figures are invented (SEC-06).</summary>
public class WealthCountingTests(FinanceApp app) : IClassFixture<FinanceApp>
{
    private static readonly CancellationToken None = CancellationToken.None;
    private static string Ago(int days) => DateOnly.FromDateTime(DateTime.Now).AddDays(-days).ToString("yyyy-MM-dd");

    private Task<Person> NewAsync() => app.NewPersonAsync("wc" + Guid.NewGuid().ToString("N")[..8]);
    private static async Task<Guid> IdAsync(Task<JsonElement> made) => (await made).GetProperty("id").GetGuid();

    private static async Task<HttpResponseMessage> PostAsync(Person p, string url, params (string, string)[] fields)
    {
        var request = Person.Request(HttpMethod.Post, url, null, p.Cookie);
        request.Content = new FormUrlEncodedContent([.. fields.Select(f => new KeyValuePair<string, string>(f.Item1, f.Item2)), new("_", "1")]);
        return await p.SendRawAsync(request);
    }

    private static async Task<string> HtmlAsync(Person p, string url) =>
        System.Net.WebUtility.HtmlDecode(await (await p.RawGetAsync(url, withCookie: true)).Content.ReadAsStringAsync(None)).Replace('\u00a0', ' ');

    private static async Task<decimal> TotalAsync(Person p) =>
        decimal.Parse((await p.OkAsync(p.Get("/api/wealth"))).GetProperty("total").GetProperty("amount").GetString()!, CultureInfo.InvariantCulture);

    /// <summary>The course on an earlier day and on today.</summary>
    private static async Task<(decimal Then, decimal Now)> CourseAsync(Person p)
    {
        var points = (await p.OkAsync(p.Get($"/api/wealth/history?from={Ago(20)}&step=day"))).GetProperty("points").EnumerateArray()
            .ToDictionary(x => x.GetProperty("day").GetString()!, x => decimal.Parse(x.GetProperty("total").GetString()!, CultureInfo.InvariantCulture));
        return (points[Ago(5)], points[Ago(0)]);
    }

    private static async Task<Guid> AccountAsync(Person p, string name, string kind, decimal amount)
    {
        var id = await IdAsync(p.OkAsync(p.Post("/api/accounts", new { name, kind, currency = "EUR" })));
        await p.OkAsync(p.Post($"/api/accounts/{id}/balances", new { amount, currency = "EUR", asOf = Ago(10) }));
        return id;
    }

    private static Task<HttpResponseMessage> AccountBoxAsync(Person p, Guid account, bool on) =>
        PostAsync(p, "/accounts/counting", ("figure", "worth"), ("shown", account.ToString()), ("account", on ? account.ToString() : ""));

    private static Task<HttpResponseMessage> ThingBoxAsync(Person p, string kind, Guid id, bool on) =>
        PostAsync(p, "/accounts/counting", on ? [("thing", kind), ("id", id.ToString()), ("figure", "worth")] : [("thing", kind), ("id", id.ToString())]);

    // the tick of a row on Vermögen
    private static Task<HttpResponseMessage> TickAsync(Person p, string kind, Guid id, bool on) =>
        PostAsync(p, "/wealth", ("thing", kind), ("id", id.ToString()), ("done", on ? "true" : "false"), ("range", "3m"));

    /// <summary>The names of the things as they stand on Vermögen, in order.</summary>
    private static async Task<string> OrderAsync(Person p)
    {
        var page = await HtmlAsync(p, "/wealth");
        return string.Join(",", new[] { "Alltag Beispiel", "Depot Beispiel", "Uhr Beispiel", "Privatkredit Beispiel" }.OrderBy(n => page.IndexOf(">" + n + "</a>", StringComparison.Ordinal)));
    }

    [Fact]
    public async Task Each_kind_is_left_out_of_the_sum_and_the_course_and_counted_again()
    {
        FinanceApp.SkipIfMissing();
        var p = await NewAsync();
        var account = await AccountAsync(p, "Alltag Beispiel", "current", 1000m);
        var depot = await AccountAsync(p, "Depot Beispiel", "depot", 500m);
        var asset = await IdAsync(p.OkAsync(p.Post("/api/assets", new { name = "Uhr Beispiel", kind = "collectible", currency = "EUR", amount = 2000m, valuedOn = Ago(10), acquiredOn = Ago(10) })));
        var loan = await IdAsync(p.OkAsync(p.Post("/api/loans", new { name = "Privatkredit Beispiel", kind = "private", currency = "EUR", amount = 300m, asOf = Ago(10) })));
        Assert.Equal(3200m, await TotalAsync(p));

        var cases = new (Func<bool, Task<HttpResponseMessage>> Set, decimal Without, string Name)[]
        {
            (on => AccountBoxAsync(p, account, on), 2200m, "Alltag Beispiel"),
            (on => AccountBoxAsync(p, depot, on), 2700m, "Depot Beispiel"),
            (on => ThingBoxAsync(p, "asset", asset, on), 1200m, "Uhr Beispiel"),
            (on => ThingBoxAsync(p, "loan", loan, on), 3500m, "Privatkredit Beispiel"),
            (on => PostAsync(p, $"/wealth/assets/{asset}", ("active", on ? "1" : "0")), 1200m, "Uhr Beispiel"),
            (on => PostAsync(p, $"/wealth/loans/{loan}", ("active", on ? "1" : "0")), 3500m, "Privatkredit Beispiel"),
            (on => TickAsync(p, "account", account, on), 2200m, "Alltag Beispiel"),
            (on => TickAsync(p, "account", depot, on), 2700m, "Depot Beispiel"),
            (on => TickAsync(p, "asset", asset, on), 1200m, "Uhr Beispiel"),
            (on => TickAsync(p, "loan", loan, on), 3500m, "Privatkredit Beispiel"),
        };
        var order = await OrderAsync(p);
        Assert.DoesNotContain("zählt nicht mit", await HtmlAsync(p, "/wealth"));
        foreach (var (set, without, name) in cases)
        {
            Assert.Equal(HttpStatusCode.SeeOther, (await set(false)).StatusCode);
            Assert.Equal(without, await TotalAsync(p));
            Assert.Equal((without, without), await CourseAsync(p));
            var page = await HtmlAsync(p, "/wealth");
            Assert.Contains(name, page);
            Assert.Contains("zählt nicht mit", page);
            Assert.Equal(order, await OrderAsync(p));                                  // what is left out stays in its place
            Assert.Equal(HttpStatusCode.SeeOther, (await set(true)).StatusCode);      // the way back is the same key
            Assert.Equal(3200m, await TotalAsync(p));
            Assert.Equal((3200m, 3200m), await CourseAsync(p));
        }
    }

    [Fact]
    public async Task Another_persons_thing_or_loan_is_refused_and_an_edit_keeps_what_was_decided()
    {
        FinanceApp.SkipIfMissing();
        var (mine, other) = (await NewAsync(), await NewAsync());
        var account = await AccountAsync(mine, "Alltag Beispiel", "current", 100m);
        var asset = await IdAsync(mine.OkAsync(mine.Post("/api/assets", new { name = "Uhr Beispiel", kind = "collectible", currency = "EUR", amount = 2000m, valuedOn = Ago(10) })));
        var loan = await IdAsync(mine.OkAsync(mine.Post("/api/loans", new { name = "Privatkredit Beispiel", kind = "private", currency = "EUR", amount = 300m, asOf = Ago(10) })));
        foreach (var answer in new[] { await ThingBoxAsync(other, "asset", asset, false), await ThingBoxAsync(other, "loan", loan, false), await PostAsync(other, $"/wealth/assets/{asset}", ("active", "0")), await PostAsync(other, $"/wealth/loans/{loan}", ("active", "0")),
            await TickAsync(other, "asset", asset, false), await TickAsync(other, "loan", loan, false), await TickAsync(other, "account", account, false) })
            Assert.NotEqual(HttpStatusCode.SeeOther, answer.StatusCode);
        Assert.Equal((true, true), (await app.Db.ScalarAsync<bool>("select in_net_worth from assets where id = $1", None, asset), await app.Db.ScalarAsync<bool>("select in_net_worth from loans where id = $1", None, loan)));
        Assert.True(await app.Db.ScalarAsync<bool>("select in_net_worth from accounts where id = $1", None, account));
        Assert.DoesNotContain("Uhr Beispiel", await HtmlAsync(other, "/accounts/counting"));
        // things of value and loans have the one column that applies to them: no dashes
        var counting = await HtmlAsync(mine, "/accounts/counting");
        Assert.DoesNotContain("cn-no", counting[counting.IndexOf("Sachwerte", StringComparison.Ordinal)..]);

        await ThingBoxAsync(mine, "asset", asset, false);
        await ThingBoxAsync(mine, "loan", loan, false);
        await mine.OkAsync(mine.Put($"/api/assets/{asset}", new { name = "Uhr Beispiel neu", kind = "collectible", currency = "EUR" }));
        await mine.OkAsync(mine.Put($"/api/loans/{loan}", new { name = "Privatkredit neu", kind = "private", currency = "EUR" }));
        Assert.Equal((false, false), (await app.Db.ScalarAsync<bool>("select in_net_worth from assets where id = $1", None, asset), await app.Db.ScalarAsync<bool>("select in_net_worth from loans where id = $1", None, loan)));
    }

    [Fact]
    public async Task A_loan_on_a_loan_account_counts_as_that_account()
    {
        FinanceApp.SkipIfMissing();
        var p = await NewAsync();
        var account = await AccountAsync(p, "Darlehen Beispiel", "loan", -400m);
        var loan = await IdAsync(p.OkAsync(p.Post("/api/loans", new { name = "Kredit am Konto", kind = "installment", currency = "EUR", accountId = account })));
        Assert.Equal(-400m, await TotalAsync(p));
        await PostAsync(p, $"/wealth/loans/{loan}", ("active", "0"));
        Assert.Equal(0m, await TotalAsync(p));
        Assert.False(await app.Db.ScalarAsync<bool>("select in_net_worth from accounts where id = $1", None, account));
        Assert.Contains("zählt als Konto Darlehen Beispiel", await HtmlAsync(p, "/accounts/counting"));
        await AccountBoxAsync(p, account, true);
        Assert.Equal(-400m, await TotalAsync(p));
        Assert.True((await p.OkAsync(p.Get($"/api/loans/{loan}"))).GetProperty("inNetWorth").GetBoolean());
    }
}
