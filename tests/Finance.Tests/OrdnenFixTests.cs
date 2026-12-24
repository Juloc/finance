using System.Net;
using Base.Data;

namespace Finance.Tests;

/// <summary>The findings of the review of Ordnen (2026-12-13, ORDNEN-1 to ORDNEN-18, POST-2) that a test can hold. Invented data only (SEC-06).</summary>
public class OrdnenFixTests(FinanceApp app) : IClassFixture<FinanceApp>
{
    private static readonly CancellationToken None = CancellationToken.None;

    private async Task<Person> PersonAsync() => await app.NewPersonAsync("ord" + Guid.NewGuid().ToString("N")[..8]);

    private static async Task<(HttpStatusCode Status, string Html, string? Location)> PostAsync(Person p, string url, params (string, string)[] fields)
    {
        var request = Person.Request(HttpMethod.Post, url, null, p.Cookie);
        request.Content = new FormUrlEncodedContent([.. fields.Select(f => new KeyValuePair<string, string>(f.Item1, f.Item2)), new("_", "1")]);
        var r = await p.SendRawAsync(request);
        return (r.StatusCode, await r.Content.ReadAsStringAsync(None), r.Headers.Location?.OriginalString);
    }

    private static async Task<(HttpStatusCode Status, string Html)> GetAsync(Person p, string url)
    {
        var r = await p.RawGetAsync(url, withCookie: true);
        return (r.StatusCode, await r.Content.ReadAsStringAsync(None));
    }

    // ---- ORDNEN-1: saving a merchant leaves a "mark as transfer" rule on it alone ------------------------------------------

    [Fact]
    public async Task Saving_a_merchant_keeps_a_rule_that_marks_its_bookings_as_transfers()
    {
        FinanceApp.SkipIfMissing();
        var p = await PersonAsync();
        var account = await p.AccountAsync();
        var merchant = (await p.OkAsync(p.Post("/api/merchants", new { name = "Umbuchung Beispiel", spellings = Array.Empty<string>() }))).GetProperty("merchant").GetProperty("id").GetGuid();
        await p.OkAsync(p.Post("/api/rules", new { matchField = "merchant", merchantId = merchant, markTransfer = true }));
        var booking = await p.BookingAsync(account, "2026-11-01", -5m, "UMBUCHUNG BEISPIEL 1");
        Assert.True(await app.Db.ScalarAsync<bool>("select is_transfer from bookings where id = $1", None, booking));

        await p.OkAsync(p.Put($"/api/merchants/{merchant}", new { name = "Umbuchung Beispiel", color = 3 }));

        Assert.Equal(1, await app.Db.ScalarAsync<long>("select count(*) from category_rules where merchant_id = $1 and mark_transfer", None, merchant));
        Assert.True(await app.Db.ScalarAsync<bool>("select is_transfer from bookings where id = $1", None, booking));

        // a category picked for the merchant is a rule of its own, beside the mark
        var food = (await p.OkAsync(p.Get("/api/categories"))).GetProperty("items").EnumerateArray().First(c => c.GetProperty("key").GetString() == "food").GetProperty("id").GetGuid();
        await p.OkAsync(p.Put($"/api/merchants/{merchant}", new { name = "Umbuchung Beispiel", categoryId = food }));
        Assert.Equal(1, await app.Db.ScalarAsync<long>("select count(*) from category_rules where merchant_id = $1 and mark_transfer", None, merchant));
    }

    // ---- ORDNEN-6: a transfer mark taken away by hand holds -------------------------------------------------------------

