using System.Net;
using System.Text.RegularExpressions;
using Base.Data;

namespace Finance.Tests;

/// <summary>The page of a tax year with the cases of one merchant as one row (PAGES.md): deciding all of them or some, what an undo brings back, and that nobody decides for another person. Invented data only (SEC-06).</summary>
public class TaxGroupTests(FinanceApp app) : IClassFixture<FinanceApp>
{
    private static readonly CancellationToken None = CancellationToken.None;

    private static async Task<string> PageAsync(Person p, string url)
    {
        var r = await p.RawGetAsync(url, withCookie: true);
        Assert.Equal(HttpStatusCode.OK, r.StatusCode);
        return WebUtility.HtmlDecode(await r.Content.ReadAsStringAsync(None));
    }

    private static async Task<HttpResponseMessage> PostAsync(Person p, string url, params (string, string)[] fields)
    {
        var request = Person.Request(HttpMethod.Post, url, null, p.Cookie);
        request.Content = new FormUrlEncodedContent([.. fields.Select(f => new KeyValuePair<string, string>(f.Item1, f.Item2)), new("_", "1")]);
        return await p.SendRawAsync(request);
    }

    /// <summary>The address of the undo in the message of an answer.</summary>
    private static string Undo(HttpResponseMessage r)
    {
        var all = WebUtility.UrlDecode(WebUtility.UrlDecode(string.Join(" ", r.Headers.SelectMany(h => h.Value))));
        return Regex.Match(all, @"undo=(\d+)").Groups[1].Value;
    }

    private Task<List<string>> StateAsync(Person p) =>
        app.Db.QueryAsync("select c.status || ' ' || c.tax_code || ' ' || trim_scale(c.eligible_percent)::text from tax_candidates c join bookings b on b.id = c.booking_id where c.user_id = $1 order by b.day", r => r.GetString(0), None, p.Id);

    private Task<long> RulesAsync(Person p) => app.Db.ScalarAsync<long>("select count(*) from tax_mappings where user_id = $1", None, p.Id);

    /// <summary>A person who gave three times to the same organisation and once to another one in 2026, the year looked through.</summary>
    private async Task<(Person P, string Group)> GivenAsync()
    {
        var p = await app.NewPersonAsync("g" + Guid.NewGuid().ToString("N")[..8]);
        var account = await p.AccountAsync("Giro");
        foreach (var day in new[] { "2026-02-03", "2026-03-03", "2026-04-03" }) await p.OkAsync(p.Post("/api/bookings", new { accountId = account, day, amount = -10.10m, currency = "EUR", counterparty = "Hilfswerk Beispiel", purpose = "Spende" }));
        await p.OkAsync(p.Post("/api/bookings", new { accountId = account, day = "2026-05-03", amount = -5m, currency = "EUR", counterparty = "Hilfswerk Muster", purpose = "Spende" }));
        await p.OkAsync(p.Post("/api/tax/years/2026/analyse"));
        // the largest sum stands first
        return (p, Regex.Match(await PageAsync(p, "/tax/2026"), "/tax/2026/group/[0-9a-f]+").Value);
    }

    [Theory]
    [InlineData("")]
    [InlineData("?look=b")]
    [InlineData("?look=c")]
    public async Task The_cases_of_one_merchant_are_one_row_with_their_exact_sum(string look)
    {
        FinanceApp.SkipIfMissing();
        var (p, group) = await GivenAsync();
        var html = (await PageAsync(p, "/tax/2026" + look)).Replace('\u00a0', ' ');
        Assert.Contains("30,30 €", html);
        Assert.Equal(2, Regex.Matches(html, "/tax/2026/group/[0-9a-f]+").Select(m => m.Value).Distinct().Count());
        Assert.Equal(3, Regex.Matches(await PageAsync(p, group), "name=\"ids\"").Count);
    }

    [Fact]
    public async Task A_row_decides_all_of_its_cases_and_the_undo_brings_them_back()
    {
        FinanceApp.SkipIfMissing();
        var (p, group) = await GivenAsync();
        var before = await StateAsync(p);
        var done = await PostAsync(p, group, ("do", "confirm"), ("whole", "1"), ("back", "/tax/2026"));
        Assert.Equal(["confirmed spenden 100", "confirmed spenden 100", "confirmed spenden 100", "suggested spenden 100"], await StateAsync(p));
        await PostAsync(p, group + "?undo=" + Undo(done) + "&was=suggested&back=%2Ftax%2F2026");
        Assert.Equal(before, await StateAsync(p));
    }

    [Fact]
    public async Task Some_of_the_cases_get_another_code_and_share_with_a_rule_and_the_undo_takes_all_of_it_back()
    {
        FinanceApp.SkipIfMissing();
        var (p, group) = await GivenAsync();
        var before = await StateAsync(p);
        var ids = Regex.Matches(await PageAsync(p, group), "name=\"ids\"[^>]*value=\"([0-9a-f-]+)\"|value=\"([0-9a-f-]+)\"[^>]*name=\"ids\"").Select(m => m.Groups[1].Length > 0 ? m.Groups[1].Value : m.Groups[2].Value).ToList();
        Assert.Equal(3, ids.Count);
        var done = await PostAsync(p, group, ("do", "confirm"), ("ids", ids[0]), ("ids", ids[1]), ("code", "sonderausgaben.versicherungen"), ("percent", "50"), ("learn", "1"), ("back", "/tax/2026"));
        Assert.Equal(["suggested spenden 100", "confirmed sonderausgaben.versicherungen 50", "confirmed sonderausgaben.versicherungen 50", "suggested spenden 100"], await StateAsync(p));
        Assert.Equal(1, await RulesAsync(p));
        await PostAsync(p, group + "?undo=" + Undo(done) + "&was=suggested&code=spenden&percent=100&back=%2Ftax%2F2026");
        Assert.Equal(before, await StateAsync(p));
        Assert.Equal(0, await RulesAsync(p));
    }

    [Fact]
    public async Task Nothing_ticked_and_a_share_past_a_hundred_change_nothing_and_another_person_finds_no_group()
    {
        FinanceApp.SkipIfMissing();
        var (p, group) = await GivenAsync();
        var before = await StateAsync(p);
        await PostAsync(p, group, ("do", "confirm"), ("back", "/tax/2026"));
        await PostAsync(p, group, ("do", "confirm"), ("whole", "0"), ("percent", "120"), ("back", "/tax/2026"));
        Assert.Equal(before, await StateAsync(p));

        var (other, own) = await GivenAsync();
        var done = await PostAsync(p, group, ("do", "confirm"), ("whole", "1"), ("back", "/tax/2026"));
        var after = await StateAsync(p);
        await app.Db.ExecAsync("delete from bookings where user_id = $1", None, other.Id);
        Assert.Equal(HttpStatusCode.NotFound, (await other.RawGetAsync(own, withCookie: true)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await other.RawGetAsync(group, withCookie: true)).StatusCode);
        await PostAsync(other, group, ("do", "reject"), ("whole", "1"), ("back", "/tax/2026"));
        await PostAsync(other, group + "?undo=" + Undo(done) + "&was=suggested&back=%2Ftax%2F2026");
        Assert.Equal(after, await StateAsync(p));
    }
}
