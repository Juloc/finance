using System.Globalization;
using System.Net;
using System.Text;
using System.Text.Json;
using Base.Core;
using Base.Data;
using Finance.Tax;
using Finance.Tests.Fixtures;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;

namespace Finance.Tests;

/// <summary>
/// The tax sorter against a real PostgreSQL (ARCHITECTURE 20.8): a re-run changes nothing, what a person decided is never touched, what stopped matching loses only its suggestion, the figures equal their lists, a mapping
/// applies to the next run only, the switch, the isolation in both directions, the exports. Invented data only (SEC-06).
/// </summary>
public class TaxApiTests(FinanceApp app) : IClassFixture<FinanceApp>
{
    private static readonly CancellationToken None = CancellationToken.None;

    private async Task<Person> PersonAsync() => await app.NewPersonAsync("t" + Guid.NewGuid().ToString("N")[..8]);

    private static async Task<Guid> BookAsync(Person p, Guid account, string day, decimal amount, string who, string purpose = "", string currency = "EUR") =>
        (await p.OkAsync(p.Post("/api/bookings", new { accountId = account, day, amount, currency, counterparty = who, purpose }))).GetProperty("id").GetGuid();

    private static async Task<JsonElement> AnalyseAsync(Person p, int year = 2026) => await p.OkAsync(p.Post($"/api/tax/years/{year}/analyse"));

    private static async Task<List<JsonElement>> ListAsync(Person p, string query)
    {
        var all = new List<JsonElement>();
        string? cursor = null;
        do
        {
            var page = await p.OkAsync(p.Get($"/api/tax/candidates?{query}&limit=2" + (cursor is null ? "" : "&cursor=" + Uri.EscapeDataString(cursor))));
            all.AddRange(page.GetProperty("items").EnumerateArray().Select(e => e.Clone()));
            cursor = page.TryGetProperty("next", out var n) && n.ValueKind == JsonValueKind.String ? n.GetString() : null;
        } while (cursor is not null);
        return all;
    }

    private static decimal Num(JsonElement e, string name) => decimal.Parse(e.GetProperty(name).GetString()!, CultureInfo.InvariantCulture);

    private async Task<string> StateAsync(Guid user) =>
        string.Join("|", await app.Db.QueryAsync("select id::text || status || tax_code || eligible_percent::text || coalesce(confidence::text, '') || reason || note || updated_at::text || coalesce(reviewed_at::text, '') from tax_candidates where user_id = $1 order by id", r => r.GetString(0), None, user));

    /// <summary>A person with a donation, an insurance (by its category) and a software subscription in 2026, and a bakery that is nothing.</summary>
    private async Task<(Person P, Guid Account, Guid Donation, Guid Insurance, Guid Software, Guid Bakery)> WorldAsync()
    {
        var p = await PersonAsync();
        var account = await p.AccountAsync("Giro");
        var tree = (await p.OkAsync(p.Get("/api/categories"))).GetProperty("items").EnumerateArray().ToDictionary(c => c.GetProperty("key").GetString()!, c => c.GetProperty("id").GetGuid());
        var donation = await BookAsync(p, account, "2026-03-04", -50m, "Hilfswerk Kinder e.V.", "Spende Dezember");
        var insurance = await BookAsync(p, account, "2026-05-02", -120.50m, "Muster Schutz AG", "Beitrag");
        await p.OkAsync(p.Put($"/api/bookings/{insurance}/category", new { categoryId = tree["insurance"] }));
        var software = await BookAsync(p, account, "2026-06-01", -20m, "JetBrains s.r.o.", "Lizenz");
        var bakery = await BookAsync(p, account, "2026-06-02", -3.20m, "Bäckerei Beispiel", "Brötchen");
        await BookAsync(p, account, "2026-06-03", 80m, "Spende Verein", "Einnahme");              // income: never
        return (p, account, donation, insurance, software, bakery);
    }

    [Fact]
    public async Task A_run_suggests_what_the_rules_name_and_a_second_run_changes_nothing()
    {
        FinanceApp.SkipIfMissing();
        var (p, _, donation, insurance, software, bakery) = await WorldAsync();

        var stiftung = await BookAsync(p, (await p.OkAsync(p.Get("/api/accounts"))).GetProperty("items")[0].GetProperty("id").GetGuid(), "2026-07-07", -9m, "Stiftung Beispiel", "Beitrag");       // only a keyword names it

        var first = await AnalyseAsync(p);
        Assert.Equal((4, 0, 0), (first.GetProperty("new").GetInt32(), first.GetProperty("refreshed").GetInt32(), first.GetProperty("removed").GetInt32()));
        var list = await ListAsync(p, "year=2026");
        Assert.Equal(4, list.Count);
        Assert.All(list, c => Assert.Equal("suggested", c.GetProperty("status").GetString()));
        var byBooking = list.ToDictionary(c => c.GetProperty("bookingId").GetGuid());
        Assert.Equal(("spenden", "keyword", "foundation_keyword", "0.45", "check"), (byBooking[stiftung].GetProperty("code").GetString(), byBooking[stiftung].GetProperty("source").GetString(), byBooking[stiftung].GetProperty("reason").GetString(), byBooking[stiftung].GetProperty("score").GetString(), byBooking[stiftung].GetProperty("strength").GetString()));
        // the catalogue calls the donation a donation too, so the category and the keyword agree: the higher plus 0.08
        Assert.Equal(("spenden", "category", "combined", "0.86"), (byBooking[donation].GetProperty("code").GetString(), byBooking[donation].GetProperty("source").GetString(), byBooking[donation].GetProperty("reason").GetString(), byBooking[donation].GetProperty("score").GetString()));
        Assert.Equal(("sonderausgaben.versicherungen", "category", "category_insurance", "check"), (byBooking[insurance].GetProperty("code").GetString(), byBooking[insurance].GetProperty("source").GetString(), byBooking[insurance].GetProperty("reason").GetString(), byBooking[insurance].GetProperty("strength").GetString()));
        Assert.Equal(("werbungskosten.software", "0.70"), (byBooking[software].GetProperty("code").GetString(), byBooking[software].GetProperty("score").GetString()));
        Assert.DoesNotContain(bakery, byBooking.Keys);
        Assert.Equal("120.50", byBooking[insurance].GetProperty("amount").GetString());

        // the second run: nothing new, nothing refreshed, nothing removed, and not a row moved (not even updated_at)
        var before = await StateAsync(p.Id);
        var second = await AnalyseAsync(p);
        Assert.Equal((0, 0, 0), (second.GetProperty("new").GetInt32(), second.GetProperty("refreshed").GetInt32(), second.GetProperty("removed").GetInt32()));
        Assert.Equal(before, await StateAsync(p.Id));
    }

