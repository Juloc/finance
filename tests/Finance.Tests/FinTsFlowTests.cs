using System.Net;
using System.Text;
using System.Text.Json;
using Base.Accounts;
using Base.Data;
using Finance.Banks;
using Microsoft.Extensions.DependencyInjection;

namespace Finance.Tests;

/// <summary>
/// The FinTS bank (ARCHITECTURE 6.9) on a real PostgreSQL against the bank's side in memory (<see cref="FakeFinTsBank"/>): connecting with a login and a
/// PIN, the choice, the read of cash and depot, the TAN as a state of its own (typed, approved in an app, in the middle of a read), the PIN that is never
/// tried twice, and that no login, PIN or TAN is in an answer, a log, the audit or the database in the clear. All data is invented (SEC-06).
/// </summary>
public class FinTsFlowTests(FinanceApp app) : IClassFixture<FinanceApp>
{
    private static readonly CancellationToken None = CancellationToken.None;
    private FakeFinTsBank Bank => app.FinTs;
    private static DateOnly Today => DateOnly.FromDateTime(DateTime.Now);

    // the password of a person made for a test is the one Anna has; hashed once, because the hash is made to be slow
    private static readonly Lazy<Task<string>> PasswordHash = new(() => new PasswordHasher().HashAsync(FinanceApp.Password));

    /// <summary>The product id set (as the administrator does), a clean bank, and a person with a password (a new PIN asks for it).</summary>
    private async Task<Person> PersonAsync(bool productId = true)
    {
        Bank.Reset();
        Assert.Equal(HttpStatusCode.NoContent, (await app.Anna.Put("/api/instance-settings/bank.fints_product_id", new { value = productId ? "TEST-PRODUCT-ID" : "" })).Status);
        var person = await app.NewPersonAsync("p" + Guid.NewGuid().ToString("N")[..8]);
        await app.Db.ExecAsync("update users set password_hash = $2 where id = $1", None, person.Id, await PasswordHash.Value);
        return person;
    }

    private static object Credentials(string pin = FakeFinTsBank.FirstPin, string login = FakeFinTsBank.Login) => new { login, pin };

    private static bool Has(JsonElement e, string name) => e.TryGetProperty(name, out var v) && v.ValueKind != JsonValueKind.Null;

    private static async Task ErrorIs(Task<(HttpStatusCode Status, JsonElement Body)> call, HttpStatusCode status, string code)
    {
        var (s, body) = await call;
        Assert.Equal((status, code), (s, body.GetProperty("error").GetString()));
    }

    /// <summary>Two pages of invented rows: two identical debits on one day, a salary, a pending one, and an older page behind the touchdown.</summary>
    private void ExampleRows()
    {
        Bank.Pages.Add((
            FakeFinTsBank.Mt940(
                (Today.AddDays(-3), -12.34m, FakeFinTsBank.Field86("Beispiel-Baeckerei", "Brot")),
                (Today.AddDays(-3), -12.34m, FakeFinTsBank.Field86("Beispiel-Baeckerei", "Brot")),
                (Today.AddDays(-5), 2000m, FakeFinTsBank.Field86("Beispiel GmbH", "Gehalt"))),
            FakeFinTsBank.Mt940((Today.AddDays(-1), -4.5m, FakeFinTsBank.Field86("Beispiel-Kiosk", "Zeitung")))));
        Bank.Pages.Add((FakeFinTsBank.Mt940((Today.AddDays(-20), -30m, FakeFinTsBank.Field86("Beispiel-Werkstatt", "Rechnung"))), null));
    }

    private async Task<JsonElement> ConnectAsync(Person person, string pin = FakeFinTsBank.FirstPin, string login = FakeFinTsBank.Login) => await person.OkAsync(person.Post("/api/bank/fints/connect", Credentials(pin, login)));

    /// <summary>Connects (no TAN) and chooses both accounts as new ones. The connection, its cash account and its depot account (the Finanzen accounts).</summary>
    private async Task<(Guid Connection, Guid Cash, Guid Depot)> LinkedAsync(Person person, string pin = FakeFinTsBank.FirstPin)
    {
        var answer = await ConnectAsync(person, pin);
        Assert.Equal("active", answer.GetProperty("state").GetString());
        var id = answer.GetProperty("id").GetGuid();
        var accounts = answer.GetProperty("connection").GetProperty("accounts").EnumerateArray().ToArray();
        Assert.Equal(2, accounts.Length);
        var chosen = await person.OkAsync(person.Put($"/api/bank/connections/{id}/accounts", new { accounts = accounts.Select(a => new { bankAccountId = a.GetProperty("id").GetGuid(), choice = "new" }) }));
        var made = chosen.GetProperty("accounts").EnumerateArray().ToDictionary(a => a.GetProperty("displayName").GetString()!, a => a.GetProperty("accountId").GetGuid());
        return (id, made["Girokonto Beispiel"], made["Depot Beispiel"]);
    }

    private const string Own = "24680", Counted = "13579";

    private static async Task<JsonElement> SyncAsync(Person person, Guid connection) => await person.OkAsync(person.Post($"/api/bank/connections/{connection}/sync"));

    private static int Count(JsonElement summary, string name) => summary.GetProperty("counts").TryGetProperty(name, out var n) ? n.GetInt32() : 0;

    // --- off, and one per person

    [Fact]
    public async Task FinTS_is_off_while_the_product_id_is_empty_and_the_bank_is_never_asked()
    {
        FinanceApp.SkipIfMissing();
        var person = await PersonAsync(productId: false);

        await ErrorIs(person.Post("/api/bank/fints/connect", Credentials()), HttpStatusCode.Conflict, "bank.fints_off");

        Assert.Empty(Bank.Requests);
    }

