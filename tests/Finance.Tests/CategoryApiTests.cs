using System.Net;
using System.Text.Json;
using Base.Data;
using Finance.Banks;
using Finance.Categories;
using Microsoft.Extensions.DependencyInjection;

namespace Finance.Tests;

/// <summary>
/// ARCHITECTURE 13.2 and 13.3 on a real PostgreSQL: the seed, the tree, the merge, the one writer (a booking has its category the moment it exists, by hand, from a
/// file and from the bank), the gate, learning, the recategorising and the owner fields. Invented data only (SEC-06).
/// </summary>
public class CategoryApiTests(FinanceApp app) : IClassFixture<FinanceApp>
{
    private static readonly CancellationToken None = CancellationToken.None;

    private static async Task<List<JsonElement>> TreeAsync(Person p) => (await p.OkAsync(p.Get("/api/categories"))).GetProperty("items").EnumerateArray().ToList();

    private static async Task<Guid> IdOfAsync(Person p, string key) => (await TreeAsync(p)).Single(c => c.GetProperty("key").GetString() == key).GetProperty("id").GetGuid();

    private sealed record Assigned(Guid? Category, string? Source, Guid? Merchant, bool Transfer);

    private async Task<Assigned> AssignedAsync(Guid booking) =>
        (await app.Db.QueryAsync("select category_id, category_source, merchant_id, is_transfer from bookings where id = $1",
            r => new Assigned(r.IsDBNull(0) ? null : r.GetGuid(0), r.TextOrNull(1), r.IsDBNull(2) ? null : r.GetGuid(2), r.GetBoolean(3)), None, booking)).Single();

    private async Task AssertAsync(Guid booking, Guid? category, string? source)
    {
        var a = await AssignedAsync(booking);
        Assert.Equal((category, source), (a.Category, a.Source));
    }

    // ---- the seed and the tree

    [Fact]
    public async Task The_default_set_is_made_once_in_the_persons_language_and_a_deleted_default_never_comes_back()
    {
        FinanceApp.SkipIfMissing();
        var english = await app.NewPersonAsync("e" + Guid.NewGuid().ToString("N")[..8]);
        await app.Db.ExecAsync("insert into user_settings (user_id, key, value) values ($1, 'lang', '\"en\"'::jsonb)", None, english.Id);
        var german = await app.NewPersonAsync("g" + Guid.NewGuid().ToString("N")[..8]);

        var en = await TreeAsync(english);
        var de = await TreeAsync(german);
        var charging = en.Single(c => c.GetProperty("key").GetString() == "vehicle.charging").GetProperty("id").GetGuid();
        Assert.Equal(HttpStatusCode.NoContent, (await english.Delete($"/api/categories/{charging}")).Status);
        var again = await TreeAsync(english);

        Assert.Equal(22, en.Count(c => !c.TryGetProperty("parentId", out _)));
        Assert.InRange(en.Count, 66, 80);
        Assert.Equal("Groceries", en.Single(c => c.GetProperty("key").GetString() == "food.groceries").GetProperty("name").GetString());
        Assert.Equal("Lebensmittel", de.Single(c => c.GetProperty("key").GetString() == "food.groceries").GetProperty("name").GetString());
        Assert.Equal(en.Count - 1, again.Count);                                      // the marker is there: the deleted default stays deleted
        Assert.DoesNotContain(again, c => c.GetProperty("key").GetString() == "vehicle.charging");
        Assert.Equal(1L, await app.Db.ScalarAsync<long>("select count(*) from category_seeds where user_id = $1", None, english.Id));
    }

    [Fact]
    public async Task An_edit_keeps_a_category_archived_and_only_an_explicit_choice_changes_it()
    {
        FinanceApp.SkipIfMissing();
        var p = await app.NewPersonAsync("t" + Guid.NewGuid().ToString("N")[..8]);
        var custom = (await p.OkAsync(p.Post("/api/categories", new { name = "Alt" }))).GetProperty("id").GetGuid();
        await p.OkAsync(p.Put($"/api/categories/{custom}", new { name = "Alt", archived = true }));

        await p.OkAsync(p.Put($"/api/categories/{custom}", new { name = "Alt neu" }));        // the edit form says nothing of it
        Assert.NotNull(await app.Db.ScalarAsync<DateTime?>("select archived_at from categories where user_id = $1 and id = $2", None, p.Id, custom));

        await p.OkAsync(p.Put($"/api/categories/{custom}", new { name = "Alt neu", archived = false }));
        Assert.Null(await app.Db.ScalarAsync<DateTime?>("select archived_at from categories where user_id = $1 and id = $2", None, p.Id, custom));
    }

