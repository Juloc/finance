using Finance.Banks.EnableBanking;
using System.Net;
using System.Text.RegularExpressions;
using Base.Data;
using Finance.Banks;
using Microsoft.Extensions.DependencyInjection;
using static Finance.Tests.BankKit;

namespace Finance.Tests;

/// <summary>
/// The pages of the bank connections as the browser gets them (M3): the HTML the server writes with no script, the callback page that changes nothing by being opened, a state that works once and only for its person, a step that needs a proof
/// leading to the confirm page, the choice of accounts, the read that runs beside the request and is found again by its id, and the refresh of an account. The rules under the pages are held by the tests of the services (BankFlowTests, BankSyncTests,
/// FinTsFlowTests); this holds what only a page can get wrong.
/// </summary>
public partial class BankPagesTests(FinanceApp app) : IClassFixture<FinanceApp>
{
    private static readonly CancellationToken None = CancellationToken.None;

    [GeneratedRegex(@"/settings/banks/read/([0-9a-f-]{36})")]
    private static partial Regex ReadAddress();

    private static async Task<(HttpStatusCode Status, string Html)> GetAsync(Person p, string url)
    {
        var r = await p.RawGetAsync(url, withCookie: true);
        return (r.StatusCode, await r.Content.ReadAsStringAsync(None));
    }

    private static async Task<(HttpStatusCode Status, string Html, string? Location)> PostAsync(Person p, string url, params (string, string)[] fields)
    {
        var request = Person.Request(HttpMethod.Post, url, null, p.Cookie);
        request.Content = new FormUrlEncodedContent([.. fields.Select(f => new KeyValuePair<string, string>(f.Item1, f.Item2)), new("_", "1")]);
        var r = await p.SendRawAsync(request);
        return (r.StatusCode, await r.Content.ReadAsStringAsync(None), r.Headers.Location?.OriginalString);
    }

    /// <summary>The way a person who just came back from the bank reaches the callback: the bank's own redirect with the state and the code, as a page request.</summary>
    private static string Callback(string state, string code = FakeBank.Code) => $"/bank/callback?state={Uri.EscapeDataString(state)}&code={Uri.EscapeDataString(code)}";

    [Fact]
    public async Task The_list_has_no_replay_button_per_account_and_the_menu_offers_the_replay_of_the_connection_only_when_answers_are_kept()
    {
        FinanceApp.SkipIfMissing();
        var link = await LinkedAsync(app);
        var replay = $"/settings/banks/{link.ConnectionId}/replay";
        Assert.DoesNotContain(replay, (await GetAsync(link.Person, "/settings/banks")).Html);                   // nothing kept yet

        Rows(app, Tx("ER-1", "2026-11-20", -12.5m));
        app.Bank.Balances[Uid] = BalanceList("987.65");
        await SyncAsync(app, link);

        var (_, html) = await GetAsync(link.Person, "/settings/banks");
        Assert.Contains(replay, html);
        Assert.Contains("Aus gespeicherten Daten neu einlesen", html);
        Assert.DoesNotContain("/settings/banks/replay/", html);                                                // no button under the accounts
        Assert.DoesNotContain("Aus gespeicherten Bankdaten", html);
        var (status, _, location) = await PostAsync(link.Person, replay);
        Assert.Equal(HttpStatusCode.SeeOther, status);
        Assert.Matches(ReadAddress(), location!);
    }

    [Fact]
    public async Task A_connection_whose_PIN_the_bank_refuses_offers_a_fresh_login_as_its_button()
    {
        FinanceApp.SkipIfMissing();
        var link = await LinkedAsync(app);
        await app.Db.ExecAsync("update bank_connections set state = 'failing', error_code = 'bank.fints_pin_wrong' where id = $1", None, link.ConnectionId);

        var (_, html) = await GetAsync(link.Person, "/settings/banks");

        Assert.Contains($"href=\"/settings/banks/{link.ConnectionId}/relogin\"", html);
        Assert.Contains("Tippe auf „Neu anmelden“ und bestätige in der Bank-App, oder setze eine neue PIN.", html);
    }