    [Fact]
    public async Task A_transfer_mark_removed_by_hand_is_not_set_again_by_rules_detection_or_a_merchant_change()
    {
        FinanceApp.SkipIfMissing();
        var p = await PersonAsync();
        var account = await p.AccountAsync();
        var other = await p.AccountAsync();
        await p.OkAsync(p.Post("/api/rules", new { matchField = "counterparty", pattern = "umbuchung sechs", markTransfer = true }));
        var booking = await p.BookingAsync(account, "2026-11-01", -5m, "UMBUCHUNG SECHS");
        var partner = await p.BookingAsync(other, "2026-11-01", 5m, "GEGENKONTO SECHS");
        Assert.True(await app.Db.ScalarAsync<bool>("select is_transfer from bookings where id = $1", None, booking));

        await p.DoneAsync(p.Put($"/api/bookings/{booking}/transfer", new { mark = false }));
        async Task<(bool Is, string? Source)> StateAsync() =>
            (await app.Db.ScalarAsync<bool>("select is_transfer from bookings where id = $1", None, booking), await app.Db.ScalarAsync<string?>("select transfer_source from bookings where id = $1", None, booking));
        Assert.Equal((false, "none"), await StateAsync());

        await p.OkAsync(p.Post("/api/rules/reapply", new { dryRun = false }));
        Assert.Equal((false, "none"), await StateAsync());
        await p.OkAsync(p.Post("/api/transfers/detect", new { apply = true }));
        Assert.Equal((false, "none"), await StateAsync());
        await p.OkAsync(p.Post("/api/merchants", new { name = "Umbuchung Sechs", spellings = new[] { "UMBUCHUNG SECHS" } }));
        Assert.Equal((false, "none"), await StateAsync());

        // by hand it can be marked again
        await p.DoneAsync(p.Put($"/api/bookings/{booking}/transfer", new { mark = true }));
        Assert.Equal((true, "manual"), await StateAsync());
    }

    // ---- ORDNEN-2: every level of the tree is on Kategorien -----------------------------------------------------------------

    [Fact]
    public async Task Kategorien_lists_the_categories_of_the_third_and_fourth_level()
    {
        FinanceApp.SkipIfMissing();
        var p = await PersonAsync();
        var a = (await p.OkAsync(p.Post("/api/categories", new { name = "Stufe Eins" }))).GetProperty("id").GetGuid();
        var b = (await p.OkAsync(p.Post("/api/categories", new { name = "Stufe Zwei", parentId = a }))).GetProperty("id").GetGuid();
        var c = (await p.OkAsync(p.Post("/api/categories", new { name = "Stufe Drei", parentId = b }))).GetProperty("id").GetGuid();
        var d = (await p.OkAsync(p.Post("/api/categories", new { name = "Stufe Vier", parentId = c }))).GetProperty("id").GetGuid();
        var (status, html) = await GetAsync(p, "/categories");
        Assert.Equal(HttpStatusCode.OK, status);
        Assert.Contains($"href=\"/categories/{c}\"", html);
        Assert.Contains($"href=\"/categories/{d}\"", html);
    }

    // ---- ORDNEN-3: a preview with a wrong field is a form notice, not a server error -------------------------------------------

    [Fact]
    public async Task A_preview_with_a_wrong_field_goes_back_to_the_form_and_does_not_throw()
    {
        FinanceApp.SkipIfMissing();
        var p = await PersonAsync();
        var (merchantNone, _, locationA) = await PostAsync(p, "/rules/preview", ("matchField", "merchant"), ("matchMode", "contains"), ("direction", "any"));
        Assert.Equal(HttpStatusCode.SeeOther, merchantNone);
        Assert.StartsWith("/rules/new", locationA);
        var (bad, _, locationB) = await PostAsync(p, "/rules/preview", ("matchField", "iban"), ("iban", "xx"), ("direction", "any"));
        Assert.Equal(HttpStatusCode.SeeOther, bad);
        Assert.StartsWith("/rules/new", locationB);
    }

    // ---- POST-2: switching a rule on or off keeps the view of the switched-off rules ---------------------------------------------

    [Fact]
    public async Task Switching_a_rule_keeps_the_off_view_it_was_pressed_in()
    {
        FinanceApp.SkipIfMissing();
        var p = await PersonAsync();
        var rule = (await p.OkAsync(p.Post("/api/rules", new { matchField = "counterparty", pattern = "abc", markTransfer = true }))).GetProperty("id").GetGuid();
        var (_, _, kept) = await PostAsync(p, "/rules?off=1", ("do", "toggle"), ("id", rule.ToString()), ("on", "0"));
        Assert.StartsWith("/rules?off=1", kept);
        var (_, _, plain) = await PostAsync(p, "/rules", ("do", "toggle"), ("id", rule.ToString()), ("on", "1"));
        Assert.DoesNotContain("off=1", plain);
    }

