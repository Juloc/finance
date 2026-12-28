using System.Net;
using Base.Data;
using Finance.Categories;
using Microsoft.Extensions.DependencyInjection;

namespace Finance.Tests;

/// <summary>"Aufräumen" (ARCHITECTURE 13.12): the category offered for a payee, one step for all of its bookings with the rule it teaches, and the way back. Invented data only.</summary>
public class TidyPageTests(FinanceApp app) : IClassFixture<FinanceApp>
{
    private static readonly CancellationToken None = CancellationToken.None;

    private static readonly Guid A = Guid.NewGuid(), B = Guid.NewGuid();

    [Fact]
    public void A_payee_is_offered_what_its_own_bookings_have_then_what_payees_of_the_same_first_word_have()
    {
        SeenCategory Seen(string key, string word, Guid category, long n, bool income = false) => new(key, word, income, category, n);
        Assert.Equal(A, TidySuggest.For("o.n.HALLE NORD", "HALLE", false, [Seen("o.n.HALLE NORD", "HALLE", A, 1), Seen("o.n.HALLE SUED", "HALLE", B, 9)]));
        Assert.Equal(B, TidySuggest.For("o.n.HALLE WEST", "HALLE", false, [Seen("o.n.HALLE NORD", "HALLE", A, 1), Seen("o.n.HALLE SUED", "HALLE", B, 9)]));
        Assert.Null(TidySuggest.For("o.n.HALLE WEST", "HALLE", false, [Seen("o.n.HALLE NORD", "HALLE", A, 2), Seen("o.n.HALLE SUED", "HALLE", B, 2)]));      // a tie is no answer
        Assert.Null(TidySuggest.For("o.n.HALLE WEST", "HALLE", false, [Seen("i.n.HALLE NORD", "HALLE", A, 2, income: true)]));                               // money in says nothing about money out
        Assert.Equal(("HALLE", "", "", "KIOSK"), (TidySuggest.Word("HALLE NORD"), TidySuggest.Word("DER LADEN"), TidySuggest.Word("0049 KIOSK"), TidySuggest.Word("KIOSK")));
    }

    [Fact]
    public void The_key_of_a_payee_reads_back_and_anything_else_is_none()
    {
        foreach (var key in new[] { new PayeeKey(true, A, null, null), new PayeeKey(false, null, "HALLE P.B NORD", null), new PayeeKey(false, null, null, B) }) Assert.Equal(key, PayeeKey.Parse(key.ToString()));
        foreach (var wrong in new[] { null, "", "o.n.", "x.n.HALLE", "o.m.HALLE", "o.b.1", "o-n-HALLE", "o.n." + new string('A', 500) }) Assert.Null(PayeeKey.Parse(wrong));
    }

    private async Task<Person> PersonAsync() => await app.NewPersonAsync("tp" + Guid.NewGuid().ToString("N")[..8]);

    private static async Task<Guid> CategoryAsync(Person p, string key) =>
        (await p.OkAsync(p.Get("/api/categories"))).GetProperty("items").EnumerateArray().Single(c => c.GetProperty("key").GetString() == key).GetProperty("id").GetGuid();

    private static async Task<(HttpStatusCode Status, string? Location)> PostAsync(Person p, string url, params (string, string)[] fields)
    {
        var request = Person.Request(HttpMethod.Post, url, null, p.Cookie);
        request.Content = new FormUrlEncodedContent([.. fields.Select(f => new KeyValuePair<string, string>(f.Item1, f.Item2)), new("_", "1")]);
        var r = await p.SendRawAsync(request);
        return (r.StatusCode, r.Headers.Location?.OriginalString);
    }

    private static async Task<string> HtmlAsync(Person p, string url)
    {
        var r = await p.RawGetAsync(url, withCookie: true);
        Assert.Equal(HttpStatusCode.OK, r.StatusCode);
        return WebUtility.HtmlDecode(await r.Content.ReadAsStringAsync(None));
    }