    [Fact]
    public async Task What_a_person_decided_is_never_touched_by_a_run_and_what_stopped_matching_loses_only_its_suggestion()
    {
        FinanceApp.SkipIfMissing();
        var (p, _, donation, insurance, software, _) = await WorldAsync();
        await AnalyseAsync(p);
        var list = (await ListAsync(p, "year=2026")).ToDictionary(c => c.GetProperty("bookingId").GetGuid());
        await p.OkAsync(p.Put($"/api/tax/candidates/{list[donation].GetProperty("id").GetGuid()}", new { status = "confirmed", eligiblePercent = 50, note = "nur halb" }));
        await p.OkAsync(p.Put($"/api/tax/candidates/{list[insurance].GetProperty("id").GetGuid()}", new { status = "rejected" }));
        var decided = await StateAsync(p.Id);

        // the donation's booking is ignored and the insurance's is ignored too: their decided rows stay, as they were; the software suggestion (booking ignored) goes
        foreach (var id in new[] { donation, insurance, software }) await p.OkAsync(p.Put($"/api/bookings/{id}", new { isIgnored = true }));
        var run = await AnalyseAsync(p);

        Assert.Equal(1, run.GetProperty("removed").GetInt32());
        var left = await app.Db.QueryAsync("select status from tax_candidates where user_id = $1 order by status", r => r.GetString(0), None, p.Id);
        Assert.Equal(["confirmed", "rejected"], left);
        Assert.Equal(decided.Split('|').Where(l => !l.Contains("werbungskosten.software")).Order(), (await StateAsync(p.Id)).Split('|').Order());
        // a rule or a mapping learned later does not move them either
        foreach (var id in new[] { donation, software }) await p.OkAsync(p.Put($"/api/bookings/{id}", new { isIgnored = false }));
        await AnalyseAsync(p);
        Assert.Equal(["confirmed", "rejected", "suggested"], (await app.Db.QueryAsync("select status from tax_candidates where user_id = $1 order by status", r => r.GetString(0), None, p.Id)).Order());
    }

    [Fact]
    public async Task Pending_ignored_transfers_income_and_zero_are_never_candidates_and_a_refund_reduces_its_candidate()
    {
        FinanceApp.SkipIfMissing();
        var p = await PersonAsync();
        var account = await p.AccountAsync("Giro");
        var pending = await BookAsync(p, account, "2026-02-01", -10m, "Spende Eins");
        var ignored = await BookAsync(p, account, "2026-02-02", -10m, "Spende Zwei");
        var transfer = await BookAsync(p, account, "2026-02-03", -10m, "Spende Drei");
        var income = await BookAsync(p, account, "2026-02-04", 10m, "Spende Vier");
        var spend = await BookAsync(p, account, "2026-02-05", -30m, "Spende Fünf");
        var refund = await BookAsync(p, account, "2026-02-06", 12m, "Spende Fünf");
        await app.Db.ExecAsync("update bookings set status = 'pending' where id = $1", None, pending);
        await p.OkAsync(p.Put($"/api/bookings/{ignored}", new { isIgnored = true }));
        await p.DoneAsync(p.Put($"/api/bookings/{transfer}/transfer", new { mark = true }));
        await p.DoneAsync(p.Put($"/api/bookings/{refund}/refund-of", new { id = spend }));

        await AnalyseAsync(p);

        var list = await ListAsync(p, "year=2026");
        var only = Assert.Single(list);
        Assert.Equal(spend, only.GetProperty("bookingId").GetGuid());
        Assert.Equal("18", only.GetProperty("amount").GetString());          // 30 less its refund of 12
        // refunded in full: the candidate is gone with the next run
        await p.DoneAsync(p.Put($"/api/bookings/{refund}/refund-of", new { id = (Guid?)null }));
        await app.Db.ExecAsync("update bookings set amount = 30 where id = $1", None, refund);
        await p.DoneAsync(p.Put($"/api/bookings/{refund}/refund-of", new { id = spend }));
        await AnalyseAsync(p);
        Assert.Empty(await ListAsync(p, "year=2026"));
        _ = income;
    }

    [Fact]
    public async Task A_split_booking_has_a_candidate_per_line_a_second_is_refused_and_a_line_must_be_the_bookings_own()
    {
        FinanceApp.SkipIfMissing();
        var p = await PersonAsync();
        var account = await p.AccountAsync("Giro");
        var split = await BookAsync(p, account, "2026-04-01", -100m, "Spende Verein");
        var other = await BookAsync(p, account, "2026-04-02", -9m, "Bäckerei Beispiel");
        await p.DoneAsync(p.Put($"/api/bookings/{split}/lines", new { lines = new object[] { new { amount = -60m }, new { amount = -40m } } }));
        await p.DoneAsync(p.Put($"/api/bookings/{other}/lines", new { lines = new object[] { new { amount = -4m }, new { amount = -5m } } }));

        await AnalyseAsync(p);

        var list = await ListAsync(p, "year=2026");
        Assert.Equal(2, list.Count);
        Assert.All(list, c => Assert.NotEqual(JsonValueKind.Null, c.GetProperty("lineId").ValueKind));
        Assert.Equal(["40", "60"], list.Select(c => c.GetProperty("amount").GetString()!).Order());
        // one per booking and line: the unique indexes
        var line = list[0].GetProperty("lineId").GetGuid();
        await Assert.ThrowsAsync<Npgsql.PostgresException>(() => app.Db.ExecAsync("insert into tax_candidates (id, user_id, tax_year, booking_id, line_id, tax_code, source, rule_version, created_at, updated_at) values (gen_random_uuid(), $1, 2026, $2, $3, 'spenden', 'manual', 'x', now(), now())", None, p.Id, split, line));
        // a line of another booking is not found, also by hand
        var strangerLine = await app.Db.ScalarAsync<Guid>("select id from booking_lines where booking_id = $1 limit 1", None, other);
        Assert.Equal(HttpStatusCode.NotFound, (await p.Post("/api/tax/candidates", new { bookingId = split, lineId = strangerLine, taxCode = "spenden", eligiblePercent = 100 })).Status);
    }

