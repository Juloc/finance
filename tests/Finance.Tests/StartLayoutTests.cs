using Base.Data;
using System.Net;
using System.Text.Json;
using Finance.Start;

namespace Finance.Tests;

/// <summary>The start board (ARCHITECTURE 16.11): the cards are a setting of the person (<c>start.board</c>), checked on every write; "Anpassen" is the same page with the base's board editing.</summary>
public partial class StartLayoutTests(FinanceApp app) : IClassFixture<FinanceApp>
{
    private static readonly CancellationToken None = CancellationToken.None;

    private async Task<Person> PersonAsync(bool withAccount = true)
    {
        var p = await app.NewPersonAsync("layout" + Guid.NewGuid().ToString("N")[..8]);
        if (withAccount) await p.OkAsync(p.Post($"/api/accounts/{await p.AccountAsync("Giro Layout")}/balances", new { amount = 100m, currency = "EUR", asOf = DateTime.Now.ToString("yyyy-MM-dd") }));
        return p;
    }

    private static async Task<string[]> IdsAsync(Person p, string device = "pc") =>
        [.. (await p.OkAsync(p.Get("/api/start/layout"))).GetProperty(device).EnumerateArray().Select(w => w.GetProperty("id").GetString()!)];

    private static async Task<(HttpStatusCode Status, string? Code, string? Field)> EditAsync(Person p, object edit)
    {
        var (status, body) = await p.Post("/api/start/layout", edit);
        var code = body.ValueKind == JsonValueKind.Object && body.TryGetProperty("error", out var e) ? e.GetString() : null;
        var field = body.ValueKind == JsonValueKind.Object && body.TryGetProperty("fields", out var f) && f.ValueKind == JsonValueKind.Object ? f.EnumerateObject().FirstOrDefault().Name : null;
        return (status, code, field);
    }

    private Task<long> RowsAsync(Person p, string key = BoardLayout.Key) => app.Db.ScalarAsync<long>("select count(*) from user_settings where user_id = $1 and key = $2", None, p.Id, key);

    private static async Task<string> PageAsync(Person p, string path = "/") => WebUtility.HtmlDecode(await (await p.RawGetAsync(path, withCookie: true)).Content.ReadAsStringAsync(None));

    private static readonly string[] Pc = ["free", "owed", "worth", "income", "spending", "left", "important", "flow", "budgets", "categories", "wealth"];

    [Fact]
    public async Task Without_a_stored_board_the_page_is_the_default_one_and_reading_writes_nothing()
    {
        FinanceApp.SkipIfMissing();
        var p = await PersonAsync();
        Assert.Equal(Pc, await IdsAsync(p));
        Assert.Equal(["free", "owed", "worth", "income", "spending", "important", "budgets", "wealth"], await IdsAsync(p, "phone"));
        var html = await PageAsync(p);
        Assert.Contains("gr-c4 gr-w1 gr-nophone", html);                  // "left" is the fourth figure of its row, and not on a phone
        Assert.Contains("class=\"fg", html);
        Assert.Contains("href=\"/?edit=1\"", html);
        Assert.Equal(0, await RowsAsync(p));
    }

    [Fact]
    public async Task An_old_layout_is_shown_as_a_board_and_stays_as_it_was()
    {
        FinanceApp.SkipIfMissing();
        var p = await PersonAsync();
        var old = new object[] { new { id = "w1", kind = "recent", width = 2, title = "Zuletzt", settings = new { rows = "8" } }, new { id = "w2", kind = "tiles", width = 2, settings = new { } } };
        await p.DoneAsync(p.SendAsync(HttpMethod.Put, "/api/start/layout-setting?key=start.layout", old));
        var before = await app.Db.ScalarAsync<string>("select value::text from user_settings where user_id = $1 and key = 'start.layout'", None, p.Id);
        Assert.Equal(["free", "owed", "recent", "worth", "income", "spending", "left"], await IdsAsync(p));
        Assert.Equal(["free", "owed", "recent", "worth", "income", "spending"], await IdsAsync(p, "phone"));
        Assert.Contains("Zuletzt", await PageAsync(p));
        Assert.Equal(0, await RowsAsync(p));
        await p.OkAsync(p.Post("/api/start/layout", new { @do = "remove", id = "recent" }));
        Assert.Equal(["free", "owed", "worth", "income", "spending", "left"], await IdsAsync(p));
        Assert.Equal(before, await app.Db.ScalarAsync<string>("select value::text from user_settings where user_id = $1 and key = 'start.layout'", None, p.Id));
    }

