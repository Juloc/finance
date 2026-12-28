using System.Net;
using Finance.Start;

namespace Finance.Tests;

/// <summary>"Karte zusammenstellen" over the board, as a browser posts it: the choice is made to hold, only the person's own parts are taken, the card takes its place and "Zurück" brings the board back. Invented data only (SEC-06).</summary>
public class StartOwnWindowTests(FinanceApp app) : IClassFixture<FinanceApp>
{
    private static readonly CancellationToken None = CancellationToken.None;

    private async Task<Person> PersonAsync() => await app.NewPersonAsync("win" + Guid.NewGuid().ToString("N")[..8]);

    private static async Task<(HttpResponseMessage Response, string Html)> PostAsync(Person p, string url, params (string Name, string Value)[] fields)
    {
        var request = Person.Request(HttpMethod.Post, url, null, p.Cookie);
        request.Content = new FormUrlEncodedContent([.. fields.Select(f => new KeyValuePair<string, string>(f.Name, f.Value)), new("_", "1")]);
        var response = await p.SendRawAsync(request);
        return (response, WebUtility.HtmlDecode(await response.Content.ReadAsStringAsync(None)));
    }

    private static async Task<System.Text.Json.JsonElement[]> CardsAsync(Person p) =>
        [.. (await p.OkAsync(p.Post("/api/start/layout", new { @do = "show" }))).GetProperty("pc").EnumerateArray()];

    [Fact]
    public async Task The_window_shows_the_choice_and_stores_only_one_that_holds()
    {
        FinanceApp.SkipIfMissing();
        var (anna, ben) = (await PersonAsync(), await PersonAsync());
        var account = await anna.AccountAsync("Giro Fenster");
        await anna.OkAsync(anna.Post($"/api/accounts/{account}/balances", new { amount = 4321m, currency = "EUR", asOf = DateTime.Now.ToString("yyyy-MM-dd") }));
        await anna.AccountAsync("Spar Fenster");
        var foreign = await ben.AccountAsync("Giro Fremd");

        var opened = WebUtility.HtmlDecode(await (await anna.RawGetAsync("/?edit=1&device=pc&own=new", withCookie: true)).Content.ReadAsStringAsync(None));
        Assert.Contains("id=\"sp-make\"", opened);
        Assert.Contains("class=\"ge ge-", opened);
        Assert.Equal(HttpStatusCode.NotFound, (await anna.RawGetAsync("/?edit=1&device=pc&own=nothing", withCookie: true)).StatusCode);

        // a choice by script is answered with the window alone, in few trips
        var url = "/?edit=1&device=pc&own=new";
        var (look, html) = await PostAsync(anna, url, ("do", "own"), ("for", "accounts"), ("what", "accounts"), ("how", "meters"), ("ids", account.ToString("D")));
        Assert.Contains("Giro Fenster", html);
        Assert.DoesNotContain("class=\"ge ge-", html);
        var counts = look.Headers.GetValues("X-Base-Counts").Single();
        Assert.True(PageBudgetTests.TripsOf(counts) <= 3, counts);

        // nothing chosen: "Übernehmen" is locked and stores nothing
        var (_, none) = await PostAsync(anna, url, ("do", "own-apply"), ("for", "accounts"), ("what", "accounts"), ("how", "meters"));
        Assert.Matches("<button[^>]*value=\"own-apply\"[^>]*disabled|<button[^>]*disabled[^>]*value=\"own-apply\"", none);
        Assert.DoesNotContain(await CardsAsync(anna), c => c.GetProperty("kind").GetString() == "own");

        // another person's account is refused and nothing is stored
        var (refused, _) = await PostAsync(anna, url, ("do", "own-apply"), ("for", "accounts"), ("what", "accounts"), ("how", "meters"), ("ids", foreign.ToString("D")));
        Assert.False(refused.IsSuccessStatusCode || refused.StatusCode == HttpStatusCode.SeeOther);
        var tool = await anna.Post("/api/start/layout", new { @do = "put", settings = new Dictionary<string, string> { ["what"] = "accounts", ["how"] = "meters", ["ids"] = foreign.ToString("D") } });
        Assert.Equal(HttpStatusCode.BadRequest, tool.Status);
        Assert.DoesNotContain(await CardsAsync(anna), c => c.GetProperty("kind").GetString() == "own");

        // budgets have no course: the way of showing is put right, and what does not apply is left out
        await PostAsync(anna, url, ("do", "own-apply"), ("for", "budgets"), ("what", "budgets"), ("how", "line"), ("months", "3"), ("compare", "month"), ("target", "500"), ("colour", "2"), ("split", "apart"));
        var own = (await CardsAsync(anna)).Single(c => c.GetProperty("kind").GetString() == "own");
        var settings = own.GetProperty("settings").EnumerateObject().ToDictionary(x => x.Name, x => x.Value.GetString());
        Assert.Equal(["colour", "how", "what"], settings.Keys.Order());
        Assert.Equal("meters", settings["how"]);

        // a ready card changed becomes an own card at its place; "Zurück" brings it back
        var before = (await CardsAsync(anna)).Select(c => c.GetProperty("id").GetString()).ToList();
        var at = before.IndexOf("spending");
        await PostAsync(anna, "/?edit=1&device=pc&own=spending", ("do", "own-apply"), ("for", "spending"), ("what", "spending"), ("how", "number"), ("title", "Meins"));
        var changed = await CardsAsync(anna);
        Assert.Equal(("own", "Meins", 1), (changed[at].GetProperty("kind").GetString(), changed[at].GetProperty("title").GetString(), changed[at].GetProperty("width").GetInt32()));
        await anna.OkAsync(anna.Post("/api/start/layout", new { @do = "undo" }));
        Assert.Equal(before, (await CardsAsync(anna)).Select(c => c.GetProperty("id").GetString()));
    }