    [Fact]
    public async Task The_list_shows_a_connection_with_its_state_its_accounts_and_its_last_runs_and_a_stranger_sees_nothing_of_it()
    {
        FinanceApp.SkipIfMissing();
        var link = await LinkedAsync(app);
        Rows(app, Tx("ER-1", "2026-11-20", -12.5m));
        app.Bank.Balances[Uid] = BalanceList("987.65");
        await SyncAsync(app, link);

        var (status, html) = await GetAsync(link.Person, "/settings/banks");
        Assert.Equal(HttpStatusCode.OK, status);
        Assert.Contains("Beispielbank", html);
        Assert.Contains("Verbunden", html);                                                      // the state as a badge
        Assert.Contains($"href=\"/accounts/{link.AccountId}#today\"", html);                   // the bank account leads to the account it fills
        Assert.Contains("Letzte Abrufe", html);
        Assert.Contains("von Hand", html);                                                       // the run says how it began
        Assert.Contains($"/settings/banks/{link.ConnectionId}/refresh", html);                   // "Jetzt aktualisieren" is a form of the row

        var stranger = await app.NewPersonAsync("s" + Guid.NewGuid().ToString("N")[..8]);
        var (_, theirs) = await GetAsync(stranger, "/settings/banks");
        Assert.DoesNotContain("Beispielbank", theirs);
        foreach (var path in new[] { $"/settings/banks/{link.ConnectionId}/runs", $"/settings/banks/choose/{link.ConnectionId}", $"/settings/banks/{link.ConnectionId}/remove", $"/settings/banks/{link.ConnectionId}/renew", $"/settings/banks/{link.ConnectionId}/tan" })
            Assert.Equal(HttpStatusCode.NotFound, (await GetAsync(stranger, path)).Status);
    }

    [Fact]
    public async Task The_callback_changes_nothing_by_being_opened_and_the_form_it_shows_makes_the_connection_once_for_its_person()
    {
        FinanceApp.SkipIfMissing();
        var person = await PersonWithProfileAsync(app);
        app.Bank.SessionBody = Session(FakeBank.SessionId);
        await person.OkAsync(person.Post("/api/bank/connect", new { institution = "Beispielbank", country = "DE" }));
        var state = app.Bank.LastState!;
        var sessions = app.Bank.Calls.Count(c => c.Path.StartsWith("/sessions", StringComparison.Ordinal) && c.Method == HttpMethod.Post);

        // opening the page shows what the bank said as a form and asks the bank for nothing
        var (status, html) = await GetAsync(person, Callback(state));
        Assert.Equal(HttpStatusCode.OK, status);
        Assert.Contains("name=\"state\"", html);
        Assert.Contains("form=\"callback\"", html);                                              // the button of the dialog's foot sends it
        Assert.Equal(sessions, app.Bank.Calls.Count(c => c.Path.StartsWith("/sessions", StringComparison.Ordinal) && c.Method == HttpMethod.Post));
        Assert.Equal(0, await app.Db.ScalarAsync<long>("select count(*) from bank_callbacks where user_id = $1 and used_at is not null", None, person.Id));

        // somebody else's browser with the same state: refused with the one answer, and the state is still good for its person
        var other = await app.NewPersonAsync("o" + Guid.NewGuid().ToString("N")[..8]);
        var theirs = await PostAsync(other, "/bank/callback", ("state", state), ("code", FakeBank.Code), ("error", ""));
        Assert.Equal(HttpStatusCode.BadRequest, theirs.Status);
        Assert.Contains("gilt nicht mehr", theirs.Html);

        var sent = await PostAsync(person, "/bank/callback", ("state", state), ("code", FakeBank.Code), ("error", ""));
        Assert.Equal(HttpStatusCode.SeeOther, sent.Status);
        var connection = await app.Db.ScalarAsync<Guid>("select id from bank_connections where user_id = $1 and state = 'active'", None, person.Id);
        Assert.Equal($"/settings/banks/choose/{connection}", sent.Location);                    // a new connection's accounts wait for the person's choice

        var again = await PostAsync(person, "/bank/callback", ("state", state), ("code", FakeBank.Code), ("error", ""));
        Assert.Equal(HttpStatusCode.BadRequest, again.Status);                                   // the state works once
        Assert.Contains("gilt nicht mehr", again.Html);
        Assert.DoesNotContain(FakeBank.Code, again.Html);
    }

    [Fact]
    public async Task A_callback_without_what_the_bank_sends_and_a_refusal_at_the_bank_say_so_and_leave_no_connection()
    {
        FinanceApp.SkipIfMissing();
        var person = await PersonWithProfileAsync(app);
        var (_, empty) = await GetAsync(person, "/bank/callback");
        Assert.Contains("gilt nicht mehr", empty);
        Assert.DoesNotContain("name=\"state\"", empty);

        await person.OkAsync(person.Post("/api/bank/connect", new { institution = "Beispielbank", country = "DE" }));
        var denied = await PostAsync(person, "/bank/callback", ("state", app.Bank.LastState!), ("code", ""), ("error", "access_denied"));
        Assert.Equal(HttpStatusCode.Conflict, denied.Status);
        Assert.Contains("nicht erlaubt", denied.Html);
        Assert.Equal(0, await app.Db.ScalarAsync<long>("select count(*) from bank_connections where user_id = $1", None, person.Id));
    }

