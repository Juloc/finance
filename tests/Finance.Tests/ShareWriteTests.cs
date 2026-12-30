using System.Net;
using System.Text.Json;
using Base.Data;
using Finance.Shares;
using Microsoft.Extensions.DependencyInjection;

namespace Finance.Tests;

/// <summary>ARCHITECTURE 17.2, 17.8: what a person who may change a shared account does (book, split, categorise, note), what he does not, what a reader and a stranger get, and the race with a revoke.</summary>
public class ShareWriteTests(FinanceApp app) : IClassFixture<FinanceApp>
{
    private static readonly CancellationToken None = CancellationToken.None;
    private ShareWorld? _w;
    private async Task<ShareWorld> WorldAsync() => _w ??= await ShareWorld.MakeAsync(app);

    private static async Task<string> UpdatedAtAsync(Person p, Guid id) => (await p.OkAsync(p.Get($"/api/bookings/{id}"))).GetProperty("booking").GetProperty("updatedAt").GetString()!;
    private static (string, object?) Code(HttpStatusCode s, JsonElement b) => (s.ToString(), b.ValueKind == JsonValueKind.Object && b.TryGetProperty("error", out var e) ? e.GetString() : null);

    [Fact]
    public async Task An_editor_books_splits_categorises_and_notes_what_he_makes_is_the_owners_and_the_owners_history_names_him()
    {
        FinanceApp.SkipIfMissing();
        var w = await WorldAsync();
        var (ben, anna) = (w.Editor, w.Owner);
        var made = await ben.OkAsync(ben.Post("/api/bookings", new { accountId = w.Shared, day = "2026-11-10", amount = -3.5m, currency = "EUR", counterparty = "Bäckerei " + w.CanaryAccount, note = "von Ben" }));
        var id = made.GetProperty("id").GetGuid();
        Assert.True(made.GetProperty("madeByMe").GetBoolean());
        Assert.True(made.GetProperty("isManual").GetBoolean());
        // the owner has it at once, as her own row, and the guest's made_by names him
        var hers = (await anna.OkAsync(anna.Get($"/api/bookings?accountId={w.Shared}"))).GetProperty("items").EnumerateArray().Select(b => b.GetProperty("id").GetGuid()).ToArray();
        Assert.Contains(id, hers);
        Assert.Equal(anna.Id, await app.Db.ScalarAsync<Guid>("select user_id from bookings where id = $1", None, id));
        Assert.Equal(ben.Id, await app.Db.ScalarAsync<Guid>("select made_by from bookings where id = $1", None, id));
        Assert.False((await anna.OkAsync(anna.Get($"/api/bookings/{id}"))).GetProperty("booking").GetProperty("madeByMe").GetBoolean());
        // the owner's account balance walks with it: the day-end of the account counts the booking
        // note, category (the owner's tree), lines
        var v1 = await UpdatedAtAsync(ben, id);
        var noted = await ben.OkAsync(ben.Put($"/api/bookings/{id}/note", new { note = "Brötchen", updatedAt = v1 }));
        Assert.Equal("Brötchen", noted.GetProperty("note").GetString());
        var v2 = noted.GetProperty("updatedAt").GetString()!;
        var categorised = await ben.OkAsync(ben.Put($"/api/bookings/{id}/category", new { categoryId = w.Leisure, updatedAt = v2 }));
        Assert.Equal("manual", categorised.GetProperty("booking").GetProperty("categorySource").GetString());
        Assert.False(categorised.GetProperty("learned").GetBoolean());
        var v3 = categorised.GetProperty("booking").GetProperty("updatedAt").GetString()!;
        await ben.DoneAsync(ben.Put($"/api/bookings/{id}/lines", new { updatedAt = v3, lines = new object[] { new { amount = -2m, categoryId = w.Food, note = "a" }, new { amount = -1.5m, note = "b" } } }));
        var seen = await anna.OkAsync(anna.Get($"/api/bookings/{id}"));
        Assert.Equal(("Brötchen", w.Leisure), (seen.GetProperty("booking").GetProperty("note").GetString(), seen.GetProperty("booking").GetProperty("categoryId").GetGuid()));
        Assert.Equal(2, seen.GetProperty("lines").GetArrayLength());
        Assert.Equal(["booking.shared_changed", "booking.shared_changed", "booking.shared_changed", "booking.shared_changed"],
            await app.Db.QueryAsync("select action from app_audit where user_id = $1 and subject = $2 order by at, id", r => r.GetString(0), None, anna.Id, id));
        var detail = await app.Db.QueryAsync("select detail::text from app_audit where user_id = $1 and subject = $2 order by at, id", r => r.GetString(0), None, anna.Id, id);
        Assert.All(detail, d => Assert.Contains(ben.Id.ToString(), d));
        Assert.DoesNotContain(detail, d => d.Contains("Brötchen") || d.Contains("3.5"));                                            // never a text or an amount
        Assert.Equal(["created", "note", "category", "lines"], detail.Select(d => JsonDocument.Parse(d).RootElement.GetProperty("field").GetString()));
        // and it is the account's: it counts for the owner's analysis like any booking of hers
        var tree = (await anna.OkAsync(anna.Get("/api/analysis?period=month&at=2026-11-15"))).GetRawText();
        Assert.Contains("\"2026-11", tree);
    }