    [Fact]
    public async Task A_card_moves_is_widened_added_changed_and_removed_on_one_device_and_a_reset_can_be_taken_back()
    {
        FinanceApp.SkipIfMissing();
        var p = await PersonAsync();
        await p.OkAsync(p.Post("/api/start/layout", new { @do = "order", device = "phone", order = new[] { "wealth", "worth" } }));
        await p.OkAsync(p.Post("/api/start/layout", new { @do = "width", device = "phone", id = "income", width = 2 }));
        await p.OkAsync(p.Post("/api/start/layout", new { @do = "add", device = "phone", kind = "upcoming" }));
        await p.OkAsync(p.Post("/api/start/layout", new { @do = "set", device = "phone", id = "upcoming", title = "  Bald  ", settings = new { rows = "10", days = "30" } }));
        await p.OkAsync(p.Post("/api/start/layout", new { @do = "remove", device = "phone", id = "budgets" }));
        string[] phone = ["wealth", "worth", "free", "owed", "income", "spending", "important", "upcoming"];
        Assert.Equal(phone, await IdsAsync(p, "phone"));
        Assert.Equal(Pc, await IdsAsync(p));
        var card = (await p.OkAsync(p.Get("/api/start/layout"))).GetProperty("phone").EnumerateArray().Last();
        Assert.Equal("Bald", card.GetProperty("title").GetString());
        Assert.Equal("30", card.GetProperty("settings").GetProperty("days").GetString());
        Assert.Contains("Bald", await PageAsync(p));

        await p.OkAsync(p.Post("/api/start/layout", new { @do = "reset", device = "phone" }));
        Assert.Equal(["free", "owed", "worth", "income", "spending", "important", "budgets", "wealth"], await IdsAsync(p, "phone"));
        await p.OkAsync(p.Post("/api/start/layout", new { @do = "undo" }));
        Assert.Equal(phone, await IdsAsync(p, "phone"));
    }

    [Fact]
    public async Task What_is_not_valid_is_refused_naming_the_field_and_nothing_is_stored()
    {
        FinanceApp.SkipIfMissing();
        var p = await PersonAsync();
        Assert.Equal((HttpStatusCode.BadRequest, "start.layout_invalid", "kind"), await EditAsync(p, new { @do = "add", kind = "tiles" }));
        Assert.Equal((HttpStatusCode.BadRequest, "start.layout_invalid", "do"), await EditAsync(p, new { @do = "explode" }));
        Assert.Equal((HttpStatusCode.BadRequest, "start.layout_invalid", "device"), await EditAsync(p, new { @do = "show", device = "watch" }));
        Assert.Equal((HttpStatusCode.BadRequest, "start.layout_invalid", "width"), await EditAsync(p, new { @do = "width", device = "phone", id = "worth", width = 3 }));
        Assert.Equal((HttpStatusCode.BadRequest, "start.layout_invalid", "settings.rows"), await EditAsync(p, new { @do = "set", id = "budgets", settings = new { rows = "11" } }));
        Assert.Equal((HttpStatusCode.BadRequest, "start.layout_invalid", "title"), await EditAsync(p, new { @do = "set", id = "budgets", title = new string('x', 61) }));
        Assert.Equal(HttpStatusCode.NotFound, (await EditAsync(p, new { @do = "remove", id = "nothing" })).Status);
        Assert.Equal(0, await RowsAsync(p));

        for (var i = 0; i < 13; i++) await p.OkAsync(p.Post("/api/start/layout", new { @do = "add", kind = "hints" }));
        Assert.Equal(24, (await IdsAsync(p)).Length);
        Assert.Equal((HttpStatusCode.BadRequest, "start.layout_invalid", "cards"), await EditAsync(p, new { @do = "add", kind = "hints" }));
        foreach (var bad in new object[] { new { pc = Array.Empty<object>() }, new { pc = new[] { new { id = "a", kind = "nothing", width = 1 } }, phone = Array.Empty<object>() } })
            Assert.Equal(HttpStatusCode.BadRequest, (await p.SendAsync(HttpMethod.Put, "/api/start/layout-setting", bad)).Status);
    }

    [Fact]
    public async Task The_board_is_the_persons_own_and_another_person_never_sees_or_changes_it()
    {
        FinanceApp.SkipIfMissing();
        var (anna, ben) = (await PersonAsync(), await PersonAsync());
        await anna.OkAsync(anna.Post("/api/start/layout", new { @do = "add", kind = "recent" }));
        await anna.OkAsync(anna.Post("/api/start/layout", new { @do = "set", id = "recent", title = "Nur Anna" }));
        Assert.Equal(Pc, await IdsAsync(ben));
        Assert.Equal(HttpStatusCode.NotFound, (await EditAsync(ben, new { @do = "remove", id = "recent" })).Status);
        Assert.Equal(HttpStatusCode.NotFound, (await ben.RawGetAsync("/?edit=1&own=recent", withCookie: true)).StatusCode);
        // an order that names her card moves only his own
        await ben.OkAsync(ben.Post("/api/start/layout", new { @do = "order", order = new[] { "recent", "wealth" } }));
        Assert.Equal("wealth", (await IdsAsync(ben))[0]);
        Assert.DoesNotContain("recent", await IdsAsync(ben));
        Assert.DoesNotContain("Nur Anna", await PageAsync(ben, "/?edit=1"));
        Assert.Contains("recent", await IdsAsync(anna));
        Assert.Equal(1, await RowsAsync(anna));
    }

