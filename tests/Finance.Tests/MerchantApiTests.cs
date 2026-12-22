using System.Net;
using System.Text.Json;
using Base.Data;
using Finance.Merchants;

namespace Finance.Tests;

/// <summary>
/// ARCHITECTURE 13.2 and 13.7 on a real PostgreSQL: merchants made by the person, their spellings and what a change does to the bookings, proposals, the picture
/// (upload, serving, the fetch through the API) and what is written down about it. Invented data (SEC-06); no call ever leaves the machine.
/// </summary>
public class MerchantApiTests(FinanceApp app) : IClassFixture<FinanceApp>
{
    private static readonly CancellationToken None = CancellationToken.None;

    private static async Task<Guid> MerchantAsync(Person p, string name, params string[] spellings) =>
        (await p.OkAsync(p.Post("/api/merchants", new { name, spellings }))).GetProperty("merchant").GetProperty("id").GetGuid();

    private async Task<Guid?> MerchantOfAsync(Guid booking) =>
        await app.Db.ScalarAsync<Guid?>("select merchant_id from bookings where id = $1", None, booking);

    private static async Task<Guid> CategoryAsync(Person p, string key) =>
        (await p.OkAsync(p.Get("/api/categories"))).GetProperty("items").EnumerateArray().Single(c => c.GetProperty("key").GetString() == key).GetProperty("id").GetGuid();

    private static Task<HttpResponseMessage> PutPictureAsync(Person p, Guid merchant, byte[] bytes, string type = "image/png") => p.PutBytesAsync($"/api/merchants/{merchant}/picture", bytes, type);

    /// <summary>The directives of a Cache-Control header, sorted: the client library writes them in an order of its own.</summary>
    private static string[] Directives(HttpResponseMessage res) => [.. res.Headers.GetValues("Cache-Control").Single().Split(',').Select(d => d.Trim()).Order()];

    private static async Task<string?> ErrorOf(HttpResponseMessage res) =>
        res.IsSuccessStatusCode ? null : JsonDocument.Parse(await res.Content.ReadAsStringAsync()).RootElement.GetProperty("error").GetString();

    // ---- merchants, spellings, and what a change does to the bookings

    [Fact]
    public async Task A_merchant_is_recognised_by_whole_words_and_a_new_spelling_decides_the_bookings_again_at_once()
    {
        FinanceApp.SkipIfMissing();
        var p = await app.NewPersonAsync("m" + Guid.NewGuid().ToString("N")[..8]);
        var account = await p.AccountAsync();
        var north = await p.BookingAsync(account, "2026-11-01", -5m, "SUPERMARKT NORD SAGT DANKE 123");
        var other = await p.BookingAsync(account, "2026-11-02", -6m, "Supermarkt Nord Filiale 9");
        var club = await p.BookingAsync(account, "2026-11-03", -7m, "ALDIANA CLUB");
        var aldi = await p.BookingAsync(account, "2026-11-04", -8m, "ALDI SUED 1");

        var id = await MerchantAsync(p, "Supermarkt Nord");
        Assert.Equal((id, null), (await MerchantOfAsync(north), await MerchantOfAsync(club)));               // "SUPERMARKT NORD" is the merchant's own name as a spelling
        Assert.Equal(id, await MerchantOfAsync(other));

        var added = await p.OkAsync(p.Post($"/api/merchants/{id}/spellings", new { text = "ALDI" }));
        Assert.Equal(id, await MerchantOfAsync(aldi));
        Assert.Null(await MerchantOfAsync(club));                                                            // ALDI is not ALDIANA

        var removed = await p.OkAsync(p.Delete($"/api/merchants/{id}/spellings?spelling={Uri.EscapeDataString("aldi")}"));
        Assert.Null(await MerchantOfAsync(aldi));
        Assert.Equal(["SUPERMARKT NORD", "ALDI"], added.GetProperty("spellings").EnumerateArray().Select(e => e.GetString()).ToArray());
        Assert.Equal(["SUPERMARKT NORD"], removed.GetProperty("spellings").EnumerateArray().Select(e => e.GetString()).ToArray());
        Assert.Equal("merchant.last_spelling", (await p.Delete($"/api/merchants/{id}/spellings?spelling=SUPERMARKT%20NORD")).Body.GetProperty("error").GetString());
    }