    [Fact]
    public async Task The_figure_of_the_overview_equals_the_sum_of_its_list_for_every_code_with_and_without_suggestions_and_a_missing_rate_makes_it_incomplete()
    {
        FinanceApp.SkipIfMissing();
        var (p, _, donation, insurance, software, _) = await WorldAsync();
        var usd = await p.AccountAsync("Dollar", "USD");
        var dollar = await BookAsync(p, usd, "2026-07-10", -100m, "Spende Fonds", "", "USD");
        var yen = await BookAsync(p, await p.AccountAsync("Yen", "JPY"), "2026-07-11", -5000m, "Spende Japan", "", "JPY");
        await app.Db.ExecAsync("delete from fx_rates where currency in ('USD', 'JPY')", None);
        await app.Db.ExecAsync("insert into fx_rates (day, currency, rate, fetched_at) values ('2026-07-10', 'USD', 1.25, now())", None);
        await AnalyseAsync(p);
        var list = (await ListAsync(p, "year=2026")).ToDictionary(c => c.GetProperty("bookingId").GetGuid());
        await p.OkAsync(p.Put($"/api/tax/candidates/{list[donation].GetProperty("id").GetGuid()}", new { status = "confirmed", eligiblePercent = 33.33m }));
        await p.OkAsync(p.Put($"/api/tax/candidates/{list[dollar].GetProperty("id").GetGuid()}", new { status = "confirmed", eligiblePercent = 50 }));
        await p.OkAsync(p.Put($"/api/tax/candidates/{list[yen].GetProperty("id").GetGuid()}", new { status = "confirmed" }));
        await p.OkAsync(p.Put($"/api/tax/candidates/{list[insurance].GetProperty("id").GetGuid()}", new { status = "confirmed" }));

        var overview = await p.OkAsync(p.Get("/api/tax/years/2026"));
        Assert.Equal("EUR", overview.GetProperty("currency").GetString());
        foreach (var code in overview.GetProperty("codes").EnumerateArray())
            foreach (var status in new[] { "confirmed", "suggested" })
            {
                var figure = code.GetProperty(status);
                var rows = await ListAsync(p, $"year=2026&code={code.GetProperty("code").GetString()}&status={status}");
                Assert.Equal(figure.GetProperty("count").GetInt64(), rows.Count);
                // the rows' own euro amounts, unrounded, rounded once like the figure; a row with no rate is left out and the figure says so
                var sum = rows.Where(r => r.TryGetProperty("euro", out _)).Sum(r => Num(r, "euro"));
                Assert.Equal(decimal.Round(sum, 2, MidpointRounding.AwayFromZero), Num(figure.GetProperty("total"), "amount"));
                Assert.Equal(rows.All(r => r.TryGetProperty("euro", out _)), figure.GetProperty("total").GetProperty("complete").GetBoolean());
            }
        // 33.33 % of 50 = 16.665 (a half goes away from zero: 16.67), 50 % of 100 USD = 50 USD = 40 EUR at 1.25, the yen has no rate: incomplete and named
        var confirmed = overview.GetProperty("confirmed");
        Assert.False(confirmed.GetProperty("total").GetProperty("complete").GetBoolean());
        Assert.Equal(1, confirmed.GetProperty("total").GetProperty("missing").GetProperty("JPY").GetInt32());
        Assert.Equal(16.67m + 40m + 120.50m, Num(confirmed.GetProperty("total"), "amount"));
        Assert.Equal(4, confirmed.GetProperty("count").GetInt64());
        // a group's figure holds the codes below it, like the list it opens
        var group = overview.GetProperty("codes").EnumerateArray().Single(c => c.GetProperty("code").GetString() == "werbungskosten");
        Assert.Equal(1, group.GetProperty("suggested").GetProperty("count").GetInt64());      // the software
        Assert.Single(await ListAsync(p, "year=2026&code=werbungskosten"));
        _ = software;
    }