    [Fact]
    public async Task A_connection_that_works_is_read_for_the_person_but_not_while_FinTS_is_switched_off_again()
    {
        FinanceApp.SkipIfMissing();
        var person = await PersonAsync();
        var (id, _, _) = await LinkedAsync(person);
        await app.Anna.Put("/api/instance-settings/bank.fints_product_id", new { value = "" });
        var asked = Bank.Requests.Count;

        await ErrorIs(person.Post($"/api/bank/connections/{id}/sync"), HttpStatusCode.Conflict, "bank.fints_off");

        Assert.Equal(asked, Bank.Requests.Count);
    }

    [Fact]
    public async Task One_FinTS_bank_to_a_person()
    {
        FinanceApp.SkipIfMissing();
        var person = await PersonAsync();
        (Bank.Pin, Bank.LoginName) = (Counted, "counted-login");                                            // a PIN no other test has: only this test's own requests are counted, however late another test's read ends
        await ConnectAsync(person, Counted, "counted-login");
        var asked = Bank.RequestsOf(Counted);

        await ErrorIs(person.Post("/api/bank/fints/connect", Credentials(Counted, "counted-login")), HttpStatusCode.Conflict, "bank.fints_exists");
        // connecting needs the confirmation too, or removing the bank would be a way round the PIN's (review finding 11)
        await ErrorIs(person.Post("/api/bank/fints/connect", new { login = "counted-login", pin = Counted }), HttpStatusCode.Conflict, "bank.fints_exists");

        Assert.Equal(asked, Bank.RequestsOf(Counted));
    }

    [Fact]
    public async Task A_TAN_is_limited_to_two_in_fifteen_minutes_and_a_poll_to_five_a_minute()
    {
        FinanceApp.SkipIfMissing();
        var person = await PersonAsync();
        var none = Guid.NewGuid();
        // a bank locks the access after three wrong answers: the third try within fifteen minutes is refused before it reaches the bank
        var tans = new List<HttpStatusCode>();
        for (var i = 0; i < 4; i++) tans.Add((await person.Post($"/api/bank/connections/{none}/tan", new { tan = "123456" })).Status);
        Assert.Equal([HttpStatusCode.NotFound, HttpStatusCode.NotFound, HttpStatusCode.TooManyRequests, HttpStatusCode.TooManyRequests], tans);
        var polls = new List<HttpStatusCode>();
        for (var i = 0; i < 12; i++) polls.Add((await person.Post($"/api/bank/connections/{none}/poll", new { tan = "123456" })).Status);
        // the minute's window may turn once in the loop, so twelve calls always contain one that is refused
        Assert.Equal(HttpStatusCode.NotFound, polls[0]);
        Assert.Contains(HttpStatusCode.TooManyRequests, polls);
    }

    // --- connecting, the choice and the read

    [Fact]
    public async Task A_login_without_a_TAN_connects_with_its_accounts_and_nothing_is_read_before_the_choice()
    {
        FinanceApp.SkipIfMissing();
        var person = await PersonAsync();

        var answer = await ConnectAsync(person);

        Assert.Equal("active", answer.GetProperty("state").GetString());
        Assert.False(Has(answer, "challenge"));
        var connection = answer.GetProperty("connection");
        Assert.Equal("fints", connection.GetProperty("provider").GetString());
        Assert.False(Has(connection, "nextRunAt"));
        var accounts = connection.GetProperty("accounts").EnumerateArray().Select(a => (Name: a.GetProperty("displayName").GetString(), Last4: a.GetProperty("ibanLast4").GetString())).OrderBy(a => a.Name).ToArray();
        Assert.Equal([("Depot Beispiel", "4321"), ("Girokonto Beispiel", "3000")], accounts);       // a depot is shown by the last four of its number, never the whole of it
        Assert.DoesNotContain(Bank.Requests, r => r.Any(t => t is "HKKAZ" or "HKSAL" or "HKWPD"));    // the connect fetches no bookings
        // a cash account is made as a current account, a depot as a depot, both of the source fints
        var kinds = await app.Db.QueryAsync("select kind, source from accounts where user_id = $1", r => (r.GetString(0), r.GetString(1)), None, person.Id);
        Assert.Empty(kinds);
        var (_, cash, depot) = await LinkedAsync(await PersonAsync());
        Assert.Equal(("current", "fints"), (await app.Db.QueryAsync("select kind, source from accounts where id = $1", r => (r.GetString(0), r.GetString(1)), None, cash)).Single());
        Assert.Equal(("depot", "fints"), (await app.Db.QueryAsync("select kind, source from accounts where id = $1", r => (r.GetString(0), r.GetString(1)), None, depot)).Single());
    }