    [Fact]
    public async Task The_choice_page_offers_every_bank_account_and_makes_the_accounts_all_or_nothing()
    {
        FinanceApp.SkipIfMissing();
        var person = await PersonWithProfileAsync(app);
        app.Bank.SessionBody = Session(FakeBank.SessionId);
        await person.OkAsync(person.Post("/api/bank/connect", new { institution = "Beispielbank", country = "DE" }));
        var made = await person.OkAsync(person.Post("/api/bank/connect/finish", new { state = app.Bank.LastState, code = FakeBank.Code }));
        var (id, bankAccount) = (made.GetProperty("id").GetGuid(), made.GetProperty("accounts")[0].GetProperty("id").GetGuid());
        var own = await person.AccountAsync("Leer Seite", "EUR");

        var (status, html) = await GetAsync(person, $"/settings/banks/choose/{id}");
        Assert.Equal(HttpStatusCode.OK, status);
        Assert.Contains("Girokonto", html);
        Assert.Contains("Beispielbank", html);                                                   // the title names the bank
        Assert.DoesNotContain("{bank}", html);                                                    // 1.0.2 showed the placeholder
        Assert.Contains($"name=\"a.{bankAccount:N}\"", html);
        Assert.Contains($"value=\"existing:{own}\"", html);                                      // an empty account of the person's own may be filled
        Assert.Contains("value=\"new\"", html);

        var refused = await PostAsync(person, $"/settings/banks/choose/{id}", ($"a.{bankAccount:N}", $"existing:{Guid.NewGuid()}"));
        Assert.True(refused.Status is HttpStatusCode.NotFound, refused.Status.ToString());
        Assert.Equal(0, await app.Db.ScalarAsync<long>("select count(*) from accounts where user_id = $1 and source = 'enable_banking'", None, person.Id));

        var chosen = await PostAsync(person, $"/settings/banks/choose/{id}", ($"a.{bankAccount:N}", "new"));
        Assert.Equal((HttpStatusCode.SeeOther, "/settings/banks"), (chosen.Status, chosen.Location));
        Assert.Equal(1, await app.Db.ScalarAsync<long>("select count(*) from accounts where user_id = $1 and source = 'enable_banking'", None, person.Id));
        // chosen: the page has nothing left to ask and leads back to the list
        Assert.Equal("/settings/banks", (await person.RawGetAsync($"/settings/banks/choose/{id}", true)).Headers.Location?.OriginalString);
    }

    [Fact]
    public async Task A_skipped_account_without_a_currency_opens_the_choice_page_and_is_turned_on_as_a_new_account_in_the_picked_currency()
    {
        FinanceApp.SkipIfMissing();
        var person = await PersonWithProfileAsync(app);
        app.Bank.SessionBody = Session(FakeBank.SessionId);
        await person.OkAsync(person.Post("/api/bank/connect", new { institution = "Beispielbank", country = "DE" }));
        var made = await person.OkAsync(person.Post("/api/bank/connect/finish", new { state = app.Bank.LastState, code = FakeBank.Code }));
        var (id, bankAccount) = (made.GetProperty("id").GetGuid(), made.GetProperty("accounts")[0].GetProperty("id").GetGuid());
        // the bank stated no currency and the person skipped it
        await app.Db.ExecAsync("update bank_accounts set currency = null, sync = false, account_id = null where id = $1", None, bankAccount);

        var (_, list) = await GetAsync(person, "/settings/banks");
        Assert.Contains("Einschalten", list);
        Assert.Contains($"href=\"/settings/banks/choose/{id}\"", list);
        var (status, html) = await GetAsync(person, $"/settings/banks/choose/{id}");            // no redirect: only a skipped account is open
        Assert.Equal(HttpStatusCode.OK, status);
        Assert.Contains($"name=\"c.{bankAccount:N}\"", html);
        Assert.Contains("value=\"new\"", html);

        var refused = await PostAsync(person, $"/settings/banks/choose/{id}", ($"a.{bankAccount:N}", "new"), ($"c.{bankAccount:N}", "eur"));
        Assert.NotEqual(HttpStatusCode.SeeOther, refused.Status);                                  // not a 3-letter upper-case code
        var chosen = await PostAsync(person, $"/settings/banks/choose/{id}", ($"a.{bankAccount:N}", "new"), ($"c.{bankAccount:N}", "EUR"));
        Assert.Equal((HttpStatusCode.SeeOther, "/settings/banks"), (chosen.Status, chosen.Location));
        var row = (await app.Db.QueryAsync("select b.sync, b.currency, a.currency, a.source from bank_accounts b join accounts a on a.id = b.account_id where b.id = $1", r => (r.GetBoolean(0), r.TextOrNull(1)?.Trim(), r.GetString(2).Trim(), r.GetString(3)), None, bankAccount)).Single();
        Assert.Equal((true, "EUR", "EUR", "enable_banking"), row);
    }

