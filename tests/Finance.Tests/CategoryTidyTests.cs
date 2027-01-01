using System.Net;
using Base.Data;
using Finance.Categories;
using Finance.Imports;
using Microsoft.Extensions.DependencyInjection;

namespace Finance.Tests;

/// <summary>The tidy of the categories a file made that the catalogue has already (ARCHITECTURE 13.2): the map of names, the page that lists and merges them, and the import that no longer makes them. Invented data only (SEC-06).</summary>
public class CategoryTidyTests(FinanceApp app) : IClassFixture<FinanceApp>
{
    private static readonly CancellationToken None = CancellationToken.None;

    [Theory]
    [InlineData("Shopping", "shopping")]
    [InlineData("shopping", "shopping")]
    [InlineData("BANKGEBÜHREN", "fees")]
    [InlineData("Bankgebuehren", "fees")]
    [InlineData("Schule & Förderung", "education")]
    [InlineData("schule & foerderung", "education")]
    [InlineData("Cloud-Dienste", "subscriptions.software")]
    [InlineData("Sonstiger  Lifestyle", "leisure")]
    [InlineData("Kleidung", "shopping.clothing")]                 // the name of a catalogue category, German
    [InlineData("Public transport", "transport.public")]          // and English
    [InlineData("Glücksspiel", "leisure.gambling")]
    [InlineData("Gluecksspiel", "leisure.gambling")]
    public void A_name_maps_to_its_catalogue_key_without_case_and_with_umlauts_written_out(string name, string key) => Assert.Equal(key, FileCategoryMap.KeyOf(name));

    [Theory]
    [InlineData("Unbekannte Kategorie")]
    [InlineData("")]
    [InlineData(null)]
    public void An_unknown_name_maps_to_nothing(string? name) => Assert.Null(FileCategoryMap.KeyOf(name));

    private async Task<Person> PersonAsync() => await app.NewPersonAsync("tidy" + Guid.NewGuid().ToString("N")[..8]);

    private static async Task<Guid> IdOfAsync(Person p, string key) =>
        (await p.OkAsync(p.Get("/api/categories"))).GetProperty("items").EnumerateArray().Single(c => c.GetProperty("key").GetString() == key).GetProperty("id").GetGuid();

    private static async Task<(HttpStatusCode Status, string Html, string? Location)> PostAsync(Person p, string url, params (string, string)[] fields)
    {
        var request = Person.Request(HttpMethod.Post, url, null, p.Cookie);
        request.Content = new FormUrlEncodedContent([.. fields.Select(f => new KeyValuePair<string, string>(f.Item1, f.Item2)), new("_", "1")]);
        var r = await p.SendRawAsync(request);
        return (r.StatusCode, await r.Content.ReadAsStringAsync(None), r.Headers.Location?.OriginalString);
    }

    [Fact]
    public async Task The_page_lists_what_the_catalogue_has_and_one_post_merges_only_the_ticked()
    {
        FinanceApp.SkipIfMissing();
        var p = await PersonAsync();
        var account = await p.AccountAsync();
        var (shopping, clothing) = (await IdOfAsync(p, "shopping"), await IdOfAsync(p, "shopping.clothing"));
        var shop = (await p.OkAsync(p.Post("/api/categories", new { name = "Shopping" }))).GetProperty("id").GetGuid();
        var dress = (await p.OkAsync(p.Post("/api/categories", new { name = "Bekleidung" }))).GetProperty("id").GetGuid();
        var other = (await p.OkAsync(p.Post("/api/categories", new { name = "Mein Hobby" }))).GetProperty("id").GetGuid();
        var one = await p.BookingAsync(account, "2026-11-01", -5m, "Laden Eins");
        var two = await p.BookingAsync(account, "2026-11-02", -6m, "Laden Zwei");
        await p.OkAsync(p.Put($"/api/bookings/{one}/category", new { categoryId = shop }));
        await p.OkAsync(p.Put($"/api/bookings/{two}/category", new { categoryId = dress }));
        await p.OkAsync(p.Post("/api/rules", new { matchField = "counterparty", pattern = "Laden", categoryId = shop }));

        var html = await (await p.RawGetAsync("/categories/tidy", withCookie: true)).Content.ReadAsStringAsync(None);
        var notice = await (await p.RawGetAsync("/categories", withCookie: true)).Content.ReadAsStringAsync(None);
        var posted = await PostAsync(p, "/categories/tidy", ("ids", shop.ToString()));
        var after = await (await p.RawGetAsync("/categories/tidy", withCookie: true)).Content.ReadAsStringAsync(None);

        Assert.Contains("Shopping → Einkaufen", html);
        Assert.Contains("Alle zusammenlegen", html);
        Assert.Contains("Bekleidung → Einkaufen › Kleidung", html);
        Assert.DoesNotContain("Mein Hobby", html);
        Assert.Contains("href=\"/categories/tidy\"", notice);
        Assert.Contains("Zweimal dasselbe?", notice);
        Assert.Contains("Shopping", notice);
        Assert.Equal(HttpStatusCode.SeeOther, posted.Status);
        Assert.StartsWith("/categories", posted.Location);
        Assert.Equal(shopping, await app.Db.ScalarAsync<Guid>("select category_id from bookings where id = $1", None, one));
        Assert.Equal(shopping, await app.Db.ScalarAsync<Guid>("select category_id from category_rules where user_id = $1", None, p.Id));
        Assert.Equal(dress, await app.Db.ScalarAsync<Guid>("select category_id from bookings where id = $1", None, two));        // not ticked: untouched
        Assert.Equal(0L, await app.Db.ScalarAsync<long>("select count(*) from categories where id = $1", None, shop));
        Assert.Equal(1L, await app.Db.ScalarAsync<long>("select count(*) from categories where id = $1", None, dress));
        Assert.Equal(1L, await app.Db.ScalarAsync<long>("select count(*) from categories where id = $1", None, other));
        Assert.DoesNotContain("Shopping →", after);
        Assert.Contains("Bekleidung →", after);

        await PostAsync(p, "/categories/tidy", ("ids", dress.ToString()));
        Assert.Equal(clothing, await app.Db.ScalarAsync<Guid>("select category_id from bookings where id = $1", None, two));
        Assert.Contains("Nichts aufzuräumen.", await (await p.RawGetAsync("/categories/tidy", withCookie: true)).Content.ReadAsStringAsync(None));
    }

