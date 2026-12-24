using Base.Data;
using System.Net;
using System.Text.Json;
using Finance.Start;

namespace Finance.Tests;

/// <summary>The start page editor (ARCHITECTURE 16.11): the layout is a setting of the person, checked on every write, with the default of today's page; "Anpassen" is the same page with forms.</summary>
public partial class StartLayoutTests(FinanceApp app) : IClassFixture<FinanceApp>
{
    private static readonly CancellationToken None = CancellationToken.None;

    private async Task<Person> PersonAsync(bool withAccount = true)
    {
        var p = await app.NewPersonAsync("layout" + Guid.NewGuid().ToString("N")[..8]);
        if (withAccount) await p.OkAsync(p.Post($"/api/accounts/{await p.AccountAsync("Giro Layout")}/balances", new { amount = 100m, currency = "EUR", asOf = DateTime.Now.ToString("yyyy-MM-dd") }));
        return p;
    }

    private static async Task<string[]> KindsAsync(Person p) =>
        [.. (await p.OkAsync(p.Get("/api/start/layout"))).GetProperty("items").EnumerateArray().Select(w => w.GetProperty("kind").GetString()!)];

    private static async Task<string[]> IdsAsync(Person p) =>
        [.. (await p.OkAsync(p.Get("/api/start/layout"))).GetProperty("items").EnumerateArray().Select(w => w.GetProperty("id").GetString()!)];

    private static async Task<(HttpStatusCode Status, string? Code, string? Field)> EditAsync(Person p, object edit)
    {
        var (status, body) = await p.Post("/api/start/layout", edit);
        var code = body.ValueKind == JsonValueKind.Object && body.TryGetProperty("error", out var e) ? e.GetString() : null;
        var field = body.ValueKind == JsonValueKind.Object && body.TryGetProperty("fields", out var f) && f.ValueKind == JsonValueKind.Object ? f.EnumerateObject().FirstOrDefault().Name : null;
        return (status, code, field);
    }

    [Fact]
    public async Task Without_a_stored_layout_the_page_is_the_default_one()
    {
        FinanceApp.SkipIfMissing();
        var p = await PersonAsync();
        Assert.Equal(["tiles", "important", "flow", "budgets", "categories", "wealth"], await KindsAsync(p));
        Assert.Equal(0, await app.Db.ScalarAsync<long>("select count(*) from user_settings where user_id = $1 and key = 'start.layout'", None, p.Id));
        var html = await (await p.RawGetAsync("/", withCookie: true)).Content.ReadAsStringAsync(None);
        Assert.Contains("widget-grid", html);
        Assert.Contains("sp-tiles", html);
        Assert.Contains("href=\"/?edit=1\"", html);
    }

    [Fact]
    public async Task A_widget_moves_is_added_changed_and_removed_and_a_reset_brings_the_default_back()
    {
        FinanceApp.SkipIfMissing();
        var p = await PersonAsync();
        await p.DoneAsync(p.Post("/api/start/layout", new { @do = "down", id = "w1" }));
        Assert.Equal(["w2", "w1", "w3", "w4", "w5", "w6"], await IdsAsync(p));
        await p.DoneAsync(p.Post("/api/start/layout", new { @do = "up", id = "w5" }));
        Assert.Equal(["w2", "w1", "w3", "w5", "w4", "w6"], await IdsAsync(p));
        await p.DoneAsync(p.Post("/api/start/layout", new { @do = "up", id = "w2" }));      // the first one stays first
        Assert.Equal("w2", (await IdsAsync(p))[0]);

        await p.DoneAsync(p.Post("/api/start/layout", new { @do = "add", kind = "upcoming" }));
        var ids = await IdsAsync(p);
        Assert.Equal("w7", ids[^1]);
        await p.DoneAsync(p.Post("/api/start/layout", new { @do = "set", id = "w7", title = "  Bald  ", width = 2, settings = new { rows = "10", days = "30" } }));
        var added = (await p.OkAsync(p.Get("/api/start/layout"))).GetProperty("items").EnumerateArray().Single(w => w.GetProperty("id").GetString() == "w7");
        Assert.Equal("Bald", added.GetProperty("title").GetString());
        Assert.Equal(2, added.GetProperty("width").GetInt32());
        Assert.Equal("30", added.GetProperty("settings").GetProperty("days").GetString());

        await p.DoneAsync(p.Post("/api/start/layout", new { @do = "remove", id = "w3" }));
        Assert.DoesNotContain("w3", await IdsAsync(p));
        await p.DoneAsync(p.Post("/api/start/layout", new { @do = "order", order = (await IdsAsync(p)).Reverse().ToArray() }));
        Assert.Equal("w7", (await IdsAsync(p))[0]);

        await p.DoneAsync(p.Post("/api/start/layout", new { @do = "reset" }));
        Assert.Equal(["w1", "w2", "w3", "w4", "w5", "w6"], await IdsAsync(p));
        Assert.Equal(0, await app.Db.ScalarAsync<long>("select count(*) from user_settings where user_id = $1 and key = 'start.layout'", None, p.Id));
    }