    [Fact]
    public async Task What_an_editor_makes_is_assigned_nothing_until_the_owner_applies_her_rules_and_a_category_he_sets_is_the_owners_manual_one_no_rule_changes()
    {
        FinanceApp.SkipIfMissing();
        var w = await WorldAsync();
        var (ben, anna) = (w.Editor, w.Owner);
        await anna.OkAsync(anna.Post("/api/rules", new { matchField = "counterparty", pattern = "Tankstelle", categoryId = w.Housing }));
        var made = (await ben.OkAsync(ben.Post("/api/bookings", new { accountId = w.Shared, day = "2026-11-11", amount = -50m, currency = "EUR", counterparty = "Tankstelle Süd" })));
        Assert.False(made.TryGetProperty("categoryId", out var c) && c.ValueKind != JsonValueKind.Null);                                              // her rule does not answer his text (17.9) ...
        var id0 = made.GetProperty("id").GetGuid();
        await anna.OkAsync(anna.Post("/api/rules/reapply", new { dryRun = false }));                                              // ... until she runs it herself
        Assert.Equal(w.Housing, (await anna.OkAsync(anna.Get($"/api/bookings/{id0}"))).GetProperty("booking").GetProperty("categoryId").GetGuid());
        var rules = (await anna.OkAsync(anna.Get("/api/rules"))).GetProperty("items").GetArrayLength();
        var id = made.GetProperty("id").GetGuid();
        // "immer so zuordnen" is a rule and so the owner's
        var refused = await ben.Put($"/api/bookings/{id}/category", new { categoryId = w.Food, learn = true, updatedAt = made.GetProperty("updatedAt").GetString() });
        Assert.Equal(("Forbidden", "share.not_allowed"), Code(refused.Status, refused.Body));
        Assert.Equal(rules, (await anna.OkAsync(anna.Get("/api/rules"))).GetProperty("items").GetArrayLength());
        // a category of his own tree is not the owner's: not found
        var own = (await ben.OkAsync(ben.Get("/api/categories"))).GetProperty("items").EnumerateArray().First().GetProperty("id").GetGuid();
        Assert.Equal(HttpStatusCode.NotFound, (await ben.Put($"/api/bookings/{id}/category", new { categoryId = own, updatedAt = made.GetProperty("updatedAt").GetString() })).Status);
        // a rule run by the owner does not take the guest's manual category away
        var set = await ben.OkAsync(ben.Put($"/api/bookings/{id}/category", new { categoryId = w.Food, updatedAt = made.GetProperty("updatedAt").GetString() }));
        await anna.OkAsync(anna.Post("/api/rules/reapply", new { dryRun = false }));
        Assert.Equal(w.Food, (await anna.OkAsync(anna.Get($"/api/bookings/{id}"))).GetProperty("booking").GetProperty("categoryId").GetGuid());
        Assert.Equal("manual", set.GetProperty("booking").GetProperty("categorySource").GetString());
    }