    [Fact]
    public async Task The_tree_refuses_a_cycle_a_fifth_level_and_deleting_what_is_in_use()
    {
        FinanceApp.SkipIfMissing();
        var p = await app.NewPersonAsync("t" + Guid.NewGuid().ToString("N")[..8]);
        var food = await IdOfAsync(p, "food");
        var groceries = await IdOfAsync(p, "food.groceries");
        var level3 = (await p.OkAsync(p.Post("/api/categories", new { name = "Bio", parentId = groceries }))).GetProperty("id").GetGuid();
        var level4 = (await p.OkAsync(p.Post("/api/categories", new { name = "Obst", parentId = level3 }))).GetProperty("id").GetGuid();

        var fifth = await p.Post("/api/categories", new { name = "Zu tief", parentId = level4 });
        var cycle = await p.Put($"/api/categories/{food}", new { name = "Essen", parentId = level4 });
        var self = await p.Put($"/api/categories/{food}", new { name = "Essen", parentId = food });
        var inUse = await p.Delete($"/api/categories/{food}");
        var custom = (await TreeAsync(p)).Single(c => c.GetProperty("id").GetGuid() == level4);

        Assert.Equal("category.too_deep", fifth.Body.GetProperty("error").GetString());
        Assert.Equal("category.cycle", cycle.Body.GetProperty("error").GetString());
        Assert.Equal("category.cycle", self.Body.GetProperty("fields").GetProperty("parentId").GetString());
        Assert.Equal(("category.in_use", "4"), (inUse.Body.GetProperty("error").GetString(), inUse.Body.GetProperty("fields").GetProperty("children").GetString()));
        Assert.Matches("^custom\\.[0-9a-f]{12}$", custom.GetProperty("key").GetString());
        Assert.Equal(HttpStatusCode.NoContent, (await p.Delete($"/api/categories/{level4}")).Status);
    }

    [Fact]
    public async Task Moving_up_and_down_renumbers_the_siblings()
    {
        FinanceApp.SkipIfMissing();
        var p = await app.NewPersonAsync("m" + Guid.NewGuid().ToString("N")[..8]);
        var (rent, mortgage) = (await IdOfAsync(p, "housing.rent"), await IdOfAsync(p, "housing.mortgage"));

        Assert.Equal(HttpStatusCode.NoContent, (await p.Post($"/api/categories/{mortgage}/move", new { direction = "up" })).Status);
        var after = (await TreeAsync(p)).Where(c => c.TryGetProperty("parentId", out _) && c.GetProperty("key").GetString()!.StartsWith("housing.")).Select(c => c.GetProperty("id").GetGuid()).Take(2).ToArray();

        Assert.Equal([mortgage, rent], after);
        Assert.Equal(HttpStatusCode.NoContent, (await p.Post($"/api/categories/{mortgage}/move", new { direction = "up" })).Status);   // at the top already: nothing
    }