    [Fact]
    public async Task What_is_not_valid_is_refused_naming_the_field_and_nothing_is_stored()
    {
        FinanceApp.SkipIfMissing();
        var p = await PersonAsync();
        Assert.Equal((HttpStatusCode.BadRequest, "start.layout_invalid", "kind"), await EditAsync(p, new { @do = "add", kind = "networth-of-the-moon" }));
        Assert.Equal((HttpStatusCode.BadRequest, "start.layout_invalid", "kind"), await EditAsync(p, new { @do = "add" }));
        Assert.Equal((HttpStatusCode.BadRequest, "start.layout_invalid", "do"), await EditAsync(p, new { @do = "explode" }));
        Assert.Equal((HttpStatusCode.BadRequest, "start.layout_invalid", "width"), await EditAsync(p, new { @do = "set", id = "w4", width = 3 }));
        Assert.Equal((HttpStatusCode.BadRequest, "start.layout_invalid", "settings.rows"), await EditAsync(p, new { @do = "set", id = "w4", settings = new { rows = "11" } }));
        Assert.Equal((HttpStatusCode.BadRequest, "start.layout_invalid", "settings.colour"), await EditAsync(p, new { @do = "set", id = "w4", settings = new { colour = "red" } }));
        Assert.Equal((HttpStatusCode.BadRequest, "start.layout_invalid", "title"), await EditAsync(p, new { @do = "set", id = "w4", title = new string('x', 61) }));
        Assert.Equal((HttpStatusCode.BadRequest, "start.layout_invalid", "order"), await EditAsync(p, new { @do = "order", order = new[] { "w1", "w2" } }));
        Assert.Equal((HttpStatusCode.BadRequest, "start.layout_invalid", "order"), await EditAsync(p, new { @do = "order", order = new[] { "w1", "w1", "w3", "w4", "w5", "w6" } }));
        Assert.Equal(HttpStatusCode.NotFound, (await EditAsync(p, new { @do = "remove", id = "w99" })).Status);
        Assert.Equal(0, await app.Db.ScalarAsync<long>("select count(*) from user_settings where user_id = $1 and key = 'start.layout'", None, p.Id));

        for (var i = 0; i < 14; i++) await p.DoneAsync(p.Post("/api/start/layout", new { @do = "add", kind = "hints" }));
        Assert.Equal(20, (await IdsAsync(p)).Length);
        Assert.Equal((HttpStatusCode.BadRequest, "start.layout_invalid", "widgets"), await EditAsync(p, new { @do = "add", kind = "hints" }));
    }

    [Fact]
    public async Task The_setting_itself_takes_only_a_layout_the_check_accepts()
    {
        FinanceApp.SkipIfMissing();
        var p = await PersonAsync();
        var good = new[] { new { id = "a1", kind = "recent", width = 2, settings = new { rows = "8" } } };
        await p.DoneAsync(p.SendAsync(HttpMethod.Put, "/api/start/layout-setting", good));
        Assert.Equal(["a1"], await IdsAsync(p));
        foreach (var bad in new object[]
        {
            new[] { new { id = "a1", kind = "nothing", width = 1, settings = new { rows = "5" } } },
            new[] { new { id = "a1", kind = "hints", width = 1, settings = new { rows = "5" } }, new { id = "a1", kind = "hints", width = 1, settings = new { rows = "5" } } },
            new[] { new { id = "has space", kind = "hints", width = 1, settings = new { rows = "5" } } },
            new[] { new { id = "a1", kind = "hints", width = 0, settings = new { rows = "5" } } },
            new[] { new { id = "a1", kind = "hints", width = 1, settings = new { rows = "6" } } },
            new[] { new { id = "a1", kind = "hints", width = 1, settings = new { } } },
            new { id = "not a list" },
        })
            Assert.Equal(HttpStatusCode.BadRequest, (await p.SendAsync(HttpMethod.Put, "/api/start/layout-setting", bad)).Status);
        Assert.Equal(["a1"], await IdsAsync(p));      // what was stored before stays
    }

