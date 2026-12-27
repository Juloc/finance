using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Base.Accounts;
using Base.Data;
using Finance.Banks;
using Microsoft.Extensions.DependencyInjection;

namespace Finance.Tests;

/// <summary>
/// Connecting a bank (ARCHITECTURE 6.1) on a real PostgreSQL against the fake provider: the profile and its password, the way there and back with a
/// state that works once for its person, the choice of accounts, removing, and that no secret is in an answer, the audit, the database or a log.
/// </summary>
public class BankFlowTests(FinanceApp app) : IClassFixture<FinanceApp>
{
    private static readonly CancellationToken None = CancellationToken.None;
    private FakeBank Bank => app.Bank;

    /// <summary>The installation's two addresses (through the settings API, as an administrator does), a clean fake, and a person with an application.</summary>
    private async Task<Person> PersonWithProfileAsync(string? name = null)
    {
        Bank.Reset();
        var anna = app.Anna;
        Assert.Equal(HttpStatusCode.NoContent, (await anna.Put("/api/instance-settings/bank.redirect_url", new { value = Bank.Redirect })).Status);
        Assert.Equal(HttpStatusCode.NoContent, (await anna.Put("/api/instance-settings/bank.base_url", new { value = "http://fake-bank:8090" })).Status);
        var person = await app.NewPersonAsync(name ?? "p" + Guid.NewGuid().ToString("N")[..8]);
        await app.Services.GetRequiredService<BankStore>().SaveProfileAsync(person.Id, Bank.AppId, Bank.PrivateKeyPem, "sandbox", true, None);
        return person;
    }

    private async Task<(JsonElement Connection, string State)> ConnectedAsync(Person person)
    {
        await person.OkAsync(person.Post("/api/bank/connect", new { institution = "beispielbank", country = "de" }));
        var state = Bank.LastState!;
        return (await person.OkAsync(person.Post("/api/bank/connect/finish", new { state, code = FakeBank.Code })), state);
    }

    private static async Task ErrorIs(Task<(HttpStatusCode Status, JsonElement Body)> call, HttpStatusCode status, string code)
    {
        var (s, body) = await call;
        Assert.Equal((status, code), (s, body.GetProperty("error").GetString()));
    }

    // --- the profile

    [Fact]
    public async Task The_key_is_saved_at_once_for_a_signed_in_person_and_a_person_without_write_rights_is_refused()
    {
        FinanceApp.SkipIfMissing();
        await PersonWithProfileAsync();
        var anna = app.Anna;
        await app.Db.ExecAsync("delete from bank_profiles where user_id = $1", None, anna.Id);
        var body = new { appId = Bank.AppId, privateKey = Bank.PrivateKeyPem, environment = "sandbox" };
        var nobody = await app.NewPersonWithoutRightsAsync("nobody-" + Guid.NewGuid().ToString("N")[..6]);
        Assert.Equal(HttpStatusCode.Forbidden, (await nobody.Put("/api/bank/profile", body)).Status);
        Assert.Equal(0, await app.Db.ScalarAsync<long>("select count(*) from bank_profiles where user_id = $1", None, nobody.Id));
        Assert.Equal(HttpStatusCode.OK, (await anna.Put("/api/bank/profile", body)).Status);        // no confirmation, no "stepup.needed"
        Assert.Equal(1, await app.Db.ScalarAsync<long>("select count(*) from bank_profiles where user_id = $1", None, anna.Id));
    }