    [Fact]
    public async Task A_merge_moves_everything_that_points_at_the_category_and_the_database_agrees_on_what_that_is()
    {
        FinanceApp.SkipIfMissing();
        var p = await app.NewPersonAsync("g" + Guid.NewGuid().ToString("N")[..8]);
        var (bakery, groceries) = (await IdOfAsync(p, "food.bakery"), await IdOfAsync(p, "food.groceries"));
        var child = (await p.OkAsync(p.Post("/api/categories", new { name = "Brot", parentId = bakery }))).GetProperty("id").GetGuid();
        var account = await p.AccountAsync();
        var booking = await p.BookingAsync(account, "2026-11-01", -3m, "Unbekannter Laden");
        await p.OkAsync(p.Put($"/api/bookings/{booking}/category", new { categoryId = bakery }));
        var rule = (await p.OkAsync(p.Post("/api/rules", new { matchField = "counterparty", pattern = "Laden", categoryId = bakery }))).GetProperty("id").GetGuid();
        await app.Db.ExecAsync("insert into booking_lines (id, user_id, booking_id, amount, category_id) values (gen_random_uuid(), $1, $2, -1, $3), (gen_random_uuid(), $1, $2, -2, $3)", None, p.Id, booking, bakery);
        await app.Db.ExecAsync("insert into planned_payments (id, user_id, direction, amount, currency, planned_on, name, category_id, created_at, updated_at) values (gen_random_uuid(), $1, 'expense', 3, 'EUR', current_date, 'Backkurs Beispiel', $2, now(), now())", None, p.Id, bakery);
        await app.Db.ExecAsync("insert into tidy_offers (user_id, payee, category_id, created_at) values ($1, 'o.n.BACKSTUBE BEISPIEL', $2, now())", None, p.Id, bakery);

        Assert.Equal(HttpStatusCode.NoContent, (await p.Post($"/api/categories/{bakery}/merge", new { targetId = groceries })).Status);

        await AssertAsync(booking, groceries, "manual");                                      // neither merge nor delete changes who decided
        Assert.Equal(groceries, await app.Db.ScalarAsync<Guid>("select category_id from category_rules where id = $1", None, rule));
        Assert.Equal(2L, await app.Db.ScalarAsync<long>("select count(*) from booking_lines where category_id = $1", None, groceries));
        Assert.Equal(groceries, await app.Db.ScalarAsync<Guid>("select category_id from planned_payments where user_id = $1", None, p.Id));
        Assert.Equal(groceries, await app.Db.ScalarAsync<Guid>("select category_id from tidy_offers where user_id = $1", None, p.Id));
        Assert.Equal(groceries, await app.Db.ScalarAsync<Guid>("select parent_id from categories where id = $1", None, child));
        Assert.DoesNotContain(await TreeAsync(p), c => c.GetProperty("id").GetGuid() == bakery);
        Assert.True(await app.Db.ScalarAsync<bool>("select true from app_audit where user_id = $1 and action = 'category.merged' and subject = $2", None, p.Id, bakery));

        // the merge is written for what points at a category today; a column that points at it tomorrow must be moved too, or this fails
        var pointing = await app.Db.QueryAsync(
            """
            select c.conrelid::regclass::text || '.' || a.attname from pg_constraint c join pg_attribute a on a.attrelid = c.conrelid and a.attnum = any(c.conkey)
            where c.confrelid = 'categories'::regclass and c.contype = 'f' and a.attname <> 'user_id' order by 1
            """, r => r.GetString(0), None);
        Assert.Equal(CategoryStore.MovedColumns.Order(), pointing);
    }

    [Fact]
    public async Task A_merge_into_a_subcategory_of_itself_or_into_itself_is_refused()
    {
        FinanceApp.SkipIfMissing();
        var p = await app.NewPersonAsync("c" + Guid.NewGuid().ToString("N")[..8]);
        var (food, groceries) = (await IdOfAsync(p, "food"), await IdOfAsync(p, "food.groceries"));

        Assert.Equal("category.cycle", (await p.Post($"/api/categories/{food}/merge", new { targetId = groceries })).Body.GetProperty("error").GetString());
        Assert.Equal("category.merge_self", (await p.Post($"/api/categories/{food}/merge", new { targetId = food })).Body.GetProperty("error").GetString());
    }

    // ---- the one writer: a booking has its category the moment it exists, whichever way it came

