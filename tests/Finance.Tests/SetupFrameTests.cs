using System.Net;
using Base.Data;
using Finance.Setup;
using static Finance.Tests.BankKit;

namespace Finance.Tests;

/// <summary>Finanzen's guided setup on the base's frame (/setup/steps): the declaration, the steps per person, the way that hides steps, a step form that leads on through the frame, the optional import with the end card, and what the migration copied from the old setup.</summary>
public sealed class SetupFrameTests(FinanceApp app) : IClassFixture<FinanceApp>
{
    private static readonly CancellationToken None = CancellationToken.None;

    private static async Task<(HttpStatusCode Status, string Html, string? Location)> GetAsync(Person p, string url)
    {
        var r = await p.RawGetAsync(url, withCookie: true);
        return (r.StatusCode, await r.Content.ReadAsStringAsync(None), r.Headers.Location?.OriginalString);
    }

    private static async Task<(HttpStatusCode Status, string Html, string? Location)> PostAsync(Person p, string url, params (string, string)[] fields)
    {
        var request = Person.Request(HttpMethod.Post, url, null, p.Cookie);
        request.Content = new FormUrlEncodedContent([.. fields.Select(f => new KeyValuePair<string, string>(f.Item1, f.Item2)), new("_", "1")]);
        var r = await p.SendRawAsync(request);
        return (r.StatusCode, await r.Content.ReadAsStringAsync(None), r.Headers.Location?.OriginalString);
    }

    private async Task<Person> NewAsync() => await app.NewPersonAsync("s" + Guid.NewGuid().ToString("N")[..8]);

    [Fact]
    public void The_declaration_passes_the_check_of_the_base_and_keeps_the_old_order_with_an_optional_import()
    {
        Base.Web.SetupPlan.Check(FinanceSetup.Declared);      // what the start does: nothing may stop it
        Assert.Equal("hi,way,legal,eb,fints,bank,accounts,import", string.Join(',', FinanceSetup.Declared.Select(s => s.Key)));
        Assert.All(FinanceSetup.Declared, s => Assert.Equal(Base.Web.SetupScope.Person, s.Scope));
        Assert.Equal(["import"], FinanceSetup.Declared.Where(s => s.MaySkip).Select(s => s.Key));
        Assert.Equal(["accounts", "hi"], FinanceSetup.Declared.Where(s => s.Done is null).Select(s => s.Key).Order());
    }

    [Fact]
    public async Task A_new_person_sees_Bevor_es_losgeht_first_and_then_the_banner_on_every_page()
    {
        FinanceApp.SkipIfMissing();
        var p = await NewAsync();
        await GetAsync(p, "/setup/steps?overview=1");                   // the first look of a fresh process is slow (the checks have 2 seconds)
        // one tap per step (base decision 803): the frame leads straight to the open step's page, the card stays at ?overview=1
        var first = await GetAsync(p, "/setup/steps");
        Assert.Equal(HttpStatusCode.SeeOther, first.Status);
        Assert.Equal("/einrichtung/hi?setup=hi", first.Location);
        var (status, html, _) = await GetAsync(p, "/setup/steps?overview=1");
        Assert.Equal(HttpStatusCode.OK, status);
        Assert.True(html.Contains("Schritt 1 von 7"), System.Text.RegularExpressions.Regex.Match(html, "Schritt \\d+ von \\d+").Value);                       // no way chosen yet: Enable Banking is the suggestion, FinTS is not shown
        Assert.Contains("Bevor es losgeht", html);
        var banner = (await GetAsync(p, "/accounts")).Html;
        Assert.Contains("Einrichtung: Schritt 1 von 7", banner);          // the banner counts like the step pages: the open step
    }