    [Fact]
    public async Task The_profile_needs_a_fresh_confirmation_a_key_that_signs_and_an_application_the_provider_knows()
    {
        FinanceApp.SkipIfMissing();
        await PersonWithProfileAsync();
        var anna = app.Anna;
        await app.Db.ExecAsync("delete from bank_profiles where user_id = $1", None, anna.Id);
        var before = await app.Db.ScalarAsync<long>("select count(*) from app_audit where user_id = $1 and action like 'bank.profile%'", None, anna.Id);   // other tests of the class save Anna's key too
        var good = new { appId = Bank.AppId, privateKey = Bank.PrivateKeyPem, environment = "sandbox" };

        // since base 2.0 the confirmation is the button on /confirm (base decision 418, AUTH-15): no password is checked, only a fresh confirmation counts
        // without a proof the key passes only while the session was confirmed in the last five minutes (AUTH-15)
        var (_, shape) = await anna.Put("/api/bank/profile", new { appId = "", privateKey = "no key", environment = "moon" });
        Assert.Equal(["appId", "environment", "privateKey"], shape.GetProperty("fields").EnumerateObject().Select(f => f.Name).Order());      // every wrong field at once
        using (var rsa = RSA.Create(2048))
            await ErrorIs(anna.Put("/api/bank/profile", good with { privateKey = rsa.ExportRSAPublicKeyPem() }), HttpStatusCode.BadRequest, "invalid");
        Assert.Equal(0, await app.Db.ScalarAsync<long>("select count(*) from bank_profiles where user_id = $1", None, anna.Id));
        Assert.Empty(Bank.Calls);                                                                 // nothing was asked of the provider before the password was right

        Bank.Environment = "PRODUCTION";
        await ErrorIs(anna.Put("/api/bank/profile", good), HttpStatusCode.BadRequest, "bank.profile_mismatch");
        Bank.Environment = "SANDBOX"; Bank.Redirect = "https://elsewhere.example/bank/callback";
        await ErrorIs(anna.Put("/api/bank/profile", good), HttpStatusCode.BadRequest, "bank.redirect_unregistered");
        Bank.Redirect = "http://localhost/bank/callback";
        await ErrorIs(anna.Put("/api/bank/profile", good with { appId = "another-app" }), HttpStatusCode.Conflict, "bank.app_auth_failed");     // the provider signs nothing for an id that is not the key's
        Assert.Equal(0, await app.Db.ScalarAsync<long>("select count(*) from bank_profiles where user_id = $1", None, anna.Id));

        var set = await anna.OkAsync(anna.Put("/api/bank/profile", good));
        Assert.Equal((Bank.AppId, "sandbox", true, Bank.Redirect), (set.GetProperty("appId").GetString(), set.GetProperty("environment").GetString(), set.GetProperty("active").GetBoolean(), set.GetProperty("redirectUrl").GetString()));
        Assert.DoesNotContain("BEGIN", set.ToString());
        var again = await anna.OkAsync(anna.Put("/api/bank/profile", good));
        Assert.Equal(Bank.AppId, again.GetProperty("appId").GetString());
        // the audit says set, then changed, and holds no key
        var audit = await app.Db.QueryAsync("select action, detail::text from app_audit where user_id = $1 and action like 'bank.profile%' order by at, id", r => (r.GetString(0), r.GetString(1)), None, anna.Id);
        Assert.Equal(["bank.profile_set", "bank.profile_changed"], audit.Skip((int)before).Select(a => a.Item1));
        Assert.All(audit, a => Assert.DoesNotContain("PRIVATE", a.Item2));

        // verifying asks again; a production application that is not active says so
        Bank.Active = false;
        Assert.False((await anna.OkAsync(anna.Post("/api/bank/profile/verify"))).GetProperty("active").GetBoolean());
        await app.Db.ExecAsync("delete from bank_profiles where user_id = $1", None, anna.Id);
    }

    [Fact]
    public async Task The_key_is_sealed_to_its_person_and_does_not_open_anywhere_else()
    {
        FinanceApp.SkipIfMissing();
        var person = await PersonWithProfileAsync();
        var sealedKey = await app.Db.ScalarAsync<byte[]>("select private_key from bank_profiles where user_id = $1", None, person.Id);
        var box = app.Services.GetRequiredService<SecretBox>();
        Assert.DoesNotContain("BEGIN", Encoding.Latin1.GetString(sealedKey!));
        Assert.Equal(Bank.PrivateKeyPem.Trim(), box.Open("bank_profiles", "private_key", person.Id, sealedKey!)!.Trim());
        Assert.Null(box.Open("bank_profiles", "private_key", app.Anna.Id, sealedKey!));               // another person's row
        Assert.Null(box.Open("bank_connections", "secret", person.Id, sealedKey!));                    // another table
    }

    [Fact]
    public async Task The_profile_cannot_be_removed_while_a_connection_lives_by_it()
    {
        FinanceApp.SkipIfMissing();
        var person = await PersonWithProfileAsync();
        var (connection, _) = await ConnectedAsync(person);
        await ErrorIs(person.Delete("/api/bank/profile"), HttpStatusCode.Conflict, "bank.has_connections");
        Assert.Equal(HttpStatusCode.NoContent, (await person.Delete($"/api/bank/connections/{connection.GetProperty("id").GetGuid()}")).Status);
        await app.Db.ExecAsync("delete from bank_connections where user_id = $1", None, person.Id);
        Assert.Equal(HttpStatusCode.NoContent, (await person.Delete("/api/bank/profile")).Status);
        await ErrorIs(person.Delete("/api/bank/profile"), HttpStatusCode.NotFound, "not_found");
    }

    // --- connecting