    [Fact]
    public async Task A_booking_by_hand_a_file_and_the_bank_all_get_their_category_and_merchant_when_they_are_made()
    {
        FinanceApp.SkipIfMissing();
        var link = await BankKit.LinkedAsync(app);
        var p = link.Person;
        var groceries = await IdOfAsync(p, "food.groceries");
        var merchant = Guid.NewGuid();
        await app.Db.ExecAsync("insert into merchants (id, user_id, name, name_norm, created_at, updated_at) values ($1, $2, 'Markt Nord', 'MARKT NORD', now(), now())", None, merchant, p.Id);
        await app.Db.ExecAsync("insert into merchant_spellings (id, user_id, merchant_id, spelling_norm, created_at) values (gen_random_uuid(), $1, $2, 'MARKT NORD', now())", None, p.Id, merchant);

        var manual = await p.BookingAsync(await p.AccountAsync("Bar"), "2026-11-01", -9m, "REWE MARKT 1234 BERLIN");
        BankKit.Rows(app, BankKit.Tx("ER-1", "2026-11-20", -12.5m, "LIDL DIENSTLEISTUNG GMBH"), BankKit.Tx("ER-2", "2026-11-21", -4m, "MARKT NORD SAGT DANKE"), BankKit.Tx("ER-3", "2026-11-22", -4m, "Unbekannter Laden"));
        await BankKit.SyncAsync(app, link);
        var fromBank = (await BankKit.BookingsAsync(app, link.AccountId)).ToDictionary(b => b.Key, b => b.Id);
        var file = await FileAccountAsync(p, "Datei", Rows.Row("2026-10-20", -7m, "ALDI SUED 123"));

        Assert.Equal(new Assigned(groceries, "catalog", null, false), await AssignedAsync(manual));
        Assert.Equal(new Assigned(groceries, "catalog", null, false), await AssignedAsync(fromBank["er:ER-1"]));
        Assert.Equal(new Assigned(null, null, merchant, false), await AssignedAsync(fromBank["er:ER-2"]));
        Assert.Equal(new Assigned(null, null, null, false), await AssignedAsync(fromBank["er:ER-3"]));
        Assert.Equal(new Assigned(groceries, "catalog", null, false), await AssignedAsync(file));
    }

    /// <summary>A file account with one applied row, as an import of a file makes it. The booking's id.</summary>
    private async Task<Guid> FileAccountAsync(Person p, string name, Finance.Imports.Candidate row)
    {
        var accountId = Guid.NewGuid();
        await app.Db.ExecAsync("insert into accounts (id, user_id, kind, name, currency, source, created_at, updated_at) values ($1, $2, 'current', $3, 'EUR', 'file', now(), now())", None, accountId, p.Id, name);
        var imports = app.Services.GetRequiredService<Finance.Imports.ImportStore>();
        var run = (await imports.PlanAsync(p.Id, new(Guid.CreateVersion7(), "csv", "konto.csv", new byte[32], null), Rows.Source(row), accountId)).Value;
        Assert.True((await imports.ApplyAsync(p.Id, run.Id, Convert.FromHexString(run.Digest), new HashSet<int>())).Ok);
        return await app.Db.ScalarAsync<Guid>("select id from bookings where account_id = $1", None, accountId);
    }

    // ---- the gate, learning and the recategorising

    [Fact]
    public async Task What_the_person_set_survives_a_recategorising_a_sync_that_changes_the_words_and_a_rule()
    {
        FinanceApp.SkipIfMissing();
        var link = await BankKit.LinkedAsync(app);
        var p = link.Person;
        var (leisure, groceries, fuel) = (await IdOfAsync(p, "leisure"), await IdOfAsync(p, "food.groceries"), await IdOfAsync(p, "vehicle.fuel"));
        BankKit.Rows(app, BankKit.Tx("ER-1", "2026-11-20", -12.5m, "REWE MARKT 1234"), BankKit.Tx("ER-2", "2026-11-21", -30m, "SHELL STATION 9"));
        await BankKit.SyncAsync(app, link);
        var rows = (await BankKit.BookingsAsync(app, link.AccountId)).ToDictionary(b => b.Key, b => b.Id);
        await p.OkAsync(p.Put($"/api/bookings/{rows["er:ER-1"]}/category", new { categoryId = leisure }));      // the person disagrees with the catalogue
        await p.OkAsync(p.Post("/api/rules", new { matchField = "counterparty", pattern = "REWE", categoryId = fuel }));
        await p.OkAsync(p.Post("/api/rules", new { matchField = "counterparty", pattern = "SHELL", categoryId = groceries }));

        var dry = await p.OkAsync(p.Post("/api/rules/reapply", new { dryRun = true }));
        var applied = await p.OkAsync(p.Post("/api/rules/reapply", new { dryRun = false }));
        BankKit.Rows(app, BankKit.Tx("ER-1", "2026-11-20", -12.5m, "REWE MARKT 1234 FILIALE 7", purpose: "neu"), BankKit.Tx("ER-2", "2026-11-21", -30m, "SHELL STATION 9"));
        await BankKit.SyncAsync(app, link);

        Assert.Equal((1L, 1L), (dry.GetProperty("changes").GetInt64(), dry.GetProperty("protected").GetInt64()));           // SHELL changes, REWE stays: "von dir gesetzt"
        Assert.Equal(1, dry.GetProperty("examples").GetArrayLength());
        Assert.True(applied.GetProperty("applied").GetBoolean());
        await AssertAsync(rows["er:ER-1"], leisure, "manual");
        await AssertAsync(rows["er:ER-2"], groceries, "rule");
        Assert.True(await app.Db.ScalarAsync<bool>("select true from app_audit where user_id = $1 and action = 'rules.reapplied'", None, p.Id));
    }