    [Fact]
    public async Task The_way_fints_hides_Datenschutz_and_Enable_Banking_and_the_count_follows()
    {
        FinanceApp.SkipIfMissing();
        var p = await NewAsync();
        var set = await PostAsync(p, "/einrichtung/way?setup=way", ("do", "way"), ("way", "fints"));
        Assert.Equal(HttpStatusCode.SeeOther, set.Status);
        Assert.Equal("/setup/steps?after=way", set.Location);           // the form leads on through the frame
        // the settings areas beside the page (SettingsBeside) or in the side menu name the legal area too: only the steps count
        var html = System.Text.RegularExpressions.Regex.Replace((await GetAsync(p, "/setup/steps?step=way")).Html, "<nav class=\"area-list\".*?</nav>|<aside class=\"side.*?</aside>", "", System.Text.RegularExpressions.RegexOptions.Singleline);
        Assert.Contains("Schritt 2 von 6", html);
        Assert.DoesNotContain("Datenschutz und Bedingungen", html);
        Assert.DoesNotContain("Enable Banking einrichten", html);
        Assert.Equal(HttpStatusCode.NotFound, (await GetAsync(p, "/setup/steps?step=legal")).Status);
        // way "both" brings all eight back
        await PostAsync(p, "/einrichtung/way?setup=way", ("do", "way"), ("way", "both"));
        Assert.Contains("Schritt 2 von 8", (await GetAsync(p, "/setup/steps?step=way")).Html);
        await PostAsync(p, "/setup/steps", ("do", "done"), ("key", "hi"));
        // the next step after the way, asked through the frame, is Datenschutz for the way Enable Banking
        await PostAsync(p, "/einrichtung/way?setup=way", ("do", "way"), ("way", "eb"));
        Assert.Equal("/settings/legal?setup=legal", (await GetAsync(p, "/setup/steps?after=way")).Location);
        Assert.Contains("Datenschutz und Bedingungen", (await GetAsync(p, "/setup/steps?overview=1")).Html);
        // a wrong way is refused and changes nothing
        Assert.NotEqual(HttpStatusCode.SeeOther, (await PostAsync(p, "/einrichtung/way?setup=way", ("do", "way"), ("way", "nothing"))).Status);
    }

    [Fact]
    public async Task The_old_addresses_lead_to_the_frame()
    {
        FinanceApp.SkipIfMissing();
        var p = await NewAsync();
        Assert.Equal("/setup/steps", (await GetAsync(p, "/einrichtung")).Location);
        Assert.Equal("/setup/steps", (await GetAsync(p, "/einrichtung/end")).Location);
        Assert.Equal(HttpStatusCode.NotFound, (await GetAsync(p, "/einrichtung/nothing")).Status);
        foreach (var step in new[] { "hi", "way", "eb", "bank" }) Assert.Equal(HttpStatusCode.OK, (await GetAsync(p, "/einrichtung/" + step + "?setup=" + step)).Status);
        Assert.Equal(HttpStatusCode.OK, (await GetAsync(p, "/einrichtung/fints")).Status);
    }

    [Fact]
    public async Task The_import_can_be_skipped_the_others_not_and_the_end_card_lists_it()
    {
        FinanceApp.SkipIfMissing();
        var p = await PersonWithProfileAsync(app);                       // an active Enable Banking application
        await ConnectAsync(app, p);                                      // a connected bank with an account
        await PostAsync(p, "/settings/legal", ("lang", "de"), ("name", "Max Beispiel"), ("address", "Beispielweg 1"), ("email", "max@example.com"), ("privacy", ""), ("terms", ""));
        await PostAsync(p, "/einrichtung/way?setup=way", ("do", "way"), ("way", "eb"));
        await PostAsync(p, "/setup/steps", ("do", "done"), ("key", "hi"));        // the two steps without a check are confirmed by a press
        await PostAsync(p, "/setup/steps", ("do", "done"), ("key", "accounts"));
        // the setup is not finished while the import is open ...
        Assert.Equal("/settings/import?setup=import", (await GetAsync(p, "/setup/steps")).Location);      // the frame leads to the open step, not to the end page
        var open = await GetAsync(p, "/setup/steps?overview=1");
        Assert.Contains("Ältere Buchungen", open.Html);
        Assert.DoesNotContain("Übersprungen:", open.Html);
        // ... a step that may not be skipped refuses, the import is put off
        Assert.NotEqual(HttpStatusCode.SeeOther, (await PostAsync(p, "/setup/steps", ("do", "skip"), ("key", "legal"))).Status);
        Assert.Equal(HttpStatusCode.SeeOther, (await PostAsync(p, "/setup/steps", ("do", "skip"), ("key", "import"))).Status);
        var end = (await GetAsync(p, "/setup/steps")).Html;
        Assert.Contains("Übersprungen: Ältere Buchungen", end);
        Assert.Contains("Ältere Buchungen", end);
        Assert.Contains("/settings/import?setup=import", end);
    }

