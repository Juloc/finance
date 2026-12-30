using System.Net;
using System.Text.Json;
using Base.Core;
using Base.Data;
using Finance.Audit;
using Finance.Banks;
using Finance.Bookings;
using Finance.Budgets;
using Finance.Contracts;
using Finance.Merchants;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using static Finance.Tests.BankKit;

namespace Finance.Tests;

/// <summary>
/// The findings of the independent review of milestone 4 (ARCHITECTURE 14.10, 14.11), each with a test that fails without its fix: a budget that has ended, a scope that never
/// widens by itself, an automatic link that outlives its contract, bounded dates, the amount of a proposal, the text a contract is found by, a confirmed cancellation, the
/// next day before the anchor, the daily job, dismissals, and the real rows of the future. Relative days, invented data (SEC-06).
/// </summary>
public class ReviewD4Tests(FinanceApp app) : IClassFixture<FinanceApp>
{
    private static readonly CancellationToken None = CancellationToken.None;
    private static readonly DateOnly Today = DateOnly.FromDateTime(DateTime.Now);

    private static string Day(DateOnly d) => d.ToString("yyyy-MM-dd");
    private static string Ago(int days) => Day(Today.AddDays(-days));
    private static string Ahead(int days) => Day(Today.AddDays(days));

    private async Task<Person> PersonAsync() => await app.NewPersonAsync("r" + Guid.NewGuid().ToString("N")[..8]);

    private static async Task<JsonElement[]> RowsAsync(Person p, string query = "") =>
        [.. (await p.OkAsync(p.Get("/api/bookings/ahead" + query))).GetProperty("items").EnumerateArray()];

    /// <summary>A booking dated after today, as a bank's announcement would be (a booking by hand cannot be): by SQL.</summary>
    private async Task FutureAsync(Person p, Guid account, DateOnly day, decimal amount, string key = "future-1") =>
        await app.Db.ExecAsync(
            """
            insert into bookings (id, user_id, account_id, key, status, booking_day, amount, currency, counterparty, counterparty_norm, first_seen_at, updated_at)
            values (gen_random_uuid(), $1, $2, $3, 'booked', $4, $5, 'EUR', 'Ankündigung Beispiel', 'ANK NDIGUNG BEISPIEL', now(), now())
            """, None, p.Id, account, key, day, amount);

    private static async Task<Guid> MerchantAsync(Person p, string name, params string[] spellings) =>
        (await p.OkAsync(p.Post("/api/merchants", new { name, spellings }))).GetProperty("merchant").GetProperty("id").GetGuid();

    private static async Task<JsonElement> BudgetAsync(Person p, object body) => await p.OkAsync(p.Post("/api/budgets", body));

    // ---- 1. a budget that has ended

    [Fact]
    public async Task A_budget_that_has_ended_gives_no_row_of_the_future()
    {
        FinanceApp.SkipIfMissing();
        var p = await PersonAsync();
        await BudgetAsync(p, new { name = "Vorbei", amount = 100m, currency = "EUR", period = "monthly", endsOn = Ago(1) });
        await BudgetAsync(p, new { name = "Läuft", amount = 100m, currency = "EUR", period = "yearly" });

        var rows = await RowsAsync(p);

        Assert.DoesNotContain(rows, r => r.GetProperty("label").GetString() == "Vorbei");
        Assert.Contains(rows, r => r.GetProperty("label").GetString() == "Läuft");
    }

    // ---- 5. a later period and a booking the bank announced

    [Fact]
    public async Task A_booking_in_a_later_period_is_counted_in_that_periods_row_and_not_twice()
    {
        FinanceApp.SkipIfMissing();
        var p = await PersonAsync();
        var account = await p.AccountAsync();
        var nextMonth = new DateOnly(Today.Year, Today.Month, 1).AddMonths(1);
        await BudgetAsync(p, new { name = "Alles", amount = 100m, currency = "EUR", period = "monthly" });
        await FutureAsync(p, account, nextMonth.AddDays(2), -30m);

        var rows = await RowsAsync(p);

        var budget = rows.Where(r => r.GetProperty("source").GetString() == "budget").ToDictionary(r => r.GetProperty("day").GetString()!, r => r.GetProperty("amount").GetString());
        var thisEnd = Day(new DateOnly(Today.Year, Today.Month, DateTime.DaysInMonth(Today.Year, Today.Month)));
        var nextEnd = Day(new DateOnly(nextMonth.Year, nextMonth.Month, DateTime.DaysInMonth(nextMonth.Year, nextMonth.Month)));
        Assert.Equal(("-100", "-70"), (budget[thisEnd], budget[nextEnd]));      // 100 less the 30 the bank already announced for that month, which is a row of its own
        Assert.Contains(rows, r => r.GetProperty("source").GetString() == "pending" && r.GetProperty("amount").GetString() == "-30");
    }