    [Fact]
    public async Task Connect_checks_what_it_needs_before_it_asks_the_bank_anything_and_makes_a_state_that_is_stored_only_as_its_hash()
    {
        FinanceApp.SkipIfMissing();
        var person = await PersonWithProfileAsync();
        var none = await app.NewPersonAsync("np" + Guid.NewGuid().ToString("N")[..6]);
        await ErrorIs(none.Post("/api/bank/connect", new { institution = "Beispielbank", country = "DE" }), HttpStatusCode.Conflict, "bank.no_profile");
        await ErrorIs(person.Post("/api/bank/connect", new { institution = "", country = "Deutschland" }), HttpStatusCode.BadRequest, "invalid");
        await ErrorIs(person.Post("/api/bank/connect", new { institution = "Gibt es nicht", country = "DE" }), HttpStatusCode.BadRequest, "bank.institution_unknown");
        await ErrorIs(person.Post("/api/bank/connect", new { institution = "Nur Firmen Bank", country = "DE", psuType = "personal" }), HttpStatusCode.BadRequest, "bank.psu_unsupported");
        Assert.Equal(0, await app.Db.ScalarAsync<long>("select count(*) from bank_connections where user_id = $1", None, person.Id));

        await app.Db.ExecAsync("update bank_profiles set environment = 'production', active = false where user_id = $1", None, person.Id);
        await ErrorIs(person.Post("/api/bank/connect", new { institution = "Beispielbank", country = "DE" }), HttpStatusCode.Conflict, "bank.profile_inactive");
        await app.Db.ExecAsync("update bank_profiles set environment = 'sandbox', active = true where user_id = $1", None, person.Id);
        await app.Anna.Put("/api/instance-settings/bank.redirect_url", new { value = "" });
        await ErrorIs(person.Post("/api/bank/connect", new { institution = "Beispielbank", country = "DE" }), HttpStatusCode.Conflict, "bank.redirect_missing");
        await app.Anna.Put("/api/instance-settings/bank.redirect_url", new { value = Bank.Redirect });

        var answer = await person.OkAsync(person.Post("/api/bank/connect", new { institution = "beispielbank", country = "de" }));
        Assert.Equal("http://127.0.0.1:9/authorize?ref=1", answer.GetProperty("url").GetString());
        var state = Bank.LastState!;
        Assert.True(Base64Length(state) >= 32);                                                      // 256 bits
        Assert.Equal(Bank.Redirect, Bank.LastAuth.GetProperty("redirect_url").GetString());          // from the setting, never from the Host header
        var until = DateTimeOffset.Parse(Bank.LastAuth.GetProperty("access").GetProperty("valid_until").GetString()!);
        Assert.InRange(until - DateTimeOffset.UtcNow, TimeSpan.FromDays(364.9), TimeSpan.FromDays(365.1));     // the bank allows two years: 365 days
        var row = (await app.Db.QueryAsync("select state_hash, expires_at - now() from bank_callbacks where user_id = $1", r => (r.GetFieldValue<byte[]>(0), r.GetFieldValue<TimeSpan>(1)), None, person.Id)).Single();
        Assert.Equal(SHA256.HashData(Encoding.UTF8.GetBytes(state)), row.Item1);
        Assert.InRange(row.Item2, TimeSpan.FromMinutes(14), TimeSpan.FromMinutes(15.1));
        Assert.Equal(0, await app.Db.ScalarAsync<long>("select count(*) from bank_callbacks where encode(state_hash, 'escape') = $1 or encode(state_hash, 'base64') like '%' || $1 || '%'", None, state));

        Bank.Reset(); Bank.MaxConsentSeconds = null;
        await person.OkAsync(person.Post("/api/bank/connect", new { institution = "Beispielbank", country = "DE" }));
        var silent = DateTimeOffset.Parse(Bank.LastAuth.GetProperty("access").GetProperty("valid_until").GetString()!);
        Assert.InRange(silent - DateTimeOffset.UtcNow, TimeSpan.FromDays(89.9), TimeSpan.FromDays(90.1));       // 90 when the bank says nothing

        // a failing provider leaves no half-made connection behind
        var before = await app.Db.ScalarAsync<long>("select count(*) from bank_connections where user_id = $1", None, person.Id);
        Bank.Override = c => c.Path == "/auth" ? new HttpResponseMessage(HttpStatusCode.UnprocessableEntity) : null;
        await ErrorIs(person.Post("/api/bank/connect", new { institution = "Beispielbank", country = "DE" }), (HttpStatusCode)500, "bank.request_rejected");
        Assert.Equal(before, await app.Db.ScalarAsync<long>("select count(*) from bank_connections where user_id = $1", None, person.Id));
    }

    private static int Base64Length(string s) => Convert.FromBase64String(s.Replace('-', '+').Replace('_', '/').PadRight((s.Length + 3) / 4 * 4, '=')).Length;