    [Fact]
    public void The_check_names_the_first_wrong_place()
    {
        static (bool Ok, string Field) Check(string json) { using var doc = JsonDocument.Parse(json); return (StartLayout.Check(doc.RootElement, out _, out var field), field); }
        Assert.Equal((true, ""), Check("[]"));
        Assert.Equal((false, "widgets"), Check("{}"));
        Assert.Equal((false, "widgets[1].kind"), Check("""[{"id":"a","kind":"hints","width":1,"settings":{"rows":"5"}},{"id":"b","kind":"x","width":1,"settings":{}}]"""));
        Assert.Equal((false, "widgets[0].extra"), Check("""[{"id":"a","kind":"month","width":1,"settings":{},"extra":1}]"""));
        Assert.Equal((false, "widgets[0].settings.rows"), Check("""[{"id":"a","kind":"month","width":1,"settings":{"rows":5}}]"""));
        Assert.Equal(StartLayout.Board, StartLayout.Default().Select(w => w.Kind));
        Assert.All(StartLayout.Default(), w => Assert.Null(StartLayout.Why(w, [])));
    }

    [Fact]
    public async Task The_layout_is_the_persons_own_and_another_person_never_sees_or_changes_it()
    {
        FinanceApp.SkipIfMissing();
        var (anna, ben) = (await PersonAsync(), await PersonAsync());
        await anna.DoneAsync(anna.Post("/api/start/layout", new { @do = "remove", id = "w1" }));
        await anna.DoneAsync(anna.Post("/api/start/layout", new { @do = "add", kind = "recent" }));
        Assert.Equal(["w2", "w3", "w4", "w5", "w6", "w1"], await IdsAsync(anna));      // the new widget took the free number
        Assert.Equal(["w1", "w2", "w3", "w4", "w5", "w6"], await IdsAsync(ben));
        // an id only Anna has does not exist for him
        await anna.DoneAsync(anna.Post("/api/start/layout", new { @do = "add", kind = "month" }));
        Assert.Equal(HttpStatusCode.NotFound, (await EditAsync(ben, new { @do = "remove", id = "w7" })).Status);
        Assert.Equal(["w1", "w2", "w3", "w4", "w5", "w6"], await IdsAsync(ben));
        Assert.Equal(HttpStatusCode.NotFound, (await ben.RawGetAsync("/start/widget/w7", withCookie: true)).StatusCode);
        Assert.Equal(0, await app.Db.ScalarAsync<long>("select count(*) from user_settings where user_id = $1 and key = 'start.layout'", None, ben.Id));
        // a change by one person writes only that person's row
        Assert.Equal(1, await app.Db.ScalarAsync<long>("select count(*) from user_settings where user_id = $1 and key = 'start.layout'", None, anna.Id));
    }

    [Fact]
    public async Task The_page_shows_the_widgets_in_their_order_with_their_settings_and_the_edit_mode_needs_no_script()
    {
        FinanceApp.SkipIfMissing();
        var p = await PersonAsync();
        // the month widget has nothing to show before the month has a booking
        await p.BookingAsync(await p.AccountAsync("Giro Monat"), DateTime.Now.ToString("yyyy-MM-dd"), -12m);
        await p.DoneAsync(p.SendAsync(HttpMethod.Put, "/api/start/layout-setting", new object[]
        {
            new { id = "w1", kind = "available", width = 2, settings = new { } }, new { id = "w2", kind = "hints", width = 2, settings = new { rows = "5" } },
            new { id = "w3", kind = "month", width = 1, settings = new { } }, new { id = "w4", kind = "upcoming", width = 1, settings = new { rows = "5", days = "7" } },
            new { id = "w5", kind = "recent", width = 2, settings = new { rows = "5" } },
        }));
        await p.DoneAsync(p.Post("/api/start/layout", new { @do = "remove", id = "w5" }));
        await p.DoneAsync(p.Post("/api/start/layout", new { @do = "set", id = "w3", title = "Mein Monat" }));
        var html = await (await p.RawGetAsync("/", withCookie: true)).Content.ReadAsStringAsync(None);
        Assert.DoesNotContain("Letzte Buchungen", html);
        Assert.Contains("Mein Monat", html);

        var edit = await (await p.RawGetAsync("/?edit=1", withCookie: true)).Content.ReadAsStringAsync(None);
        Assert.Contains("Mein Monat", edit);
        Assert.Contains("4 von 20 Widgets", edit);
        Assert.Contains("name=\"do\" value=\"remove\"", edit);
        Assert.Contains("href=\"/start/add\"", edit);
        Assert.Contains("href=\"/start/widget/w3\"", edit);
        Assert.DoesNotContain("<script", edit.Substring(edit.IndexOf("<main", StringComparison.Ordinal)));
        Assert.Equal(HttpStatusCode.OK, (await p.RawGetAsync("/start/add", withCookie: true)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await p.RawGetAsync("/start/reset", withCookie: true)).StatusCode);
        var dialog = await (await p.RawGetAsync("/start/widget/w4", withCookie: true)).Content.ReadAsStringAsync(None);
        Assert.Contains("name=\"s.days\"", dialog);
        Assert.Contains("name=\"s.rows\"", dialog);
    }
}