    [Fact]
    public async Task A_spelling_means_one_merchant_a_name_is_unique_and_a_rename_adds_the_new_name()
    {
        FinanceApp.SkipIfMissing();
        var p = await app.NewPersonAsync("s" + Guid.NewGuid().ToString("N")[..8]);
        var account = await p.AccountAsync();
        var booking = await p.BookingAsync(account, "2026-11-01", -5m, "KIOSK ECKE 3");
        var first = await MerchantAsync(p, "Kiosk Ecke");
        var second = await MerchantAsync(p, "Imbiss");

        var dup = await p.Post("/api/merchants", new { name = "kiosk-ecke" });
        var taken = await p.Post($"/api/merchants/{second}/spellings", new { text = "Kiosk Ecke" });
        var renamed = await p.OkAsync(p.Put($"/api/merchants/{first}", new { name = "Kiosk an der Ecke" }));

        Assert.Equal("merchant.exists", dup.Body.GetProperty("error").GetString());
        Assert.Equal((HttpStatusCode.Conflict, "merchant.spelling_taken"), (taken.Status, taken.Body.GetProperty("error").GetString()));
        Assert.Equal(["KIOSK ECKE", "KIOSK AN DER ECKE"], renamed.GetProperty("spellings").EnumerateArray().Select(e => e.GetString()).ToArray());    // the old one stays: the bank still writes it
        Assert.Equal(first, await MerchantOfAsync(booking));
    }

    [Fact]
    public async Task The_merchants_category_is_a_visible_rule_that_follows_the_order_and_deleting_the_merchant_takes_the_bookings_back_to_what_the_app_would_choose()
    {
        FinanceApp.SkipIfMissing();
        var p = await app.NewPersonAsync("c" + Guid.NewGuid().ToString("N")[..8]);
        var account = await p.AccountAsync();
        var booking = await p.BookingAsync(account, "2026-11-01", -5m, "KIOSK ECKE 3");
        var leisure = await CategoryAsync(p, "leisure");

        var id = (await p.OkAsync(p.Post("/api/merchants", new { name = "Kiosk Ecke", categoryId = leisure }))).GetProperty("merchant").GetProperty("id").GetGuid();
        var rule = (await p.OkAsync(p.Get("/api/rules"))).GetProperty("items").EnumerateArray().Single();
        var category = await app.Db.QueryAsync("select category_id, category_source from bookings where id = $1", r => (r.GetGuid(0), r.GetString(1)), None, booking);
        await p.OkAsync(p.Put($"/api/merchants/{id}", new { name = "Kiosk Ecke", categoryId = (Guid?)null }));
        var afterRemoval = await app.Db.ScalarAsync<Guid?>("select category_id from bookings where id = $1", None, booking);
        await p.OkAsync(p.Put($"/api/merchants/{id}", new { name = "Kiosk Ecke", categoryId = leisure }));
        Assert.Equal(HttpStatusCode.NoContent, (await p.Delete($"/api/merchants/{id}")).Status);

        Assert.Equal(("merchant", id, leisure), (rule.GetProperty("matchField").GetString(), rule.GetProperty("merchantId").GetGuid(), rule.GetProperty("categoryId").GetGuid()));
        Assert.Equal([(leisure, "rule")], category);
        Assert.Null(afterRemoval);                                                                           // no rule, no catalogue entry: no category
        Assert.Null(await app.Db.ScalarAsync<Guid?>("select category_id from bookings where id = $1", None, booking));
        Assert.Null(await MerchantOfAsync(booking));
        Assert.Empty((await p.OkAsync(p.Get("/api/rules"))).GetProperty("items").EnumerateArray());          // the rule went with the merchant
    }

