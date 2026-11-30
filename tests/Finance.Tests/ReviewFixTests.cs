using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Base.Data;
using Finance.Accounts;
using Finance.Imports;
using Finance.Transfers;
using Microsoft.Extensions.DependencyInjection;
using static Finance.Tests.Rows;

namespace Finance.Tests;

/// <summary>
/// What the review of milestone 3 found, on a real PostgreSQL: an import's rollback with the links the app made after it, a category that is gone, the caps and the
/// one scan per person. Invented data only (SEC-06).
/// </summary>
public class ReviewFixTests(FinanceApp app) : IClassFixture<FinanceApp>
{
    private static readonly CancellationToken None = CancellationToken.None;

    private async Task<Person> NewAsync() => await app.NewPersonAsync("r" + Guid.NewGuid().ToString("N")[..8]);

    private async Task<PlannedRun> PlanAsync(Person person, Guid account, string format, params Candidate[] rows) =>
        (await app.Services.GetRequiredService<ImportStore>().PlanAsync(person.Id, new ImportUpload(Guid.CreateVersion7(), format, "konto." + format, SHA256.HashData(Encoding.UTF8.GetBytes(format + rows.Length + Guid.NewGuid())), null),
            Source(rows), account, None)).Value;

    private static Task<JsonElement> ApplyAsync(Person person, PlannedRun run) => person.OkAsync(person.Post($"/api/imports/{run.Id}/apply", new { digest = run.Digest }));

    private Task<Guid> OnlyBookingAsync(Guid account) => app.Db.ScalarAsync<Guid>("select id from bookings where account_id = $1", None, account);

    private Task<(Guid? Transfer, bool Flag, string? Source)> TransferOfAsync(Guid booking) =>
        app.Db.QueryAsync("select transfer_id, is_transfer, transfer_source from bookings where id = $1", r => (r.IsDBNull(0) ? (Guid?)null : r.GetGuid(0), r.GetBoolean(1), r.TextOrNull(2)), None, booking).ContinueWith(t => t.Result.Single());

    private async Task AutoLinkAsync(Guid userId, Guid first, Guid second) =>
        Assert.True((await app.Services.GetRequiredService<TransferService>().LinkAsync(userId, first, second, "auto", None)).Ok);

    // ---- the rollback and the links that were made after the apply

    [Fact]
    public async Task Rolling_back_a_created_leg_of_an_auto_linked_transfer_frees_the_partner_and_the_sums_stay_right()
    {
        FinanceApp.SkipIfMissing();
        var p = await NewAsync();
        var (giro, sparen) = (await p.AccountAsync("Giro"), await p.AccountAsync("Sparen"));
        var run = await PlanAsync(p, giro, "csv", Row("2026-10-01", -50m, "Umbuchung Beispiel"));
        await ApplyAsync(p, run);
        var leg = await OnlyBookingAsync(giro);
        var partner = await p.BookingAsync(sparen, "2026-10-01", 50m, "Von Giro");
        await AutoLinkAsync(p.Id, leg, partner);
        Assert.Equal(0, await app.Db.ScalarAsync<long>("select count(*) from counted_rows where booking_id = $1", None, partner));      // linked: not counted

        await p.OkAsync(p.Post($"/api/imports/{run.Id}/rollback"));

        Assert.Equal((null, false, null), await TransferOfAsync(partner));
        Assert.Equal(1, await app.Db.ScalarAsync<long>("select count(*) from counted_rows where booking_id = $1", None, partner));      // an ordinary booking again
        Assert.Equal(0, await app.Db.ScalarAsync<long>("select count(*) from bookings where account_id = $1", None, giro));
    }