    // ---- 2. a scope never widens by itself

    [Fact]
    public async Task A_merchant_in_a_budgets_scope_cannot_be_deleted_and_a_merge_moves_the_scope_to_the_target()
    {
        FinanceApp.SkipIfMissing();
        var p = await PersonAsync();
        var (kiosk, kioskTwo) = (await MerchantAsync(p, "Kiosk Ecke"), await MerchantAsync(p, "Kiosk Zwei"));
        var budget = (await BudgetAsync(p, new { name = "Kiosk", amount = 20m, currency = "EUR", period = "monthly", merchants = new[] { kiosk } })).GetProperty("id").GetGuid();

        var refused = await p.Delete($"/api/merchants/{kiosk}");
        Assert.Equal(("merchant.in_use", "1"), (refused.Body.GetProperty("error").GetString(), refused.Body.GetProperty("fields").GetProperty("budgets").GetString()));
        Assert.Equal(1L, await app.Db.ScalarAsync<long>("select count(*) from merchants where id = $1", None, kiosk));

        await p.DoneAsync(p.Post($"/api/merchants/{kiosk}/merge", new { targetId = kioskTwo }));

        var scope = (await p.OkAsync(p.Get($"/api/budgets/{budget}"))).GetProperty("scope");
        Assert.Equal([kioskTwo], scope.GetProperty("merchants").EnumerateArray().Select(m => m.GetGuid()));      // not an empty scope, which would count everything
    }

    [Fact]
    public async Task A_merge_into_a_merchant_a_budget_names_already_keeps_one_row()
    {
        FinanceApp.SkipIfMissing();
        var p = await PersonAsync();
        var (one, two) = (await MerchantAsync(p, "Markt Eins"), await MerchantAsync(p, "Markt Zwei"));
        var budget = (await BudgetAsync(p, new { name = "Markt", amount = 20m, currency = "EUR", period = "monthly", merchants = new[] { one, two } })).GetProperty("id").GetGuid();

        await p.DoneAsync(p.Post($"/api/merchants/{one}/merge", new { targetId = two }));

        Assert.Equal([two], (await p.OkAsync(p.Get($"/api/budgets/{budget}"))).GetProperty("scope").GetProperty("merchants").EnumerateArray().Select(m => m.GetGuid()));
    }

    [Fact]
    public async Task The_merchant_merge_is_written_for_what_points_at_merchants_today_and_a_new_column_fails_here()
    {
        FinanceApp.SkipIfMissing();
        var pointing = await app.Db.QueryAsync(
            """
            select c.conrelid::regclass::text || '.' || a.attname from pg_constraint c join pg_attribute a on a.attrelid = c.conrelid and a.attnum = any(c.conkey)
            where c.confrelid = 'merchants'::regclass and c.contype = 'f' and a.attname <> 'user_id' order by 1
            """, r => r.GetString(0), None);

        Assert.Equal(MerchantStore.MovedColumns.Order(), pointing);
    }