    [Fact]
    public async Task A_split_by_a_guest_says_nothing_of_the_owners_tax_case_and_leaves_her_open_suggestion()
    {
        FinanceApp.SkipIfMissing();
        var w = await ShareWorld.MakeAsync(app);
        var (ben, anna) = (w.Editor, w.Owner);
        Task SuggestAsync(Guid booking, string status) => app.Db.ExecAsync(
            "insert into tax_candidates (id, user_id, tax_year, booking_id, tax_code, status, eligible_percent, source, rule_version, created_at, updated_at) values (gen_random_uuid(), $1, 2026, $2, 'spenden', $3, 100, 'manual', 'x', now(), now())",
            None, anna.Id, booking, status);
        async Task<(HttpStatusCode, string)> SplitAsync(Guid booking, decimal a, decimal b) => await ben.Put($"/api/bookings/{booking}/lines",
            new { updatedAt = await UpdatedAtAsync(ben, booking), lines = new object[] { new { amount = a, note = "a" }, new { amount = b, note = "b" } } }).CodeAsync();

        var decided = await anna.BookingAsync(w.Shared, "2026-11-03", -10m, "Verein");
        await SuggestAsync(decided, "confirmed");
        var (status, code) = await SplitAsync(decided, -4m, -6m);
        Assert.Equal(HttpStatusCode.Conflict, status);
        Assert.Equal("split.owner_only", code);

        var open = await anna.BookingAsync(w.Shared, "2026-11-04", -10m, "Verein");
        await SuggestAsync(open, "suggested");
        Assert.True((int)(await SplitAsync(open, -4m, -6m)).Item1 < 300);
        Assert.Equal(1, await app.Db.ScalarAsync<long>("select count(*) from tax_candidates where booking_id = $1", None, open));
    }

    [Fact]
    public async Task A_booking_a_guest_made_does_not_meet_the_owners_planned_payment()
    {
        FinanceApp.SkipIfMissing();
        var w = await ShareWorld.MakeAsync(app);
        await w.Editor.OkAsync(w.Editor.Post("/api/bookings", new { accountId = w.Shared, day = "2026-11-10", amount = -77.7m, currency = "EUR", counterparty = "Verein" }));
        var planned = Guid.NewGuid();
        await app.Db.ExecAsync("insert into planned_payments (id, user_id, direction, amount, currency, is_about, planned_on, name, note, created_at, updated_at) values ($1, $2, 'expense', 77.7, 'EUR', false, '2026-11-10', 'Verein', '', now() - interval '1 day', now())", None, planned, w.Owner.Id);
        await Finance.Planned.PlannedStore.MatchAsync(app.Db, TimeProvider.System, w.Owner.Id, None);
        Assert.Null(await app.Db.ScalarAsync<Guid?>("select booking_id from planned_payments where id = $1", None, planned));
    }

    [Fact]
    public async Task A_reader_does_none_of_the_four_and_a_stranger_and_an_invited_person_find_nothing()
    {
        FinanceApp.SkipIfMissing();
        var w = await WorldAsync();
        var version = await UpdatedAtAsync(w.Owner, w.Booking);
        var line = new object[] { new { amount = -6.34m, note = "" }, new { amount = -6m, note = "" } };
        foreach (var (person, expected) in new[] { (w.Viewer, "share.read_only"), (w.Stranger, "not_found"), (w.Invited, "not_found") })
        {
            var calls = new[]
            {
                await person.Post("/api/bookings", new { accountId = w.Shared, day = "2026-11-10", amount = -1m, currency = "EUR" }),
                await person.Put($"/api/bookings/{w.Booking}/note", new { note = "x", updatedAt = version }),
                await person.Put($"/api/bookings/{w.Booking}/category", new { categoryId = w.Leisure, updatedAt = version }),
                await person.Put($"/api/bookings/{w.Booking}/lines", new { lines = line, updatedAt = version }),
            };
            Assert.All(calls, c => Assert.Equal(expected, c.Body.GetProperty("error").GetString()));
            Assert.All(calls, c => Assert.Equal(expected == "not_found" ? HttpStatusCode.NotFound : HttpStatusCode.Forbidden, c.Status));
        }
        // nothing changed
        Assert.Equal(version, await UpdatedAtAsync(w.Owner, w.Booking));
        Assert.Equal("Notiz " + w.CanaryAccount, (await w.Owner.OkAsync(w.Owner.Get($"/api/bookings/{w.Booking}"))).GetProperty("booking").GetProperty("note").GetString());
    }