    [Fact]
    public async Task The_first_read_takes_the_rows_the_balance_and_the_depot_report_and_the_second_changes_nothing()
    {
        FinanceApp.SkipIfMissing();
        var person = await PersonAsync();
        ExampleRows();
        var (id, cash, depot) = await LinkedAsync(person);

        var first = await SyncAsync(person, id);

        Assert.Equal("success", first.GetProperty("result").GetString());
        Assert.Equal((5, 3), (Count(first, "new"), Count(first, "pages")));       // two pages of the cash account, one of the depot
        var rows = await BankKit.BookingsAsync(app, cash);
        Assert.Equal(5, rows.Count);
        // the key of a booking is fints:<sha256 hex>#n, and two identical rows of a day are #1 and #2
        Assert.All(rows, r => Assert.Matches("^fints:[0-9a-f]{64}#[0-9]+$", r.Key));
        Assert.Equal(2, rows.Count(r => r.Amount == -12.34m));
        Assert.Equal(["#1", "#2"], rows.Where(r => r.Amount == -12.34m).Select(r => r.Key[^2..]).Order());
        Assert.Equal(1, rows.Count(r => r.Status == "pending"));
        Assert.Equal(("Beispiel-Baeckerei", -12.34m), (rows.First(r => r.Amount == -12.34m).Counterparty, -12.34m));
        // the balance of the bank as it said it, from the source fints
        var balances = await app.Db.QueryAsync("select amount, type, source from balances where account_id = $1", r => (r.GetDecimal(0), r.GetString(1), r.GetString(2)), None, cash);
        Assert.Equal([(1234.56m, "CLBD", "fints")], balances);
        // asked for at most 90 days, from today back, and the second page with the touchdown of the first
        Assert.All(Bank.Windows, w => Assert.Equal((Today.AddDays(-90), Today), (w.From, w.To)));
        Assert.Equal(["", "TD1"], Bank.Windows.Where(w => w.From == Today.AddDays(-90)).Select(w => w.Touchdown).Take(2));
        // the depot has a report kept sealed and no balance, no booking, no holding
        Assert.Equal(1, await app.Db.ScalarAsync<long>("select count(*) from bank_raw_reports where account_id = $1", None, depot));
        var body = await app.Db.ScalarAsync<byte[]>("select body from bank_raw_reports where account_id = $1", None, depot);
        Assert.DoesNotContain("EXM001", Encoding.Latin1.GetString(body!));
        // the narrative of the holding is in no log line as a word or a figure (review of phase B: its letters are masked, and it is logged at Debug only)
        Assert.DoesNotContain(app.Logs.Lines, l => l.Contains("Einstandskurs") || l.Contains("123,45") || l.Contains("BEISPIEL-ETF"));
        Assert.Contains(app.Logs.Lines, l => l.Contains("Xxxxxxxxxxxxx XXX ###,##"));
        Assert.Empty(await BankKit.BookingsAsync(app, depot));
        Assert.Equal(0, await app.Db.ScalarAsync<long>("select count(*) from balances where account_id = $1", None, depot));

        var before = await BankKit.BookingsAsync(app, cash);
        var second = await SyncAsync(person, id);

        Assert.Equal("success", second.GetProperty("result").GetString());
        Assert.Equal((0, 0, 5), (Count(second, "new"), Count(second, "updated"), Count(second, "same")));
        Assert.Equal(before, await BankKit.BookingsAsync(app, cash));          // not even updated_at moved
        Assert.Equal(1, await app.Db.ScalarAsync<long>("select count(*) from bank_raw_reports where account_id = $1", None, depot));       // the same report is kept once
        Assert.Equal(1, await app.Db.ScalarAsync<long>("select count(*) from balances where account_id = $1", None, cash));                    // the same figure is not appended again
    }

    [Fact]
    public async Task A_pending_row_that_books_with_the_same_text_keeps_its_key_and_is_updated_in_place()
    {
        FinanceApp.SkipIfMissing();
        var person = await PersonAsync();
        ExampleRows();
        var (id, cash, _) = await LinkedAsync(person);
        await SyncAsync(person, id);
        var pending = (await BankKit.BookingsAsync(app, cash)).Single(r => r.Status == "pending");
        // the bank books it: the row moves from the unbooked MT940 to the booked one
        Bank.Pages[0] = (FakeFinTsBank.Mt940(
            (Today.AddDays(-3), -12.34m, FakeFinTsBank.Field86("Beispiel-Baeckerei", "Brot")), (Today.AddDays(-3), -12.34m, FakeFinTsBank.Field86("Beispiel-Baeckerei", "Brot")),
            (Today.AddDays(-5), 2000m, FakeFinTsBank.Field86("Beispiel GmbH", "Gehalt")), (Today.AddDays(-1), -4.5m, FakeFinTsBank.Field86("Beispiel-Kiosk", "Zeitung"))), null);

        var second = await SyncAsync(person, id);

        var booked = (await BankKit.BookingsAsync(app, cash)).Single(r => r.Amount == -4.5m);
        Assert.Equal((pending.Id, pending.Key, "booked"), (booked.Id, booked.Key, booked.Status));
        Assert.Equal((0, 1), (Count(second, "new"), Count(second, "updated")));
    }

    [Fact]
    public async Task The_history_is_asked_for_the_days_of_the_setting_and_a_value_the_code_would_ignore_cannot_be_stored()
    {
        FinanceApp.SkipIfMissing();
        var person = await PersonAsync();
        ExampleRows();
        var (id, _, _) = await LinkedAsync(person);
        Assert.Equal(HttpStatusCode.BadRequest, (await app.Anna.Put("/api/instance-settings/bank.fints_history_days", new { value = 91 })).Status);
        Assert.Equal(HttpStatusCode.NoContent, (await app.Anna.Put("/api/instance-settings/bank.fints_history_days", new { value = 30 })).Status);
        try
        {
            await SyncAsync(person, id);

            Assert.All(Bank.Windows, w => Assert.Equal(Today.AddDays(-30), w.From));
        }
        finally { await app.Anna.Put("/api/instance-settings/bank.fints_history_days", new { value = 90 }); }
    }

    [Fact]
    public async Task A_read_of_the_depot_alone_keeps_one_report_per_content_and_the_last_ten()
    {
        FinanceApp.SkipIfMissing();
        var person = await PersonAsync();
        var (id, _, depot) = await LinkedAsync(person);
        var service = app.Services.GetRequiredService<Finance.Banks.FinTs.FinTsStore>();

        for (var i = 0; i < 12; i++) await service.AddRawReportAsync(person.Id, depot, FakeFinTsBank.Mt535(new DateOnly(2026, 1, 1).AddDays(i)), None);
        await service.AddRawReportAsync(person.Id, depot, FakeFinTsBank.Mt535(new DateOnly(2026, 1, 12)), None);       // the newest again: no new row

        var kept = await app.Db.QueryAsync("select captured_at from bank_raw_reports where account_id = $1 order by captured_at", r => r.GetFieldValue<DateTimeOffset>(0), None, depot);
        Assert.Equal(10, kept.Count);
        Assert.NotEqual(Guid.Empty, id);
    }

