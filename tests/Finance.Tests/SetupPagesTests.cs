using System.Net;
using Base.Data;
using Finance.Setup;
using Microsoft.Extensions.DependencyInjection;
using static Finance.Tests.BankKit;

namespace Finance.Tests;

/// <summary>The pages of the guided setup as the browser gets them: every step renders without script, Weiter is only there when the check is ok, Später puts a step off and the setup resumes at the next open one, and the key file's name is the application's id.</summary>
public sealed class SetupPagesTests(FinanceApp app) : IClassFixture<FinanceApp>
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

    private static async Task<(HttpStatusCode Status, string Html, string? Location)> PostFileAsync(Person p, string url, string fileName, byte[] bytes)
    {
        var request = Person.Request(HttpMethod.Post, url, null, p.Cookie);
        request.Content = new MultipartFormDataContent { { new StringContent("upload"), "do" }, { new ByteArrayContent(bytes), "file", fileName } };
        var r = await p.SendRawAsync(request);
        return (r.StatusCode, await r.Content.ReadAsStringAsync(None), r.Headers.Location?.OriginalString);
    }

    private async Task<Person> NewAsync() => await app.NewPersonAsync("s" + Guid.NewGuid().ToString("N")[..8]);

    /// <summary>The installation's two addresses and a clean fake provider: the way the setup of a real installation starts.</summary>
    private async Task<Person> ConfiguredAsync()
    {
        app.Bank.Reset();
        app.Bank.Redirect = "http://localhost/bank/callback";   // a test before may have changed it
        app.Bank.Environment = "PRODUCTION";
        Assert.Equal(HttpStatusCode.NoContent, (await app.Anna.Put("/api/instance-settings/bank.redirect_url", new { value = app.Bank.Redirect })).Status);
        Assert.Equal(HttpStatusCode.NoContent, (await app.Anna.Put("/api/instance-settings/bank.base_url", new { value = "http://fake-bank:8090" })).Status);
        return await NewAsync();
    }

    [Fact]
    public async Task Every_step_renders_without_script_a_step_of_the_other_way_leads_on_and_the_foot_bar_has_back_later_and_next()
    {
        FinanceApp.SkipIfMissing();
        var p = await NewAsync();
        foreach (var step in SetupPlan.Visible(null))
        {
            var (status, html, _) = await GetAsync(p, "/einrichtung/" + step);
            Assert.True(status == HttpStatusCode.OK, $"{step} answered {(int)status}");
            Assert.Contains("class=\"meter-row", html);                 // the progress
            Assert.Contains("fold-card", html);                         // the folded list of all steps
            Assert.Contains("foot-bar", html);
        }
        var first = (await GetAsync(p, "/einrichtung/hi")).Html;
        Assert.Contains("Schritt 1 von 7", first);
        Assert.DoesNotContain("name=\"do\" value=\"skip\"", first);     // nothing to put off in the first step
        var legal = (await GetAsync(p, "/einrichtung/legal")).Html;
        Assert.Contains("name=\"do\" value=\"skip\"", legal);
        Assert.Contains("href=\"/einrichtung/way\"", legal);                  // Zurück
        Assert.Contains("href=\"/settings/legal\"", legal);
        Assert.Contains("Rechtstexte einrichten", legal);
        // FinTS is not part of the default way: its step leads on to the list; after the choice "both" it renders
        Assert.Equal(HttpStatusCode.SeeOther, (await GetAsync(p, "/einrichtung/fints")).Status);
        Assert.Equal(HttpStatusCode.NotFound, (await GetAsync(p, "/einrichtung/nothing")).Status);
        await PostAsync(p, "/einrichtung/way", ("do", "next"), ("way", "both"));
        var fints = await GetAsync(p, "/einrichtung/fints");
        Assert.Equal(HttpStatusCode.OK, fints.Status);
        Assert.Contains("href=\"/einrichtung/bank\"", (await GetAsync(p, "/einrichtung/accounts")).Html);   // Zurück of Konten prüfen
    }

    [Fact]
    public async Task Weiter_cannot_be_pressed_until_the_check_of_the_step_is_ok_and_a_post_before_that_changes_nothing()
    {
        FinanceApp.SkipIfMissing();
        var p = await NewAsync();
        var html = (await GetAsync(p, "/einrichtung/eb")).Html;
        Assert.Matches(@"<button[^>]*disabled[^>]*>", html);
        var (status, _, location) = await PostAsync(p, "/einrichtung/eb", ("do", "next"));
        Assert.Equal(HttpStatusCode.SeeOther, status);
        Assert.Equal("/einrichtung/eb", location);

        // an application that is saved and active makes the step done: Weiter is pressable and leads on
        var withProfile = await PersonWithProfileAsync(app);
        var done = (await GetAsync(withProfile, "/einrichtung/eb")).Html;
        Assert.DoesNotMatch(@"<button[^>]*disabled[^>]*>", done);
        var (_, _, next) = await PostAsync(withProfile, "/einrichtung/eb", ("do", "next"));
        Assert.NotEqual("/einrichtung/eb", next);
    }

    [Fact]
    public async Task Spaeter_marks_the_step_as_put_off_and_the_setup_resumes_at_the_next_open_step()
    {
        FinanceApp.SkipIfMissing();
        var p = await NewAsync();
        Assert.Equal("/einrichtung/hi", (await GetAsync(p, "/einrichtung")).Location);                       // nothing done yet: the first step
        Assert.Equal("/einrichtung/way", (await PostAsync(p, "/einrichtung/hi", ("do", "next"))).Location);
        Assert.Equal("/einrichtung/legal", (await PostAsync(p, "/einrichtung/way", ("do", "next"), ("way", "eb"))).Location);
        Assert.Equal("/einrichtung/eb", (await PostAsync(p, "/einrichtung/legal", ("do", "skip"))).Location);
        Assert.Equal("/einrichtung/bank", (await PostAsync(p, "/einrichtung/eb", ("do", "skip"))).Location);
        // the put-off steps come after the open ones: the list says so and "Weitermachen" goes to Bank verbinden
        Assert.Equal("/einrichtung/bank", (await GetAsync(p, "/einrichtung")).Location);
        var list = (await GetAsync(p, "/einrichtung/bank")).Html;
        Assert.Contains("Auf später gelegt", list);
        Assert.Equal("/einrichtung/accounts", (await PostAsync(p, "/einrichtung/bank", ("do", "skip"))).Location);
        Assert.Equal("/einrichtung/import", (await PostAsync(p, "/einrichtung/accounts", ("do", "next"))).Location);
        Assert.Equal("/einrichtung/end", (await PostAsync(p, "/einrichtung/import", ("do", "skip"))).Location);
        // what is left open is only what was put off: the first of them
        Assert.Equal("/einrichtung/legal", (await GetAsync(p, "/einrichtung")).Location);
        // the first steps cannot be put off
        Assert.Equal("/einrichtung/way", (await PostAsync(p, "/einrichtung/way", ("do", "skip"))).Location);
    }

    [Fact]
    public async Task The_name_of_the_key_file_gives_the_application_id_and_a_file_that_is_no_pem_gets_the_plain_error()
    {
        FinanceApp.SkipIfMissing();
        var p = await ConfiguredAsync();

        var wrong = await PostFileAsync(p, "/einrichtung/eb", "notes.txt", "hello"u8.ToArray());
        Assert.Equal(HttpStatusCode.UnprocessableEntity, wrong.Status);
        Assert.Contains("Das ist keine Schlüsseldatei", wrong.Html);
        Assert.Empty(await app.Db.QueryAsync("select 1 from bank_profiles where user_id = $1", r => r.GetInt32(0), None, p.Id));

        var noKey = await PostFileAsync(p, "/einrichtung/eb", app.Bank.AppId + ".pem", "not a key"u8.ToArray());
        Assert.Equal(HttpStatusCode.UnprocessableEntity, noKey.Status);
        Assert.Contains("steckt kein privater Schlüssel", noKey.Html);

        var saved = await PostFileAsync(p, "/einrichtung/eb", app.Bank.AppId + ".pem", System.Text.Encoding.UTF8.GetBytes(app.Bank.PrivateKeyPem));
        Assert.Equal(HttpStatusCode.SeeOther, saved.Status);
        Assert.Equal("/einrichtung/eb", saved.Location);
        var row = await app.Db.QueryAsync("select app_id, environment, active from bank_profiles where user_id = $1", r => (r.GetString(0), r.GetString(1), r.GetBoolean(2)), None, p.Id);
        Assert.Equal((app.Bank.AppId, "production", true), Assert.Single(row));
        var html = (await GetAsync(p, "/einrichtung/eb")).Html;
        Assert.Contains(app.Bank.AppId, html);
        Assert.DoesNotContain("PRIVATE KEY", html);
        Assert.DoesNotMatch(@"<button[^>]*disabled[^>]*>", html);      // saved and active: Weiter works
    }

    [Fact]
    public async Task A_wrong_environment_and_an_unregistered_address_each_show_their_plain_fix()
    {
        FinanceApp.SkipIfMissing();
        var p = await ConfiguredAsync();
        app.Bank.Environment = "SANDBOX";                                                        // the application exists, but not as Production
        var mismatch = await PostFileAsync(p, "/einrichtung/eb", app.Bank.AppId + ".pem", System.Text.Encoding.UTF8.GetBytes(app.Bank.PrivateKeyPem));
        Assert.Equal(HttpStatusCode.UnprocessableEntity, mismatch.Status);
        Assert.Contains("keine Anwendung mit dieser Kennung in der Umgebung Production", mismatch.Html);

        app.Bank.Environment = "PRODUCTION";
        app.Bank.Redirect = "http://localhost/elsewhere";                                         // the application has another address registered
        var redirect = await PostFileAsync(p, "/einrichtung/eb", app.Bank.AppId + ".pem", System.Text.Encoding.UTF8.GetBytes(app.Bank.PrivateKeyPem));
        Assert.Equal(HttpStatusCode.UnprocessableEntity, redirect.Status);
        Assert.Contains("unter Redirect URLs genau die Adresse von oben ein", redirect.Html);
    }

    [Fact]
    public async Task The_recheck_of_a_saved_application_that_is_not_active_names_what_to_do_and_the_page_keeps_Weiter_off()
    {
        FinanceApp.SkipIfMissing();
        var p = await ConfiguredAsync();
        await app.Services.GetRequiredService<Finance.Banks.BankStore>().SaveProfileAsync(p.Id, app.Bank.AppId, app.Bank.PrivateKeyPem, "production", false, None);
        var html = (await GetAsync(p, "/einrichtung/eb")).Html;
        Assert.Contains("Activate by linking accounts", html);
        Assert.Matches(@"<button[^>]*disabled[^>]*>", html);
        Assert.Contains("data-setup-live=\"wait\"", html);
        var (status, _, location) = await PostAsync(p, "/einrichtung/eb", ("do", "recheck"));
        Assert.Equal(HttpStatusCode.SeeOther, status);
        Assert.Equal("/einrichtung/eb", location);                                                      // the provider says active: the stored state moves on
        Assert.Contains("data-setup-live=\"ok\"", (await GetAsync(p, "/einrichtung/eb")).Html);
    }
}