    [Fact]
    public async Task A_merge_moves_spellings_rules_and_the_picture_and_decides_the_bookings_again()
    {
        FinanceApp.SkipIfMissing();
        var p = await app.NewPersonAsync("g" + Guid.NewGuid().ToString("N")[..8]);
        var account = await p.AccountAsync();
        var a = await p.BookingAsync(account, "2026-11-01", -5m, "KIOSK ECKE 3");
        var b = await p.BookingAsync(account, "2026-11-02", -5m, "IMBISS AM PLATZ");
        var (source, target) = (await MerchantAsync(p, "Kiosk Ecke"), await MerchantAsync(p, "Imbiss"));
        Assert.Equal(HttpStatusCode.OK, (await PutPictureAsync(p, source, Images.Png(300, 300))).StatusCode);

        Assert.Equal(HttpStatusCode.NoContent, (await p.Post($"/api/merchants/{source}/merge", new { targetId = target })).Status);

        Assert.Equal((target, target), (await MerchantOfAsync(a), await MerchantOfAsync(b)));
        Assert.Equal(2L, await app.Db.ScalarAsync<long>("select count(*) from merchant_spellings where merchant_id = $1", None, target));
        Assert.Equal(1L, await app.Db.ScalarAsync<long>("select count(*) from merchant_pictures where merchant_id = $1", None, target));
        Assert.Equal(0L, await app.Db.ScalarAsync<long>("select count(*) from merchants where id = $1", None, source));
        Assert.True(await app.Db.ScalarAsync<bool>("select true from app_audit where user_id = $1 and action = 'merchant.merged'", None, p.Id));
        Assert.Equal("merchant.merge_self", (await p.Post($"/api/merchants/{target}/merge", new { targetId = target })).Body.GetProperty("error").GetString());
    }

    [Fact]
    public async Task A_failure_in_the_middle_of_a_merchant_write_leaves_nothing_half_written()
    {
        FinanceApp.SkipIfMissing();
        var p = await app.NewPersonAsync("h" + Guid.NewGuid().ToString("N")[..8]);
        var account = await p.AccountAsync();
        var booking = await p.BookingAsync(account, "2026-11-01", -5m, "KIOSK ECKE 3");
        var (source, target) = (await MerchantAsync(p, "Kiosk Ecke"), await MerchantAsync(p, "Imbiss"));

        // the second spelling is taken after the merchant and its first spellings were written
        var refused = await p.Post("/api/merchants", new { name = "Neuer Laden", spellings = new[] { "Laden Eins", "Imbiss" } });
        Assert.Equal((HttpStatusCode.Conflict, "merchant.spelling_taken"), (refused.Status, refused.Body.GetProperty("error").GetString()));
        Assert.Equal(2L, await app.Db.ScalarAsync<long>("select count(*) from merchants where user_id = $1", None, p.Id));
        Assert.Equal(2L, await app.Db.ScalarAsync<long>("select count(*) from merchant_spellings where user_id = $1", None, p.Id));

        // the merge's last statement fails: what it had moved and decided again is as before
        var trigger = "stop_" + source.ToString("N");
        await app.Db.ExecAsync($"create function {trigger}() returns trigger language plpgsql as $f$ begin raise exception 'stopped by the test'; end $f$", None);
        await app.Db.ExecAsync($"create trigger {trigger} before delete on merchants for each row when (old.id = '{source}') execute function {trigger}()", None);
        try
        {
            var status = HttpStatusCode.OK;
            var thrown = await Record.ExceptionAsync(async () => status = (await p.Post($"/api/merchants/{source}/merge", new { targetId = target })).Status);
            Assert.True(thrown is not null || status == HttpStatusCode.InternalServerError, status.ToString());
        }
        finally
        {
            await app.Db.ExecAsync($"drop trigger {trigger} on merchants", None);
            await app.Db.ExecAsync($"drop function {trigger}()", None);
        }
        Assert.Equal(source, await MerchantOfAsync(booking));
        Assert.Equal(1L, await app.Db.ScalarAsync<long>("select count(*) from merchant_spellings where merchant_id = $1", None, source));
        Assert.Equal(1L, await app.Db.ScalarAsync<long>("select count(*) from merchant_spellings where merchant_id = $1", None, target));
        Assert.Equal(0L, await app.Db.ScalarAsync<long>("select count(*) from app_audit where user_id = $1 and action = 'merchant.merged'", None, p.Id));
    }