    // --- the TAN

    [Fact]
    public async Task A_TAN_while_connecting_is_a_state_of_its_own_with_the_challenge_parked_and_a_wrong_TAN_may_be_tried_again()
    {
        FinanceApp.SkipIfMissing();
        var person = await PersonAsync();
        Bank.TanAtOpen = true;

        var answer = await ConnectAsync(person);

        Assert.Equal("connecting", answer.GetProperty("state").GetString());
        Assert.False(Has(answer, "connection"));                   // it is only being made: it is not in the person's list
        Assert.Contains("TAN", answer.GetProperty("challenge").GetProperty("text").GetString());
        Assert.False(answer.GetProperty("challenge").GetProperty("decoupled").GetBoolean());
        var id = answer.GetProperty("id").GetGuid();
        Assert.Empty((await person.OkAsync(person.Get("/api/bank/connections"))).GetProperty("items").EnumerateArray());
        Assert.Equal(answer.GetProperty("challenge").GetProperty("text").GetString(), (await person.OkAsync(person.Get($"/api/bank/connections/{id}/challenge"))).GetProperty("text").GetString());

        await ErrorIs(person.Post($"/api/bank/connections/{id}/tan", new { tan = "000000" }), HttpStatusCode.Conflict, "bank.tan_refused");
        Assert.Equal("active", (await person.OkAsync(person.Post($"/api/bank/connections/{id}/tan", new { tan = FakeFinTsBank.TanCode }))).GetProperty("state").GetString());

        var after = await person.OkAsync(person.Get($"/api/bank/connections/{id}"));
        Assert.Equal("active", after.GetProperty("state").GetString());
        Assert.Equal(2, after.GetProperty("accounts").GetArrayLength());
        Assert.False(Has(after, "nextRunAt"));                     // nothing is read before the choice
        await ErrorIs(person.Get($"/api/bank/connections/{id}/challenge"), HttpStatusCode.NotFound, "not_found");
    }

    [Fact]
    public async Task An_approval_in_the_banks_app_is_polled_one_round_trip_a_call_and_a_refusal_drops_the_attempt()
    {
        FinanceApp.SkipIfMissing();
        var person = await PersonAsync();
        Bank.TanAtOpen = Bank.Decoupled = true;
        var answer = await ConnectAsync(person);
        var id = answer.GetProperty("id").GetGuid();
        Assert.True(answer.GetProperty("challenge").GetProperty("decoupled").GetBoolean());
        Assert.Equal(1, answer.GetProperty("challenge").GetProperty("pollSeconds").GetInt32());     // the wait the bank announced

        var asked = Bank.Requests.Count;
        var pending = await person.OkAsync(person.Post($"/api/bank/connections/{id}/poll"));
        Assert.Equal(("connecting", asked + 1), (pending.GetProperty("state").GetString(), Bank.Requests.Count));      // one round trip, still waiting
        Bank.Approved = true;
        var done = await person.OkAsync(person.Post($"/api/bank/connections/{id}/poll"));
        Assert.Equal("active", done.GetProperty("state").GetString());

        var refused = await PersonAsync();
        Bank.TanAtOpen = Bank.Decoupled = Bank.Refused = true;
        var attempt = (await ConnectAsync(refused)).GetProperty("id").GetGuid();
        await ErrorIs(refused.Post($"/api/bank/connections/{attempt}/poll"), HttpStatusCode.Conflict, "bank.tan_refused");
        await ErrorIs(refused.Get($"/api/bank/connections/{attempt}/challenge"), HttpStatusCode.NotFound, "not_found");       // the attempt is gone, and a new one may begin
        Assert.Equal("connecting", (await ConnectAsync(refused)).GetProperty("state").GetString());
        // a TAN typed is not an approval: the typed one cannot be polled
        var typed = await PersonAsync();
        Bank.TanAtOpen = true;
        var typedId = (await ConnectAsync(typed)).GetProperty("id").GetGuid();
        await ErrorIs(typed.Post($"/api/bank/connections/{typedId}/poll"), HttpStatusCode.Conflict, "bank.no_tan_pending");
    }

    [Fact]
    public async Task A_TAN_in_the_middle_of_a_read_parks_it_and_the_runner_never_asks_for_a_second_one()
    {
        FinanceApp.SkipIfMissing();
        var person = await PersonAsync();
        ExampleRows();
        Bank.TanAtTransactions = true;
        var (id, cash, _) = await LinkedAsync(person);

        var run = await SyncAsync(person, id);

        Assert.Equal(("failed", "bank.tan_needed"), (run.GetProperty("result").GetString(), run.GetProperty("errorCode").GetString()));
        var connection = await person.OkAsync(person.Get($"/api/bank/connections/{id}"));
        Assert.Equal(("tan_needed", "bank.tan_needed"), (connection.GetProperty("state").GetString(), connection.GetProperty("errorCode").GetString()));
        Assert.False(Has(connection, "nextRunAt"));
        Assert.Empty(await BankKit.BookingsAsync(app, cash));
        // the challenge reads back, the runner does not pick the connection, and a refresh does not ask the person's phone a second time
        Assert.Contains("TAN", (await person.OkAsync(person.Get($"/api/bank/connections/{id}/challenge"))).GetProperty("text").GetString());
        var store = app.Services.GetRequiredService<BankSyncStore>();
        Assert.DoesNotContain(await store.DueAsync(DateTimeOffset.UtcNow.AddYears(1), 20, None), d => d.Id == id);
        var asked = Bank.Requests.Count;
        await ErrorIs(person.Post($"/api/bank/connections/{id}/sync"), HttpStatusCode.Conflict, "bank.tan_pending");
        Assert.Equal(asked, Bank.Requests.Count);

        await ErrorIs(person.Post($"/api/bank/connections/{id}/tan", new { tan = "000000" }), HttpStatusCode.Conflict, "bank.tan_refused");
        var accepted = await person.OkAsync(person.Post($"/api/bank/connections/{id}/tan", new { tan = FakeFinTsBank.TanCode }));
        Assert.Equal("active", accepted.GetProperty("state").GetString());
        Assert.True(Has(accepted.GetProperty("connection"), "nextRunAt"));                    // due at once: the runner is woken
        Assert.Contains(await store.DueAsync(DateTimeOffset.UtcNow.AddMinutes(1), 20, None), d => d.Id == id);
        var read = await SyncAsync(person, id);
        Assert.Equal(("success", 5), (read.GetProperty("result").GetString(), Count(read, "new")));
    }