    [Fact]
    public async Task Always_so_writes_one_learned_rule_that_the_younger_decision_replaces_and_it_changes_only_what_is_not_protected()
    {
        FinanceApp.SkipIfMissing();
        var p = await app.NewPersonAsync("l" + Guid.NewGuid().ToString("N")[..8]);
        var account = await p.AccountAsync();
        var (leisure, health, education) = (await IdOfAsync(p, "leisure"), await IdOfAsync(p, "health"), await IdOfAsync(p, "education"));
        var first = await p.BookingAsync(account, "2026-11-01", -5m, "Kiosk Ecke");
        var second = await p.BookingAsync(account, "2026-11-02", -6m, "Kiosk Ecke");
        var protectedOne = await p.BookingAsync(account, "2026-11-03", -7m, "Kiosk Ecke");
        var income = await p.BookingAsync(account, "2026-11-04", 8m, "Kiosk Ecke");
        await p.OkAsync(p.Put($"/api/bookings/{protectedOne}/category", new { categoryId = education }));

        var preview = await p.OkAsync(p.Get($"/api/bookings/{first}/learn-preview?categoryId={leisure}"));
        var learned = await p.OkAsync(p.Put($"/api/bookings/{first}/category", new { categoryId = leisure, learn = true }));
        var younger = await p.OkAsync(p.Put($"/api/bookings/{second}/category", new { categoryId = health, learn = true }));

        Assert.Equal(1, preview.GetProperty("count").GetInt32());                      // the second is not protected; the third is the person's, the income is another direction
        Assert.Equal((true, 1L), (learned.GetProperty("learned").GetBoolean(), learned.GetProperty("changed").GetInt64()));
        Assert.True(younger.GetProperty("learned").GetBoolean());
        Assert.Equal(1L, await app.Db.ScalarAsync<long>("select count(*) from category_rules where user_id = $1 and origin = 'learned'", None, p.Id));
        Assert.Equal(health, await app.Db.ScalarAsync<Guid>("select category_id from category_rules where user_id = $1 and origin = 'learned'", None, p.Id));
        await AssertAsync(protectedOne, education, "manual");
        await AssertAsync(first, leisure, "manual");                                   // set by hand once, a person's act: it stays
        await AssertAsync(second, health, "manual");
        Assert.Null((await AssignedAsync(income)).Category);
    }

    [Fact]
    public async Task A_learned_rule_is_applied_to_the_bookings_that_are_not_protected_and_to_later_ones()
    {
        FinanceApp.SkipIfMissing();
        var p = await app.NewPersonAsync("a" + Guid.NewGuid().ToString("N")[..8]);
        var account = await p.AccountAsync();
        var leisure = await IdOfAsync(p, "leisure");
        var first = await p.BookingAsync(account, "2026-11-01", -5m, "Kiosk Ecke");
        var other = await p.BookingAsync(account, "2026-11-02", -6m, "Kiosk Ecke");

        var set = await p.OkAsync(p.Put($"/api/bookings/{first}/category", new { categoryId = leisure, learn = true }));
        var later = await p.BookingAsync(account, "2026-11-05", -2m, "Kiosk Ecke");

        Assert.Equal(1L, set.GetProperty("changed").GetInt64());
        await AssertAsync(other, leisure, "learned");
        await AssertAsync(later, leisure, "learned");
    }