    private async Task<(Guid? Category, string? Source)> OfAsync(Guid booking) =>
        (await app.Db.QueryAsync("select category_id, category_source from bookings where id = $1", r => (r.IsDBNull(0) ? (Guid?)null : r.GetGuid(0), r.IsDBNull(1) ? null : r.GetString(1)), None, booking))[0];

    private Task<Guid> StepAsync(Person p) => app.Db.ScalarAsync<Guid>("select id from tidy_steps where user_id = $1 order by created_at desc limit 1", None, p.Id);

    private const string Payee = "o.n.PFLANZENHOF ZWEI";

    [Fact]
    public async Task One_step_orders_what_was_chosen_teaches_the_rule_and_goes_back_whole()
    {
        FinanceApp.SkipIfMissing();
        var (p, stranger) = (await PersonAsync(), await PersonAsync());
        var account = await p.AccountAsync();
        var (home, leisure) = (await CategoryAsync(p, "housing"), await CategoryAsync(p, "leisure"));
        var one = await p.BookingAsync(account, "2026-11-01", -5m, "Pflanzenhof Zwei");
        var two = await p.BookingAsync(account, "2026-11-02", -6m, "Pflanzenhof Zwei");
        var back = await p.BookingAsync(account, "2026-11-03", 6m, "Pflanzenhof Zwei");
        var other = await p.BookingAsync(account, "2026-11-04", -9m, "Schuster Drei");

        var html = await HtmlAsync(p, "/tidy?p=" + Uri.EscapeDataString(Payee));
        Assert.Contains("Pflanzenhof Zwei", html);
        Assert.Contains("Schuster Drei", html);
        Assert.Contains(one.ToString(), html);
        Assert.DoesNotContain(other.ToString(), html);

        // one is chosen, the rule takes the other of the same payee and direction; the id of another payee is left alone
        var next = "o.n.SCHUSTER DREI";
        var done = await PostAsync(p, "/tidy", ("payee", Payee), ("ids", one.ToString()), ("ids", other.ToString()), ("category", home.ToString()), ("always", "1"), ("next", next));
        Assert.Equal((HttpStatusCode.SeeOther, "/tidy?p=o.n.SCHUSTER%20DREI"), done);
        Assert.Equal((home, "manual"), await OfAsync(one));
        Assert.Equal((home, "learned"), await OfAsync(two));
        Assert.Null((await OfAsync(back)).Category);
        Assert.Null((await OfAsync(other)).Category);
        // the history names it with the way back, for its owner only
        Assert.Contains("/tidy?undo=" + await StepAsync(p) + "&from=history", await HtmlAsync(p, "/history"));
        Assert.DoesNotContain("Pflanzenhof", await HtmlAsync(stranger, "/history"));
        Assert.Equal((home, "learned"), await OfAsync(await p.BookingAsync(account, "2026-11-05", -7m, "Pflanzenhof Zwei")));

        // what the person changed since stays, the rest and the rule go back; nobody else can take it back, and nobody twice
        var step = await StepAsync(p);
        await p.OkAsync(p.Put($"/api/bookings/{two}/category", new { categoryId = leisure }));
        await PostAsync(stranger, "/tidy?undo=" + step);
        Assert.Equal((home, "manual"), await OfAsync(one));
        Assert.Equal((HttpStatusCode.SeeOther, "/history"), await PostAsync(p, "/tidy?undo=" + step + "&from=history"));
        Assert.Contains("Rückgängig gemacht", await HtmlAsync(p, "/history"));
        Assert.Null((await OfAsync(one)).Category);
        Assert.Equal((leisure, "manual"), await OfAsync(two));
        Assert.Equal(0L, await app.Db.ScalarAsync<long>("select count(*) from category_rules where user_id = $1", None, p.Id));
        await p.OkAsync(p.Put($"/api/bookings/{one}/category", new { categoryId = home }));
        await PostAsync(p, "/tidy?undo=" + step);
        Assert.Equal((home, "manual"), await OfAsync(one));
    }