    [Fact]
    public async Task A_cancelled_challenge_leaves_tan_needed_without_one_and_a_refresh_makes_a_new_challenge()
    {
        FinanceApp.SkipIfMissing();
        var person = await PersonAsync();
        Bank.TanAtTransactions = true;
        var (id, _, _) = await LinkedAsync(person);
        await SyncAsync(person, id);

        var cancelled = await person.OkAsync(person.Post($"/api/bank/connections/{id}/cancel"));

        Assert.Equal("tan_needed", cancelled.GetProperty("state").GetString());
        Assert.False(Has(cancelled, "challenge"));
        await ErrorIs(person.Get($"/api/bank/connections/{id}/challenge"), HttpStatusCode.NotFound, "not_found");
        await ErrorIs(person.Post($"/api/bank/connections/{id}/tan", new { tan = FakeFinTsBank.TanCode }), HttpStatusCode.Conflict, "bank.no_tan_pending");
        var again = await SyncAsync(person, id);                                                   // a person's refresh: a new dialog, a new challenge
        Assert.Equal("bank.tan_needed", again.GetProperty("errorCode").GetString());
        Assert.Contains("TAN", (await person.OkAsync(person.Get($"/api/bank/connections/{id}/challenge"))).GetProperty("text").GetString());
    }

    [Fact]
    public async Task A_decoupled_approval_that_is_refused_drops_the_challenge_and_keeps_tan_needed()
    {
        FinanceApp.SkipIfMissing();
        var person = await PersonAsync();
        Bank.TanAtTransactions = Bank.Decoupled = true;
        var (id, _, _) = await LinkedAsync(person);
        await SyncAsync(person, id);
        Assert.True((await person.OkAsync(person.Get($"/api/bank/connections/{id}/challenge"))).GetProperty("decoupled").GetBoolean());

        Bank.Refused = true;
        await ErrorIs(person.Post($"/api/bank/connections/{id}/poll"), HttpStatusCode.Conflict, "bank.tan_refused");

        var connection = await person.OkAsync(person.Get($"/api/bank/connections/{id}"));
        Assert.Equal("tan_needed", connection.GetProperty("state").GetString());
        await ErrorIs(person.Get($"/api/bank/connections/{id}/challenge"), HttpStatusCode.NotFound, "not_found");
    }

    [Fact]
    public async Task An_attempt_that_waited_a_day_for_a_TAN_is_deleted_with_its_secret_by_the_daily_job_and_a_fresh_one_stays()
    {
        FinanceApp.SkipIfMissing();
        var (stale, fresh) = (await PersonAsync(), await PersonAsync());
        Bank.TanAtOpen = true;
        var staleId = (await ConnectAsync(stale)).GetProperty("id").GetGuid();
        var freshId = (await ConnectAsync(fresh)).GetProperty("id").GetGuid();
        await app.Db.ExecAsync("update bank_connections set updated_at = now() - interval '2 days' where id = $1", None, staleId);

        await app.Services.GetRequiredService<BankStore>().PurgeCallbacksAsync(None);

        Assert.Equal([freshId], await app.Db.QueryAsync("select id from bank_connections where id = any($1)", r => r.GetGuid(0), None, new[] { staleId, freshId }));
    }

    // --- the PIN

    [Fact]
    public async Task A_wrong_PIN_at_the_connect_makes_no_connection_and_a_locked_access_says_so()
    {
        FinanceApp.SkipIfMissing();
        var person = await PersonAsync();

        await ErrorIs(person.Post("/api/bank/fints/connect", Credentials("00000")), HttpStatusCode.Conflict, "bank.fints_pin_wrong");

        Assert.Equal(1, Bank.WrongPinsOf("00000"));
        Assert.Empty((await person.OkAsync(person.Get("/api/bank/connections"))).GetProperty("items").EnumerateArray());
        Assert.Equal(0, await app.Db.ScalarAsync<long>("select count(*) from bank_connections where user_id = $1", None, person.Id));
        Bank.Locked = true;
        await ErrorIs(person.Post("/api/bank/fints/connect", Credentials()), HttpStatusCode.Conflict, "bank.fints_access_locked");
    }

    [Fact]
    public async Task A_refused_PIN_leaves_the_connection_failing_even_when_the_record_of_the_run_cannot_be_written()
    {
        FinanceApp.SkipIfMissing();
        var person = await PersonAsync();
        ExampleRows();
        var (id, _, _) = await LinkedAsync(person);
        Bank.Pin = FakeFinTsBank.ChangedPin;
        // only this connection's runs fail to be written: the tests of the other classes share the database
        var name = "refuse_run_" + id.ToString("N");
        await app.Db.ExecAsync($"create function {name}() returns trigger language plpgsql as $$ begin if new.connection_id = '{id}' then raise exception 'no run'; end if; return new; end $$", None);
        await app.Db.ExecAsync($"create trigger {name} before insert on bank_sync_runs for each row execute function {name}()", None);
        try { await person.Post($"/api/bank/connections/{id}/sync"); } catch (Exception) { /* the run cannot be written: the state is what is looked at */ }
        finally
        {
            await app.Db.ExecAsync($"drop trigger {name} on bank_sync_runs", None);
            await app.Db.ExecAsync($"drop function {name}()", None);
        }

        Assert.Equal(("failing", "bank.fints_pin_wrong"), (await app.Db.QueryAsync("select state, error_code from bank_connections where id = $1", r => (r.GetString(0), r.GetString(1)), None, id)).Single());
    }