    [Fact]
    public async Task Proposals_name_the_same_provider_and_a_no_is_remembered_and_the_common_recipients_start_the_list()
    {
        FinanceApp.SkipIfMissing();
        var p = await app.NewPersonAsync("p" + Guid.NewGuid().ToString("N")[..8]);
        var account = await p.AccountAsync();
        // "SUPERMARKTNORD" is one word: the spelling of two words does not match it, but it is the same provider
        await p.BookingAsync(account, "2026-11-01", -5m, "SUPERMARKT NORD");
        await p.BookingAsync(account, "2026-11-02", -5m, "SUPERMARKTNORD 12");
        await p.BookingAsync(account, "2026-11-03", -5m, "SUPERMARKTNORD 12");
        await p.BookingAsync(account, "2026-11-04", -5m, "BAECKEREI");
        var common = await p.OkAsync(p.Get("/api/merchants/proposals"));
        var id = await MerchantAsync(p, "Supermarkt Nord");

        var detail = await p.OkAsync(p.Get($"/api/merchants/{id}"));
        var proposal = detail.GetProperty("proposals").EnumerateArray().Select(e => e.GetProperty("spelling").GetString()).ToArray();
        var declined = await p.OkAsync(p.Post($"/api/merchants/{id}/proposals", new { spelling = "SUPERMARKTNORD 12", accept = false }));
        var again = (await p.OkAsync(p.Get($"/api/merchants/{id}"))).GetProperty("proposals").GetArrayLength();

        Assert.Equal("SUPERMARKTNORD 12", common.GetProperty("items")[0].GetProperty("spelling").GetString());
        Assert.Equal(2, common.GetProperty("items")[0].GetProperty("count").GetInt32());
        Assert.Equal(1, common.GetProperty("items").GetArrayLength());                                        // the others occur once
        Assert.Equal(["SUPERMARKTNORD 12"], proposal);
        Assert.Equal(0, again);
        Assert.Equal(0, declined.GetProperty("proposals").GetArrayLength());
        // saying yes later is an answer too: the "no" is gone, and the bookings belong to the merchant
        await p.OkAsync(p.Post($"/api/merchants/{id}/proposals", new { spelling = "SUPERMARKTNORD 12", accept = true }));
        Assert.Equal(3L, (await p.OkAsync(p.Get($"/api/merchants"))).GetProperty("items")[0].GetProperty("bookings").GetInt64());
    }

    [Fact]
    public async Task The_lite_list_has_what_a_row_needs_and_a_booking_can_be_filtered_by_merchant()
    {
        FinanceApp.SkipIfMissing();
        var p = await app.NewPersonAsync("l" + Guid.NewGuid().ToString("N")[..8]);
        var account = await p.AccountAsync();
        var mine = await p.BookingAsync(account, "2026-11-01", -5m, "KIOSK ECKE");
        await p.BookingAsync(account, "2026-11-02", -6m, "ANDERS");
        var id = await MerchantAsync(p, "Kiosk Ecke");
        Assert.Equal(HttpStatusCode.OK, (await PutPictureAsync(p, id, Images.Png(300, 300))).StatusCode);

        var lite = (await p.OkAsync(p.Get("/api/merchants?lite=true"))).GetProperty("items")[0];
        var filtered = (await p.OkAsync(p.Get($"/api/bookings?merchantId={id}"))).GetProperty("items");

        Assert.Equal(["id", "name", "pictureVersion"], lite.EnumerateObject().Select(o => o.Name).Order().ToArray());          // no counts, no rule, no spellings: what a row of a list needs
        Assert.Equal(8, lite.GetProperty("pictureVersion").GetString()!.Length);
        Assert.Equal(mine, filtered.EnumerateArray().Single().GetProperty("id").GetGuid());
    }

    // ---- the picture