    [Fact]
    public async Task Choosing_a_bank_leads_to_the_banks_own_page()
    {
        FinanceApp.SkipIfMissing();
        var person = await PersonWithProfileAsync(app);

        var (status, list) = await GetAsync(person, "/settings/banks/connect?country=DE&q=Beispiel");
        Assert.Equal(HttpStatusCode.OK, status);
        Assert.Contains("Beispielbank", list);
        Assert.DoesNotContain("Nur Firmen Bank", list);                                          // the person's own kind of account is the default, and a search narrows
        Assert.Contains("name=\"institution\" value=\"Beispielbank\"", list);

        var sent = await PostAsync(person, "/settings/banks/connect", ("institution", "Beispielbank"), ("country", "DE"), ("psuType", "personal"));
        Assert.Equal(HttpStatusCode.OK, sent.Status);
        Assert.Contains("href=\"http://127.0.0.1:9/authorize?ref=1\"", sent.Html);             // the answer is the way on, as a link the page also follows
        Assert.Equal(1, await app.Db.ScalarAsync<long>("select count(*) from bank_connections where user_id = $1 and state = 'connecting'", None, person.Id));

        // DECISIONS "bank connections ask for no confirmation" (owner, 2026-12-14): a session whose proof is old starts the connection all the same, the bank signs the person in
        var again = await PostAsync(person, "/settings/banks/connect", ("institution", "Beispielbank"), ("country", "DE"), ("psuType", "personal"));
        Assert.Equal(HttpStatusCode.OK, again.Status);
        Assert.DoesNotContain("/confirm?purpose=bank.connect", again.Html);
    }

    [Fact]
    public async Task Without_an_application_choosing_a_bank_leads_to_where_it_is_entered_and_the_key_is_saved_without_a_proof()
    {
        FinanceApp.SkipIfMissing();
        Bank.Reset();
        Assert.Equal(HttpStatusCode.NoContent, (await app.Anna.Put("/api/instance-settings/bank.redirect_url", new { value = Bank.Redirect })).Status);
        var person = await app.NewPersonAsync("n" + Guid.NewGuid().ToString("N")[..8]);
        Assert.Equal("/settings/banks/profile", (await person.RawGetAsync("/settings/banks/connect", true)).Headers.Location?.OriginalString);

        var (status, form) = await GetAsync(person, "/settings/banks/profile");
        Assert.Equal(HttpStatusCode.OK, status);
        Assert.Contains("name=\"privateKey\"", form);
        Assert.Contains(app.Bank.Redirect, form.Replace("<wbr>", ""));                                             // the address to register at the provider stands there, to copy

        var stale = await PostAsync(person, "/settings/banks/profile", ("appId", app.Bank.AppId), ("privateKey", app.Bank.PrivateKeyPem), ("environment", "sandbox"));
        Assert.Equal(HttpStatusCode.SeeOther, stale.Status);
        Assert.DoesNotContain("/confirm", stale.Location);                                      // the key is saved at once, no confirmation page
        Assert.Equal(1, await app.Db.ScalarAsync<long>("select count(*) from bank_profiles where user_id = $1", None, person.Id));
    }

    [Fact]
    public async Task The_profile_dialog_offers_a_key_file_that_is_never_posted_under_a_name()
    {
        FinanceApp.SkipIfMissing();
        Bank.Reset();
        var person = await app.NewPersonAsync("n" + Guid.NewGuid().ToString("N")[..8]);
        var (status, form) = await GetAsync(person, "/settings/banks/profile");
        Assert.Equal(HttpStatusCode.OK, status);
        Assert.Contains("type=\"file\"", form);
        Assert.Contains(".pem,.key,.txt,application/x-pem-file", form);
        Assert.Contains("BankProfileKey.js", form);
        Assert.Contains("name=\"privateKey\"", form);                                          // the text box stays
        Assert.DoesNotContain("<input id=\"key-file-input\" name=", form);                       // the file control has no name: only the text field is posted
    }