    [Fact]
    public async Task The_migration_copied_the_old_marks_a_finished_and_dismissed_person_shows_finished_and_no_banner()
    {
        FinanceApp.SkipIfMissing();
        var p = await PersonWithProfileAsync(app);
        await ConnectAsync(app, p);
        await PostAsync(p, "/settings/legal", ("lang", "de"), ("name", "Max Beispiel"), ("address", "Beispielweg 1"), ("email", "max@example.com"), ("privacy", ""), ("terms", ""));
        // what the old setup left: a row with the way, two confirmed steps, the import put off, the reminder dismissed
        await app.Db.ExecAsync("insert into setup_progress (user_id, way, marks, dismissed, created_at, updated_at) values ($1, 'eb', '{\"hi\":\"confirmed\",\"accounts\":\"confirmed\",\"import\":\"skipped\"}', true, now(), now())", None, p.Id);
        var sql = await File.ReadAllTextAsync(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "..", "src", "Finance", "Migrations", "048_setup_to_base_frame.sql"), None);
        await app.Db.ExecAsync(sql, None);
        var stored = await app.Db.QueryAsync("select value::text from user_settings where user_id = $1 and key = 'base.setup'", r => r.GetString(0), None, p.Id);
        var state = System.Text.Json.JsonDocument.Parse(Assert.Single(stored)).RootElement;
        Assert.True(state.GetProperty("started").GetBoolean());
        Assert.True(state.GetProperty("dismissed").GetBoolean());
        Assert.Equal(["accounts", "hi"], state.GetProperty("confirmed").EnumerateArray().Select(e => e.GetString()!).Order());
        Assert.Equal(["import"], state.GetProperty("skipped").EnumerateArray().Select(e => e.GetString()!));
        // finished: no step open, the end card; and the dismissed banner stays away
        Assert.Contains("Übersprungen: Ältere Buchungen", (await GetAsync(p, "/setup/steps")).Html);
        Assert.DoesNotContain("setup-banner", (await GetAsync(p, "/accounts")).Html);
        // running it again changes nothing (a person's own state is never overwritten)
        await app.Db.ExecAsync(sql, None);
        Assert.Single(await app.Db.QueryAsync("select 1 from user_settings where user_id = $1 and key = 'base.setup'", r => r.GetInt32(0), None, p.Id));
    }

    private static readonly Lazy<Task<string>> PasswordHash = new(() => new Base.Accounts.PasswordHasher().HashAsync(FinanceApp.Password));

    private static async Task<(HttpStatusCode Status, string? Location)> PostFileAsync(Person p, string url, string fileName, byte[] bytes)
    {
        var request = Person.Request(HttpMethod.Post, url, null, p.Cookie);
        request.Content = new MultipartFormDataContent { { new StringContent("upload"), "do" }, { new ByteArrayContent(bytes), "file", fileName } };
        var r = await p.SendRawAsync(request);
        return (r.StatusCode, r.Headers.Location?.OriginalString);
    }

    [Fact]
    public async Task The_save_of_the_way_and_of_the_legal_texts_leads_on_through_the_frame_only_when_opened_from_it()
    {
        FinanceApp.SkipIfMissing();
        var p = await NewAsync();
        Assert.Equal("/setup/steps?after=way", (await PostAsync(p, "/einrichtung/way?setup=way", ("do", "way"), ("way", "eb"))).Location);
        Assert.Equal("/einrichtung/way", (await PostAsync(p, "/einrichtung/way", ("do", "way"), ("way", "eb"))).Location);
        Assert.Contains("Speichern und weiter", (await GetAsync(p, "/einrichtung/way?setup=way")).Html);
        Assert.DoesNotContain("Speichern und weiter", (await GetAsync(p, "/einrichtung/way")).Html);

        var legal = new (string, string)[] { ("lang", "de"), ("name", "Max Beispiel"), ("address", "Beispielweg 1"), ("email", "max@example.com"), ("privacy", ""), ("terms", "") };
        Assert.Contains("action=\"/settings/legal?setup=legal\"", (await GetAsync(p, "/settings/legal?setup=legal")).Html);
        Assert.Contains("Speichern und weiter", (await GetAsync(p, "/settings/legal?setup=legal")).Html);
        Assert.Equal("/setup/steps?after=legal", (await PostAsync(p, "/settings/legal?setup=legal", legal)).Location);
        Assert.Equal("/settings/legal", (await PostAsync(p, "/settings/legal", legal)).Location);
    }

    [Fact]
    public async Task The_key_file_of_Enable_Banking_leads_on_through_the_frame_only_when_opened_from_it()
    {
        FinanceApp.SkipIfMissing();
        app.Bank.Reset();
        app.Bank.Redirect = "http://localhost/bank/callback";
        app.Bank.Environment = "PRODUCTION";
        Assert.Equal(HttpStatusCode.NoContent, (await app.Anna.Put("/api/instance-settings/bank.redirect_url", new { value = app.Bank.Redirect })).Status);
        Assert.Equal(HttpStatusCode.NoContent, (await app.Anna.Put("/api/instance-settings/bank.base_url", new { value = "http://fake-bank:8090" })).Status);
        var pem = System.Text.Encoding.UTF8.GetBytes(app.Bank.PrivateKeyPem);
        var (a, b) = (await NewAsync(), await NewAsync());
        Assert.Equal("/setup/steps?after=eb", (await PostFileAsync(a, "/einrichtung/eb?setup=eb", app.Bank.AppId + ".pem", pem)).Location);
        Assert.Equal("/einrichtung/eb", (await PostFileAsync(b, "/einrichtung/eb", app.Bank.AppId + ".pem", pem)).Location);
        Assert.Contains("Speichern und weiter", (await GetAsync(await NewAsync(), "/einrichtung/eb?setup=eb")).Html);
    }

    [Fact]
    public async Task The_FinTS_connection_and_the_choice_of_accounts_lead_on_through_the_frame_only_when_opened_from_it()
    {
        FinanceApp.SkipIfMissing();
        app.FinTs.Reset();
        Assert.Equal(HttpStatusCode.NoContent, (await app.Anna.Put("/api/instance-settings/bank.fints_product_id", new { value = "TEST-PRODUCT-ID" })).Status);
        var p = await NewAsync();
        await app.Db.ExecAsync("update users set password_hash = $2 where id = $1", None, p.Id, await PasswordHash.Value);
        var connect = await PostAsync(p, "/settings/banks/fints?setup=fints", ("login", FakeFinTsBank.Login), ("pin", FakeFinTsBank.FirstPin), ("tanMedium", ""));
        Assert.Matches(@"^/settings/banks/choose/[0-9a-f-]{36}\?setup=fints$", connect.Location);
        var page = (await GetAsync(p, connect.Location!)).Html;
        Assert.Contains("Speichern und weiter", page);

        // the choice of accounts (the last page of the FinTS and of the Enable Banking connection): from the frame it goes back to it, else to the bank
        var mine = await PersonWithProfileAsync(app);
        app.Bank.SessionBody = Session(FakeBank.SessionId);
        await mine.OkAsync(mine.Post("/api/bank/connect", new { institution = "Beispielbank", country = "DE" }));
        var made = await mine.OkAsync(mine.Post("/api/bank/connect/finish", new { state = app.Bank.LastState, code = FakeBank.Code }));
        var (id, bankAccount) = (made.GetProperty("id").GetGuid(), made.GetProperty("accounts")[0].GetProperty("id").GetGuid());
        var chosen = await PostAsync(mine, $"/settings/banks/choose/{id}?setup=bank", ($"a.{bankAccount:N}", "new"));
        Assert.Equal("/setup/steps?after=bank", chosen.Location);

        var other = await PersonWithProfileAsync(app);
        app.Bank.SessionBody = Session(FakeBank.SessionId);
        await other.OkAsync(other.Post("/api/bank/connect", new { institution = "Beispielbank", country = "DE" }));
        var made2 = await other.OkAsync(other.Post("/api/bank/connect/finish", new { state = app.Bank.LastState, code = FakeBank.Code }));
        var plain = await PostAsync(other, $"/settings/banks/choose/{made2.GetProperty("id").GetGuid()}", ($"a.{made2.GetProperty("accounts")[0].GetProperty("id").GetGuid():N}", "new"));
        Assert.Equal($"/accounts/banks/{made2.GetProperty("id").GetGuid()}", plain.Location);
    }
}