    [Fact]
    public async Task An_upload_is_kept_as_it_came_and_served_with_the_exact_type_nosniff_and_a_policy_that_runs_nothing()
    {
        FinanceApp.SkipIfMissing();
        var p = await app.NewPersonAsync("u" + Guid.NewGuid().ToString("N")[..8]);
        var id = await MerchantAsync(p, "Kiosk Ecke");
        var png = Images.RealPng(96);

        var put = await PutPictureAsync(p, id, png, "image/jpeg");                     // the name or the header says nothing: the bytes do
        var version = JsonDocument.Parse(await put.Content.ReadAsStringAsync()).RootElement.GetProperty("version").GetString();
        var get = await p.RawGetAsync($"/api/merchants/{id}/picture", withCookie: true);
        var cached = await p.RawGetAsync($"/api/merchants/{id}/picture?v={version}", withCookie: true);
        var etag = get.Headers.ETag!.Tag;
        var req = Person.Request(HttpMethod.Get, $"/api/merchants/{id}/picture", null, p.Cookie);
        req.Headers.TryAddWithoutValidation("If-None-Match", etag);
        var revalidated = await p.SendRawAsync(req);

        Assert.Equal(HttpStatusCode.OK, put.StatusCode);
        Assert.Equal(png, await get.Content.ReadAsByteArrayAsync());
        Assert.Equal("image/png", get.Content.Headers.ContentType!.MediaType);
        Assert.Equal("nosniff", get.Headers.GetValues("X-Content-Type-Options").Single());
        Assert.Equal("default-src 'none'; sandbox", get.Headers.GetValues("Content-Security-Policy").Single());
        Assert.Equal(["max-age=0", "must-revalidate", "private"], Directives(get));
        Assert.Equal(["immutable", "max-age=31536000", "private"], Directives(cached));
        Assert.Equal(HttpStatusCode.NotModified, revalidated.StatusCode);
        Assert.Equal(version, Convert.ToHexStringLower((await app.Db.ScalarAsync<byte[]>("select sha256 from merchant_pictures where merchant_id = $1", None, id))!)[..8]);
        Assert.Equal(HttpStatusCode.NoContent, (await p.Delete($"/api/merchants/{id}/picture")).Status);
        Assert.Equal(HttpStatusCode.NotFound, (await p.RawGetAsync($"/api/merchants/{id}/picture", withCookie: true)).StatusCode);
    }

    [Fact]
    public async Task An_upload_that_is_an_svg_too_large_or_too_wide_is_refused_and_nothing_is_kept()
    {
        FinanceApp.SkipIfMissing();
        var p = await app.NewPersonAsync("r" + Guid.NewGuid().ToString("N")[..8]);
        var id = await MerchantAsync(p, "Kiosk Ecke");

        async Task<string?> Code(byte[] bytes, string type = "image/png") => await ErrorOf(await PutPictureAsync(p, id, bytes, type));

        Assert.Equal("picture.type_refused", await Code(System.Text.Encoding.UTF8.GetBytes(Images.Svg), "image/svg+xml"));
        Assert.Equal("picture.type_refused", await Code(System.Text.Encoding.UTF8.GetBytes(Images.Svg), "image/png"));
        Assert.Equal("picture.type_refused", await Code(Images.Gif));
        Assert.Equal("picture.dimensions", await Code(Images.Png(2000, 2000)));
        Assert.Equal("picture.too_large", await Code(Images.Png(100, 100, padTo: PictureCheck.MaxBytes + 1)));
        Assert.Equal("picture.too_large", await Code(Images.Png(100, 100, padTo: 2_000_000)));               // far over the size: the service refuses it by its size alone (the page's body limit stops it before, MerchantPagesTests)
        Assert.Null(await Code(Images.Png(800, 100)));                                                       // a wide wordmark is the person's choice
        Assert.Equal(1L, await app.Db.ScalarAsync<long>("select count(*) from merchant_pictures where merchant_id = $1", None, id));
    }

    [Fact]
    public async Task Per_person_the_pictures_may_take_64_MB_and_no_more()
    {
        FinanceApp.SkipIfMissing();
        var p = await app.NewPersonAsync("q" + Guid.NewGuid().ToString("N")[..8]);
        var id = await MerchantAsync(p, "Kiosk Ecke");
        // 255 pictures of 256 KB are 63.75 MB: another of 256 KB is over
        var second = await MerchantAsync(p, "Imbiss");
        await app.Db.ExecAsync(
            """
            with made as (insert into merchants (id, user_id, name, name_norm, created_at, updated_at)
                          select gen_random_uuid(), $1, 'M' || n, 'M' || n, now(), now() from generate_series(1, 255) n returning id)
            insert into merchant_pictures (merchant_id, user_id, content_type, bytes, sha256, width, height, source, created_at)
            select id, $1, 'image/png', decode(repeat('00', 262144), 'hex'), decode(repeat('00', 32), 'hex'), 10, 10, 'upload', now() from made
            """, None, p.Id);

        var exactly = await PutPictureAsync(p, id, Images.Png(300, 300, padTo: PictureCheck.MaxBytes));                // 64 MB together: allowed
        var over = await PutPictureAsync(p, second, Images.Png(300, 300, padTo: 1000));                              // any more: not
        var replaced = await PutPictureAsync(p, id, Images.Png(300, 300, padTo: 1000));                              // a picture takes the room of the one it replaces

        Assert.Equal(HttpStatusCode.OK, exactly.StatusCode);
        Assert.Equal((HttpStatusCode.Conflict, "picture.quota"), (over.StatusCode, await ErrorOf(over)));
        Assert.Equal(HttpStatusCode.OK, replaced.StatusCode);
    }