    [Fact]
    public async Task The_key_pasted_into_the_text_box_still_saves_the_profile()
    {
        FinanceApp.SkipIfMissing();
        Bank.Reset();
        Assert.Equal(HttpStatusCode.NoContent, (await app.Anna.Put("/api/instance-settings/bank.redirect_url", new { value = Bank.Redirect })).Status);
        var person = await app.NewPersonAsync("n" + Guid.NewGuid().ToString("N")[..8]);
        var saved = await PostAsync(person, "/settings/banks/profile", ("appId", app.Bank.AppId), ("privateKey", app.Bank.PrivateKeyPem), ("environment", "sandbox"));
        Assert.Equal(HttpStatusCode.SeeOther, saved.Status);
        Assert.StartsWith("/settings/banks", saved.Location);
        Assert.Equal(1, await app.Db.ScalarAsync<long>("select count(*) from bank_profiles where user_id = $1", None, person.Id));
    }

    private FakeBank Bank => app.Bank;

    [Fact]
    public async Task A_read_runs_beside_the_request_and_is_found_again_by_its_id_and_only_by_its_person()
    {
        FinanceApp.SkipIfMissing();
        var link = await LinkedAsync(app);
        Rows(app, Tx("ER-1", "2026-11-20", -12.5m), Tx("ER-2", "2026-11-21", -3m));
        app.Bank.Balances[Uid] = BalanceList("500.00");

        var started = await PostAsync(link.Person, $"/settings/banks/{link.ConnectionId}/refresh");
        Assert.Equal(HttpStatusCode.SeeOther, started.Status);                                    // the post answers at once with the page that follows the read
        var job = ReadAddress().Match(started.Location!).Groups[1].Value;
        var read = $"/settings/banks/read/{job}";
        Assert.StartsWith(read, started.Location);
        string html;
        for (var i = 0; ; i++)
        {
            html = (await GetAsync(link.Person, read)).Html;
            if (html.Contains("Aktualisiert", StringComparison.Ordinal) || i > 100) break;
            await Task.Delay(100);
        }
        Assert.Contains("Aktualisiert: 2 neue Buchungen", html);
        Assert.Contains("data-stream=\"/api/live/bank/read/" + job + "\"", html);                  // the region follows the read with script; the page is the state without
        var (partStatus, part) = await GetAsync(link.Person, $"{read}/state");
        Assert.Equal(HttpStatusCode.OK, partStatus);
        Assert.Contains("Aktualisiert: 2 neue Buchungen", part);
        Assert.Equal(2, await app.Db.ScalarAsync<long>("select count(*) from bookings where account_id = $1", None, link.AccountId));

        // nobody else finds it, with the same answer as for an id that never was
        var stranger = await app.NewPersonAsync("s" + Guid.NewGuid().ToString("N")[..8]);
        foreach (var path in new[] { read, $"{read}/state" })
            Assert.NotEqual(HttpStatusCode.OK, (await GetAsync(stranger, path)).Status);
        Assert.Equal(HttpStatusCode.NotFound, (await PostAsync(stranger, $"/settings/banks/{link.ConnectionId}/refresh")).Status);
    }

    [Fact]
    public async Task The_refresh_of_a_group_starts_every_connection_and_leads_to_one_page_that_leads_back_to_Konten()
    {
        FinanceApp.SkipIfMissing();
        var link = await LinkedAsync(app);
        var second = await app.Db.ScalarAsync<Guid>("insert into bank_connections (id, user_id, provider, institution, country, state, created_at, updated_at) select gen_random_uuid(), user_id, provider, 'Probebank', country, 'active', now(), now() from bank_connections where id = $1 returning id", None, link.ConnectionId);

        var one = await PostAsync(link.Person, "/settings/banks/refresh", ("id", link.ConnectionId.ToString()), ("back", "/accounts"));
        Assert.Equal(HttpStatusCode.SeeOther, one.Status);
        Assert.Matches(@"^/settings/banks/read/[0-9a-f-]{36}\?back=%2Faccounts$", one.Location);          // one connection: the page of that read, back to Konten

        var both = await PostAsync(link.Person, "/settings/banks/refresh", ("id", link.ConnectionId.ToString()), ("id", second.ToString()), ("back", "/accounts"));
        Assert.Equal(HttpStatusCode.SeeOther, both.Status);
        Assert.StartsWith("/settings/banks/reads?jobs=", both.Location);
        Assert.EndsWith("&back=%2Faccounts", both.Location);
        var jobs = ReadAddressless().Matches(both.Location!).Select(m => m.Value).ToList();
        Assert.Equal(2, jobs.Count);
        var (status, html) = await GetAsync(link.Person, both.Location!);
        Assert.Equal(HttpStatusCode.OK, status);
        Assert.Equal(2, html.Split("data-stream=\"/api/live/bank/read/").Length - 1);            // a card for each read, each follows its own
        Assert.Contains("Beispielbank", html);
        Assert.Contains("Probebank", html);
        Assert.Contains("href=\"/accounts\"", html);                                              // the way back is where the person started

        // another person's connection is not found, a back address of another site is not followed
        var stranger = await app.NewPersonAsync("s" + Guid.NewGuid().ToString("N")[..8]);
        Assert.Equal(HttpStatusCode.NotFound, (await PostAsync(stranger, "/settings/banks/refresh", ("id", link.ConnectionId.ToString()), ("back", "/accounts"))).Status);
        var odd = await PostAsync(link.Person, "/settings/banks/refresh", ("id", link.ConnectionId.ToString()), ("back", "https://example.com/"));
        Assert.Contains("back=%2Fsettings%2Fbanks", odd.Location);
    }