    [Fact]
    public async Task An_editor_cannot_book_on_an_account_that_is_not_shared_or_not_manual_or_in_the_future_and_never_deletes_or_ignores()
    {
        FinanceApp.SkipIfMissing();
        var w = await WorldAsync();
        var ben = w.Editor;
        Assert.Equal(HttpStatusCode.NotFound, (await ben.Post("/api/bookings", new { accountId = w.Private, day = "2026-11-10", amount = -1m, currency = "EUR" })).Status);
        Assert.Equal(HttpStatusCode.NotFound, (await ben.Put($"/api/bookings/{w.PrivateBooking}/note", new { note = "x", updatedAt = "2026-11-10T00:00:00Z" })).Status);
        // a file account takes no booking by hand, also not through a share
        var file = await w.Owner.AccountAsync("Dateikonto " + w.CanaryAccount);
        await app.Db.ExecAsync("update accounts set source = 'file' where id = $1", None, file);
        await app.ShareAsync(w.Owner, file, ben, "editor");
        Assert.Equal("booking.account_not_manual", (await ben.Post("/api/bookings", new { accountId = file, day = "2026-11-10", amount = -1m, currency = "EUR" })).Body.GetProperty("error").GetString());
        Assert.Equal("booking.future", (await ben.Post("/api/bookings", new { accountId = w.Shared, day = "2099-01-01", amount = -1m, currency = "EUR" })).Body.GetProperty("fields").GetProperty("day").GetString());
        // the rest is the owner's: each is a route of her own rows and answers as for an id that is not his
        var made = (await ben.OkAsync(ben.Post("/api/bookings", new { accountId = w.Shared, day = "2026-11-10", amount = -1m, currency = "EUR" }))).GetProperty("id").GetGuid();
        foreach (var call in new[]
        {
            await ben.Delete($"/api/bookings/{made}"), await ben.Put($"/api/bookings/{made}", new { note = "x", isIgnored = true }), await ben.Put($"/api/bookings/{made}/transfer", new { mark = true }),
            await ben.Put($"/api/bookings/{made}/collections", new { ids = Array.Empty<Guid>() }), await ben.Put($"/api/bookings/{made}/refund-of", new { id = w.Booking }), await ben.Put($"/api/bookings/{made}/contract", new { none = true }),
            await ben.Post($"/api/accounts/{w.Shared}/balances", new { amount = 1m, currency = "EUR", asOf = "2026-11-01" }), await ben.Post($"/api/accounts/{w.Shared}/hide"), await ben.Delete($"/api/accounts/{w.Shared}"),
            await ben.Put($"/api/accounts/{w.Shared}", new { name = "x", kind = "current" }), await ben.Get($"/api/bookings/{made}/learn-preview?categoryId={w.Food}"),
        })
            Assert.Equal(HttpStatusCode.NotFound, call.Status);
        Assert.False((await w.Owner.OkAsync(w.Owner.Get($"/api/bookings/{made}"))).GetProperty("booking").GetProperty("isIgnored").GetBoolean());
        // the bulk call counts his own ids only: the owner's booking is not changed, and not named
        var bulk = await ben.OkAsync(ben.Post("/api/bookings/bulk", new { ids = new[] { made }, action = "ignore" }));
        Assert.Equal(1, bulk.GetProperty("notFound").GetInt32());
    }