    [Fact]
    public async Task The_fetch_keeps_the_logo_with_its_host_and_writes_nothing_else_down()
    {
        FinanceApp.SkipIfMissing();
        var p = await app.NewPersonAsync("f" + Guid.NewGuid().ToString("N")[..8]);
        var id = await MerchantAsync(p, "Kiosk Ecke");
        app.Logos.Reset();
        app.Logos.Redirect("https://kiosk-ecke.example/apple-touch-icon.png", "https://cdn.kiosk-ecke.example/geheimer-pfad-4711/logo.png?token=abc");
        app.Logos.Image("https://cdn.kiosk-ecke.example/geheimer-pfad-4711/logo.png?token=abc", Images.Png(180, 180));

        var ok = await p.OkAsync(p.Post($"/api/merchants/{id}/picture/fetch", new { domain = "https://Kiosk-Ecke.example/ignored?x=1" }));

        Assert.Equal("kiosk-ecke.example", ok.GetProperty("host").GetString());
        Assert.Equal(("fetched", "kiosk-ecke.example"), (await app.Db.QueryAsync("select source, source_host from merchant_pictures where merchant_id = $1", r => (r.GetString(0), r.GetString(1)), None, id)).Single());
        var audit = await app.Db.QueryAsync("select action || ' ' || detail::text from app_audit where user_id = $1 and action like 'merchant.picture%'", r => r.GetString(0), None, p.Id);
        Assert.Contains(audit, a => a.StartsWith("merchant.picture_fetched") && a.Contains("kiosk-ecke.example"));
        // nothing beyond the host: not the path the logo came from, not a query, in the audit, in the answer or in any line the app logged
        Assert.DoesNotContain(audit, a => a.Contains("geheimer-pfad") || a.Contains("token"));
        Assert.DoesNotContain("geheimer-pfad", ok.ToString());
        Assert.DoesNotContain(app.Logs.Lines, l => l.Contains("geheimer-pfad") || l.Contains("token=abc"));
    }

    [Fact]
    public async Task The_fetch_answers_with_a_code_and_an_administrator_can_switch_it_off()
    {
        FinanceApp.SkipIfMissing();
        var p = await app.NewPersonAsync("o" + Guid.NewGuid().ToString("N")[..8]);
        var id = await MerchantAsync(p, "Kiosk Ecke");
        app.Logos.Reset();

        var none = await p.Post($"/api/merchants/{id}/picture/fetch", new { domain = "nirgends.example" });
        var bad = await p.Post($"/api/merchants/{id}/picture/fetch", new { domain = "127.0.0.1" });
        Assert.Equal(HttpStatusCode.NoContent, (await app.Anna.Put("/api/instance-settings/merchants.logo_fetch", new { value = false })).Status);
        var off = await p.Post($"/api/merchants/{id}/picture/fetch", new { domain = "nirgends.example" });
        var askedWhileOff = app.Logos.Asked.Count;
        await app.Anna.Put("/api/instance-settings/merchants.logo_fetch", new { value = true });

        Assert.Equal("picture.not_found", none.Body.GetProperty("error").GetString());
        Assert.Equal("picture.domain_invalid", bad.Body.GetProperty("error").GetString());
        Assert.Equal((HttpStatusCode.Conflict, "picture.fetch_off"), (off.Status, off.Body.GetProperty("error").GetString()));
        Assert.Equal(PictureFetcher.Paths.Length, askedWhileOff);                       // only the first one asked; the one that was switched off asked nothing
    }
}