    [GeneratedRegex(@"[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}")]
    private static partial Regex ReadAddressless();

    [Fact]
    public async Task The_refresh_of_an_account_reads_its_bank_account_and_one_no_bank_fills_says_so()
    {
        FinanceApp.SkipIfMissing();
        var link = await LinkedAsync(app);
        Rows(app, Tx("ER-1", "2026-11-20", -12.5m));
        app.Bank.Balances[Uid] = BalanceList("500.00");

        var (_, konten) = await GetAsync(link.Person, "/accounts");
        Assert.Contains("action=\"/settings/banks/refresh\"", konten);                           // one key on the row of the bank, and the form of "Alle abrufen"
        Assert.Contains("id=\"fetch-all\"", konten);
        Assert.Equal(2, konten.Split("action=\"/settings/banks/refresh\"").Length - 1);
        Assert.Contains($"name=\"id\" value=\"{link.ConnectionId}\"", konten);
        Assert.DoesNotContain($"/settings/banks/{link.ConnectionId}/refresh", konten);
        Assert.DoesNotContain($"/accounts/{link.AccountId}/refresh", konten);                    // and the rows have none
        var manual = await link.Person.AccountAsync("Von Hand Bank Seite", "EUR");
        Assert.DoesNotContain($"/accounts/{manual}/refresh", (await GetAsync(link.Person, "/accounts")).Html);

        var started = await PostAsync(link.Person, $"/accounts/{link.AccountId}/refresh");
        Assert.Equal(HttpStatusCode.SeeOther, started.Status);
        Assert.Contains("back=%2Faccounts%2F", started.Location);                                 // and the read leads back to the account
        var none = await PostAsync(link.Person, $"/accounts/{manual}/refresh");
        Assert.Equal((HttpStatusCode.SeeOther, $"/accounts/{manual}"), (none.Status, none.Location));
        Assert.Equal(HttpStatusCode.NotFound, (await PostAsync(link.Person, $"/accounts/{Guid.NewGuid()}/refresh")).Status);
    }

    [Fact]
    public async Task A_connection_that_needs_a_renewal_or_a_removal_asks_before_it_does_either()
    {
        FinanceApp.SkipIfMissing();
        var link = await LinkedAsync(app);
        await app.Db.ExecAsync("update bank_connections set state = 'consent_ended', next_run_at = null, error_code = 'bank.consent_ended' where id = $1", None, link.ConnectionId);
        var (_, list) = await GetAsync(link.Person, "/settings/banks");
        Assert.Contains("Zugriff beendet", list);
        Assert.Contains($"/settings/banks/{link.ConnectionId}/renew", list);                     // the one thing to do about it is a button on the row

        var (status, renew) = await GetAsync(link.Person, $"/settings/banks/{link.ConnectionId}/renew");
        Assert.Equal(HttpStatusCode.OK, status);
        Assert.Contains("Beispielbank", renew);
        var sent = await PostAsync(link.Person, $"/settings/banks/{link.ConnectionId}/renew");
        Assert.Equal(HttpStatusCode.OK, sent.Status);
        Assert.Contains("http://127.0.0.1:9/authorize", sent.Html);

        var (_, remove) = await GetAsync(link.Person, $"/settings/banks/{link.ConnectionId}/remove");
        Assert.Contains("Beispielbank", remove);
        Assert.Equal(1, await app.Db.ScalarAsync<long>("select count(*) from bank_connections where id = $1 and state <> 'removed'", None, link.ConnectionId));
        var removed = await PostAsync(link.Person, $"/settings/banks/{link.ConnectionId}/remove");
        Assert.Equal((HttpStatusCode.SeeOther, "/settings/banks"), (removed.Status, removed.Location));
        Assert.Equal(1, await app.Db.ScalarAsync<long>("select count(*) from bank_connections where id = $1 and state = 'removed'", None, link.ConnectionId));
        Assert.DoesNotContain("Beispielbank", (await GetAsync(link.Person, "/settings/banks")).Html);
    }