    [Fact]
    public async Task Finish_makes_the_session_the_accounts_and_a_connection_that_waits_for_the_choice()
    {
        FinanceApp.SkipIfMissing();
        var person = await PersonWithProfileAsync();
        var (connection, state) = await ConnectedAsync(person);

        Assert.Equal(("active", "Beispielbank"), (connection.GetProperty("state").GetString(), connection.GetProperty("institution").GetString()));
        Assert.Equal(JsonValueKind.Undefined, connection.TryGetProperty("nextRunAt", out var due) ? due.ValueKind : JsonValueKind.Undefined);       // nothing is read before the choice
        var names = connection.GetProperty("accounts").EnumerateArray().Select(a => a.GetProperty("displayName").GetString()).Order().ToArray();
        Assert.Equal(["Fremdwährung", "Girokonto", "Tagesgeld"], names);                              // two named in the session, one resolved by its uid, one that cannot be resolved left out
        Assert.Contains(Bank.Calls, c => c.Path == "/accounts/uid-bare-bad/details");
        var accounts = connection.GetProperty("accounts").EnumerateArray().ToDictionary(a => a.GetProperty("displayName").GetString()!);
        Assert.Equal("3000", accounts["Girokonto"].GetProperty("ibanLast4").GetString());
        Assert.False(accounts["Fremdwährung"].TryGetProperty("currency", out _));                        // XXX is no currency, and never EUR
        Assert.Equal("EUR", accounts["Tagesgeld"].GetProperty("currency").GetString());

        // the session is sealed to its connection; the IBAN is a token and four characters, not text
        var id = connection.GetProperty("id").GetGuid();
        var secret = await app.Db.ScalarAsync<byte[]>("select secret from bank_connections where id = $1", None, id);
        var box = app.Services.GetRequiredService<SecretBox>();
        Assert.Contains(FakeBank.SessionId, box.Open("bank_connections", "secret", id, secret!)!);
        Assert.Null(box.Open("bank_connections", "secret", Guid.NewGuid(), secret!));
        Assert.DoesNotContain(FakeBank.SessionId, Encoding.Latin1.GetString(secret!));
        var stored = await app.Db.QueryAsync("select to_jsonb(b)::text from bank_accounts b where connection_id = $1", r => r.GetString(0), None, id);
        Assert.All(stored, s => Assert.DoesNotContain("DE89", s));
        Assert.Equal("used", await app.Db.ScalarAsync<string>("select case when used_at is null then 'open' else 'used' end from bank_callbacks where user_id = $1 and connection_id = $2", None, person.Id, id));
        Assert.Equal(1, await app.Db.ScalarAsync<long>("select count(*) from app_audit where user_id = $1 and action = 'bank.connected' and subject = $2", None, person.Id, id));
        Assert.NotNull(state);
    }

    [Fact]
    public async Task A_state_works_once_for_its_person_while_it_lasts_and_every_other_case_answers_the_same()
    {
        FinanceApp.SkipIfMissing();
        var (anna, ben) = (await PersonWithProfileAsync(), await PersonWithProfileAsync());
        const string invalid = "bank.state_invalid";

        // another person's state: refused, and it stays Annas
        await anna.OkAsync(anna.Post("/api/bank/connect", new { institution = "Beispielbank", country = "DE" }));
        var state = Bank.LastState!;
        await ErrorIs(ben.Post("/api/bank/connect/finish", new { state, code = FakeBank.Code }), HttpStatusCode.BadRequest, invalid);
        Assert.Null(await app.Db.ScalarAsync<DateTime?>("select used_at from bank_callbacks where user_id = $1", None, anna.Id));
        // an unknown one
        await ErrorIs(anna.Post("/api/bank/connect/finish", new { state = "no-such-state", code = FakeBank.Code }), HttpStatusCode.BadRequest, invalid);
        // hers works once, and the second time is the same answer as any other
        await anna.OkAsync(anna.Post("/api/bank/connect/finish", new { state, code = FakeBank.Code }));
        var sessions = Bank.Calls.Count(c => c.Path == "/sessions");
        await ErrorIs(anna.Post("/api/bank/connect/finish", new { state, code = FakeBank.Code }), HttpStatusCode.BadRequest, invalid);
        Assert.Equal(sessions, Bank.Calls.Count(c => c.Path == "/sessions"));                         // the bank was not asked again

        // one that ran out
        await anna.OkAsync(anna.Post("/api/bank/connect", new { institution = "Beispielbank", country = "DE" }));
        var late = Bank.LastState!;
        await app.Db.ExecAsync("update bank_callbacks set expires_at = now() - interval '1 second' where user_id = $1 and used_at is null", None, anna.Id);
        await ErrorIs(anna.Post("/api/bank/connect/finish", new { state = late, code = FakeBank.Code }), HttpStatusCode.BadRequest, invalid);

        // a state whose connection is not being made any more
        await anna.OkAsync(anna.Post("/api/bank/connect", new { institution = "Beispielbank", country = "DE" }));
        var wrong = Bank.LastState!;
        await app.Db.ExecAsync("update bank_connections set state = 'active' where user_id = $1 and state = 'connecting'", None, anna.Id);
        await ErrorIs(anna.Post("/api/bank/connect/finish", new { state = wrong, code = FakeBank.Code }), HttpStatusCode.BadRequest, invalid);
        // two calls at the same moment: one wins
        await anna.OkAsync(anna.Post("/api/bank/connect", new { institution = "Beispielbank", country = "DE" }));
        var race = Bank.LastState!;
        var both = await Task.WhenAll(anna.Post("/api/bank/connect/finish", new { state = race, code = FakeBank.Code }), anna.Post("/api/bank/connect/finish", new { state = race, code = FakeBank.Code }));
        Assert.Equal([HttpStatusCode.OK, HttpStatusCode.BadRequest], both.Select(b => b.Status).OrderByDescending(s => s == HttpStatusCode.OK));
    }