    [Fact]
    public async Task Without_script_the_key_Vorschau_draws_the_page_with_the_choice_over_the_board()
    {
        FinanceApp.SkipIfMissing();
        var p = await PersonAsync();
        await p.AccountAsync("Giro Ohne");
        var url = "/?edit=1&device=pc&own=new";
        var opened = WebUtility.HtmlDecode(await (await p.RawGetAsync(url, withCookie: true)).Content.ReadAsStringAsync(None));
        var token = System.Text.RegularExpressions.Regex.Match(opened, "id=\"sp-make\".*?name=\"_token\" value=\"([^\"]+)\"", System.Text.RegularExpressions.RegexOptions.Singleline).Groups[1].Value;
        var request = Person.Request(HttpMethod.Post, url, null, p.Cookie);
        request.Headers.Remove("X-Base");
        request.Content = new FormUrlEncodedContent([new("_token", token), new("do", "own"), new("for", "accounts"), new("what", "accounts"), new("how", "meters"), new("title", "Ohne Skript")]);
        var response = await p.SendRawAsync(request);
        var html = WebUtility.HtmlDecode(await response.Content.ReadAsStringAsync(None));
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Contains("class=\"ge ge-", html);
        Assert.Contains("id=\"sp-make\"", html);
        Assert.Contains("Ohne Skript", html);
        Assert.Contains("Giro Ohne", html);
    }

    [Fact]
    public void A_group_whose_things_are_all_ticked_is_kept_as_the_group()
    {
        static OwnPart Part(string id, string? group = null) => new(id, id, null, "bank", 0, 1m, null, [], 1m, 1m, 1m) { Group = group, InAll = group is null };
        var data = new OwnData(OwnCard.Worth, [Part("accounts"), Part("debts"), Part("a", "accounts"), Part("b", "accounts"), Part("c", "debts")]);

        Assert.Equal(["accounts", "c-gone"], OwnPick.Gather(["a", "b", "c-gone"], data));
        Assert.Equal(["a"], OwnPick.Gather(["a"], data));
        Assert.Equal(["accounts", "debts"], OwnPick.Gather(["a", "b", "c"], data).Order());
        Assert.Empty((OwnPick.New with { Ids = OwnPick.Gather(["a", "b", "c"], data) }).Shape(data).Card.Ids);
        Assert.Empty(OwnPick.Gather([], data));
    }

    [Fact]
    public void The_shape_follows_the_choice()
    {
        static OwnPart Part(string id, bool inAll = true) => new(id, id, null, "bank", 0, 1m, null, [.. Enumerable.Repeat<decimal?>(1m, 12)], 1m, 1m, 1m) { InAll = inAll };
        var data = new OwnData(OwnCard.Accounts, [Part("a"), Part("b"), Part("c", inAll: false)]);
        var pick = OwnPick.New with { What = OwnCard.Accounts, How = OwnCard.Bars, Apart = true, Colour = 4, Target = "1.500", Compare = "month" };

        var all = pick.Shape(data);
        Assert.Equal((0, false, true, true, false, true), (all.Card.Ids.Count, all.Nothing, all.Split, all.Course, all.Colour, all.Which));
        Assert.Equal((1500m, "month", null), (all.Card.Target!.Value, all.Card.Compare, all.Card.Colour));
        Assert.Equal(["a", "c"], (pick with { Ids = ["a", "c", "gone"] }).Shape(data).Card.Ids);
        Assert.True((pick with { Ids = [] }).Shape(data).Nothing);
        var one = (pick with { Ids = ["a"] }).Shape(data);
        Assert.Equal((false, true, 4), (one.Split, one.Colour, one.Card.Colour!.Value));
        var ring = (pick with { How = OwnCard.Pie }).Shape(data);
        Assert.Equal((false, false, false, true, null, 12), (ring.Split, ring.Course, ring.Colour, ring.Compare, ring.Card.Target, ring.Card.Months));
        Assert.Equal("meters", (pick with { What = OwnCard.Budgets, How = OwnCard.Line }).Shape(data).Card.How);
        Assert.False((pick with { What = OwnCard.InOut, How = OwnCard.Line }).Shape(data).Split);
        Assert.Null(OwnPick.Amount("-5"));
        Assert.Equal(12.5m, OwnPick.Amount("12,50 €"));
    }
}