    [Fact]
    public async Task Two_people_on_one_booking_the_one_who_read_an_old_version_is_told_and_gets_the_current_row()
    {
        FinanceApp.SkipIfMissing();
        var w = await WorldAsync();
        var (anna, ben) = (w.Owner, w.Editor);
        var id = (await ben.OkAsync(ben.Post("/api/bookings", new { accountId = w.Shared, day = "2026-11-12", amount = -9m, currency = "EUR", counterparty = "Zwei" }))).GetProperty("id").GetGuid();
        var stale = await UpdatedAtAsync(ben, id);
        await anna.OkAsync(anna.Put($"/api/bookings/{id}/note", new { note = "Annas Notiz" }));                          // the owner needs no version
        var lost = await ben.Put($"/api/bookings/{id}/note", new { note = "Bens Notiz", updatedAt = stale });
        Assert.Equal((HttpStatusCode.Conflict, "booking.changed"), (lost.Status, lost.Body.GetProperty("error").GetString()!));
        Assert.Equal("Annas Notiz", lost.Body.GetProperty("booking").GetProperty("note").GetString());                   // the current row comes with it
        Assert.Equal(HttpStatusCode.Conflict, (await ben.Put($"/api/bookings/{id}/category", new { categoryId = w.Food, updatedAt = stale })).Status);
        Assert.Equal(HttpStatusCode.Conflict, (await ben.Put($"/api/bookings/{id}/lines", new { updatedAt = stale, lines = Array.Empty<object>() })).Status);
        Assert.Equal("Annas Notiz", (await anna.OkAsync(anna.Get($"/api/bookings/{id}"))).GetProperty("booking").GetProperty("note").GetString());
        // without a version a guest's change is refused
        Assert.Equal("booking.version_needed", (await ben.Put($"/api/bookings/{id}/note", new { note = "x" })).Body.GetProperty("error").GetString());
        var current = lost.Body.GetProperty("booking").GetProperty("updatedAt").GetString();
        await ben.OkAsync(ben.Put($"/api/bookings/{id}/note", new { note = "Bens Notiz", updatedAt = current }));
    }

    [Fact]
    public async Task A_revoked_share_stops_every_read_and_every_write_on_the_next_request_and_what_the_guest_made_stays()
    {
        FinanceApp.SkipIfMissing();
        var w = await ShareWorld.MakeAsync(app);
        var ben = w.Editor;
        var made = (await ben.OkAsync(ben.Post("/api/bookings", new { accountId = w.Shared, day = "2026-11-10", amount = -2m, currency = "EUR", counterparty = "Bleibt" }))).GetProperty("id").GetGuid();
        var version = await UpdatedAtAsync(ben, made);
        Assert.Equal(HttpStatusCode.OK, (await ben.Get($"/api/bookings?accountId={w.Shared}")).Status);
        await w.Owner.DoneAsync(w.Owner.Delete($"/api/accounts/{w.Shared}/shares/{ben.Id}"));
        foreach (var call in new[]
        {
            await ben.Get($"/api/bookings?accountId={w.Shared}"), await ben.Get($"/api/bookings/{made}"), await ben.Get($"/api/shares/categories?accountId={w.Shared}"), await ben.Get($"/api/shares/merchants?accountId={w.Shared}"),
            await ben.Post("/api/bookings", new { accountId = w.Shared, day = "2026-11-10", amount = -1m, currency = "EUR" }), await ben.Put($"/api/bookings/{made}/note", new { note = "x", updatedAt = version }),
            await ben.Put($"/api/bookings/{made}/category", new { categoryId = w.Food, updatedAt = version }), await ben.Put($"/api/bookings/{made}/lines", new { updatedAt = version, lines = Array.Empty<object>() }),
        })
            Assert.Equal(HttpStatusCode.NotFound, call.Status);
        Assert.Equal(HttpStatusCode.NotFound, (await ben.RawGetAsync($"/api/merchants/{w.Merchant}/picture", withCookie: true)).StatusCode);
        Assert.Empty((await ben.OkAsync(ben.Get("/api/accounts"))).GetProperty("shared").EnumerateArray());
        Assert.Equal(anna(w), await app.Db.ScalarAsync<Guid>("select user_id from bookings where id = $1", None, made));      // what he made stays, and is hers
        Assert.Contains(made, (await w.Owner.OkAsync(w.Owner.Get($"/api/bookings?accountId={w.Shared}"))).GetProperty("items").EnumerateArray().Select(b => b.GetProperty("id").GetGuid()));
    }

    private static Guid anna(ShareWorld w) => w.Owner.Id;