    [Fact]
    public async Task A_rule_that_was_there_says_again_what_it_said_before_the_step()
    {
        FinanceApp.SkipIfMissing();
        var p = await PersonAsync();
        var account = await p.AccountAsync();
        var (home, leisure) = (await CategoryAsync(p, "housing"), await CategoryAsync(p, "leisure"));
        var one = await p.BookingAsync(account, "2026-11-01", -5m, "Pflanzenhof Zwei");
        await PostAsync(p, "/tidy", ("payee", Payee), ("all", "1"), ("category", home.ToString()), ("always", "1"));
        // the same page pressed once more does nothing over what is decided
        await PostAsync(p, "/tidy", ("payee", Payee), ("ids", one.ToString()), ("category", leisure.ToString()), ("always", "1"));
        Assert.Equal((home, "manual"), await OfAsync(one));
        Assert.Equal(1L, await app.Db.ScalarAsync<long>("select count(*) from tidy_steps where user_id = $1", None, p.Id));

        await p.OkAsync(p.Put($"/api/bookings/{one}/category", new { categoryId = (Guid?)null }));
        await PostAsync(p, "/tidy", ("payee", Payee), ("ids", one.ToString()), ("category", leisure.ToString()), ("always", "1"));
        Assert.Equal(leisure, await app.Db.ScalarAsync<Guid>("select category_id from category_rules where user_id = $1", None, p.Id));

        await PostAsync(p, "/tidy?undo=" + await StepAsync(p));

        Assert.Null((await OfAsync(one)).Category);
        Assert.Equal(home, await app.Db.ScalarAsync<Guid>("select category_id from category_rules where user_id = $1", None, p.Id));
    }

    [Fact]
    public async Task Transfers_need_no_category_are_remembered_and_go_back()
    {
        FinanceApp.SkipIfMissing();
        var p = await PersonAsync();
        var account = await p.AccountAsync();
        var one = await p.BookingAsync(account, "2026-11-01", -5m, "Pflanzenhof Zwei");
        var two = await p.BookingAsync(account, "2026-11-02", -6m, "Pflanzenhof Zwei");
        Task<string?> Mark(Guid id) => app.Db.ScalarAsync<string?>("select transfer_source from bookings where id = $1 and is_transfer and category_id is null", None, id);
        Task<long> Rules() => app.Db.ScalarAsync<long>("select count(*) from transfer_rules where user_id = $1", None, p.Id);

        await PostAsync(p, "/tidy", ("payee", Payee), ("ids", one.ToString()), ("do", "transfer"));
        Assert.Equal(("manual", null, 0L), (await Mark(one), await Mark(two), await Rules()));
        await PostAsync(p, "/tidy", ("payee", Payee), ("ids", two.ToString()), ("do", "transfer"), ("always", "1"));
        Assert.Equal(("manual", 1L), (await Mark(two), await Rules()));
        Assert.Contains("Umbuchung · 1 Buchung", await HtmlAsync(p, "/history"));

        await PostAsync(p, "/tidy?undo=" + await StepAsync(p));
        Assert.Equal(("manual", null, 0L), (await Mark(one), await Mark(two), await Rules()));
    }