    [Fact]
    public async Task Rolling_back_an_enriched_leg_of_an_auto_linked_transfer_works_and_leaves_both_unlinked()
    {
        FinanceApp.SkipIfMissing();
        var p = await NewAsync();
        var (giro, sparen) = (await p.AccountAsync("Giro"), await p.AccountAsync("Sparen"));
        var leg = await p.BookingAsync(giro, "2026-10-06", -30m, "Tankstelle Beispiel");
        var partner = await p.BookingAsync(sparen, "2026-10-06", 30m, "Von Giro");
        var run = await PlanAsync(p, giro, Ingest.Finanzguru, Row("2026-10-06", -30m, "Tankstelle Beispiel", id: "fg-1", lines: [new(-25m, "Benzin"), new(-5m, "Kaffee")]));
        Assert.Equal(["enriches"], run.Plan.Rows.Select(r => r.Outcome));
        await ApplyAsync(p, run);
        await AutoLinkAsync(p.Id, leg, partner);

        var (status, body) = await p.Post($"/api/imports/{run.Id}/rollback");

        Assert.True(status == HttpStatusCode.OK, body.ToString());
        Assert.Equal(1, body.GetProperty("restored").GetInt32());
        Assert.Equal((null, false, null), await TransferOfAsync(leg));
        Assert.Equal((null, false, null), await TransferOfAsync(partner));
        Assert.Equal(2, await app.Db.ScalarAsync<long>("select count(*) from counted_rows where booking_id = any($1)", None, new[] { leg, partner }));
    }

    [Fact]
    public async Task A_partner_a_file_marked_as_a_transfer_keeps_that_mark_when_the_pair_is_taken_apart_by_a_rollback()
    {
        FinanceApp.SkipIfMissing();
        var p = await NewAsync();
        var (giro, sparen) = (await p.AccountAsync("Giro"), await p.AccountAsync("Sparen"));
        var run = await PlanAsync(p, giro, "csv", Row("2026-10-01", -50m, "Umbuchung Beispiel"));
        await ApplyAsync(p, run);
        var leg = await OnlyBookingAsync(giro);
        var partner = await p.BookingAsync(sparen, "2026-10-01", 50m, "Von Giro");
        await app.Db.ExecAsync("update bookings set is_transfer = true, transfer_source = 'import' where id = $1", None, partner);
        await AutoLinkAsync(p.Id, leg, partner);

        await p.OkAsync(p.Post($"/api/imports/{run.Id}/rollback"));

        Assert.Equal((null, true, "import"), await TransferOfAsync(partner));
    }

    [Fact]
    public async Task Rolling_back_the_created_original_of_a_refund_drops_the_link_and_the_refund_stays()
    {
        FinanceApp.SkipIfMissing();
        var p = await NewAsync();
        var account = await p.AccountAsync("Karte");
        var run = await PlanAsync(p, account, "csv", Row("2026-10-01", -20m, "Wochenmarkt Beispiel"));
        await ApplyAsync(p, run);
        var original = await OnlyBookingAsync(account);
        var refund = await p.BookingAsync(account, "2026-10-05", 20m, "Wochenmarkt Erstattung");
        await p.DoneAsync(p.Put($"/api/bookings/{refund}/refund-of", new { id = original }));

        var (status, body) = await p.Post($"/api/imports/{run.Id}/rollback");

        Assert.True(status == HttpStatusCode.OK, body.ToString());
        Assert.Null(await app.Db.ScalarAsync<Guid?>("select refund_of_id from bookings where id = $1", None, refund));
        Assert.Equal(1, await app.Db.ScalarAsync<long>("select count(*) from counted_rows where booking_id = $1", None, refund));
    }

    // ---- a category that is gone since