    [Fact]
    public async Task A_PIN_the_bank_refuses_is_never_tried_again_by_itself_and_only_a_new_PIN_with_a_fresh_confirmation_starts_it()
    {
        FinanceApp.SkipIfMissing();
        var person = await PersonAsync();
        ExampleRows();
        Bank.Pin = Own;                                            // a PIN no other test has: a read that outlives its test sends its own
        var (id, _, _) = await LinkedAsync(person, Own);
        Bank.Pin = FakeFinTsBank.ChangedPin;                       // the person changed it at the bank

        var run = await SyncAsync(person, id);

        Assert.Equal(("failed", "bank.fints_pin_wrong"), (run.GetProperty("result").GetString(), run.GetProperty("errorCode").GetString()));
        var connection = await person.OkAsync(person.Get($"/api/bank/connections/{id}"));
        Assert.Equal(("failing", "bank.fints_pin_wrong"), (connection.GetProperty("state").GetString(), connection.GetProperty("errorCode").GetString()));
        Assert.False(Has(connection, "nextRunAt"));                // nothing is due: the runner leaves it alone
        Assert.Equal(1, Bank.WrongPinsOf(Own));
        // a refresh does not ask again either: three wrong PINs lock the access
        await ErrorIs(person.Post($"/api/bank/connections/{id}/sync"), HttpStatusCode.Conflict, "bank.fints_pin_wrong");
        Assert.Equal(1, Bank.WrongPinsOf(Own));
        // Konten says it in a few words under each account the bank fills; the whole sentence is on Bankverbindungen only
        var konten = await (await person.SendRawAsync(Person.Request(HttpMethod.Get, "/accounts", null, person.Cookie))).Content.ReadAsStringAsync();
        Assert.Contains("Bank lehnt die PIN ab", konten);
        Assert.DoesNotContain("drei falsche PINs", konten);

        // a new PIN needs a fresh confirmation (since base 2.0 the button on /confirm, base decision 418), and sets the connection due at once
        Assert.Equal(1, Bank.WrongPinsOf(Own));
        var changed = await person.OkAsync(person.Put($"/api/bank/connections/{id}/pin", new { pin = FakeFinTsBank.ChangedPin }));
        Assert.Equal("active", changed.GetProperty("state").GetString());
        Assert.True(Has(changed.GetProperty("connection"), "nextRunAt"));
        Assert.False(Has(changed.GetProperty("connection"), "errorCode"));
        Assert.Equal("success", (await SyncAsync(person, id)).GetProperty("result").GetString());
        Assert.Equal(1, await app.Db.ScalarAsync<long>("select count(*) from app_audit where user_id = $1 and action = 'bank.fints_pin_changed'", None, person.Id));
    }

    [Fact]
    public async Task A_bank_that_wants_a_login_on_its_website_is_not_read_again_by_itself_says_so_and_is_read_again_after_the_PIN_is_saved()
    {
        FinanceApp.SkipIfMissing();
        var person = await PersonAsync();
        ExampleRows();
        var (id, _, _) = await LinkedAsync(person);
        Bank.RenewAtBank = true;

        var run = await SyncAsync(person, id);

        Assert.Equal(("failed", "bank.fints_renew_at_bank"), (run.GetProperty("result").GetString(), run.GetProperty("errorCode").GetString()));
        var connection = await person.OkAsync(person.Get($"/api/bank/connections/{id}"));
        Assert.Equal(("failing", "bank.fints_renew_at_bank"), (connection.GetProperty("state").GetString(), connection.GetProperty("errorCode").GetString()));
        Assert.False(Has(connection, "nextRunAt"));
        var asked = Bank.Requests.Count;
        await ErrorIs(person.Post($"/api/bank/connections/{id}/sync"), HttpStatusCode.Conflict, "bank.fints_renew_at_bank");
        Assert.Equal(asked, Bank.Requests.Count);                  // the bank is not asked again
        var konten = await (await person.SendRawAsync(Person.Request(HttpMethod.Get, "/accounts", null, person.Cookie))).Content.ReadAsStringAsync();
        Assert.Contains("Bank möchte eine Anmeldung auf ihrer Website", konten);
        Assert.DoesNotContain("Bank lehnt die PIN ab", konten);
        var page = await (await person.SendRawAsync(Person.Request(HttpMethod.Get, $"/accounts/banks/{id}", null, person.Cookie))).Content.ReadAsStringAsync();
        Assert.Contains("auf ihrer Website anmeldest", page);
        Assert.Contains($"/settings/banks/{id}/relogin", page);

        Bank.RenewAtBank = false;                                   // the person logged in at the bank
        await person.OkAsync(person.Put($"/api/bank/connections/{id}/pin", new { pin = FakeFinTsBank.FirstPin }));
        Assert.Equal("success", (await SyncAsync(person, id)).GetProperty("result").GetString());
    }