    // ---- ORDNEN-7: a standing order of one amount every week still pairs, once the pair is confirmed -----------------------------

    [Fact]
    public void Confirmed_weekly_transfers_of_one_amount_pair_by_the_nearest_day()
    {
        var (p, q) = (Guid.NewGuid(), Guid.NewGuid());
        var monday = new DateOnly(2026, 11, 2);
        Transfers.TransferCandidate Leg(Guid account, decimal amount, int days) => new(Guid.NewGuid(), account, amount, "EUR", monday.AddDays(days), "dauerauftrag");
        var (out1, in1, out2, in2) = (Leg(p, -50m, 0), Leg(q, 50m, 1), Leg(p, -50m, 7), Leg(q, 50m, 8));
        var rules = new Dictionary<(Guid Account, string Counterparty, bool Income), Guid?> { [(p, "dauerauftrag", false)] = q, [(q, "dauerauftrag", true)] = p };
        var pairs = Transfers.TransferDetection.Find([out1, in1, out2, in2], rules);
        Assert.Equal(2, pairs.Count);
        Assert.Contains(pairs, x => (x.First == out1.Id && x.Second == in1.Id) || (x.First == in1.Id && x.Second == out1.Id));
        Assert.Contains(pairs, x => (x.First == out2.Id && x.Second == in2.Id) || (x.First == in2.Id && x.Second == out2.Id));
    }

    // ---- ORDNEN-9: a merge decides the target's own bookings again --------------------------------------------------------------

    [Fact]
    public async Task A_merge_decides_the_bookings_the_target_already_had_by_the_rule_it_took_over()
    {
        FinanceApp.SkipIfMissing();
        var p = await PersonAsync();
        var account = await p.AccountAsync();
        var food = (await p.OkAsync(p.Get("/api/categories"))).GetProperty("items").EnumerateArray().First(c => c.GetProperty("key").GetString() == "food").GetProperty("id").GetGuid();
        var source = (await p.OkAsync(p.Post("/api/merchants", new { name = "Quelle Beispiel", categoryId = food, spellings = Array.Empty<string>() }))).GetProperty("merchant").GetProperty("id").GetGuid();
        var target = (await p.OkAsync(p.Post("/api/merchants", new { name = "Ziel Beispiel", spellings = Array.Empty<string>() }))).GetProperty("merchant").GetProperty("id").GetGuid();
        var own = await p.BookingAsync(account, "2026-11-01", -5m, "ZIEL BEISPIEL 1");
        Assert.Equal(target, await app.Db.ScalarAsync<Guid?>("select merchant_id from bookings where id = $1", None, own));
        Assert.NotEqual(food, await app.Db.ScalarAsync<Guid?>("select category_id from bookings where id = $1", None, own));

        Assert.Equal(HttpStatusCode.NoContent, (await p.Post($"/api/merchants/{source}/merge", new { targetId = target })).Status);

        Assert.Equal(food, await app.Db.ScalarAsync<Guid?>("select category_id from bookings where id = $1", None, own));
    }

    // ---- ORDNEN-11: the file dialog does not offer what is always refused ---------------------------------------------------------

    [Fact]
    public async Task The_picture_dialog_does_not_offer_gif()
    {
        FinanceApp.SkipIfMissing();
        var p = await PersonAsync();
        var merchant = (await p.OkAsync(p.Post("/api/merchants", new { name = "Bild Beispiel", spellings = Array.Empty<string>() }))).GetProperty("merchant").GetProperty("id").GetGuid();
        var (status, html) = await GetAsync(p, $"/merchants/{merchant}/picture");
        Assert.Equal(HttpStatusCode.OK, status);
        Assert.Contains("image/png", html);
        Assert.DoesNotContain("image/gif", html);
    }

    // ---- ORDNEN-12: a collection touches only the bookings whose membership changed --------------------------------------------------