    [Fact]
    public async Task Confirming_makes_a_guess_the_persons_without_changing_it_and_the_bulk_routes_count_what_they_did()
    {
        FinanceApp.SkipIfMissing();
        var p = await app.NewPersonAsync("b" + Guid.NewGuid().ToString("N")[..8]);
        var account = await p.AccountAsync();
        var leisure = await IdOfAsync(p, "leisure");
        var guessed = await p.BookingAsync(account, "2026-11-01", -5m, "REWE MARKT 1");
        var none = await p.BookingAsync(account, "2026-11-02", -6m, "Unbekannter Laden");
        var foreign = Guid.NewGuid();

        var unconfirmed = await p.OkAsync(p.Get("/api/bookings?unconfirmed=true"));
        var confirm = await p.OkAsync(p.Post("/api/bookings/bulk", new { ids = new[] { guessed, none, foreign }, action = "confirm_category" }));
        var after = await AssignedAsync(guessed);
        var all = await p.OkAsync(p.Post("/api/bookings/bulk", new { ids = new[] { guessed, none }, action = "category", categoryId = leisure }));
        var ignore = await p.OkAsync(p.Post("/api/bookings/bulk", new { ids = new[] { guessed, none }, action = "ignore" }));
        var tooMany = await p.Post("/api/bookings/bulk", new { ids = Enumerable.Range(0, 501).Select(_ => Guid.NewGuid()).ToArray(), action = "ignore" });
        var unknownAction = await p.Post("/api/bookings/bulk", new { ids = new[] { guessed }, action = "explode" });

        Assert.Equal(guessed, unconfirmed.GetProperty("items").EnumerateArray().Single().GetProperty("id").GetGuid());
        Assert.Equal((1, 1, 1), (confirm.GetProperty("changed").GetInt32(), confirm.GetProperty("unchanged").GetInt32(), confirm.GetProperty("notFound").GetInt32()));
        Assert.Equal("manual", after.Source);
        Assert.Equal((2, 0), (all.GetProperty("changed").GetInt32(), all.GetProperty("unchanged").GetInt32()));
        Assert.Equal(2, ignore.GetProperty("changed").GetInt32());
        Assert.Equal(HttpStatusCode.BadRequest, tooMany.Status);
        Assert.Equal("invalid", unknownAction.Body.GetProperty("error").GetString());
    }

    [Fact]
    public async Task A_second_sync_of_the_same_data_changes_nothing_not_even_the_category()
    {
        FinanceApp.SkipIfMissing();
        var link = await BankKit.LinkedAsync(app);
        BankKit.Rows(app, BankKit.Tx("ER-1", "2026-11-20", -12.5m, "REWE MARKT 1234"), BankKit.Tx("ER-2", "2026-11-21", -4m, "Unbekannter Laden"));
        await BankKit.SyncAsync(app, link);
        Task<string[]> Snapshot() => app.Db.QueryAsync("select row_to_json(b)::text from bookings b where account_id = $1 order by key", r => r.GetString(0), None, link.AccountId).ContinueWith(t => t.Result.ToArray());
        var before = await Snapshot();

        var second = await BankKit.SyncAsync(app, link);

        Assert.Equal(0, BankKit.Count(second, "updated"));
        Assert.Equal(before, await Snapshot());
    }

    // ---- what a pending row a person worked on takes along

    [Fact]
    public async Task A_pending_row_the_person_categorised_is_not_deleted_and_hands_its_category_to_the_booking_that_replaces_it()
    {
        FinanceApp.SkipIfMissing();
        var link = await BankKit.LinkedAsync(app);
        var p = link.Person;
        var leisure = await IdOfAsync(p, "leisure");
        BankKit.Rows(app, BankKit.Tx("ER-P", "2026-11-21", -9m, "Kino Beispiel", "PDNG"), BankKit.Tx("ER-Q", "2026-11-21", -3m, "Imbiss Beispiel", "PDNG"));
        await BankKit.SyncAsync(app, link);
        var rows = (await BankKit.BookingsAsync(app, link.AccountId)).ToDictionary(r => r.Key, r => r.Id);
        await p.OkAsync(p.Put($"/api/bookings/{rows["er:ER-P"]}/category", new { categoryId = leisure }));

        BankKit.Rows(app, BankKit.Tx("ER-X", "2026-11-22", -9m, "Kino Beispiel"));            // both pending rows vanish; one booking arrives that the touched row pairs with
        await BankKit.SyncAsync(app, link);

        var left = await BankKit.BookingsAsync(app, link.AccountId);
        Assert.Contains(left, b => b.Key == "er:ER-P");                                        // a category the person set is their work: the row stays, marked
        Assert.DoesNotContain(left, b => b.Key == "er:ER-Q");
        var booked = left.Single(b => b.Key == "er:ER-X").Id;
        await AssertAsync(booked, leisure, "manual");
    }

