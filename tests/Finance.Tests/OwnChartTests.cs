using System.Net;
using System.Text.Json;
using Base.Data;
using Finance.Analysis;

namespace Finance.Tests;

/// <summary>Analyse › Eigene: the rule of the stored charts, whose they are, and the pages as a browser posts them. Invented data only (SEC-06).</summary>
public class OwnChartTests(FinanceApp app) : IClassFixture<FinanceApp>
{
    private static readonly CancellationToken None = CancellationToken.None;

    private async Task<Person> PersonAsync() => await app.NewPersonAsync("own" + Guid.NewGuid().ToString("N")[..8]);

    private static Dictionary<string, string> Accounts(params Guid[] ids)
    {
        var settings = new Dictionary<string, string> { ["what"] = "accounts", ["how"] = "meters" };
        if (ids.Length > 0) settings["ids"] = string.Join(',', ids.Select(i => i.ToString("D")));
        return settings;
    }

    private static async Task<JsonElement[]> ChartsAsync(Person p) => [.. (await p.OkAsync(p.Get("/api/own-charts"))).EnumerateArray()];

    private static async Task<string[]> TitlesAsync(Person p) => [.. (await ChartsAsync(p)).Select(c => c.GetProperty("title").GetString()!)];

    private static async Task<string> PutAsync(Person p, string title, string? id = null, Dictionary<string, string>? settings = null) =>
        (await p.OkAsync(p.Post("/api/own-charts", new { @do = "put", id, title, settings = settings ?? Accounts() }))).GetProperty("id").GetString()!;

    private static async Task<(HttpResponseMessage Response, string Html)> PostAsync(Person p, string url, params (string Name, string Value)[] fields)
    {
        var request = Person.Request(HttpMethod.Post, url, null, p.Cookie);
        request.Content = new FormUrlEncodedContent([.. fields.Select(f => new KeyValuePair<string, string>(f.Name, f.Value)), new("_", "1")]);
        var response = await p.SendRawAsync(request);
        return (response, WebUtility.HtmlDecode(await response.Content.ReadAsStringAsync(None)));
    }

    private static async Task<string> PageAsync(Person p, string url) => WebUtility.HtmlDecode(await (await p.RawGetAsync(url, withCookie: true)).Content.ReadAsStringAsync(None));

    [Fact]
    public void The_rule_refuses_what_is_not_a_chart_and_keeps_what_is()
    {
        static string? Norm(string json) { using var d = JsonDocument.Parse(json); return OwnCharts.Normalize(d.RootElement); }
        var good = new OwnCharts([new("a", "Meins", Accounts()), new("b", null, new Dictionary<string, string> { ["what"] = "worth", ["how"] = "line" })]).Remove("a");

        var back = OwnCharts.Read(good.Write());
        Assert.Equal(good.Write(), back.Write());
        Assert.Equal(["a", "b"], back.Restore().Charts.Select(c => c.Id));

        Assert.Null(Norm("""{"charts":[{"id":"a","settings":{"what":"nothing"}}]}"""));
        Assert.Null(Norm("""{"charts":[{"id":"a","settings":{"what":"accounts"},"more":1}]}"""));
        Assert.Null(Norm("""{"charts":[{"id":"a","settings":{"what":"accounts"}},{"id":"a","settings":{"what":"worth"}}]}"""));
        Assert.Null(Norm("""{"charts":[{"id":"a","title":"01234567890123456789012345678901234567890","settings":{"what":"accounts"}}]}"""));
        Assert.Null(Norm("[]"));
        var full = Enumerable.Range(0, 21).Select(i => new OwnChart("c" + i, null, Accounts())).ToList();
        Assert.Null(Norm(new OwnCharts(full).Write()));
        Assert.NotNull(Norm(new OwnCharts([.. full.Take(20)]).Write()));
        Assert.Null(new OwnCharts([.. full.Take(20)]).Put(full[20]));
    }