    [Fact]
    public async Task Arranging_is_the_real_page_with_forms_and_the_new_cards_show_their_figures()
    {
        FinanceApp.SkipIfMissing();
        var p = await PersonAsync();
        var account = await p.AccountAsync("Giro Brett");
        await p.OkAsync(p.Post($"/api/accounts/{account}/balances", new { amount = 1234m, currency = "EUR", asOf = DateTime.Now.ToString("yyyy-MM-dd") }));
        await p.BookingAsync(account, DateTime.Now.ToString("yyyy-MM-dd"), -12m);
        await app.Db.ExecAsync("update bookings set status = 'pending' where user_id = $1", None, p.Id);
        var edit = await PageAsync(p, "/?edit=1");
        Assert.Contains("class=\"ge ge-pc\"", edit);
        Assert.DoesNotContain("class=\"look\"", edit);                          // the switch of the looks is an administrator's
        Assert.Contains("name=\"do\" value=\"remove\"", edit);
        Assert.Contains("name=\"kind\" value=\"balance\"", edit);
        // a card that is on no board shows the same figures in the store: 1234 and 100, less the 12 that are noted
        var offer = edit[edit.IndexOf("data-kind=\"balance\"", StringComparison.Ordinal)..];
        Assert.Contains("1.322", offer[..offer.IndexOf("\"ge-offer\"", StringComparison.Ordinal)]);
        // every card opens in the one window
        Assert.Contains("href=\"/?edit=1&device=pc&own=budgets\"", edit);
        Assert.Contains("href=\"/?edit=1&device=pc&own=important\"", edit);
        Assert.Contains("href=\"/?edit=1&device=pc&own=new\"", edit);
        Assert.Contains("data-kind=\"budgets\"", edit);
        Assert.DoesNotContain("data-kind=\"own\"", edit);

        foreach (var kind in new[] { "balance", "sofar", "accounts", "goals", "upcoming", "recent" }) await p.OkAsync(p.Post("/api/start/layout", new { @do = "add", kind }));
        var response = await p.RawGetAsync("/", withCookie: true);
        var html = WebUtility.HtmlDecode(await response.Content.ReadAsStringAsync(None));
        foreach (var words in new[] { "Kontostand", "verfügbar", "Ausgegeben seit Monatsanfang", "Alle Konten", "Giro Brett", "Noch keine Sparziele.", "Kommt als Nächstes", "Letzte Buchungen" }) Assert.Contains(words, html);
        var counts = response.Headers.GetValues("X-Base-Counts").Single();
        Assert.True(PageBudgetTests.TripsOf(counts) <= 10, counts);

        var hidden = WebUtility.HtmlDecode(await (await p.RawGetAsync("/", "fin_hide=1")).Content.ReadAsStringAsync(None));
        var main = hidden[hidden.IndexOf("<main", StringComparison.Ordinal)..];
        foreach (var amount in new[] { "1.234", "1234", "1.222", "1222" }) Assert.DoesNotContain(amount, main);

        var dialog = await PageAsync(p, "/?edit=1&device=pc&own=upcoming");
        Assert.Contains("name=\"s.days\"", dialog);
        Assert.Contains("name=\"s.rows\"", dialog);
    }

    private static async Task<(HttpStatusCode Status, string? Location, string Html)> PostAsync(Person p, string path, params (string Name, string Value)[] fields)
    {
        var request = Person.Request(HttpMethod.Post, path, null, p.Cookie);
        request.Content = new FormUrlEncodedContent(fields.Select(f => KeyValuePair.Create(f.Name, f.Value)));
        var answer = await p.SendRawAsync(request);
        return (answer.StatusCode, answer.Headers.Location?.OriginalString, WebUtility.HtmlDecode(await answer.Content.ReadAsStringAsync(None)));
    }

    private static async Task<(int Row, int Col, int Width)> WhereAsync(Person p, string id, string device = "pc")
    {
        var card = (await p.OkAsync(p.Get("/api/start/layout"))).GetProperty(device).EnumerateArray().Single(w => w.GetProperty("id").GetString() == id);
        return (card.GetProperty("row").GetInt32(), card.GetProperty("col").GetInt32(), card.GetProperty("width").GetInt32());
    }