    [Fact]
    public async Task A_fresh_login_asks_for_the_approval_in_the_banks_app_keeps_the_accounts_and_reads_after_the_poll()
    {
        FinanceApp.SkipIfMissing();
        var person = await PersonAsync();
        ExampleRows();
        var (id, cash, depot) = await LinkedAsync(person);
        Bank.RenewAtBank = true;
        await SyncAsync(person, id);
        Bank.RenewAtBank = false;
        Bank.TanAtOpen = Bank.Decoupled = true;

        var answer = await person.OkAsync(person.Post($"/api/bank/connections/{id}/relogin", new { pin = FakeFinTsBank.FirstPin }));

        Assert.Equal("tan_needed", answer.GetProperty("state").GetString());
        Assert.True(answer.GetProperty("challenge").GetProperty("decoupled").GetBoolean());
        await ErrorIs(person.Post($"/api/bank/connections/{id}/sync"), HttpStatusCode.Conflict, "bank.tan_pending");
        Bank.Approved = true;
        var done = await person.OkAsync(person.Post($"/api/bank/connections/{id}/poll"));
        Assert.Equal("active", done.GetProperty("state").GetString());
        Assert.Equal("success", (await SyncAsync(person, id)).GetProperty("result").GetString());
        var linked = (await person.OkAsync(person.Get($"/api/bank/connections/{id}"))).GetProperty("accounts").EnumerateArray().Select(a => a.GetProperty("accountId").GetGuid()).Order().ToArray();
        Assert.Equal(new[] { cash, depot }.Order().ToArray(), linked);
    }

    [Fact]
    public async Task A_fresh_login_at_a_bank_that_wants_HKTAN_in_every_dialog_start_goes_through_the_app_approval_without_the_one_step_synchronisation()
    {
        FinanceApp.SkipIfMissing();
        var person = await PersonAsync();
        ExampleRows();
        var (id, _, _) = await LinkedAsync(person);
        Bank.RenewWithoutHktan = true;                             // ING: a start without HKTAN, and the one-step 999 sync, get 9942
        Bank.TanAtOpen = Bank.Decoupled = true;
        Bank.Requests.Clear();

        var answer = await person.OkAsync(person.Post($"/api/bank/connections/{id}/relogin", new { pin = FakeFinTsBank.FirstPin }));

        Assert.Equal("tan_needed", answer.GetProperty("state").GetString());
        Assert.True(answer.GetProperty("challenge").GetProperty("decoupled").GetBoolean());
        Assert.Contains("HKTAN", Bank.Requests[0]);
        Assert.DoesNotContain(Bank.Requests, r => r.Contains("HKSYN"));
        Bank.Approved = true;
        var done = await person.OkAsync(person.Post($"/api/bank/connections/{id}/poll"));
        Assert.Equal("active", done.GetProperty("state").GetString());
    }

    [Fact]
    public async Task A_PIN_that_was_changed_but_is_still_wrong_fails_once_and_waits_again()
    {
        FinanceApp.SkipIfMissing();
        var person = await PersonAsync();
        Bank.Pin = Own;                                            // a PIN no other test has: a read that outlives its test sends its own
        var (id, _, _) = await LinkedAsync(person, Own);
        Bank.Pin = FakeFinTsBank.ChangedPin;
        await SyncAsync(person, id);

        await person.OkAsync(person.Put($"/api/bank/connections/{id}/pin", new { pin = "11111" }));
        var run = await SyncAsync(person, id);

        Assert.Equal("bank.fints_pin_wrong", run.GetProperty("errorCode").GetString());
        Assert.Equal(2, Bank.WrongPinsOf(Own, "11111"));
        await ErrorIs(person.Post($"/api/bank/connections/{id}/sync"), HttpStatusCode.Conflict, "bank.fints_pin_wrong");
        Assert.Equal(2, Bank.WrongPinsOf(Own, "11111"));
    }

    [Fact]
    public async Task A_read_gives_a_bank_made_current_account_the_kind_the_bank_reports_and_never_overwrites_another_kind()
    {
        FinanceApp.SkipIfMissing();
        var person = await PersonAsync();
        Bank.OmitKinds = true;                                                      // connected before 1.0.3: the stored accounts know no Kontoart
        var (connection, cash, depot) = await LinkedAsync(person);
        Bank.OmitKinds = false;
        Task<string?> KindAsync(Guid account) => app.Db.ScalarAsync<string?>("select kind from accounts where id = $1", None, account);
        Assert.Equal("current", await KindAsync(cash));
        try
        {
        // connected before 1.0.3: still "current"; the bank says savings (invented Kontoart 12) with its next account list (a newer UPD version)
        Bank.CashKind = "12";
        Bank.UpdVersion = 4;
        await SyncAsync(person, connection);
        Assert.Equal("savings", await KindAsync(cash));
        Assert.Equal("depot", await KindAsync(depot));
        Assert.Equal(1, await app.Db.ScalarAsync<long>("select count(*) from app_audit where user_id = $1 and action = 'account.kind_from_bank'", None, person.Id));

        // a kind that is not "current" is left alone, also when the bank says something else later
        Bank.CashKind = "41";
        Bank.UpdVersion = 5;
        await SyncAsync(person, connection);
        Assert.Equal("savings", await KindAsync(cash));

        // an account the person made (source manual, linked to the bank account) keeps its kind
        await app.Db.ExecAsync("update accounts set kind = 'current', source = 'manual' where id = $1", None, cash);
        Bank.CashKind = "12";
        Bank.UpdVersion = 6;
        await SyncAsync(person, connection);
        Assert.Equal("current", await KindAsync(cash));
        }
        finally { Bank.CashKind = "1"; Bank.UpdVersion = 3; }
    }

    // --- removing, the runner, the account refresh

    [Fact]
    public async Task Removing_the_connection_deletes_it_with_its_secret_at_once_and_keeps_accounts_and_bookings()
    {
        FinanceApp.SkipIfMissing();
        var person = await PersonAsync();
        ExampleRows();
        var (id, cash, _) = await LinkedAsync(person);
        await SyncAsync(person, id);

        Assert.Equal(HttpStatusCode.NoContent, (await person.Delete($"/api/bank/connections/{id}")).Status);

        Assert.Equal(0, await app.Db.ScalarAsync<long>("select count(*) from bank_connections where user_id = $1", None, person.Id));
        Assert.Equal(0, await app.Db.ScalarAsync<long>("select count(*) from bank_accounts where user_id = $1", None, person.Id));
        Assert.Equal(5, (await BankKit.BookingsAsync(app, cash)).Count);
        Assert.Equal(1, await app.Db.ScalarAsync<long>("select count(*) from accounts where id = $1", None, cash));
        // and the person may connect again
        Assert.Equal("active", (await ConnectAsync(person)).GetProperty("state").GetString());
    }