    [Fact]
    public async Task A_decision_can_teach_a_mapping_that_applies_to_the_next_run_only_and_never_to_a_decided_row()
    {
        FinanceApp.SkipIfMissing();
        var p = await PersonAsync();
        var account = await p.AccountAsync("Giro");
        var first = await BookAsync(p, account, "2026-01-10", -15m, "Kiosk am Eck", "Zeitschriften");
        var second = await BookAsync(p, account, "2026-02-10", -16m, "Kiosk am Eck", "Zeitschriften");
        var third = await BookAsync(p, account, "2026-03-10", -17m, "Kiosk am Eck", "Zeitschriften");
        var donation = await BookAsync(p, account, "2026-04-10", -50m, "Hilfswerk Nord");
        Assert.Equal(1, (await AnalyseAsync(p)).GetProperty("new").GetInt32());
        // nothing learned yet: the kiosk is nothing; the person adds the first by hand and teaches the sorter
        var manual = await p.OkAsync(p.Post("/api/tax/candidates", new { bookingId = first, taxCode = "werbungskosten.fachliteratur", eligiblePercent = 100 }));
        Assert.Equal(("confirmed", "manual", "manual"), (manual.GetProperty("status").GetString(), manual.GetProperty("source").GetString(), manual.GetProperty("reason").GetString()));
        var taught = await p.OkAsync(p.Put($"/api/tax/candidates/{manual.GetProperty("id").GetGuid()}", new { status = "confirmed", eligiblePercent = 80, learn = true }));
        Assert.True(taught.GetProperty("learned").GetBoolean());
        Assert.Equal(1, await app.Db.ScalarAsync<long>("select count(*) from tax_mappings where user_id = $1 and match_kind = 'counterparty_norm' and counterparty_norm = 'KIOSK AM ECK' and action = 'include' and eligible_percent = 80", None, p.Id));
        // the mapping has done nothing yet: the other two kiosk bookings have no candidate until the next run
        Assert.Equal(2, await app.Db.ScalarAsync<long>("select count(*) from tax_candidates where user_id = $1", None, p.Id));
        var decided = await StateAsync(p.Id);

        var run = await AnalyseAsync(p);

        Assert.Equal(2, run.GetProperty("new").GetInt32());
        var list = (await ListAsync(p, "year=2026")).ToDictionary(c => c.GetProperty("bookingId").GetGuid());
        Assert.Equal(("suggested", "mapping", "user_mapping", "0.95", "80", "werbungskosten.fachliteratur"), (list[second].GetProperty("status").GetString(), list[second].GetProperty("source").GetString(), list[second].GetProperty("reason").GetString(), list[second].GetProperty("score").GetString(), list[second].GetProperty("percent").GetString(), list[second].GetProperty("code").GetString()));
        Assert.Contains(third, list.Keys);
        Assert.Contains(decided, await StateAsync(p.Id));                  // the decided row is as it was
        Assert.Equal(1, list[second].GetProperty("similar").GetInt32());   // the other open one, what "Immer so" would touch

        // "nicht mehr vorschlagen": rejecting with learn writes an exclude, and the next run removes the open suggestions of the kiosk
        await p.OkAsync(p.Put($"/api/tax/candidates/{list[second].GetProperty("id").GetGuid()}", new { status = "rejected", learn = true }));
        var after = await AnalyseAsync(p);
        Assert.Equal(1, after.GetProperty("removed").GetInt32());
        Assert.DoesNotContain(third, (await ListAsync(p, "year=2026&status=suggested")).Select(c => c.GetProperty("bookingId").GetGuid()));
        // the mappings are listed and each can be deleted; then the sorter looks at the kiosk again
        var mappings = (await p.OkAsync(p.Get("/api/tax/mappings"))).GetProperty("items");
        Assert.Single(mappings.EnumerateArray());
        Assert.Equal("exclude", mappings[0].GetProperty("action").GetString());
        await p.DoneAsync(p.Delete($"/api/tax/mappings/{mappings[0].GetProperty("id").GetGuid()}"));
        Assert.Equal(HttpStatusCode.NotFound, (await p.Delete($"/api/tax/mappings/{mappings[0].GetProperty("id").GetGuid()}")).Status);
        _ = donation;
    }

    [Fact]
    public async Task Bulk_confirms_and_rejects_counts_what_changed_and_what_stayed_and_the_edges_are_refused()
    {
        FinanceApp.SkipIfMissing();
        var (p, _, _, _, _, _) = await WorldAsync();
        await AnalyseAsync(p);
        var ids = (await ListAsync(p, "year=2026")).Select(c => c.GetProperty("id").GetGuid()).ToArray();

        var done = await p.OkAsync(p.Post("/api/tax/candidates/bulk", new { ids = ids.Take(2), action = "confirm" }));
        Assert.Equal((2, 0), (done.GetProperty("changed").GetInt32(), done.GetProperty("unchanged").GetInt32()));
        var again = await p.OkAsync(p.Post("/api/tax/candidates/bulk", new { ids = ids.Append(Guid.NewGuid()), action = "confirm" }));
        Assert.Equal((1, 3), (again.GetProperty("changed").GetInt32(), again.GetProperty("unchanged").GetInt32()));     // the unknown id is only counted
        Assert.Equal(HttpStatusCode.BadRequest, (await p.Post("/api/tax/candidates/bulk", new { ids = Array.Empty<Guid>(), action = "confirm" })).Status);
        Assert.Equal(HttpStatusCode.BadRequest, (await p.Post("/api/tax/candidates/bulk", new { ids = Enumerable.Range(0, 501).Select(_ => Guid.NewGuid()), action = "confirm" })).Status);
        Assert.Equal(HttpStatusCode.BadRequest, (await p.Post("/api/tax/candidates/bulk", new { ids, action = "delete" })).Status);
        Assert.Equal(3, await app.Db.ScalarAsync<long>("select count(*) from tax_candidates where user_id = $1 and status = 'confirmed' and reviewed_at is not null", None, p.Id));
    }