    [Fact]
    public async Task A_person_who_says_no_a_session_that_cannot_be_read_and_a_code_the_bank_refuses_leave_no_connection()
    {
        FinanceApp.SkipIfMissing();
        var person = await PersonWithProfileAsync();
        await person.OkAsync(person.Post("/api/bank/connect", new { institution = "Beispielbank", country = "DE" }));
        await ErrorIs(person.Post("/api/bank/connect/finish", new { state = Bank.LastState, error = "access_denied" }), HttpStatusCode.Conflict, "bank.connect_denied");
        Assert.Equal(0, await app.Db.ScalarAsync<long>("select count(*) from bank_connections where user_id = $1", None, person.Id));

        // a fault on the bank's side is not called a refusal
        await person.OkAsync(person.Post("/api/bank/connect", new { institution = "Beispielbank", country = "DE" }));
        await ErrorIs(person.Post("/api/bank/connect/finish", new { state = Bank.LastState, error = "server_error", description = "Something broke" }), HttpStatusCode.Conflict, "bank.connect_failed");
        Assert.Equal(0, await app.Db.ScalarAsync<long>("select count(*) from bank_connections where user_id = $1", None, person.Id));

        await person.OkAsync(person.Post("/api/bank/connect", new { institution = "Beispielbank", country = "DE" }));
        await ErrorIs(person.Post("/api/bank/connect/finish", new { state = Bank.LastState, code = "a-wrong-code" }), (HttpStatusCode)500, "bank.request_rejected");
        Assert.Equal(0, await app.Db.ScalarAsync<long>("select count(*) from bank_connections where user_id = $1", None, person.Id));

        await person.OkAsync(person.Post("/api/bank/connect", new { institution = "Beispielbank", country = "DE" }));
        Bank.SessionBody = new() { ["session_id"] = FakeBank.SessionId, ["access"] = new System.Text.Json.Nodes.JsonObject() };         // no valid_until
        await ErrorIs(person.Post("/api/bank/connect/finish", new { state = Bank.LastState, code = FakeBank.Code }), (HttpStatusCode)500, "bank.session_unreadable");
        Assert.Contains(Bank.Calls, c => c.Method == HttpMethod.Delete && c.Path == "/sessions/" + FakeBank.SessionId);       // the unusable session is closed at the bank
        Assert.Equal(0, await app.Db.ScalarAsync<long>("select count(*) from bank_connections where user_id = $1", None, person.Id));
        await ErrorIs(person.Post("/api/bank/connect/finish", new { state = "x" }), HttpStatusCode.BadRequest, "invalid");
    }

    [Fact]
    public async Task Finish_is_limited_to_ten_a_minute_for_a_person()
    {
        FinanceApp.SkipIfMissing();
        var person = await PersonWithProfileAsync();
        var statuses = new List<HttpStatusCode>();
        for (var i = 0; i < 11; i++) statuses.Add((await person.Post("/api/bank/connect/finish", new { state = "guess-" + i, code = "c" })).Status);
        Assert.Equal(10, statuses.Count(s => s == HttpStatusCode.BadRequest));
        Assert.Equal(HttpStatusCode.TooManyRequests, statuses[^1]);
    }

    // --- the choice