    [Fact]
    public async Task A_card_stays_where_the_page_puts_it_and_the_other_device_keeps_its_own_arrangement()
    {
        FinanceApp.SkipIfMissing();
        var p = await PersonAsync();
        await p.AccountAsync("Giro Brett");
        var phone = await IdsAsync(p, "phone");
        Assert.Equal((2, 3, 1), await WhereAsync(p, "left"));
        // by the pointer: onto the first place of its row
        Assert.Equal(HttpStatusCode.SeeOther, (await PostAsync(p, "/", ("do", "place"), ("device", "pc"), ("id", "left"), ("row", "2"), ("col", "0"))).Status);
        Assert.Equal((2, 0, 1), await WhereAsync(p, "left"));
        // without script one place at a time, and by the keys of the size
        await PostAsync(p, "/", ("do", "step"), ("device", "pc"), ("id", "left"), ("to", "right"));
        Assert.Equal((2, 1, 1), await WhereAsync(p, "left"));
        await PostAsync(p, "/", ("do", "width"), ("device", "pc"), ("id", "wealth"), ("width", "4"));
        Assert.Equal(4, (await WhereAsync(p, "wealth")).Width);
        // a height of its own, in steps; 0 gives it back to what the card shows, and a size there is not is refused
        async Task<string> PlacedAsync(string height) => (await PostAsync(p, "/", ("do", "place"), ("device", "pc"), ("id", "left"), ("row", "2"), ("col", "1"), ("height", height))).Status == HttpStatusCode.SeeOther ? await (await p.RawGetAsync("/", withCookie: true)).Content.ReadAsStringAsync(None) : "refused";
        Assert.Contains("gr-high gr-h6", await PlacedAsync("6"));
        Assert.DoesNotContain("gr-high", await PlacedAsync("0"));
        Assert.Equal("refused", await PlacedAsync("99"));
        // out of the store into a row of its own on top
        Assert.EndsWith("&focus=recent", (await PostAsync(p, "/", ("do", "add"), ("device", "pc"), ("kind", "recent"), ("row", "0"), ("col", "2"), ("width", "2"), ("insert", "1"))).Location);
        Assert.Equal((0, 2, 2), await WhereAsync(p, "recent"));
        Assert.Equal(phone, await IdsAsync(p, "phone"));
        // removed, and back at its place
        await PostAsync(p, "/", ("do", "remove"), ("device", "pc"), ("id", "recent"));
        Assert.DoesNotContain("recent", await IdsAsync(p));
        await PostAsync(p, "/?edit=1&device=pc&undo=1");
        Assert.Equal((0, 2, 2), await WhereAsync(p, "recent"));
        Assert.NotEqual(HttpStatusCode.SeeOther, (await PostAsync(p, "/", ("do", "place"), ("device", "pc"), ("id", "left"))).Status);
        Assert.NotEqual(HttpStatusCode.SeeOther, (await PostAsync(p, "/", ("do", "place"), ("device", "phone"), ("id", "worth"), ("row", "0"), ("col", "0"), ("width", "3"))).Status);
    }

    [Fact]
    public async Task The_window_of_a_card_shows_a_choice_before_it_is_kept()
    {
        FinanceApp.SkipIfMissing();
        var p = await PersonAsync();
        await p.AccountAsync("Giro Brett");
        await p.OkAsync(p.Post("/api/start/layout", new { @do = "add", kind = "upcoming" }));
        const string Window = "/?edit=1&device=pc&own=upcoming";
        var before = await app.Db.ScalarAsync<string>("select value::text from user_settings where user_id = $1 and key = 'start.board'", None, p.Id);
        var look = await PostAsync(p, Window, ("do", "own"), ("s.days", "30"), ("s.rows", "nonsense"), ("title", "Bald dran"));
        Assert.Equal(HttpStatusCode.OK, look.Status);
        Assert.Contains("Bald dran", look.Html);
        Assert.Equal(before, await app.Db.ScalarAsync<string>("select value::text from user_settings where user_id = $1 and key = 'start.board'", None, p.Id));
        Assert.Equal("/?edit=1&device=pc&focus=upcoming", (await PostAsync(p, Window, ("do", "own-apply"), ("s.days", "30"), ("s.rows", "3"), ("title", "Bald dran"))).Location);
        var stored = await app.Db.ScalarAsync<string>("select value::text from user_settings where user_id = $1 and key = 'start.board'", None, p.Id);
        Assert.Contains("Bald dran", stored);
        Assert.Contains("\"30\"", stored);
        Assert.NotEqual(HttpStatusCode.SeeOther, (await PostAsync(p, Window, ("do", "own-apply"), ("s.days", "31"), ("s.rows", "3"))).Status);
        // what is owed has nothing to choose
        Assert.Equal(HttpStatusCode.NotFound, (await p.RawGetAsync("/?edit=1&device=pc&own=owed", withCookie: true)).StatusCode);
    }
}