    // ---- the guards

    [Fact]
    public async Task Only_the_one_writer_inserts_bookings()
    {
        FinanceApp.SkipIfMissing();
        var offenders = Directory.EnumerateFiles(Path.Combine(Repository.Root, "src", "Finance"), "*.cs", SearchOption.AllDirectories)
            .Where(f => !f.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}") && !f.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}"))
            .Where(f => System.Text.RegularExpressions.Regex.IsMatch(File.ReadAllText(f), @"insert\s+into\s+bookings\b", System.Text.RegularExpressions.RegexOptions.IgnoreCase) && Path.GetFileName(f) != "BookingWriter.cs")
            .Select(Path.GetFileName).ToArray();

        Assert.Empty(offenders);
        await Task.CompletedTask;
    }

    [Fact]
    public async Task The_catalogue_resolves_for_a_hundred_thousand_distinct_looking_bookings_quickly()
    {
        FinanceApp.SkipIfMissing();
        var categorizer = new Categorizer([], new Dictionary<string, Guid> { ["food.groceries"] = Guid.NewGuid() });
        var clock = System.Diagnostics.Stopwatch.StartNew();
        for (var i = 0; i < 100_000; i++)
            categorizer.Decide(new Facts(-5m, "REWE MARKT " + i, "REWE MARKT " + i, "", null, null, null));
        Assert.True(clock.Elapsed < TimeSpan.FromSeconds(5), $"took {clock.Elapsed}");
        await Task.CompletedTask;
    }

    [Fact]
    public async Task A_rule_previews_how_many_bookings_it_would_match()
    {
        FinanceApp.SkipIfMissing();
        var p = await app.NewPersonAsync("v" + Guid.NewGuid().ToString("N")[..8]);
        var account = await p.AccountAsync();
        await p.BookingAsync(account, "2026-11-01", -5m, "Kiosk Ecke");
        await p.BookingAsync(account, "2026-11-02", -600m, "Kiosk Ecke");
        await p.BookingAsync(account, "2026-11-03", -7m, "Bäckerei");
        var leisure = await IdOfAsync(p, "leisure");

        var preview = await p.OkAsync(p.Post("/api/rules/preview", new { matchField = "counterparty", pattern = "kiosk", minAmount = 500m, direction = "out" }));
        var bad = await p.Post("/api/rules", new { matchField = "merchant", pattern = "", categoryId = leisure });
        var empty = await p.Post("/api/rules", new { matchField = "counterparty", pattern = "x" });

        Assert.Equal((1L, 3L, 1), (preview.GetProperty("matches").GetInt64(), preview.GetProperty("total").GetInt64(), preview.GetProperty("examples").GetArrayLength()));
        Assert.Equal(HttpStatusCode.BadRequest, bad.Status);
        Assert.Equal("required", empty.Body.GetProperty("fields").GetProperty("categoryId").GetString());
    }

    [Fact]
    public async Task An_iban_rule_keeps_only_a_token_and_the_last_four_characters()
    {
        FinanceApp.SkipIfMissing();
        var p = await app.NewPersonAsync("i" + Guid.NewGuid().ToString("N")[..8]);
        var leisure = await IdOfAsync(p, "leisure");

        var made = await p.OkAsync(p.Post("/api/rules", new { matchField = "iban", iban = Fixtures.FinanzguruWorkbook.SampleIban, categoryId = leisure }));
        var read = (await p.OkAsync(p.Get("/api/rules"))).GetProperty("items").EnumerateArray().Single();

        Assert.Equal(Fixtures.FinanzguruWorkbook.SampleIban[^4..], made.GetProperty("ibanLast4").GetString());
        Assert.DoesNotContain(Fixtures.FinanzguruWorkbook.SampleIban, read.ToString());
        Assert.DoesNotContain("ibanToken", read.ToString());
        Assert.Equal(0L, await app.Db.ScalarAsync<long>("select count(*) from category_rules where user_id = $1 and (pattern like '%DE%' or iban_last4 is null)", None, p.Id));
    }
}