    [Fact]
    public async Task The_choice_makes_accounts_links_empty_ones_skips_and_refuses_the_rest_all_or_nothing()
    {
        FinanceApp.SkipIfMissing();
        var person = await PersonWithProfileAsync();
        var other = await PersonWithProfileAsync();
        var (connection, _) = await ConnectedAsync(person);
        var id = connection.GetProperty("id").GetGuid();
        var accounts = connection.GetProperty("accounts").EnumerateArray().ToDictionary(a => a.GetProperty("displayName").GetString()!, a => a.GetProperty("id").GetGuid());
        var (giro, fremd, tages) = (accounts["Girokonto"], accounts["Fremdwährung"], accounts["Tagesgeld"]);
        var withBookings = await person.AccountAsync("Mit Buchungen");
        await person.BookingAsync(withBookings, "2026-11-01", -1m);
        var empty = await person.AccountAsync("Leer");
        var foreign = await other.AccountAsync("Fremd");

        // one wrong choice and nothing is applied
        await ErrorIs(person.Put($"/api/bank/connections/{id}/accounts", new { accounts = new object[] { new { bankAccountId = giro, choice = "new" }, new { bankAccountId = tages, choice = "existing", accountId = withBookings } } }), HttpStatusCode.Conflict, "bank.account_has_bookings");
        await ErrorIs(person.Put($"/api/bank/connections/{id}/accounts", new { accounts = new object[] { new { bankAccountId = giro, choice = "new" }, new { bankAccountId = fremd, choice = "new" } } }), HttpStatusCode.Conflict, "bank.currency_unknown");
        await ErrorIs(person.Put($"/api/bank/connections/{id}/accounts", new { accounts = new object[] { new { bankAccountId = tages, choice = "existing", accountId = foreign } } }), HttpStatusCode.NotFound, "not_found");
        await ErrorIs(person.Put($"/api/bank/connections/{id}/accounts", new { accounts = new object[] { new { bankAccountId = Guid.NewGuid(), choice = "skip" } } }), HttpStatusCode.NotFound, "not_found");
        Assert.Equal(0, await app.Db.ScalarAsync<long>("select count(*) from bank_accounts where connection_id = $1 and account_id is not null", None, id));
        Assert.Equal(0, await app.Db.ScalarAsync<long>("select count(*) from accounts where user_id = $1 and source = 'enable_banking'", None, person.Id));
        var (_, shape) = await person.Put($"/api/bank/connections/{id}/accounts", new { accounts = new object[] { new { bankAccountId = giro, choice = "existing" }, new { bankAccountId = giro, choice = "dance" } } });
        Assert.Equal("invalid", shape.GetProperty("error").GetString());

        var wake = app.Services.GetRequiredService<RunnerWake>();
        wake.Clear();
        var done = await person.OkAsync(person.Put($"/api/bank/connections/{id}/accounts", new { accounts = new object[]
        {
            new { bankAccountId = giro, choice = "new" }, new { bankAccountId = tages, choice = "existing", accountId = empty }, new { bankAccountId = fremd, choice = "skip" },
        } }));
        Assert.True(wake.Next.IsCompleted);                                                           // the runner was woken
        Assert.NotEqual(JsonValueKind.Undefined, done.GetProperty("nextRunAt").ValueKind);            // and the connection is due
        var made = (await app.Db.QueryAsync("select id, name, institution, currency, kind, source, iban_last4, iban_token is not null, group_id is not null from accounts where user_id = $1 and source = 'enable_banking'", r => (r.GetGuid(0), r.GetString(1), r.GetString(2), r.GetString(3), r.GetString(4), r.GetString(5), r.TextOrNull(6), r.GetBoolean(7), r.GetBoolean(8)), None, person.Id)).Single();
        Assert.Equal(("Girokonto", "Beispielbank", "EUR", "current", "enable_banking", "3000", true, true), (made.Item2, made.Item3, made.Item4, made.Item5, made.Item6, made.Item7, made.Item8, made.Item9));
        var views = done.GetProperty("accounts").EnumerateArray().ToDictionary(a => a.GetProperty("displayName").GetString()!);
        Assert.Equal(made.Item1, views["Girokonto"].GetProperty("accountId").GetGuid());
        Assert.Equal(empty, views["Tagesgeld"].GetProperty("accountId").GetGuid());
        Assert.False(views["Fremdwährung"].GetProperty("sync").GetBoolean());
        Assert.Equal(1, await app.Db.ScalarAsync<long>("select count(*) from app_audit where user_id = $1 and action = 'account.created' and subject = $2", None, person.Id, made.Item1));

        // a bank account fills one account only, and an account has one bank account
        await ErrorIs(person.Put($"/api/bank/connections/{id}/accounts", new { accounts = new object[] { new { bankAccountId = giro, choice = "new" } } }), HttpStatusCode.Conflict, "bank.already_linked");
        await ErrorIs(person.Put($"/api/bank/connections/{id}/accounts", new { accounts = new object[] { new { bankAccountId = fremd, choice = "existing", accountId = empty } } }), HttpStatusCode.Conflict, "bank.account_taken");
    }

    // --- removing