    [Fact]
    public async Task The_switch_of_the_person_and_the_settings_of_the_installation_are_saved_by_their_own_forms()
    {
        FinanceApp.SkipIfMissing();
        var member = await app.NewPersonAsync("m" + Guid.NewGuid().ToString("N")[..8]);
        var (_, plain) = await GetAsync(member, "/settings/banks");
        Assert.DoesNotContain("bank.min_interval_minutes", plain);                                // a member has no settings of the installation
        var off = await PostAsync(member, "/settings/banks", ("_form", "auto"), ("do", "auto"));
        Assert.Equal(HttpStatusCode.SeeOther, off.Status);                                         // an unchecked switch is not sent: it is off
        Assert.Equal("false", await app.Db.ScalarAsync<string>("select value::text from user_settings where user_id = $1 and key = 'bank.auto_sync'", None, member.Id));
        var denied = await PostAsync(member, "/settings/banks", ("_form", "instance"), ("bank.min_interval_minutes", "400"));
        Assert.NotEqual(HttpStatusCode.SeeOther, denied.Status);

        var admin = app.Anna;
        var (_, card) = await GetAsync(admin, "/settings/banks");
        Assert.Contains("bank.min_interval_minutes", card);
        var wrong = await PostAsync(admin, "/settings/banks", ("_form", "instance"), ("bank.min_interval_minutes", "10"));
        Assert.Equal(HttpStatusCode.UnprocessableEntity, wrong.Status);                            // below the 6 hours PSD2 allows: the rule says no, at the field
        var saved = await PostAsync(admin, "/settings/banks", ("_form", "instance"), ("bank.min_interval_minutes", "720"));
        Assert.Equal(HttpStatusCode.SeeOther, saved.Status);
        Assert.Equal("720", await app.Db.ScalarAsync<string>("select value::text from instance_settings where key = 'bank.min_interval_minutes'", None));
        var before = await app.Db.ScalarAsync<string>("select value::text from instance_settings where key = 'bank.redirect_url'", None);
        // exactly what the drawn form sends: every field, the empty ones too, and no "do" (1.0.0 answered 400 here)
        var whole = await PostAsync(admin, "/settings/banks", ("_form", "instance"), ("bank.redirect_url", "https://finance.example.com/bank/callback"), ("bank.base_url", ""),
            ("bank.min_interval_minutes", "360"), ("bank.rate_limit_rest_minutes", "360"), ("bank.overlap_days", "7"), ("bank.fints_product_id", ""), ("bank.fints_history_days", "90"));
        Assert.Equal(HttpStatusCode.SeeOther, whole.Status);
        Assert.Equal("\"https://finance.example.com/bank/callback\"", await app.Db.ScalarAsync<string>("select value::text from instance_settings where key = 'bank.redirect_url'", None));
        await app.Db.ExecAsync("delete from instance_settings where key in ('bank.min_interval_minutes', 'bank.redirect_url', 'bank.rate_limit_rest_minutes', 'bank.overlap_days', 'bank.fints_history_days', 'bank.base_url', 'bank.fints_product_id')", None);
        if (before is not null) await app.Db.ExecAsync("insert into instance_settings (key, value) values ('bank.redirect_url', $1::jsonb)", None, before);   // other tests of the class read it
    }

