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
        await GetAsync(p, "/setup/steps");                              // the first look of a fresh process is slow (the checks have 2 seconds)
        var (status, html, _) = await GetAsync(p, "/setup/steps");
        Assert.Equal(HttpStatusCode.OK, status);
        Assert.True(html.Contains("Schritt 1 von 7"), System.Text.RegularExpressions.Regex.Match(html, "Schritt \\d+ von \\d+").Value);                       // no way chosen yet: Enable Banking is the suggestion, FinTS is not shown
        Assert.Contains("Bevor es losgeht", html);
        var banner = (await GetAsync(p, "/accounts")).Html;
        Assert.Contains("Einrichtung: 0 von 7 erledigt", banner);
    }

    [Fact]
    public async Task The_way_fints_hides_Datenschutz_and_Enable_Banking_and_the_count_follows()
    {
        FinanceApp.SkipIfMissing();
        var p = await NewAsync();
        var set = await PostAsync(p, "/einrichtung/way?setup=way", ("do", "way"), ("way", "fints"));
        Assert.Equal(HttpStatusCode.SeeOther, set.Status);
        Assert.Equal("/setup/steps?after=way", set.Location);           // the form leads on through the frame
        var html = (await GetAsync(p, "/setup/steps?step=way")).Html;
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
        Assert.Contains("Datenschutz und Bedingungen", (await GetAsync(p, "/setup/steps?after=way")).Html);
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
        foreach (var step in new[] { "hi", "way", "legal", "eb", "bank" }) Assert.Equal(HttpStatusCode.OK, (await GetAsync(p, "/einrichtung/" + step + "?setup=" + step)).Status);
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
        var open = await GetAsync(p, "/setup/steps");
        Assert.Contains("Ältere Buchungen", open.Html);
        Assert.DoesNotContain("Alle Schritte sind erledigt", open.Html);
        // ... a step that may not be skipped refuses, the import is put off
        Assert.NotEqual(HttpStatusCode.SeeOther, (await PostAsync(p, "/setup/steps", ("do", "skip"), ("key", "legal"))).Status);
        Assert.Equal(HttpStatusCode.SeeOther, (await PostAsync(p, "/setup/steps", ("do", "skip"), ("key", "import"))).Status);
        var end = (await GetAsync(p, "/setup/steps")).Html;
        Assert.Contains("Diese Schritte hast du übersprungen", end);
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
        Assert.Contains("Diese Schritte hast du übersprungen", (await GetAsync(p, "/setup/steps")).Html);
        Assert.DoesNotContain("setup-banner", (await GetAsync(p, "/accounts")).Html);
        // running it again changes nothing (a person's own state is never overwritten)
        await app.Db.ExecAsync(sql, None);
        Assert.Single(await app.Db.QueryAsync("select 1 from user_settings where user_id = $1 and key = 'base.setup'", r => r.GetInt32(0), None, p.Id));
    }
}