    [Fact]
    public async Task Removing_keeps_the_accounts_hides_the_connection_and_the_runner_closes_the_session_and_then_deletes_the_row()
    {
        FinanceApp.SkipIfMissing();
        var person = await PersonWithProfileAsync();
        var (connection, _) = await ConnectedAsync(person);
        var id = connection.GetProperty("id").GetGuid();
        var giro = connection.GetProperty("accounts").EnumerateArray().Single(a => a.GetProperty("displayName").GetString() == "Girokonto").GetProperty("id").GetGuid();
        await person.OkAsync(person.Put($"/api/bank/connections/{id}/accounts", new { accounts = new object[] { new { bankAccountId = giro, choice = "new" } } }));

        Assert.Equal(HttpStatusCode.NoContent, (await person.Delete($"/api/bank/connections/{id}")).Status);
        await ErrorIs(person.Delete($"/api/bank/connections/{id}"), HttpStatusCode.NotFound, "not_found");
        Assert.Empty((await person.OkAsync(person.Get("/api/bank/connections"))).GetProperty("items").EnumerateArray());
        Assert.Equal("removed", await app.Db.ScalarAsync<string>("select state from bank_connections where id = $1", None, id));
        Assert.Equal(1, await app.Db.ScalarAsync<long>("select count(*) from accounts where user_id = $1 and source = 'enable_banking'", None, person.Id));       // the account stays
        Assert.Equal(1, await app.Db.ScalarAsync<long>("select count(*) from app_audit where user_id = $1 and action = 'bank.removed' and subject = $2", None, person.Id, id));

        var banks = app.Services.GetRequiredService<BankService>();
        Bank.Override = c => c.Method == HttpMethod.Delete ? new HttpResponseMessage(HttpStatusCode.ServiceUnavailable) : null;
        await banks.CloseRemovedAsync(None);
        Assert.Equal(1, await app.Db.ScalarAsync<long>("select count(*) from bank_connections where id = $1", None, id));              // the bank failed: the row stays for the next tick
        Bank.Override = null;
        await banks.CloseRemovedAsync(None);
        Assert.Contains(Bank.Calls, c => c.Method == HttpMethod.Delete && c.Path == "/sessions/" + FakeBank.SessionId);
        Assert.Equal(0, await app.Db.ScalarAsync<long>("select count(*) from bank_connections where id = $1", None, id));
        Assert.Equal(1, await app.Db.ScalarAsync<long>("select count(*) from accounts where user_id = $1 and source = 'enable_banking'", None, person.Id));
        Assert.Equal(0, await app.Db.ScalarAsync<long>("select count(*) from bank_accounts where user_id = $1", None, person.Id));

        // a session the bank says is gone counts as closed; after a week of trying the row goes without asking
        var (second, _) = await ConnectedAsync(person);
        var secondId = second.GetProperty("id").GetGuid();
        await person.Delete($"/api/bank/connections/{secondId}");
        Bank.Override = c => c.Method == HttpMethod.Delete ? new HttpResponseMessage(HttpStatusCode.NotFound) : null;
        await banks.CloseRemovedAsync(None);
        Assert.Equal(0, await app.Db.ScalarAsync<long>("select count(*) from bank_connections where id = $1", None, secondId));
        var (third, _) = await ConnectedAsync(person);
        var thirdId = third.GetProperty("id").GetGuid();
        await person.Delete($"/api/bank/connections/{thirdId}");
        await app.Db.ExecAsync("update bank_connections set updated_at = now() - interval '8 days' where id = $1", None, thirdId);
        var calls = Bank.Calls.Length;
        await banks.CloseRemovedAsync(None);
        Assert.Equal(calls, Bank.Calls.Length);
        Assert.Equal(0, await app.Db.ScalarAsync<long>("select count(*) from bank_connections where id = $1", None, thirdId));
    }

    // --- the jobs

    [Fact]
    public async Task A_connect_left_at_the_bank_goes_after_its_sign_in_ran_out_and_a_fresh_one_still_finishes()
    {
        FinanceApp.SkipIfMissing();
        var person = await PersonWithProfileAsync();
        var store = app.Services.GetRequiredService<BankStore>();
        await person.OkAsync(person.Post("/api/bank/connect", new { institution = "beispielbank", country = "de" }));
        var stale = await app.Db.ScalarAsync<Guid>("select id from bank_connections where user_id = $1 and state = 'connecting'", None, person.Id);
        await app.Db.ExecAsync("update bank_connections set created_at = now() - interval '20 minutes' where id = $1", None, stale);
        await app.Db.ExecAsync("update bank_callbacks set expires_at = now() - interval '5 minutes' where connection_id = $1", None, stale);

        // a second attempt, fresh: someone is at the bank right now
        await person.OkAsync(person.Post("/api/bank/connect", new { institution = "beispielbank", country = "de" }));
        var freshState = Bank.LastState!;
        Assert.Equal(1, await store.ExpireStaleConnectingAsync(None));
        Assert.Equal(0, await app.Db.ScalarAsync<long>("select count(*) from bank_connections where id = $1", None, stale));
        Assert.Equal(1, await app.Db.ScalarAsync<long>("select count(*) from app_audit where user_id = $1 and action = 'bank.connect_expired'", None, person.Id));
        Assert.Equal(1, await app.Db.ScalarAsync<long>("select count(*) from bank_connections where user_id = $1 and state = 'connecting'", None, person.Id));
        Assert.Equal(0, await store.ExpireStaleConnectingAsync(None));

        // the fresh one still finishes through its callback and is listed; an old one that has a bank account is never removed
        var finished = await person.OkAsync(person.Post("/api/bank/connect/finish", new { state = freshState, code = FakeBank.Code }));
        var id = finished.GetProperty("id").GetGuid();
        await app.Db.ExecAsync("update bank_connections set state = 'connecting', created_at = now() - interval '20 minutes' where id = $1", None, id);
        Assert.Equal(0, await store.ExpireStaleConnectingAsync(None));
        Assert.Equal(1, await app.Db.ScalarAsync<long>("select count(*) from bank_connections where id = $1", None, id));
    }