    [Fact]
    public async Task The_runner_picks_a_chosen_connection_without_an_application_and_the_account_refresh_reads_its_own_bank_account()
    {
        FinanceApp.SkipIfMissing();
        var person = await PersonAsync();
        ExampleRows();
        var (id, cash, _) = await LinkedAsync(person);
        var store = app.Services.GetRequiredService<BankSyncStore>();

        var due = await store.DueAsync(DateTimeOffset.UtcNow.AddMinutes(1), 20, None);
        Assert.Contains(due, d => d.Id == id && d.First);

        Assert.Equal(0, await app.Db.ScalarAsync<long>("select count(*) from bank_profiles where user_id = $1", None, person.Id));
        await person.OkAsync(person.Post($"/api/accounts/{cash}/refresh"));
        Assert.Equal(5, (await BankKit.BookingsAsync(app, cash)).Count);
        Assert.DoesNotContain(Bank.Requests, r => r.Contains("HKWPD"));          // only the one account: not the depot
        Assert.Contains(await store.DueAsync(DateTimeOffset.UtcNow.AddMinutes(1), 20, None), d => d.Id == id);           // a read of one account leaves the schedule of the connection alone (BANKS-5)
    }

    // --- no secret anywhere

    [Fact]
    public async Task No_login_PIN_or_TAN_is_in_an_answer_the_audit_a_log_or_the_database_in_the_clear()
    {
        FinanceApp.SkipIfMissing();
        var person = await PersonAsync();
        ExampleRows();
        Bank.TanAtTransactions = Bank.TanAtOpen = true;
        var answers = new StringBuilder();
        async Task<JsonElement> Take(Task<(HttpStatusCode Status, JsonElement Body)> call)
        {
            var (status, body) = await call;
            answers.AppendLine($"{(int)status} {body}");
            return body;
        }

        var connect = await Take(person.Post("/api/bank/fints/connect", Credentials()));
        var id = connect.GetProperty("id").GetGuid();
        await Take(person.Get($"/api/bank/connections/{id}/challenge"));
        await Take(person.Post($"/api/bank/connections/{id}/tan", new { tan = "000000" }));
        await Take(person.Post($"/api/bank/connections/{id}/tan", new { tan = FakeFinTsBank.TanCode }));
        var connection = await Take(person.Get($"/api/bank/connections/{id}"));
        await Take(person.Put($"/api/bank/connections/{id}/accounts", new { accounts = connection.GetProperty("accounts").EnumerateArray().Select(a => new { bankAccountId = a.GetProperty("id").GetGuid(), choice = "new" }) }));
        await Take(person.Post($"/api/bank/connections/{id}/sync"));                                       // a TAN in the middle of the read
        await Take(person.Post($"/api/bank/connections/{id}/tan", new { tan = FakeFinTsBank.TanCode }));
        await Take(person.Post($"/api/bank/connections/{id}/sync"));
        Bank.Pin = FakeFinTsBank.ChangedPin;
        await Take(person.Post($"/api/bank/connections/{id}/sync"));                                       // a wrong PIN
        await Take(person.Put($"/api/bank/connections/{id}/pin", new { pin = FakeFinTsBank.ChangedPin }));
        await Take(person.Get($"/api/bank/connections/{id}/runs"));
        await Take(person.Get("/api/bank/connections"));

        string[] secrets = [FakeFinTsBank.Login, FakeFinTsBank.FirstPin, FakeFinTsBank.ChangedPin, FakeFinTsBank.TanCode, "SYSTEM-ID-1"];
        foreach (var secret in secrets)
        {
            Assert.DoesNotContain(secret, answers.ToString());
            Assert.DoesNotContain(secret, string.Join("\n", app.Logs.Lines));
            var audit = string.Join("\n", await app.Db.QueryAsync("select action || ' ' || detail::text from app_audit where user_id = $1", r => r.GetString(0), None, person.Id));
            Assert.DoesNotContain(secret, audit);
            var runs = string.Join("\n", await app.Db.QueryAsync("select counts::text || coalesce(error_code, '') || coalesce(provider_code, '') from bank_sync_runs where user_id = $1", r => r.GetString(0), None, person.Id));
            Assert.DoesNotContain(secret, runs);
        }
        // in the database the secret is sealed to its row: not readable, and not openable as the secret of another row
        var sealedSecret = (await app.Db.ScalarAsync<byte[]>("select secret from bank_connections where id = $1", None, id))!;
        foreach (var secret in secrets.Take(3)) Assert.DoesNotContain(secret, Encoding.Latin1.GetString(sealedSecret));
        var box = app.Services.GetRequiredService<SecretBox>();
        var opened = box.Open("bank_connections", "secret", id, sealedSecret)!;
        Assert.Contains("\"pin\":\"" + FakeFinTsBank.ChangedPin + "\"", opened);
        Assert.Null(box.Open("bank_connections", "secret", Guid.NewGuid(), sealedSecret));
        Assert.Null(box.Open("bank_profiles", "private_key", id, sealedSecret));
        // the rows of a booking are sealed too, and carry none of it
        var raw = await app.Db.QueryAsync("select raw from bookings where user_id = $1", r => r.GetFieldValue<byte[]>(0), None, person.Id);
        Assert.NotEmpty(raw);
        Assert.All(raw, r => Assert.DoesNotContain("Beispiel", Encoding.Latin1.GetString(r)));
    }
}