    [Fact]
    public async Task Nothing_is_done_with_what_is_not_the_persons_own()
    {
        FinanceApp.SkipIfMissing();
        var (p, stranger) = (await PersonAsync(), await PersonAsync());
        var booking = await p.BookingAsync(await p.AccountAsync(), "2026-11-01", -5m, "Pflanzenhof Zwei");
        var (mine, theirs) = (await CategoryAsync(p, "housing"), await CategoryAsync(stranger, "housing"));

        await PostAsync(stranger, "/tidy", ("payee", Payee), ("ids", booking.ToString()), ("category", theirs.ToString()), ("always", "1"));
        await PostAsync(p, "/tidy", ("payee", Payee), ("ids", booking.ToString()), ("category", theirs.ToString()));
        await PostAsync(p, "/tidy", ("payee", "o.n.NIEMAND"), ("ids", booking.ToString()), ("category", mine.ToString()));
        await PostAsync(p, "/tidy", ("payee", Payee), ("category", mine.ToString()));                                             // no booking chosen

        Assert.Null((await OfAsync(booking)).Category);
        Assert.Equal(0L, await app.Db.ScalarAsync<long>("select count(*) from tidy_steps where user_id = any($1)", None, new[] { p.Id, stranger.Id }));
        Assert.DoesNotContain("Pflanzenhof", await HtmlAsync(stranger, "/tidy?p=" + Uri.EscapeDataString(Payee)));
    }

    /// <summary>On a narrow window several payees are ticked and get one category together: one press, one way back.</summary>
    [Fact]
    public async Task Several_ticked_payees_get_one_category_and_go_back_together()
    {
        FinanceApp.SkipIfMissing();
        var p = await PersonAsync();
        var account = await p.AccountAsync();
        var one = await p.BookingAsync(account, "2026-11-01", -5m, "Pflanzenhof Zwei");
        var two = await p.BookingAsync(account, "2026-11-02", -6m, "Radwerk Drei");
        var other = await p.BookingAsync(account, "2026-11-03", -7m, "Segelhafen Vier");
        var category = await app.Db.ScalarAsync<Guid>("select id from categories where user_id = $1 and parent_id is null order by sort, name limit 1", None, p.Id);
        const string first = "o.n.PFLANZENHOF ZWEI", second = "o.n.RADWERK DREI";
        async Task<HttpResponseMessage> Send(string path, params KeyValuePair<string, string>[] fields)
        {
            var request = Person.Request(HttpMethod.Post, path, null, p.Cookie);
            request.Content = new FormUrlEncodedContent(fields);
            return await p.SendRawAsync(request);
        }

        var window = WebUtility.HtmlDecode(await (await Send("/tidy", new("payees", first), new("payees", second), new("do", "choose"))).Content.ReadAsStringAsync(None));
        Assert.Contains($"name=\"payees\" value=\"{first}\"", window);
        Assert.Contains($"name=\"payees\" value=\"{second}\"", window);

        await Send("/tidy", new("payees", first), new("payees", second), new("category", category.ToString()));
        Assert.Equal((category, category), ((await OfAsync(one)).Category, (await OfAsync(two)).Category));
        Assert.Null((await OfAsync(other)).Category);

        await Send("/tidy?undo=" + await app.Db.ScalarAsync<Guid>("select distinct batch_id from tidy_steps where user_id = $1", None, p.Id));
        Assert.Null((await OfAsync(one)).Category);
        Assert.Null((await OfAsync(two)).Category);
    }

    [Fact]
    public async Task The_window_with_all_categories_keeps_what_was_chosen_for_one_payee()
    {
        FinanceApp.SkipIfMissing();
        var p = await PersonAsync();
        var account = await p.AccountAsync();
        var one = await p.BookingAsync(account, "2026-11-01", -5m, "Pflanzenhof Zwei");
        await p.BookingAsync(account, "2026-11-02", -6m, "Pflanzenhof Zwei");
        var request = Person.Request(HttpMethod.Post, "/tidy", null, p.Cookie);
        request.Content = new FormUrlEncodedContent([new("payee", Payee), new("ids", one.ToString()), new("always", "on"), new("do", "choose")]);
        var html = WebUtility.HtmlDecode(await (await p.SendRawAsync(request)).Content.ReadAsStringAsync(None));

        Assert.Contains("Kategorie wählen", html);
        Assert.Contains($"name=\"ids\" value=\"{one}\"", html);
        Assert.Contains("name=\"always\" value=\"on\"", html);
        Assert.Null((await OfAsync(one)).Category);
    }
}