    [Fact]
    public async Task A_bank_that_wants_its_sign_in_typed_in_asks_for_it_once_validates_it_and_never_writes_it_back()
    {
        FinanceApp.SkipIfMissing();
        var person = await PersonWithProfileAsync(app);

        // the list leads to the sign-in page for this bank, and straight to the bank for the other
        var (_, list) = await GetAsync(person, "/settings/banks/connect?country=DE&q=bank");
        Assert.Contains("/settings/banks/connect/sign-in?institution=Anmeldebank", list);
        Assert.Contains("name=\"institution\" value=\"Beispielbank\"", list);

        // the page: the visible way only, the provider's title and description, the template as the pattern, a PIN as a password
        var (status, page) = await GetAsync(person, "/settings/banks/connect/sign-in?institution=Anmeldebank&country=DE&psu=personal");
        Assert.Equal(HttpStatusCode.OK, status);
        Assert.Contains("Benutzerkennung", page);
        Assert.Contains("Die Kennung aus dem Brief.", page);
        Assert.Contains("pattern=\"[0-9]{4,8}\"", page);
        Assert.Matches("type=\"password\"[^>]*name=\"c.0.1\"|name=\"c.0.1\"[^>]*type=\"password\"", page);
        Assert.DoesNotContain("Altes Verfahren", page);

        // wrong: nothing is made, nothing is sent to the provider, and what was typed is not in the answer
        var asked = app.Bank.Calls.Length;
        var wrong = await PostAsync(person, "/settings/banks/connect/sign-in?institution=Anmeldebank&country=DE&psu=personal", ("c.0.0", "abc"), ("c.0.1", "secret-pin-8431"));
        Assert.NotEqual(HttpStatusCode.OK, wrong.Status);
        Assert.DoesNotContain("secret-pin-8431", wrong.Html);
        Assert.DoesNotContain("abc\"", wrong.Html);
        Assert.Equal(0, await app.Db.ScalarAsync<long>("select count(*) from bank_connections where user_id = $1 and state = 'connecting'", None, person.Id));
        Assert.DoesNotContain(app.Bank.Calls.Skip(asked), call => call.Path == "/auth");

        // right: the provider gets the method and the fields in the one request that starts the connection
        var sent = await PostAsync(person, "/settings/banks/connect/sign-in?institution=Anmeldebank&country=DE&psu=personal", ("c.0.0", "123456"), ("c.0.1", "secret-pin-8431"));
        Assert.True(sent.Status == HttpStatusCode.OK, sent.Status + " " + sent.Location);
        Assert.DoesNotContain("secret-pin-8431", sent.Html);
        Assert.Equal("APP", Bank.LastAuth.GetProperty("auth_method").GetString());
        Assert.Equal("123456", Bank.LastAuth.GetProperty("credentials").GetProperty("user_id").GetString());
        Assert.Equal("secret-pin-8431", Bank.LastAuth.GetProperty("credentials").GetProperty("app_pin").GetString());
        Assert.Equal(0, await app.Db.ScalarAsync<long>("select count(*) from app_audit where detail::text like '%secret-pin-8431%'", None));
    }

    [Fact]
    public void The_sign_in_is_checked_against_what_the_bank_says_and_a_bank_without_fields_needs_none()
    {
        var method = new EbAuthMethod("APP", "App", "personal", false, [new("user_id", "Kennung", null, "[0-9]{4,8}", true), new("note", "Notiz", null, null, false)]);
        var bank = new EbBank("Anmeldebank", "DE", ["personal"], null, [], [method, new("OLD", "Alt", "personal", true, [])]);

        Assert.Null(BankService.CheckSignIn(bank, "personal", null, null).Error);                               // no method, no fields: connect as before
        Assert.Equal("bank.credentials_invalid", BankService.CheckSignIn(bank, "personal", null, new Dictionary<string, string> { ["user_id"] = "1234" }).Error!.Code);   // fields without a method
        Assert.Equal("bank.auth_method_unknown", BankService.CheckSignIn(bank, "personal", "OLD", null).Error!.Code);           // hidden
        Assert.Equal("bank.auth_method_unknown", BankService.CheckSignIn(bank, "business", "APP", null).Error!.Code);          // not for this kind of person
        Assert.Equal("bank.credentials_invalid", BankService.CheckSignIn(bank, "personal", "APP", null).Error!.Code);           // a wanted field is missing
        Assert.Equal("bank.credentials_invalid", BankService.CheckSignIn(bank, "personal", "APP", new Dictionary<string, string> { ["user_id"] = "12" }).Error!.Code);   // the template
        Assert.Equal("bank.credentials_invalid", BankService.CheckSignIn(bank, "personal", "APP", new Dictionary<string, string> { ["user_id"] = "1234", ["other"] = "x" }).Error!.Code);   // an unknown field
        var ok = BankService.CheckSignIn(bank, "personal", "APP", new Dictionary<string, string> { ["user_id"] = " 1234 " });
        Assert.Null(ok.Error);
        Assert.Equal("APP", ok.Method);
        Assert.Equal("1234", ok.Credentials!["user_id"]);
    }

    [Theory]
    [InlineData("C24 Bank", "phone_number", "Phone", "banks.cred.c24.mobile", "tel")]
    [InlineData("C24 Bank", "pin", "PIN", "banks.cred.c24.pin", "password")]
    [InlineData("Other Bank", "password", "Password", null, "password")]
    [InlineData("C24 Bank", "login_name", "Login Name", "banks.cred.c24.mobile", "tel")]
    [InlineData("Other Bank", "user", "User", null, "text")]
    public void Fields_of_particular_banks_get_their_own_words_and_the_rest_keep_the_providers(string bank, string name, string title, string? key, string type)
    {
        var look = EbFieldTexts.Of(bank, new(name, title, null, null, true));
        Assert.Equal(key, look.LabelKey);
        Assert.Equal(type, look.InputType);
    }
}