    [Fact]
    public async Task Charts_keep_their_order_and_come_back_and_are_nobody_elses()
    {
        FinanceApp.SkipIfMissing();
        var (anna, ben) = (await PersonAsync(), await PersonAsync());
        var account = await anna.AccountAsync("Giro Eigene");
        var foreign = await ben.AccountAsync("Giro Fremd");

        var first = await PutAsync(anna, "Eins", settings: Accounts(account));
        var second = await PutAsync(anna, "Zwei");
        await anna.OkAsync(anna.Post("/api/own-charts", new { @do = "up", id = second }));
        Assert.Equal(["Zwei", "Eins"], await TitlesAsync(anna));
        await anna.OkAsync(anna.Post("/api/own-charts", new { @do = "remove", id = second }));
        Assert.Equal(["Eins"], await TitlesAsync(anna));
        await anna.OkAsync(anna.Post("/api/own-charts", new { @do = "restore" }));
        Assert.Equal(["Zwei", "Eins"], await TitlesAsync(anna));

        // another person neither sees nor changes them, and cannot name a part that is not theirs
        Assert.Empty(await ChartsAsync(ben));
        foreach (var what in new[] { "remove", "up", "put" })
            Assert.Equal(HttpStatusCode.NotFound, (await ben.Post("/api/own-charts", new { @do = what, id = first, settings = Accounts() })).Status);
        Assert.Equal(HttpStatusCode.BadRequest, (await ben.Post("/api/own-charts", new { @do = "put", settings = Accounts(account) })).Status);
        Assert.Equal(HttpStatusCode.BadRequest, (await anna.Post("/api/own-charts", new { @do = "put", id = first, settings = Accounts(foreign) })).Status);
        Assert.Equal(["Zwei", "Eins"], await TitlesAsync(anna));
        Assert.Empty(await ChartsAsync(ben));
        Assert.DoesNotContain("Giro Eigene", await PageAsync(ben, "/analysis/own"));

        // the twenty-first is refused
        for (var i = 2; i < OwnCharts.Most; i++) await PutAsync(anna, "Nr " + i);
        Assert.Equal(HttpStatusCode.BadRequest, (await anna.Post("/api/own-charts", new { @do = "put", settings = Accounts() })).Status);
        Assert.Equal(OwnCharts.Most, (await ChartsAsync(anna)).Length);
    }

    [Fact]
    public async Task The_pages_make_change_delete_and_put_a_chart_on_Start()
    {
        FinanceApp.SkipIfMissing();
        var p = await PersonAsync();
        var account = await p.AccountAsync("Giro Seite");
        await p.OkAsync(p.Post($"/api/accounts/{account}/balances", new { amount = 4321m, currency = "EUR", asOf = DateTime.Now.ToString("yyyy-MM-dd") }));

        Assert.Contains("/analysis/own/new?like=spending", await PageAsync(p, "/analysis/own"));
        Assert.Contains("id=\"sp-make\"", await PageAsync(p, "/analysis/own/new?like=spending"));

        // a choice by script is answered with the window alone
        var (_, look) = await PostAsync(p, "/analysis/own/new", ("do", "own"), ("for", "accounts"), ("what", "accounts"), ("how", "meters"), ("ids", account.ToString("D")));
        Assert.Contains("Giro Seite", look);
        Assert.DoesNotContain("class=\"oc", look);

        await PostAsync(p, "/analysis/own/new", ("do", "own-apply"), ("for", "accounts"), ("what", "accounts"), ("how", "meters"), ("title", "Meine Konten"));
        var id = (await ChartsAsync(p)).Single().GetProperty("id").GetString()!;
        var list = await PageAsync(p, "/analysis/own");
        Assert.Contains("Meine Konten", list);
        Assert.Contains("Giro Seite", list);
        Assert.Contains($"/analysis/own/{id}/edit", list);

        await PostAsync(p, $"/analysis/own/{id}/edit", ("do", "own-apply"), ("for", "accounts"), ("what", "accounts"), ("how", "number"), ("title", "Anders"));
        Assert.Equal(["Anders"], await TitlesAsync(p));
        Assert.Equal(HttpStatusCode.NotFound, (await p.RawGetAsync("/analysis/own/nothing/edit", withCookie: true)).StatusCode);

        // on Start: one card at the end of both devices
        await PostAsync(p, "/analysis/own", ("do", "start"), ("id", id));
        var board = await p.OkAsync(p.Post("/api/start/layout", new { @do = "show" }));
        var (pc, phone) = (board.GetProperty("pc").EnumerateArray().Last(), board.GetProperty("phone").EnumerateArray().Last());
        Assert.Equal(("own", "Anders"), (pc.GetProperty("kind").GetString(), pc.GetProperty("title").GetString()));
        Assert.Equal(pc.GetProperty("id").GetString(), phone.GetProperty("id").GetString());

        await PostAsync(p, "/analysis/own", ("do", "remove"), ("id", id));
        Assert.Empty(await ChartsAsync(p));
        await PostAsync(p, "/analysis/own?undo=1");
        Assert.Equal(["Anders"], await TitlesAsync(p));
    }

    [Fact]
    public async Task A_person_without_rights_cannot_save()
    {
        FinanceApp.SkipIfMissing();
        var p = await app.NewPersonWithoutRightsAsync("own" + Guid.NewGuid().ToString("N")[..8]);

        var (saved, _) = await PostAsync(p, "/analysis/own/new", ("do", "own-apply"), ("for", "accounts"), ("what", "accounts"), ("how", "meters"));
        Assert.Equal(HttpStatusCode.Forbidden, saved.StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await p.Post("/api/own-charts", new { @do = "put", settings = Accounts() })).Status);
        Assert.Equal(0L, await app.Db.ScalarAsync<long>("select count(*) from user_settings where user_id = $1 and key = $2", None, p.Id, OwnCharts.Key));
    }
}