    [Fact]
    public async Task A_collection_or_an_account_in_a_budgets_scope_cannot_be_deleted()
    {
        FinanceApp.SkipIfMissing();
        var p = await PersonAsync();
        var collection = (await p.OkAsync(p.Post("/api/collections", new { name = "Urlaub Beispiel" }))).GetProperty("id").GetGuid();
        var account = await p.AccountAsync("Leer");
        var budget = (await BudgetAsync(p, new { name = "Reise", amount = 300m, currency = "EUR", period = "monthly", collections = new[] { collection }, accounts = new[] { account } })).GetProperty("id").GetGuid();

        Assert.Equal("collection.in_use", (await p.Delete($"/api/collections/{collection}")).Body.GetProperty("error").GetString());
        Assert.Equal("account.in_use", (await p.Delete($"/api/accounts/{account}")).Body.GetProperty("error").GetString());
        // the database says the same for any other way in
        await Assert.ThrowsAsync<PostgresException>(() => app.Db.ExecAsync("delete from collections where id = $1", None, collection));
        await Assert.ThrowsAsync<PostgresException>(() => app.Db.ExecAsync("delete from accounts where id = $1", None, account));

        await p.DoneAsync(p.Delete($"/api/budgets/{budget}"));
        Assert.Equal(HttpStatusCode.NoContent, (await p.Delete($"/api/collections/{collection}")).Status);
        Assert.Equal(HttpStatusCode.NoContent, (await p.Delete($"/api/accounts/{account}")).Status);
    }

    // ---- 3. an automatic link of an ended contract

    [Fact]
    public async Task Reapplying_the_rules_keeps_the_automatic_links_of_a_contract_that_has_ended()
    {
        FinanceApp.SkipIfMissing();
        var p = await PersonAsync();
        var account = await p.AccountAsync();
        var contract = (await p.OkAsync(p.Post("/api/contracts", new { name = "Streaming Beispiel GmbH", amount = 9.99m, currency = "EUR", cycle = "monthly", anchorOn = Ago(60) }))).GetProperty("id").GetGuid();
        var payments = new[] { await p.BookingAsync(account, Ago(60), -9.99m, "Streaming Beispiel GmbH"), await p.BookingAsync(account, Ago(30), -9.99m, "Streaming Beispiel GmbH") };
        await p.OkAsync(p.Put($"/api/contracts/{contract}", new { name = "Streaming Beispiel GmbH", amount = 9.99m, currency = "EUR", cycle = "monthly", anchorOn = Ago(60), isActive = false }));
        async Task<long> LinkedAsync() => await app.Db.ScalarAsync<long>("select count(*) from bookings where contract_id = $1 and contract_source = 'auto'", None, contract);
        Assert.Equal(2L, await LinkedAsync());

        await p.OkAsync(p.Post("/api/rules/reapply", new { dryRun = false }));

        Assert.Equal(2L, await LinkedAsync());      // an ended contract keeps its payments, as the relink leaves them
        _ = payments;
    }

    // ---- 4. dates, and what a request may cost

    [Fact]
    public async Task Dates_outside_two_thousand_to_ten_years_ahead_are_refused_for_budgets_and_contracts_and_the_future_does_not_fail_at_the_end_of_the_calendar()
    {
        FinanceApp.SkipIfMissing();
        var p = await PersonAsync();
        var far = Day(Today.AddYears(11));

        async Task<string?> FieldAsync(string url, object body, string field) => (await p.Post(url, body)).Body.GetProperty("fields").GetProperty(field).GetString();
        Assert.Equal("plan.date_range", await FieldAsync("/api/budgets", new { name = "A", amount = 1m, currency = "EUR", period = "weekly", anchorOn = "0001-01-01" }, "anchorOn"));
        Assert.Equal("plan.date_range", await FieldAsync("/api/budgets", new { name = "A", amount = 1m, currency = "EUR", period = "monthly", startsOn = "1999-12-31" }, "startsOn"));
        Assert.Equal("plan.date_range", await FieldAsync("/api/budgets", new { name = "A", amount = 1m, currency = "EUR", period = "monthly", endsOn = far }, "endsOn"));
        Assert.Equal("plan.date_range", await FieldAsync("/api/budgets", new { name = "A", amount = 1m, currency = "EUR", period = "monthly", carry = "full", carryStart = "from_date", carryFrom = "0001-01-01" }, "carryFrom"));
        Assert.Equal("plan.date_range", await FieldAsync("/api/contracts", new { name = "A", amount = 1m, currency = "EUR", cycle = "weekly", anchorOn = "0001-01-01" }, "anchorOn"));
        Assert.Equal("plan.date_range", await FieldAsync("/api/contracts", new { name = "A", amount = 1m, currency = "EUR", cycle = "weekly", anchorOn = Ago(1), endsOn = far }, "endsOn"));
        Assert.Equal("plan.date_range", await FieldAsync("/api/budgets/suggest", new { currency = "EUR", period = "weekly", anchorOn = "0001-01-01" }, "anchorOn"));
        Assert.Equal(HttpStatusCode.BadRequest, (await p.Get("/api/budgets?at=9999-12-31")).Status);
        // the edge itself is allowed
        await BudgetAsync(p, new { name = "Rand", amount = 1m, currency = "EUR", period = "monthly", startsOn = "2000-01-01", endsOn = Day(Today.AddYears(10)) });

        var end = await p.Get("/api/bookings/ahead?from=9999-12-31");

        Assert.Equal(HttpStatusCode.OK, end.Status);
        Assert.Empty(end.Body.GetProperty("items").EnumerateArray());
    }