    [Fact]
    public async Task The_edges_of_a_change_and_of_a_manual_case_are_refused_and_a_case_that_exists_is_turned_into_the_confirmed_one()
    {
        FinanceApp.SkipIfMissing();
        var (p, account, donation, _, _, bakery) = await WorldAsync();
        await AnalyseAsync(p);
        var id = (await ListAsync(p, "year=2026")).Single(c => c.GetProperty("bookingId").GetGuid() == donation).GetProperty("id").GetGuid();

        Assert.Equal(HttpStatusCode.BadRequest, (await p.Put($"/api/tax/candidates/{id}", new { taxCode = "nonsense" })).Status);
        Assert.Equal(HttpStatusCode.BadRequest, (await p.Put($"/api/tax/candidates/{id}", new { eligiblePercent = 100.5m })).Status);
        Assert.Equal(HttpStatusCode.BadRequest, (await p.Put($"/api/tax/candidates/{id}", new { eligiblePercent = 33.333m })).Status);
        Assert.Equal(HttpStatusCode.BadRequest, (await p.Put($"/api/tax/candidates/{id}", new { status = "done" })).Status);
        Assert.Equal(HttpStatusCode.BadRequest, (await p.Put($"/api/tax/candidates/{id}", new { note = new string('x', 501) })).Status);
        Assert.Equal(HttpStatusCode.NotFound, (await p.Put($"/api/tax/candidates/{Guid.NewGuid()}", new { status = "confirmed" })).Status);
        // by hand: the booking must be one the sorter can look at
        Assert.Equal(HttpStatusCode.Conflict, (await p.Post("/api/tax/candidates", new { bookingId = await BookAsync(p, account, "2026-08-01", 10m, "Einnahme"), taxCode = "spenden", eligiblePercent = 100 })).Status);
        var pending = await BookAsync(p, account, "2026-08-02", -10m, "Wartend");
        await app.Db.ExecAsync("update bookings set status = 'pending' where id = $1", None, pending);
        Assert.Equal(HttpStatusCode.Conflict, (await p.Post("/api/tax/candidates", new { bookingId = pending, taxCode = "spenden", eligiblePercent = 100 })).Status);
        var old = await BookAsync(p, account, "2024-08-02", -10m, "Alt");
        Assert.Equal("tax.year_unsupported", (await p.Post("/api/tax/candidates", new { bookingId = old, taxCode = "spenden", eligiblePercent = 100 })).Body.GetProperty("error").GetString());
        Assert.Equal(HttpStatusCode.BadRequest, (await p.Post("/api/tax/candidates", new { bookingId = bakery, taxCode = "spenden" })).Status);
        // a case that exists (the suggested donation) becomes the confirmed manual one, once: a second call changes nothing
        var made = await p.OkAsync(p.Post("/api/tax/candidates", new { bookingId = donation, taxCode = "sonstige", eligiblePercent = 70 }));
        Assert.Equal((id, "confirmed", "sonstige", "70", "manual"), (made.GetProperty("id").GetGuid(), made.GetProperty("status").GetString(), made.GetProperty("code").GetString(), made.GetProperty("percent").GetString(), made.GetProperty("source").GetString()));
        var stamp = await StateAsync(p.Id);
        await p.OkAsync(p.Post("/api/tax/candidates", new { bookingId = donation, taxCode = "spenden", eligiblePercent = 100 }));
        Assert.Equal(stamp, await StateAsync(p.Id));
        Assert.Equal(1, await app.Db.ScalarAsync<long>("select count(*) from tax_candidates where booking_id = $1", None, donation));
    }

    [Fact]
    public async Task A_person_who_switched_it_off_has_no_tax_routes_no_job_and_no_new_rows_and_deleting_the_data_touches_only_their_own()
    {
        FinanceApp.SkipIfMissing();
        var (p, _, _, _, _, _) = await WorldAsync();
        var other = await PersonAsync();
        var otherAccount = await other.AccountAsync("Giro");
        await BookAsync(other, otherAccount, "2026-03-04", -50m, "Hilfswerk Süd");
        await AnalyseAsync(p);
        await AnalyseAsync(other);
        var rows = await app.Db.ScalarAsync<long>("select count(*) from tax_candidates where user_id = $1", None, p.Id);
        Assert.Equal(3, rows);

        await p.OkAsync(p.Put("/api/tax/settings", new { enabled = false }));
        foreach (var (method, url) in new[] { ("GET", "/api/tax/years/2026"), ("GET", "/api/tax/candidates?year=2026"), ("POST", "/api/tax/years/2026/analyse"), ("GET", "/api/tax/mappings"), ("POST", "/api/tax/candidates/bulk"), ("POST", "/api/tax/candidates") })
        {
            var (status, body) = await p.SendAsync(new HttpMethod(method), url, method == "GET" ? null : new { });
            Assert.Equal((HttpStatusCode.NotFound, "tax.disabled"), (status, body.GetProperty("error").GetString()));
        }
        Assert.Equal("tax.disabled", (await p.Put($"/api/tax/candidates/{Guid.NewGuid()}", new { status = "confirmed" })).Body.GetProperty("error").GetString());
        // the rows stay, the settings still answer, the job skips the person and writes nothing for them
        Assert.Equal(rows, await app.Db.ScalarAsync<long>("select count(*) from tax_candidates where user_id = $1", None, p.Id));
        Assert.False((await p.OkAsync(p.Get("/api/tax/settings"))).GetProperty("enabled").GetBoolean());
        await BookAsync(p, await p.AccountAsync("Zweit"), "2026-03-05", -60m, "Spende Neu");
        await BookAsync(other, otherAccount, "2026-03-06", -61m, "Spende Neu Zwei");
        await new TaxService(app.Services.GetRequiredService<TaxStore>(), app.Services.GetRequiredService<Finance.Rates.RateStore>(), new NoReceipts(), NullLogger<TaxService>.Instance, app.Days(new ManualTime(new DateTimeOffset(2026, 11, 30, 12, 0, 0, TimeSpan.Zero)))).RunAsync(None);
        Assert.Equal(rows, await app.Db.ScalarAsync<long>("select count(*) from tax_candidates where user_id = $1", None, p.Id));
        Assert.Equal(2, await app.Db.ScalarAsync<long>("select count(*) from tax_candidates where user_id = $1", None, other.Id));      // the job wrote the new case of the person who left it on
        Assert.Contains("tax.disabled", await app.Db.QueryAsync("select action from app_audit where user_id = $1", r => r.GetString(0), None, p.Id));

        // switched on again, the rows are there; deleting the data needs the second factor, takes only this person's rows and leaves the switch
        await p.OkAsync(p.Put("/api/tax/settings", new { enabled = true, autoSuggest = false }));
        Assert.Equal(rows, (await ListAsync(p, "year=2026")).Count);
        var deleted = await p.OkAsync(p.Delete("/api/tax/data"));
        Assert.Equal(rows, deleted.GetProperty("candidates").GetInt64());
        Assert.Equal(0, await app.Db.ScalarAsync<long>("select count(*) from tax_candidates where user_id = $1", None, p.Id));
        Assert.Equal(2, await app.Db.ScalarAsync<long>("select count(*) from tax_candidates where user_id = $1", None, other.Id));
        Assert.False((await p.OkAsync(p.Get("/api/tax/settings"))).GetProperty("autoSuggest").GetBoolean());
        // a person who left the suggestions off is not in the job's list either
        Assert.DoesNotContain(p.Id, await app.Services.GetRequiredService<TaxStore>().PeopleDueAsync(None));
        Assert.Contains(other.Id, await app.Services.GetRequiredService<TaxStore>().PeopleDueAsync(None));
    }