    [Fact]
    public async Task A_rollback_puts_back_a_category_that_still_exists_or_none_when_it_is_gone_and_a_merge_moves_it_along()
    {
        FinanceApp.SkipIfMissing();
        var p = await NewAsync();
        var account = await p.AccountAsync("Giro");
        var (gone, merged, target) = (await Category(p, "Weg"), await Category(p, "Zusammen"), await Category(p, "Ziel"));
        var (a, b) = (await p.BookingAsync(account, "2026-10-06", -30m, "Tankstelle Beispiel"), await p.BookingAsync(account, "2026-10-07", -31m, "Tankstelle Beispiel"));
        var run = await PlanAsync(p, account, Ingest.Finanzguru,
            Row("2026-10-06", -30m, "Tankstelle Beispiel", id: "fg-1", lines: [new(-25m, "Benzin"), new(-5m, "Kaffee")]),
            Row("2026-10-07", -31m, "Tankstelle Beispiel", id: "fg-2", lines: [new(-25m, "Benzin"), new(-6m, "Kaffee")]));
        await ApplyAsync(p, run);
        // what the run found on the bookings before: a category the rules had given (made so, as an import that enriched a decided booking would have recorded it)
        foreach (var (booking, category) in new[] { (a, gone), (b, merged) })
            await app.Db.ExecAsync(
                "update import_effects set before = jsonb_set(jsonb_set(before, '{category_id}', to_jsonb($3::text)), '{category_source}', '\"rule\"') where run_id = $1 and booking_id = $2", None, run.Id, booking, category);
        await p.DoneAsync(p.Delete($"/api/categories/{gone}"));
        await p.DoneAsync(p.Post($"/api/categories/{merged}/merge", new { targetId = target }));

        var (status, body) = await p.Post($"/api/imports/{run.Id}/rollback");

        Assert.True(status == HttpStatusCode.OK, body.ToString());
        Assert.Equal(2, body.GetProperty("restored").GetInt32());
        var rows = await app.Db.QueryAsync("select id, category_id, category_source from bookings where id = any($1)", r => (r.GetGuid(0), r.IsDBNull(1) ? (Guid?)null : r.GetGuid(1), r.TextOrNull(2)), None, new[] { a, b });
        Assert.Contains((a, (Guid?)null, (string?)null), rows);
        Assert.Contains((b, (Guid?)target, (string?)"rule"), rows);
    }

    private static async Task<Guid> Category(Person p, string name) => (await p.OkAsync(p.Post("/api/categories", new { name }))).GetProperty("id").GetGuid();

    // ---- caps

    [Fact]
    public async Task The_caps_on_categories_collections_and_merchants_refuse_the_next_one_with_a_code()
    {
        FinanceApp.SkipIfMissing();
        var p = await NewAsync();
        await p.OkAsync(p.Get("/api/categories"));                                                                // seeds
        await app.Db.ExecAsync(
            """
            insert into categories (id, user_id, key, name, sort, is_default, created_at, updated_at)
            select gen_random_uuid(), $1, 'custom.' || i, 'K' || i, i, false, now(), now() from generate_series(1, 1000 - (select count(*) from categories where user_id = $1)::int) i
            """, None, p.Id);
        await app.Db.ExecAsync("insert into collections (id, user_id, name, name_norm, created_at, updated_at) select gen_random_uuid(), $1, 'S' || i, 'S' || i, now(), now() from generate_series(1, 500) i", None, p.Id);
        await app.Db.ExecAsync("insert into merchants (id, user_id, name, name_norm, created_at, updated_at) select gen_random_uuid(), $1, 'H' || i, 'H' || i, now(), now() from generate_series(1, 20000) i", None, p.Id);

        var category = await p.Post("/api/categories", new { name = "Eine zu viel" });
        var collection = await p.Post("/api/collections", new { name = "Eine zu viel" });
        var merchant = await p.Post("/api/merchants", new { name = "Eine zu viel" });

        Assert.Equal(("category.too_many", HttpStatusCode.Conflict), (category.Body.GetProperty("error").GetString(), category.Status));
        Assert.Equal(("collection.too_many", HttpStatusCode.Conflict), (collection.Body.GetProperty("error").GetString(), collection.Status));
        Assert.Equal(("merchant.too_many", HttpStatusCode.Conflict), (merchant.Body.GetProperty("error").GetString(), merchant.Status));
    }