    [Fact]
    public async Task A_write_that_is_running_holds_back_a_revoke_and_a_write_after_it_fails_the_race_goes_both_ways()
    {
        FinanceApp.SkipIfMissing();
        var w = await ShareWorld.MakeAsync(app);
        var ben = w.Editor;
        var version = await UpdatedAtAsync(ben, w.Booking);
        // the write is in its transaction, has read the share (for share), and has not committed
        await using var conn = await app.Db.OpenConnectionAsync(None);
        await using var tx = await conn.BeginTransactionAsync(None);
        var who = await Access.ForBookingAsync(new Finance.Logic.ConnDb(conn, tx), ben.Id, w.Booking, SharedAction.Note, None);
        Assert.True(who.Ok);
        var revoke = w.Owner.Delete($"/api/accounts/{w.Shared}/shares/{ben.Id}");
        Assert.True(await LockWait.BlockedByAsync(app.Db, conn.ProcessID, revoke), "a revoke must wait for the write that is running");
        await tx.CommitAsync(None);
        Assert.Equal(HttpStatusCode.NoContent, (await revoke).Status);
        // the next one fails
        Assert.Equal(HttpStatusCode.NotFound, (await ben.Put($"/api/bookings/{w.Booking}/note", new { note = "late", updatedAt = version })).Status);

        // the other way: the revoke is first, the write that starts after it is refused
        await app.ShareAsync(w.Owner, w.Shared, ben, "editor");
        await using var conn2 = await app.Db.OpenConnectionAsync(None);
        await using var tx2 = await conn2.BeginTransactionAsync(None);
        await conn2.ExecAsync(tx2, "delete from account_shares where account_id = $1 and person_id = $2", None, w.Shared, ben.Id);
        var write = ben.Put($"/api/bookings/{w.Booking}/note", new { note = "racing", updatedAt = version });
        Assert.True(await LockWait.BlockedByAsync(app.Db, conn2.ProcessID, write), "a write must wait for the revoke that is running");
        await tx2.CommitAsync(None);
        Assert.Equal(HttpStatusCode.NotFound, (await write).Status);
        Assert.Equal("Notiz " + w.CanaryAccount, (await w.Owner.OkAsync(w.Owner.Get($"/api/bookings/{w.Booking}"))).GetProperty("booking").GetProperty("note").GetString());
    }

    [Fact]
    public async Task Lowering_a_share_while_the_guest_writes_is_judged_by_the_new_mode_and_many_writers_on_one_account_never_deadlock()
    {
        FinanceApp.SkipIfMissing();
        var w = await ShareWorld.MakeAsync(app);
        var (anna, ben) = (w.Owner, w.Editor);
        var ids = new List<Guid>();
        for (var i = 0; i < 6; i++) ids.Add((await ben.OkAsync(ben.Post("/api/bookings", new { accountId = w.Shared, day = "2026-11-10", amount = -1m - i, currency = "EUR", counterparty = "Last " + i }))).GetProperty("id").GetGuid());
        var tasks = new List<Task<(HttpStatusCode Status, JsonElement Body)>>();
        foreach (var id in ids)
        {
            var version = await UpdatedAtAsync(ben, id);
            tasks.Add(ben.Put($"/api/bookings/{id}/note", new { note = "n", updatedAt = version }));
            tasks.Add(ben.Put($"/api/bookings/{id}/category", new { categoryId = w.Food, updatedAt = version }));
            tasks.Add(anna.Post("/api/bookings/bulk", new { ids = ids.ToArray(), action = "category", categoryId = w.Leisure }));
            tasks.Add(anna.Post("/api/rules/reapply", new { dryRun = false }));
            tasks.Add(anna.Post("/api/bookings", new { accountId = w.Shared, day = "2026-11-10", amount = -1m, currency = "EUR", counterparty = "Anna " + id }));
        }
        var results = await Task.WhenAll(tasks);
        Assert.DoesNotContain(results, r => (int)r.Status >= 500);                                  // no deadlock, no failed transaction
        // lowering: a write after it is read-only
        await w.Owner.DoneAsync(w.Owner.Put($"/api/accounts/{w.Shared}/shares/{ben.Id}", new { mode = "viewer" }));
        var after = await ben.Put($"/api/bookings/{ids[0]}/note", new { note = "late", updatedAt = await UpdatedAtAsync(ben, ids[0]) });
        Assert.Equal((HttpStatusCode.Forbidden, "share.read_only"), (after.Status, after.Body.GetProperty("error").GetString()!));
    }
}