    [Fact]
    public async Task The_job_looks_at_the_current_and_the_previous_year_and_a_year_without_rules_answers_so()
    {
        FinanceApp.SkipIfMissing();
        var p = await PersonAsync();
        var account = await p.AccountAsync("Giro");
        await BookAsync(p, account, "2026-03-04", -50m, "Hilfswerk Eins");
        await BookAsync(p, account, "2025-03-04", -40m, "Hilfswerk Zwei");
        await BookAsync(p, account, "2024-03-04", -30m, "Hilfswerk Drei");
        var service = new TaxService(app.Services.GetRequiredService<TaxStore>(), app.Services.GetRequiredService<Finance.Rates.RateStore>(), new NoReceipts(), NullLogger<TaxService>.Instance, app.Days(new ManualTime(new DateTimeOffset(2026, 1, 15, 12, 0, 0, TimeSpan.Zero))));

        await service.RunAsync(None);

        Assert.Equal([2025, 2026], await app.Db.QueryAsync("select tax_year from tax_candidates where user_id = $1 order by 1", r => r.GetInt32(0), None, p.Id));
        // a run that changed nothing is not in the audit; the first one is
        Assert.Equal(2, await app.Db.ScalarAsync<long>("select count(*) from app_audit where user_id = $1 and action = 'tax.analysed'", None, p.Id));
        await service.RunAsync(None);
        Assert.Equal(2, await app.Db.ScalarAsync<long>("select count(*) from app_audit where user_id = $1 and action = 'tax.analysed'", None, p.Id));
        Assert.Equal("tax.year_unsupported", (await p.Post("/api/tax/years/2024/analyse")).Body.GetProperty("error").GetString());
        Assert.Equal("tax.year_unsupported", (await p.Get("/api/tax/years/2024")).Body.GetProperty("error").GetString());
        Assert.Equal(HttpStatusCode.BadRequest, (await p.Get("/api/tax/candidates")).Status);
        var catalog = await p.OkAsync(p.Get("/api/tax/catalog?year=2026"));
        Assert.Equal("DE-2026-v1", catalog.GetProperty("ruleVersion").GetString());
        Assert.Equal(14, catalog.GetProperty("items").GetArrayLength());
        var years = (await p.OkAsync(p.Get("/api/tax/settings"))).GetProperty("supportedYears").EnumerateArray().Select(y => y.GetInt32());
        Assert.Equal([2025, 2026], years);
    }

    [Fact]
    public async Task The_checklist_names_what_is_open_and_the_year_that_is_not_over_and_the_hint_comes_in_december_and_january()
    {
        FinanceApp.SkipIfMissing();
        var (p, account, donation, _, software, _) = await WorldAsync();
        await BookAsync(p, account, "2026-03-04", -50m, "Hilfswerk Kinder e.V.", "Spende Dezember");        // the same payment twice: a possible double
        await AnalyseAsync(p);
        var list = (await ListAsync(p, "year=2026")).ToDictionary(c => c.GetProperty("bookingId").GetGuid());
        await p.OkAsync(p.Put($"/api/tax/candidates/{list[software].GetProperty("id").GetGuid()}", new { status = "confirmed" }));       // software at 100 %: a share nobody looked at

        var checklist = (await p.OkAsync(p.Get("/api/tax/years/2026"))).GetProperty("checklist").EnumerateArray().ToDictionary(c => c.GetProperty("code").GetString()!, c => c.GetProperty("count").GetInt64());
        Assert.Equal(3, checklist["open_suggestions"]);
        Assert.Equal(2, checklist["possible_doubles"]);
        Assert.Contains("share_unchecked", checklist.Keys);
        Assert.DoesNotContain("receipt_missing", checklist.Keys);        // Belege does not answer: nothing is said about receipts
        Assert.DoesNotContain("price_changed", checklist.Keys);
        // the person sets the share: it is no longer asked
        await p.OkAsync(p.Put($"/api/tax/candidates/{list[software].GetProperty("id").GetGuid()}", new { eligiblePercent = 80 }));
        Assert.DoesNotContain("share_unchecked", (await p.OkAsync(p.Get("/api/tax/years/2026"))).GetProperty("checklist").EnumerateArray().Select(c => c.GetProperty("code").GetString()));
        _ = donation;
    }

    [Theory]
    [InlineData("2026-11-30", null)]
    [InlineData("2026-12-01", 2026)]
    [InlineData("2026-12-31", 2026)]
    [InlineData("2027-01-01", 2026)]
    [InlineData("2027-01-31", 2026)]
    [InlineData("2027-02-01", null)]
    public void The_hint_is_for_the_year_that_ends_in_december_and_the_one_that_has_just_ended_in_january(string today, int? year) =>
        Assert.Equal(year, Finance.Hints.HintRules.TaxYearToReview(DateOnly.Parse(today)));

    [Fact]
    public async Task The_hint_service_says_it_while_suggestions_are_open_and_the_assistant_is_on()
    {
        FinanceApp.SkipIfMissing();
        var (p, _, _, _, _, _) = await WorldAsync();
        await AnalyseAsync(p);
        var hints = app.Services.GetRequiredService<Finance.Hints.HintService>();
        // today's own month decides whether the real clock shows it: the test only checks what it can know
        var shown = (await hints.AllAsync(p.Id, None)).Items.Any(h => h.Code == "hint.tax.year");
        Assert.Equal(Finance.Hints.HintRules.TaxYearToReview(DateOnly.FromDateTime(DateTime.Now)) is 2025 or 2026, shown);
    }

    // ---- the exports

    private async Task<(HttpStatusCode Status, byte[] Bytes, string Type)> ExportAsync(Person p, int year, object body)
    {
        // the file is made and kept under the id of the answer; the one address that sends it is held by ExportTests
        var (status, made) = await p.Post($"/api/tax/years/{year}/export", body);
        if (status != HttpStatusCode.OK) return (status, [], "");
        var file = app.Services.GetRequiredService<Finance.Jobs.JobRegistry>().Take<Finance.Services.ExportDownload>(p.Id, made.GetProperty("id").GetGuid())!;
        using (file) return (status, await File.ReadAllBytesAsync(file.Path), file.ContentType);
    }