    [Fact]
    public async Task The_housekeeping_job_deletes_old_states_and_unfinished_connections_and_the_health_job_follows_the_database()
    {
        FinanceApp.SkipIfMissing();
        var person = await PersonWithProfileAsync();
        await person.OkAsync(person.Post("/api/bank/connect", new { institution = "Beispielbank", country = "DE" }));
        var store = app.Services.GetRequiredService<BankStore>();
        await store.PurgeCallbacksAsync(None);
        Assert.Equal(1, await app.Db.ScalarAsync<long>("select count(*) from bank_callbacks where user_id = $1", None, person.Id));       // a fresh one stays
        await app.Db.ExecAsync("update bank_callbacks set expires_at = now() - interval '2 days' where user_id = $1", None, person.Id);
        await store.PurgeCallbacksAsync(None);
        Assert.Equal((0L, 0L), (await app.Db.ScalarAsync<long>("select count(*) from bank_callbacks where user_id = $1", None, person.Id), await app.Db.ScalarAsync<long>("select count(*) from bank_connections where user_id = $1", None, person.Id)));

        var (connection, _) = await ConnectedAsync(person);
        var health = new Base.Web.HealthState();
        var job = RunnerJobs.BankHealth(store, health);
        await job.Run(None);
        Assert.False(health.Degraded);
        await app.Db.ExecAsync("update bank_connections set state = 'failing', next_run_at = now() where id = $1", None, connection.GetProperty("id").GetGuid());
        await job.Run(None);
        Assert.Contains("bank.failing", health.Signals);
        await app.Db.ExecAsync("update bank_connections set next_run_at = null where id = $1", None, connection.GetProperty("id").GetGuid());     // a person has to look: not the installation's fault
        await job.Run(None);
        Assert.False(health.Degraded);
    }

    // --- the callback page and the secrets

    // The callback page of the bank was a file of the 0.x frontend (wwwroot/bank/callback.html); its test goes with it and comes back with the page in M3 (docs/MOVE-1.0.md).

    [Fact]
    public async Task No_secret_is_in_any_answer_the_audit_the_database_or_a_log()
    {
        FinanceApp.SkipIfMissing();
        var person = await PersonWithProfileAsync();
        var answers = new List<string>();
        async Task<JsonElement> Ok(Task<(HttpStatusCode Status, JsonElement Body)> call) { var b = await person.OkAsync(call); answers.Add(b.ToString()); return b; }
        answers.Add((await person.Get("/api/bank/profile")).Body.ToString());
        await Ok(person.Post("/api/bank/profile/verify"));
        await Ok(person.Get("/api/bank/institutions?country=de"));
        await Ok(person.Post("/api/bank/connect", new { institution = "Beispielbank", country = "DE" }));
        var state = Bank.LastState!;
        var connection = await Ok(person.Post("/api/bank/connect/finish", new { state, code = FakeBank.Code }));
        var id = connection.GetProperty("id").GetGuid();
        answers.Add((await person.Post("/api/bank/connect/finish", new { state, code = FakeBank.Code })).Body.ToString());       // the refusal too
        await Ok(person.Get("/api/bank/connections"));
        await Ok(person.Get($"/api/bank/connections/{id}"));
        var giro = connection.GetProperty("accounts").EnumerateArray().First().GetProperty("id").GetGuid();
        await Ok(person.Put($"/api/bank/connections/{id}/accounts", new { accounts = new object[] { new { bankAccountId = giro, choice = "skip" } } }));
        await person.Delete($"/api/bank/connections/{id}");
        await app.Services.GetRequiredService<BankService>().CloseRemovedAsync(None);

        var body = string.Concat(Bank.PrivateKeyPem.Split('\n').Skip(1).SkipLast(2));
        string[] secrets = [FakeBank.SessionId, FakeBank.Code, state, body[..40], "PRIVATE KEY", "DE89370400440532013000"];
        var audit = await app.Db.QueryAsync("select detail::text from app_audit where user_id = $1", r => r.GetString(0), None, person.Id);
        var dump = await app.Db.QueryAsync("select row_to_json(t)::text from bank_connections t where user_id = $1 union all select row_to_json(t)::text from bank_accounts t where user_id = $1 union all select row_to_json(t)::text from bank_callbacks t where user_id = $1", r => r.GetString(0), None, person.Id);
        foreach (var secret in secrets)
        {
            Assert.DoesNotContain(answers, a => a.Contains(secret));
            Assert.DoesNotContain(audit, a => a.Contains(secret));
            Assert.DoesNotContain(app.Logs.Lines, l => l.Contains(secret));
        }
        foreach (var secret in new[] { FakeBank.SessionId, state })
            Assert.DoesNotContain(dump, d => d.Contains(secret));
        // the token that signed the calls is a secret too: it is on the wire to the provider, not in a log
        var tokens = Bank.Calls.Select(c => c.Token).Where(t => t is not null).Distinct().ToArray();
        Assert.NotEmpty(tokens);
        Assert.DoesNotContain(app.Logs.Lines, l => tokens.Any(t => l.Contains(t!)));
    }
}