    [Fact]
    public async Task A_pair_that_stays_two_is_asked_no_more_until_the_answer_is_taken_back()
    {
        FinanceApp.SkipIfMissing();
        var p = await PersonAsync();
        var other = await PersonAsync();
        var shop = (await p.OkAsync(p.Post("/api/categories", new { name = "Shopping" }))).GetProperty("id").GetGuid();
        var key = await app.Db.ScalarAsync<string>("select key from categories where id = $1", None, shop);
        var apart = FileCategoryMap.ApartKey(key!, "shopping");

        // another person's category is no proposal of this one
        await PostAsync(other, "/categories", ("do", "keep"), ("id", shop.ToString()));
        Assert.Equal(0L, await app.Db.ScalarAsync<long>("select count(*) from hint_answers where key = $1", None, apart));

        var posted = await PostAsync(p, "/categories", ("do", "keep"), ("id", shop.ToString()));
        Assert.Equal(HttpStatusCode.SeeOther, posted.Status);
        Assert.Equal(1L, await app.Db.ScalarAsync<long>("select count(*) from hint_answers where user_id = $1 and key = $2", None, p.Id, apart));
        Assert.DoesNotContain("Zweimal dasselbe?", await (await p.RawGetAsync("/categories", withCookie: true)).Content.ReadAsStringAsync(None));
        Assert.Contains("Nichts aufzuräumen.", await (await p.RawGetAsync("/categories/tidy", withCookie: true)).Content.ReadAsStringAsync(None));

        await PostAsync(p, "/categories?undo=" + Uri.EscapeDataString(apart));
        Assert.Contains("Zweimal dasselbe?", await (await p.RawGetAsync("/categories", withCookie: true)).Content.ReadAsStringAsync(None));
        Assert.Equal(1L, await app.Db.ScalarAsync<long>("select count(*) from categories where id = $1", None, shop));
    }

    [Fact]
    public void Only_the_kept_target_is_left_out()
    {
        var target = Guid.NewGuid();
        var rows = new List<TidyRow> { new(target, "shopping", null, "Einkaufen", false, 0), new(Guid.NewGuid(), "custom.aaa", null, "Shopping", false, 2, ["shopping"]), new(Guid.NewGuid(), "custom.bbb", null, "Shopping", false, 1, ["fees"]) };
        Assert.Equal(FileCategoryMap.ApartKey("custom.bbb", "shopping"), Assert.Single(FileCategoryMap.Propose(rows)).Apart);
    }

    [Fact]
    public async Task A_second_import_naming_a_catalogue_category_makes_no_category_of_its_own()
    {
        FinanceApp.SkipIfMissing();
        var p = await PersonAsync();
        var shopping = await IdOfAsync(p, "shopping");
        var accountId = Guid.NewGuid();
        await app.Db.ExecAsync("insert into accounts (id, user_id, kind, name, currency, source, created_at, updated_at) values ($1, $2, 'current', 'Datei', 'EUR', 'file', now(), now())", None, accountId, p.Id);
        var imports = app.Services.GetRequiredService<ImportStore>();
        foreach (var (day, amount) in new[] { ("2026-10-20", -7m), ("2026-10-21", -8m) })
        {
            var row = Rows.Row(day, amount, "Versandhandel Muster", "Bestellung " + day) with { MainCategory = "Lifestyle", SubCategory = "Shopping" };
            var run = (await imports.PlanAsync(p.Id, new(Guid.CreateVersion7(), "csv", "konto.csv", new byte[32], null), Rows.Source(row), accountId)).Value;
            Assert.True((await imports.ApplyAsync(p.Id, run.Id, Convert.FromHexString(run.Digest), new HashSet<int>())).Ok);
        }

        Assert.Equal(0L, await app.Db.ScalarAsync<long>("select count(*) from categories where user_id = $1 and key like 'custom.%'", None, p.Id));
        Assert.Equal(2L, await app.Db.ScalarAsync<long>("select count(*) from bookings where account_id = $1 and category_id = $2", None, accountId, shopping));
    }

    /// <summary>Nothing led to "Aufräumen" any more (found on 1 January): the bookings page has its key, and the start page says how many payees wait and leads there.</summary>
    [Fact]
    public async Task The_bookings_page_and_the_start_page_lead_to_the_payees_without_a_category()
    {
        FinanceApp.SkipIfMissing();
        var p = await PersonAsync();
        var account = await p.AccountAsync();
        Assert.DoesNotContain("noch keine Kategorie", await StartAsync());
        await p.BookingAsync(account, "2026-12-01", -5m, "Laden Eins");
        await p.BookingAsync(account, "2026-12-02", -6m, "Laden Eins");
        await p.BookingAsync(account, "2026-12-03", -7m, "Kiosk Zwei");

        Assert.Contains("2 Empfänger haben noch keine Kategorie", await StartAsync());
        Assert.Contains("href=\"/tidy\"", await (await p.RawGetAsync("/bookings", withCookie: true)).Content.ReadAsStringAsync(None));

        async Task<string> StartAsync() => await (await p.RawGetAsync("/", withCookie: true)).Content.ReadAsStringAsync(None);
    }
}