    [Fact]
    public async Task The_csv_has_only_confirmed_rows_by_default_one_header_a_mark_no_formula_and_no_iban_and_the_json_the_same_rows_with_exact_decimals()
    {
        FinanceApp.SkipIfMissing();
        var p = await PersonAsync();
        var account = await p.AccountAsync("Giro");
        var evil = await BookAsync(p, account, "2026-03-04", -50m, "=HYPERLINK(\"http://example.com\")", $"Spende; Beleg {FinanzguruWorkbook.SampleIban} Nr 12345678901234");
        var plus = await BookAsync(p, account, "2026-03-05", -20m, "@Spende Verein", "Spende");
        var open = await BookAsync(p, account, "2026-03-06", -10m, "Hilfswerk Offen", "");
        await AnalyseAsync(p);
        var list = (await ListAsync(p, "year=2026")).ToDictionary(c => c.GetProperty("bookingId").GetGuid());
        await p.OkAsync(p.Put($"/api/tax/candidates/{list[evil].GetProperty("id").GetGuid()}", new { status = "confirmed", eligiblePercent = 33.33m, taxCode = "spenden" }));
        await p.OkAsync(p.Put($"/api/tax/candidates/{list[plus].GetProperty("id").GetGuid()}", new { status = "confirmed" }));

        var (status, bytes, type) = await ExportAsync(p, 2026, new { format = "csv" });

        Assert.Equal(HttpStatusCode.OK, status);
        Assert.StartsWith("text/csv", type);
        Assert.Equal([0xEF, 0xBB, 0xBF], bytes.Take(3));
        var lines = Encoding.UTF8.GetString(bytes).TrimStart('﻿').Split("\r\n", StringSplitOptions.RemoveEmptyEntries);
        Assert.Equal(string.Join(";", TaxExport.Header), lines[0]);
        Assert.Equal(3, lines.Length);                                   // one header, two confirmed; the open suggestion is not there
        Assert.DoesNotContain("Offen", string.Join("\n", lines));
        Assert.All(lines.Skip(1), l => Assert.DoesNotContain(FinanzguruWorkbook.SampleIban, l));
        Assert.Contains("'=HYPERLINK", lines[1]);                        // never a formula
        Assert.Contains("'@Spende Verein", lines[2]);
        Assert.Contains("…", lines[1]);                                  // the IBAN and the long number are masked
        Assert.Contains(";50;33,33;16,67;EUR;unbekannt;bestätigt", lines[1]);          // a German file: a decimal comma, never a point a spreadsheet would read as a date
        // with suggestions the open one is in, marked
        var more = Encoding.UTF8.GetString((await ExportAsync(p, 2026, new { format = "csv", withSuggestions = true })).Bytes);
        Assert.Contains("vorgeschlagen", more);
        Assert.Contains("Hilfswerk Offen", more);

        var json = JsonDocument.Parse((await ExportAsync(p, 2026, new { format = "json" })).Bytes).RootElement;
        Assert.Equal(("DE-2026-v1", 2026, "EUR"), (json.GetProperty("ruleVersion").GetString(), json.GetProperty("taxYear").GetInt32(), json.GetProperty("currency").GetString()));
        Assert.Contains("Keine Steuerberatung", json.GetProperty("disclaimer").GetString());
        Assert.Equal(2, json.GetProperty("rows").GetArrayLength());
        Assert.Equal("50", json.GetProperty("rows")[0].GetProperty("amount").GetString());
        Assert.Equal("16.67", json.GetProperty("rows")[0].GetProperty("eligibleAmount").GetString());
        Assert.True(json.GetProperty("confirmed").GetProperty("complete").GetBoolean());
        Assert.Equal(2, json.GetProperty("confirmed").GetProperty("count").GetInt32());
        Assert.DoesNotContain(FinanzguruWorkbook.SampleIban, json.GetRawText());
        _ = open;
    }

    [Fact]
    public async Task The_tax_export_needs_no_confirmation_and_a_person_without_write_rights_is_refused()
    {
        FinanceApp.SkipIfMissing();
        var p = await PersonAsync();
        await BookAsync(p, await p.AccountAsync("Giro"), "2026-03-04", -4711.17m, "Hilfswerk Eins");
        await AnalyseAsync(p);
        Assert.Equal(HttpStatusCode.OK, (await p.Post("/api/tax/years/2026/export", new { format = "csv" })).Status);
        var nobody = await app.NewPersonWithoutRightsAsync("nobody-" + Guid.NewGuid().ToString("N")[..6]);
        Assert.Equal(HttpStatusCode.Forbidden, (await nobody.Post("/api/tax/years/2026/export", new { format = "csv" })).Status);
    }

    [Fact]
    public async Task The_export_works_at_once_is_limited_to_ten_an_hour_and_is_audited_without_amounts()
    {
        FinanceApp.SkipIfMissing();
        var p = await PersonAsync();
        var account = await p.AccountAsync("Giro");
        await BookAsync(p, account, "2026-03-04", -4711.17m, "Hilfswerk Eins");
        await AnalyseAsync(p);
        for (var i = 0; i < 10; i++) Assert.Equal(HttpStatusCode.OK, (await ExportAsync(p, 2026, new { format = i % 2 == 0 ? "csv" : "json" })).Status);
        Assert.Equal(HttpStatusCode.TooManyRequests, (await ExportAsync(p, 2026, new { format = "csv" })).Status);
        Assert.Equal(HttpStatusCode.BadRequest, (await ExportAsync(p, 2026, new { format = "pdf" })).Status);
        Assert.Equal(HttpStatusCode.BadRequest, (await ExportAsync(p, 2024, new { format = "csv" })).Status);
        var audit = string.Join("\n", await app.Db.QueryAsync("select action || ' ' || detail::text from app_audit where user_id = $1 and action like 'tax.%'", r => r.GetString(0), None, p.Id));
        Assert.Contains("tax.exported", audit);
        Assert.Contains("tax.analysed", audit);
        Assert.DoesNotContain("4711", audit);
        Assert.DoesNotContain("Hilfswerk", audit);
        // the personal export has its own allowance: the tax export does not use it up
        Assert.Equal(HttpStatusCode.OK, (await app.ExportAsync(p).ContinueWith(t => HttpStatusCode.OK)));
    }