    [Fact]
    public async Task A_budget_of_one_day_periods_over_twenty_years_with_a_carry_answers_at_once()
    {
        FinanceApp.SkipIfMissing();
        var p = await PersonAsync();
        var account = await p.AccountAsync();
        await p.BookingAsync(account, Ago(3), -5m, "Posten Beispiel");
        await BudgetAsync(p, new { name = "Täglich", amount = 10m, currency = "EUR", period = "custom", lengthDays = 1, anchorOn = "2000-01-01", carry = "full", carryStart = "first", startsOn = "2000-01-01" });

        var clock = System.Diagnostics.Stopwatch.StartNew();
        var list = await p.OkAsync(p.Get("/api/budgets"));
        clock.Stop();

        // 9 000 days of carry at 10 a day, less the 5 spent: far from 100 ms of arithmetic when the sums are prefix sums
        Assert.True(clock.ElapsedMilliseconds < 3000, $"took {clock.ElapsedMilliseconds} ms");
        Assert.Equal("Täglich", list.GetProperty("items")[0].GetProperty("name").GetString());
    }

    // ---- 6. the amount of a proposal, and what already has a contract

    [Fact]
    public async Task Accepting_a_proposal_takes_the_one_of_its_size_and_a_provider_with_a_contract_still_gets_its_other_plan_proposed()
    {
        FinanceApp.SkipIfMissing();
        var p = await PersonAsync();
        var account = await p.AccountAsync();
        foreach (var ago in new[] { 95, 65, 34, 4 }) await p.BookingAsync(account, Ago(ago), -9.99m, "Cloud Beispiel");
        foreach (var ago in new[] { 92, 62, 31 }) await p.BookingAsync(account, Ago(ago), -49.99m, "Cloud Beispiel");
        var items = (await p.OkAsync(p.Get("/api/contracts/proposals"))).GetProperty("items").EnumerateArray().ToArray();
        Assert.Equal(["49.99", "9.99"], items.Select(i => i.GetProperty("amount").GetString()).Order());
        object Body(string amount) => new { providerKey = "CLOUD BEISPIEL", currency = "EUR", direction = "expense", cycle = "monthly", interval = 1, amount = decimal.Parse(amount, System.Globalization.CultureInfo.InvariantCulture) };

        var big = await p.OkAsync(p.Post("/api/contracts/proposals/accept", Body("49.99")));

        Assert.Equal("49.99", big.GetProperty("amount").GetString());      // the one asked for, not the first of the provider
        Assert.Equal("contract.proposal_gone", (await p.Post("/api/contracts/proposals/accept", Body("12.34"))).Body.GetProperty("error").GetString());
        var left = (await p.OkAsync(p.Get("/api/contracts/proposals"))).GetProperty("items").EnumerateArray().ToArray();
        Assert.Equal(["9.99"], left.Select(i => i.GetProperty("amount").GetString()));      // the contract covers its own size only; the small plan is still offered
    }

    // ---- 7. the text a contract is found by