    [Fact]
    public async Task A_merchants_category_rule_counts_against_the_cap_on_rules()
    {
        FinanceApp.SkipIfMissing();
        var p = await NewAsync();
        var category = await Category(p, "Laden");
        var merchant = (await p.OkAsync(p.Post("/api/merchants", new { name = "Kiosk Beispiel" }))).GetProperty("merchant").GetProperty("id").GetGuid();
        await app.Db.ExecAsync(
            "insert into category_rules (id, user_id, origin, priority, match_field, match_mode, pattern, direction, category_id, stop, created_at, updated_at) select gen_random_uuid(), $1, 'own', i, 'counterparty', 'contains', 'x' || i, 'any', $2, true, now(), now() from generate_series(1, 500) i",
            None, p.Id, category);

        var rule = await p.Post("/api/rules", new { matchField = "counterparty", pattern = "neu", categoryId = category });
        var viaMerchant = await p.Put($"/api/merchants/{merchant}", new { name = "Kiosk Beispiel", categoryId = category });

        Assert.Equal("rule.too_many", rule.Body.GetProperty("error").GetString());
        Assert.Equal("rule.too_many", viaMerchant.Body.GetProperty("error").GetString());
    }

    // ---- one scan per person

    [Fact]
    public async Task A_second_rule_preview_or_reapply_of_the_same_person_waits_with_a_429_while_one_runs()
    {
        FinanceApp.SkipIfMissing();
        var p = await NewAsync();
        var other = await NewAsync();
        var body = new { matchField = "counterparty", pattern = "kiosk" };

        await using (var hold = await PersonLock.TryHoldScanAsync(app.Db, p.Id, None))
        {
            Assert.NotNull(hold);
            var preview = await p.Post("/api/rules/preview", body);
            var reapply = await p.Post("/api/rules/reapply", new { dryRun = true });
            var notTheSame = await other.Post("/api/rules/preview", body);

            Assert.Equal((HttpStatusCode.TooManyRequests, "rules.busy"), (preview.Status, preview.Body.GetProperty("error").GetString()));
            Assert.Equal(HttpStatusCode.TooManyRequests, reapply.Status);
            Assert.Equal(HttpStatusCode.OK, notTheSame.Status);
        }

        Assert.Equal(HttpStatusCode.OK, (await p.Post("/api/rules/preview", body)).Status);
    }

    // ---- locks that exist to be taken in an order

    [Fact]
    public async Task Concurrent_moves_of_categories_cannot_make_a_cycle()
    {
        FinanceApp.SkipIfMissing();
        var p = await NewAsync();
        var (x, y) = (await Category(p, "X"), await Category(p, "Y"));

        var results = await Task.WhenAll(Enumerable.Range(0, 6).Select(i => i % 2 == 0
            ? p.Put($"/api/categories/{x}", new { name = "X", parentId = y })
            : p.Put($"/api/categories/{y}", new { name = "Y", parentId = x })));

        Assert.All(results, r => Assert.Contains(r.Status, new[] { HttpStatusCode.OK, HttpStatusCode.Conflict }));
        Assert.True(await app.Db.ScalarAsync<long>("select count(*) from categories where id = any($1) and parent_id is not null", None, new[] { x, y }) <= 1);
    }

    [Fact]
    public async Task A_pending_booking_cannot_be_linked_as_a_transfer()
    {
        FinanceApp.SkipIfMissing();
        var p = await NewAsync();
        var (giro, sparen) = (await p.AccountAsync("Giro"), await p.AccountAsync("Sparen"));
        var (a, b) = (await p.BookingAsync(giro, "2026-10-01", -50m, "Umbuchung"), await p.BookingAsync(sparen, "2026-10-01", 50m, "Von Giro"));
        await app.Db.ExecAsync("update bookings set status = 'pending' where id = $1", None, b);

        var link = await p.Post("/api/transfers/link", new { firstId = a, secondId = b });

        Assert.Equal((HttpStatusCode.Conflict, "transfer.pending"), (link.Status, link.Body.GetProperty("error").GetString()));
        Assert.Equal((null, false, null), await TransferOfAsync(a));
    }
}