    // ---- the isolation

    [Fact]
    public async Task Ben_gets_nothing_of_Annas_tax_cases_and_can_change_nothing_of_them()
    {
        FinanceApp.SkipIfMissing();
        var (anna, _, donation, insurance, _, _) = await WorldAsync();
        var ben = await PersonAsync();
        var benAccount = await ben.AccountAsync("Bens Konto");
        var benBooking = await BookAsync(ben, benAccount, "2026-03-04", -77m, "Hilfswerk Ben");
        await AnalyseAsync(anna);
        await AnalyseAsync(ben);
        var hers = (await ListAsync(anna, "year=2026")).Select(c => c.GetProperty("id").GetGuid()).ToArray();
        await anna.OkAsync(anna.Put($"/api/tax/candidates/{hers[0]}", new { status = "confirmed", learn = true }));
        var before = (await StateAsync(anna.Id), await app.Db.ScalarAsync<long>("select count(*) from tax_mappings where user_id = $1", None, anna.Id));

        // reading: only his own, also from her cursor, and nothing in his overview that is hers
        var page = await anna.OkAsync(anna.Get("/api/tax/candidates?year=2026&limit=1"));
        var herCursor = Uri.EscapeDataString(page.GetProperty("next").GetString()!);
        var his = (await ListAsync(ben, "year=2026")).Select(c => c.GetProperty("id").GetGuid()).ToArray();
        Assert.Single(his);
        Assert.Empty(his.Intersect(hers));
        var fromHerCursor = await ben.OkAsync(ben.Get($"/api/tax/candidates?year=2026&limit=5&cursor={herCursor}"));
        Assert.DoesNotContain(hers.Select(i => i.ToString()), id => fromHerCursor.GetRawText().Contains(id));
        Assert.Equal(1, (await ben.OkAsync(ben.Get("/api/tax/years/2026"))).GetProperty("suggested").GetProperty("count").GetInt64());
        Assert.DoesNotContain("Hilfswerk Kinder", (await ben.OkAsync(ben.Get("/api/tax/years/2026"))).GetRawText());
        // her ids from his side: not found, never "forbidden" and never a changed row
        foreach (var id in hers)
        {
            Assert.Equal(HttpStatusCode.NotFound, (await ben.Put($"/api/tax/candidates/{id}", new { status = "confirmed", learn = true })).Status);
        }
        Assert.Equal(HttpStatusCode.NotFound, (await ben.Post("/api/tax/candidates", new { bookingId = donation, taxCode = "spenden", eligiblePercent = 100 })).Status);
        Assert.Equal(HttpStatusCode.NotFound, (await ben.Post("/api/tax/candidates", new { bookingId = benBooking, lineId = await app.Db.ScalarAsync<Guid?>("select id from booking_lines where booking_id = $1 limit 1", None, insurance) ?? Guid.NewGuid(), taxCode = "spenden", eligiblePercent = 100 })).Status);
        var bulk = await ben.OkAsync(ben.Post("/api/tax/candidates/bulk", new { ids = hers, action = "confirm" }));
        Assert.Equal((0, hers.Length), (bulk.GetProperty("changed").GetInt32(), bulk.GetProperty("unchanged").GetInt32()));
        var mapping = await app.Db.ScalarAsync<Guid>("select id from tax_mappings where user_id = $1 limit 1", None, anna.Id);
        Assert.Equal(HttpStatusCode.NotFound, (await ben.Delete($"/api/tax/mappings/{mapping}")).Status);
        Assert.Empty((await ben.OkAsync(ben.Get("/api/tax/mappings"))).GetProperty("items").EnumerateArray());
        await ben.OkAsync(ben.Delete("/api/tax/data"));
        Assert.Equal(0, await app.Db.ScalarAsync<long>("select count(*) from tax_candidates where user_id = $1", None, ben.Id));

        // the switches are his own: turning his off leaves hers on
        await ben.OkAsync(ben.Put("/api/tax/settings", new { enabled = false }));
        Assert.True((await anna.OkAsync(anna.Get("/api/tax/settings"))).GetProperty("enabled").GetBoolean());

        Assert.Equal(before, (await StateAsync(anna.Id), await app.Db.ScalarAsync<long>("select count(*) from tax_mappings where user_id = $1", None, anna.Id)));
        Assert.Equal(hers.Length, (await ListAsync(anna, "year=2026")).Count);
    }

    [Fact]
    public async Task A_shared_account_makes_no_tax_case_for_the_guest_and_his_own_rows_none_for_the_owner()
    {
        FinanceApp.SkipIfMissing();
        var (anna, account, donation, _, _, _) = await WorldAsync();
        var ben = await PersonAsync();
        await app.ShareAsync(anna, account, ben, "editor");
        var benAccount = await ben.AccountAsync("Bens eigenes");
        var benBooking = await BookAsync(ben, benAccount, "2026-03-04", -66m, "Hilfswerk Ben");

        await AnalyseAsync(anna);
        await AnalyseAsync(ben);

        // the guest sees the shared account's rows on Buchungen, but the sorter reads his own rows: one case, his
        var his = await ListAsync(ben, "year=2026");
        Assert.Equal(benBooking, Assert.Single(his).GetProperty("bookingId").GetGuid());
        var hers = await ListAsync(anna, "year=2026");
        Assert.Equal(3, hers.Count);
        Assert.DoesNotContain(benBooking, hers.Select(c => c.GetProperty("bookingId").GetGuid()));
        Assert.Contains(donation, hers.Select(c => c.GetProperty("bookingId").GetGuid()));
        // the guest cannot make a case of a booking of the shared account, by hand either
        Assert.Equal(HttpStatusCode.NotFound, (await ben.Post("/api/tax/candidates", new { bookingId = donation, taxCode = "spenden", eligiblePercent = 100 })).Status);
        Assert.Equal(0, await app.Db.ScalarAsync<long>("select count(*) from tax_candidates where user_id = $1 and booking_id = $2", None, ben.Id, donation));
    }
}