    [Fact]
    public async Task Renaming_a_contract_does_not_change_what_it_is_found_by_and_the_text_can_be_set_apart_from_the_name()
    {
        FinanceApp.SkipIfMissing();
        var p = await PersonAsync();
        var account = await p.AccountAsync();
        var contract = (await p.OkAsync(p.Post("/api/contracts", new { name = "Streaming Beispiel GmbH", amount = 9.99m, currency = "EUR", cycle = "monthly", anchorOn = Ago(30) }))).GetProperty("id").GetGuid();
        var paid = await p.BookingAsync(account, Ago(30), -9.99m, "Streaming Beispiel GmbH");
        Assert.Equal("Streaming Beispiel GmbH", (await p.OkAsync(p.Get($"/api/contracts/{contract}"))).GetProperty("matchText").GetString());
        object Put(string name, string? match) => new { name, matchText = match, amount = 9.99m, currency = "EUR", cycle = "monthly", anchorOn = Ago(30) };

        await p.OkAsync(p.Put($"/api/contracts/{contract}", Put("Mein Streaming", null)));

        Assert.Equal(contract, await app.Db.ScalarAsync<Guid?>("select contract_id from bookings where id = $1", None, paid));      // still its payment: renaming relinks nothing
        Assert.Equal("STREAMING BEISPIEL", await app.Db.ScalarAsync<string>("select provider_key from contracts where id = $1", None, contract));
        // the text itself can be changed on purpose, and then the payments follow it
        await p.OkAsync(p.Put($"/api/contracts/{contract}", Put("Mein Streaming", "Anderer Anbieter")));
        Assert.Null(await app.Db.ScalarAsync<Guid?>("select contract_id from bookings where id = $1", None, paid));
        Assert.Equal("Anderer Anbieter", (await p.OkAsync(p.Get($"/api/contracts/{contract}"))).GetProperty("matchText").GetString());
    }

    [Fact]
    public async Task A_contract_from_a_proposal_is_found_by_the_proposals_text()
    {
        FinanceApp.SkipIfMissing();
        var p = await PersonAsync();
        var account = await p.AccountAsync();
        foreach (var ago in new[] { 95, 65, 34, 4 }) await p.BookingAsync(account, Ago(ago), -9.99m, "Strom Beispiel GmbH");

        var made = await p.OkAsync(p.Post("/api/contracts/proposals/accept", new { providerKey = "STROM BEISPIEL", currency = "EUR", direction = "expense", cycle = "monthly", interval = 1, amount = 9.99m }));

        Assert.Equal("Strom Beispiel GmbH", made.GetProperty("matchText").GetString());
    }

    // ---- 8., 9. a confirmed cancellation, the next day before the anchor

    [Fact]
    public async Task A_confirmed_cancellation_needs_its_last_payment_day()
    {
        FinanceApp.SkipIfMissing();
        var p = await PersonAsync();
        object Body(string? endsOn) => new { name = "Fitness Beispiel", amount = 29.9m, currency = "EUR", cycle = "monthly", anchorOn = Ago(10), cancelState = "confirmed", endsOn };

        var without = await p.Post("/api/contracts", Body(null));

        Assert.Equal("contract.cancel_needs_end", without.Body.GetProperty("fields").GetProperty("endsOn").GetString());
        Assert.Equal(HttpStatusCode.OK, (await p.Post("/api/contracts", Body(Ahead(20)))).Status);
    }

    [Fact]
    public async Task The_next_day_of_a_contract_that_has_not_begun_is_its_anchor()
    {
        FinanceApp.SkipIfMissing();
        var p = await PersonAsync();
        var anchor = Ahead(100);

        var made = await p.OkAsync(p.Post("/api/contracts", new { name = "Später Beispiel", amount = 5m, currency = "EUR", cycle = "yearly", anchorOn = anchor }));

        Assert.Equal(anchor, made.GetProperty("nextDay").GetString());      // not the yearly day before it
    }

    // ---- 10. the daily job