    [Fact]
    public async Task Adding_to_a_collection_leaves_updated_at_of_a_booking_that_was_a_member_already()
    {
        FinanceApp.SkipIfMissing();
        var p = await PersonAsync();
        var account = await p.AccountAsync();
        var old = await p.BookingAsync(account, "2026-11-01", -5m, "ALT BEISPIEL");
        var fresh = await p.BookingAsync(account, "2026-11-02", -6m, "NEU BEISPIEL");
        var collection = (await p.OkAsync(p.Post("/api/collections", new { name = "Reise Beispiel" }))).GetProperty("id").GetGuid();
        await p.OkAsync(p.Post($"/api/collections/{collection}/bookings", new { ids = new[] { old } }));
        await app.Db.ExecAsync("update bookings set updated_at = '2020-01-01T00:00:00Z' where id = any($1)", None, new[] { old, fresh });

        await p.OkAsync(p.Post($"/api/collections/{collection}/bookings", new { ids = new[] { old, fresh } }));
        Assert.True(await app.Db.ScalarAsync<bool>("select updated_at = '2020-01-01T00:00:00Z' from bookings where id = $1", None, old));
        Assert.True(await app.Db.ScalarAsync<bool>("select updated_at > '2020-01-01T00:00:00Z' from bookings where id = $1", None, fresh));

        await app.Db.ExecAsync("update bookings set updated_at = '2020-01-01T00:00:00Z' where id = $1", None, old);
        await p.DoneAsync(p.Put($"/api/bookings/{old}/collections", new { ids = new[] { collection } }));
        Assert.True(await app.Db.ScalarAsync<bool>("select updated_at = '2020-01-01T00:00:00Z' from bookings where id = $1", None, old));
    }

    // ---- ORDNEN-14: a category that only a budget uses says so ----------------------------------------------------------------------

    [Fact]
    public async Task The_delete_question_of_a_category_used_by_a_budget_names_the_budget()
    {
        FinanceApp.SkipIfMissing();
        var p = await PersonAsync();
        var category = (await p.OkAsync(p.Post("/api/categories", new { name = "Nur Budget" }))).GetProperty("id").GetGuid();
        await p.OkAsync(p.Post("/api/budgets", new { name = "Budget Beispiel", amount = 100m, currency = "EUR", period = "monthly", categories = new[] { new { id = category, includeChildren = false } } }));
        var (status, html, _) = await PostAsync(p, $"/categories/{category}/delete");
        Assert.Equal(HttpStatusCode.OK, status);
        Assert.True(html.Contains("1 Budgets") || html.Contains("1 budgets"), html);
    }

    [Fact]
    public async Task Kategorien_suggests_what_the_payee_had_before_and_one_press_sets_it_only_for_the_own_booking()
    {
        FinanceApp.SkipIfMissing();
        var p = await PersonAsync();
        var account = await p.AccountAsync();
        await GetAsync(p, "/categories");                                                          // the first visit makes the default set
        var food = await app.Db.ScalarAsync<Guid>("select id from categories where user_id = $1 and key = 'food'", None, p.Id);
        var known = await p.BookingAsync(account, "2026-11-01", -5m, "HOFLADEN BEISPIEL");
        await p.OkAsync(p.Put($"/api/bookings/{known}/category", new { categoryId = food }));
        var open = await p.BookingAsync(account, "2026-11-20", -7m, "HOFLADEN BEISPIEL");
        await app.Db.ExecAsync("update bookings set category_id = null, category_source = null where id = $1", None, open);

        var (status, html) = await GetAsync(p, "/categories");
        Assert.Equal(HttpStatusCode.OK, status);
        Assert.Contains($"name=\"id\" value=\"{open}\"", html);
        Assert.Contains($"name=\"category\" value=\"{food}\"", html);

        // somebody else can neither set it nor use the category
        var stranger = await PersonAsync();
        await GetAsync(stranger, "/categories");
        Assert.NotEqual(HttpStatusCode.SeeOther, (await PostAsync(stranger, "/categories", ("do", "assign"), ("id", open.ToString()), ("category", food.ToString()))).Status);
        Assert.True(await app.Db.ScalarAsync<bool>("select category_id is null from bookings where id = $1", None, open));

        Assert.Equal(HttpStatusCode.SeeOther, (await PostAsync(p, "/categories", ("do", "assign"), ("id", open.ToString()), ("category", food.ToString()))).Status);
        Assert.Equal(food, await app.Db.ScalarAsync<Guid>("select category_id from bookings where id = $1", None, open));
    }
}