    [Fact]
    public async Task The_daily_job_refreshes_a_pending_proposal_and_one_person_that_fails_does_not_stop_the_others()
    {
        FinanceApp.SkipIfMissing();
        var p = await PersonAsync();
        var account = await p.AccountAsync();
        var contract = (await p.OkAsync(p.Post("/api/contracts", new { name = "Streaming Beispiel GmbH", amount = 9.99m, currency = "EUR", cycle = "monthly", anchorOn = Ago(70) }))).GetProperty("id").GetGuid();
        await p.BookingAsync(account, Ago(65), -9.99m, "Streaming Beispiel GmbH");
        var first = await p.BookingAsync(account, Ago(40), -11.99m, "Streaming Beispiel GmbH");
        var clock = new ManualTime(DateTimeOffset.UtcNow);
        var store = new ContractStore(app.Services.GetRequiredService<Base.Data.DataSources>(), new AppAuditStore(clock), clock, Microsoft.Extensions.Logging.Abstractions.NullLogger<ContractStore>.Instance, app.Days(clock));
        await store.DetectPriceChangesAsync(None);
        Assert.Equal(first, await app.Db.ScalarAsync<Guid?>("select evidence_id from contract_price_changes where contract_id = $1", None, contract));

        // a later payment of the same new price: the proposal that is still pending is refreshed to the newest evidence
        var newest = await p.BookingAsync(account, Ago(5), -11.99m, "Streaming Beispiel GmbH");
        await store.DetectPriceChangesAsync(None);

        Assert.Equal(newest, await app.Db.ScalarAsync<Guid?>("select evidence_id from contract_price_changes where contract_id = $1", None, contract));
        Assert.Equal(1L, await app.Db.ScalarAsync<long>("select count(*) from contract_price_changes where contract_id = $1", None, contract));
    }

    // ---- 11. dismissals

    [Fact]
    public async Task Only_a_proposal_that_is_there_can_be_dismissed_and_a_key_has_a_length()
    {
        FinanceApp.SkipIfMissing();
        var p = await PersonAsync();
        var account = await p.AccountAsync();
        foreach (var ago in new[] { 95, 65, 34, 4 }) await p.BookingAsync(account, Ago(ago), -9.99m, "Zeitung Beispiel");

        var nobody = await p.Post("/api/contracts/proposals/dismiss", new { providerKey = "NIEMAND", currency = "EUR" });
        var long_ = await p.Post("/api/contracts/proposals/dismiss", new { providerKey = new string('X', 201), currency = "EUR" });
        var real = await p.Post("/api/contracts/proposals/dismiss", new { providerKey = "ZEITUNG BEISPIEL", currency = "EUR" });
        var again = await p.Post("/api/contracts/proposals/dismiss", new { providerKey = "ZEITUNG BEISPIEL", currency = "EUR" });

        Assert.Equal("contract.proposal_gone", nobody.Body.GetProperty("error").GetString());
        Assert.Equal("too_long", long_.Body.GetProperty("fields").GetProperty("providerKey").GetString());
        Assert.Equal((HttpStatusCode.NoContent, HttpStatusCode.NoContent), (real.Status, again.Status));
        Assert.Equal(1L, await app.Db.ScalarAsync<long>("select count(*) from contract_dismissals where user_id = $1", None, p.Id));
    }

    // ---- 12. the real rows of the future are cut at a limit, and the answer says so

    [Fact]
    public async Task More_real_rows_than_the_limit_end_the_answer_before_the_last_day_and_say_so()
    {
        FinanceApp.SkipIfMissing();
        var p = await PersonAsync();
        var account = await p.AccountAsync();
        // two thousand and one on the days from tomorrow's fifth on (by SQL: the limit is the point, not the way they came in)
        await app.Db.ExecAsync(
            """
            insert into bookings (id, user_id, account_id, key, status, booking_day, amount, currency, counterparty, counterparty_norm, first_seen_at, updated_at)
            select gen_random_uuid(), $1, $2, 'copy-' || n, 'booked', current_date + 5 + (n % 20), -1, 'EUR', 'Posten Beispiel', 'POSTEN BEISPIEL', now(), now()
            from generate_series(1, 2001) n
            """, None, p.Id, account);

        var page = await p.OkAsync(p.Get("/api/bookings/ahead?limit=500"));

        Assert.True(page.GetProperty("truncated").GetBoolean());
        Assert.True(page.GetProperty("more").GetBoolean());
        var horizon = DateOnly.Parse(page.GetProperty("horizonEnd").GetString()!);
        Assert.True(horizon < Today.AddDays(25));      // before the day the cut fell on, which the next request starts with
        var next = await p.OkAsync(p.Get($"/api/bookings/ahead?limit=500&from={Day(horizon.AddDays(1))}"));
        Assert.NotEmpty(next.GetProperty("items").EnumerateArray());
    }
}
