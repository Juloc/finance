using System.Net;
using System.Text.RegularExpressions;
using Base.Data;
using Finance.Tests.Fixtures;
using Finance.Jobs;
using Microsoft.Extensions.DependencyInjection;

namespace Finance.Tests;

/// <summary>
/// Einstellungen › Import and Einstellungen › Daten as the browser gets them (M2), with no script: a file is a form post that answers at once with a redirect to the page of its job, which shows the progress and, when the job ended, the
/// next step; every step is its own address, so a reload comes back to it. The rules under the pages (the plans, the digest, the ZIP guard, the ids of others) are held by the tests of the services; this holds what only a page and a job can get wrong:
/// the redirect with the job's id, the panel while it runs, the page that takes it up again, the way back that is checked, the proof before a restore and the file that is offered once.
/// </summary>
public partial class ImportDataPagesTests(FinanceApp app) : IClassFixture<FinanceApp>
{
    private static readonly CancellationToken None = CancellationToken.None;

    [GeneratedRegex(@"name=""digest\.0"" value=""([0-9a-f]{64})""")]
    private static partial Regex Digest();

    [GeneratedRegex(@"name=""run\.0"" value=""([0-9a-f-]{36})""")]
    private static partial Regex RunId();

    private static byte[] Fixture(string name) => File.ReadAllBytes(Path.Combine(Repository.Root, "dev", "fixtures", name));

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

    /// <summary>A file posted to a page as the drop field does: multipart, the file first of the fields that follow the token.</summary>
    private static async Task<(HttpStatusCode Status, string Html, string? Location)> PostFileAsync(Person p, string url, string name, byte[] bytes, string field = "file")
    {
        var request = Person.Request(HttpMethod.Post, url, null, p.Cookie);
        request.Content = new MultipartFormDataContent { { new ByteArrayContent(bytes), field, name } };
        var r = await p.SendRawAsync(request);
        return (r.StatusCode, await r.Content.ReadAsStringAsync(None), r.Headers.Location?.OriginalString);
    }

    /// <summary>The page at an address until the job it shows has ended (the panel says running).</summary>
    private static async Task<string> EndedAsync(Person p, string url)
    {
        for (var i = 0; i < 600; i++)
        {
            var (status, html, location) = await GetAsync(p, url);
            Assert.True(status == HttpStatusCode.OK, $"{url} answered {(int)status} {location}");
            if (!html.Contains("data-job=\"running\"")) return html;
            await Task.Delay(20);
        }
        throw new TimeoutException(url + " still shows a job that runs.");
    }

    [Fact]
    public async Task The_accounts_step_names_each_option_with_bank_last_four_and_balance_and_says_why_an_account_was_found()
    {
        FinanceApp.SkipIfMissing();
        var p = await app.NewPersonAsync("konten" + Guid.NewGuid().ToString("N")[..6]);
        var made = await p.OkAsync(p.Post("/api/accounts", new { name = "Girokonto Karte", kind = "current", institution = "Beispielbank", currency = "EUR", iban = FinanzguruWorkbook.SampleIban }));
        var account = made.GetProperty("id").GetGuid();
        await app.Db.ExecAsync("insert into balances (id, user_id, account_id, amount, currency, type, source, as_of, captured_at) values (gen_random_uuid(), $1, $2, 1234.50, 'EUR', 'booked', 'manual', '2026-12-01', now())", None, p.Id, account);
        var posted = await PostFileAsync(p, "/settings/import", "statement.mt940", Fixture("statement.mt940"));
        var html = await EndedAsync(p, posted.Location!);
        var option = Regex.Match(html, $@"<option value=""{account}""[^>]*>([^<]*)</option>").Groups[1].Value;
        Assert.Contains("Girokonto Karte", option);
        Assert.Contains("Beispielbank", option);
        Assert.Contains("…3000", option);
        Assert.Matches(@"1[.,]234[.,]50", option);
        Assert.Contains(": …3000 (EUR)", html);                                            // the new account says what it would make
        Assert.Matches("(per|by) IBAN", html);                                                  // and why this one was found
    }

    [Fact]
    public async Task A_file_is_a_post_that_redirects_to_the_page_of_its_job_and_the_steps_follow_by_address()
    {
        FinanceApp.SkipIfMissing();
        var p = await app.NewPersonAsync("datei" + Guid.NewGuid().ToString("N")[..6]);
        var account = await p.AccountAsync("Girokonto Datei");
        var start = await GetAsync(p, "/settings/import?back=%2Faccounts");
        Assert.Equal(HttpStatusCode.OK, start.Status);
        Assert.Contains("class=\"drop-form\"", start.Html);                                // the file drop of the base, a real form
        Assert.Contains("name=\"file\"", start.Html);
        // the file: the answer is at once a redirect with the way back kept, to the page of the upload (its job's id is its own)
        var posted = await PostFileAsync(p, "/settings/import?back=%2Faccounts", "bank.csv", Fixture("bookings.csv"));
        Assert.Equal(HttpStatusCode.SeeOther, posted.Status);
        Assert.Matches(@"^/settings/import/[0-9a-f-]{36}\?back=%2Faccounts$", posted.Location!);
        var upload = posted.Location!.Split('?')[0];
        // the CSV waits in memory for the person to say which column is what and where it goes; the page that shows it can be read again and again
        var columns = await EndedAsync(p, posted.Location);
        Assert.Contains("name=\"role.0\"", columns);
        Assert.Contains("name=\"account\"", columns);
        Assert.Contains("Girokonto Datei", columns);
        Assert.Equal(columns, await EndedAsync(p, posted.Location));
        // the columns answered (the roles are the proposed ones): the next job is the upload's dry run
        var roles = Regex.Matches(columns, @"<select[^>]*name=""role\.(\d+)""[^>]*>.*?<option value=""([a-z_]+)""\s+selected", RegexOptions.Singleline).Select(m => (m.Groups[1].Value, m.Groups[2].Value)).ToArray();
        Assert.True(roles.Length >= 4, "the proposed roles are on the page");
        var answered = await PostAsync(p, posted.Location, [("_form", "columns"), .. roles.Select(r => ($"role.{r.Item1}", r.Item2)), ("account", account.ToString())]);
        Assert.Equal(HttpStatusCode.SeeOther, answered.Status);
        var dry = await EndedAsync(p, answered.Location!);
        Assert.Contains("class=\"trio", dry);
        Assert.Contains("name=\"digest.0\"", dry);
        Assert.Contains("class=\"day-list", dry);                                         // the coming bookings as day cards
        Assert.Equal(0, await app.Db.ScalarAsync<long>("select count(*) from bookings where user_id = $1", None, p.Id));      // nothing is written before "übernehmen"
        // apply: a post that redirects to a job; its result names the count and leads back to where the person came from
        var applied = await PostAsync(p, answered.Location!.Split('?')[0] + "?back=%2Faccounts&step=dry", ("_form", "apply"), ("run.0", RunId().Match(dry).Groups[1].Value), ("digest.0", Digest().Match(dry).Groups[1].Value));
        Assert.Equal(HttpStatusCode.SeeOther, applied.Status);
        Assert.Contains("job=", applied.Location);
        var done = await EndedAsync(p, applied.Location!);
        Assert.Contains("href=\"/accounts\"", done);
        Assert.Equal(4, await app.Db.ScalarAsync<long>("select count(*) from bookings where user_id = $1", None, p.Id));
        // the run is in "Bisher" and can be taken back from there: the question is a page of its own, the rollback a job whose result is the history
        var history = await GetAsync(p, "/settings/import");
        var run = Regex.Match(history.Html, @"/settings/import/runs/([0-9a-f-]{36})/rollback").Groups[1].Value;
        Assert.NotEmpty(run);
        var question = await GetAsync(p, $"/settings/import/runs/{run}/rollback");
        Assert.Contains($"action=\"/settings/import/runs/{run}/rollback", question.Html);
        var back = await PostAsync(p, $"/settings/import/runs/{run}/rollback", ("_", "1"));
        Assert.Equal(HttpStatusCode.SeeOther, back.Status);
        Assert.Contains("job=", back.Location);
        Assert.Contains("class=\"notice ok", await EndedAsync(p, back.Location!));
        Assert.Equal(0, await app.Db.ScalarAsync<long>("select count(*) from bookings where user_id = $1", None, p.Id));
    }

    [Fact]
    public async Task A_finanzguru_account_goes_to_the_account_with_its_iban_without_being_chosen()
    {
        FinanceApp.SkipIfMissing();
        var p = await app.NewPersonAsync("iban" + Guid.NewGuid().ToString("N")[..6]);
        // two accounts of one name, as a bank names its savings accounts: the one with the file's IBAN is meant, and the pickers tell them apart by their last digits
        var meant = (await p.OkAsync(p.Post("/api/accounts", new { name = "Extra-Konto", kind = "savings", currency = "EUR", iban = FinanzguruWorkbook.SampleIban }))).GetProperty("id").GetGuid();
        await p.OkAsync(p.Post("/api/accounts", new { name = "Extra-Konto", kind = "savings", currency = "EUR", iban = "1234567890" }));
        var posted = await PostFileAsync(p, "/settings/import", "export.xlsx", FinanzguruWorkbook.Create(FinanzguruWorkbook.Sample));
        var page = await EndedAsync(p, posted.Location!);
        Assert.Matches($@"<option value=""{meant}""\s+selected", page);
        Assert.Contains("Extra-Konto …3000", page);
        Assert.Contains("Extra-Konto …7890", page);
    }

    [Fact]
    public async Task While_a_job_runs_the_page_holds_its_room_as_a_live_region_and_refreshes_itself_without_script_and_the_way_back_is_checked()
    {
        FinanceApp.SkipIfMissing();
        var p = await app.NewPersonAsync("laeuft" + Guid.NewGuid().ToString("N")[..6]);
        var jobs = app.Services.GetRequiredService<JobRegistry>();
        var (job, release) = (Guid.NewGuid(), new TaskCompletionSource());
        jobs.Start(p.Id, job, async (progress, _) => { progress.Step("writing", 12, 40); await release.Task; return new JobEnd("dry"); });
        // an address that is a stranger's or invented shows "gone", never anything of a job of somebody else
        var stranger = await GetAsync(app.Anna, $"/settings/import/{Guid.NewGuid()}?job={job}");
        Assert.DoesNotContain("12 von 40", stranger.Html);
        Assert.Contains("nicht mehr offen", stranger.Html);
        var strangerPart = await app.Anna.SendRawAsync(Person.Request(HttpMethod.Get, $"/jobs/panel?job={job}", null, app.Anna.Cookie).WithPartMarker());
        Assert.Contains("data-job=\"gone\"", await strangerPart.Content.ReadAsStringAsync(None));
        // the person's own: the step in words with its numbers, the bar, the region that follows the stream, and the refresh that works without script
        var running = await GetAsync(p, $"/settings/import/{job}?back=https%3A%2F%2Fevil.example%2F&job={job}");
        Assert.Contains("data-job=\"running\"", running.Html);
        Assert.Contains("12 von 40", running.Html);
        Assert.Contains("data-region=\"job\"", running.Html);
        Assert.Contains("data-stream=\"/api/live/jobs\"", running.Html);
        Assert.Contains("<noscript><meta http-equiv=\"refresh\"", running.Html);
        // a way back that is not an address of this server is the settings: no link of the page leads there (the shell echoes the address it was asked for, which is data, not a link)
        Assert.DoesNotMatch(@"href=""https?:", running.Html);
        // the part the region asks for is the same panel, by the job's id
        var part = await p.SendRawAsync(Person.Request(HttpMethod.Get, $"/jobs/panel?job={job}&then=%2Fsettings&retry=%2Fsettings", null, p.Cookie).WithPartMarker());
        Assert.Contains("data-job=\"running\"", await part.Content.ReadAsStringAsync(None));
        release.SetResult();
        var ended = await EndedAsync(p, $"/settings/import/{job}?job={job}");
        Assert.DoesNotContain("data-job=\"running\"", ended);
    }

    [Fact]
    public async Task A_job_that_failed_says_why_in_words_and_offers_to_try_again()
    {
        FinanceApp.SkipIfMissing();
        var p = await app.NewPersonAsync("scheitert" + Guid.NewGuid().ToString("N")[..6]);
        var posted = await PostFileAsync(p, "/settings/import", "leer.csv", "a;b\n"u8.ToArray());
        var page = await EndedAsync(p, posted.Location!);
        Assert.Contains("data-job=\"failed\"", page);
        Assert.Contains("Die Datei enthält keine Buchung.", page);
        Assert.Contains("href=\"/settings/import", page);
        // and no file at all is said before a job is made
        var none = await PostFileAsync(p, "/settings/import", "x", [], "other");
        Assert.Equal(HttpStatusCode.UnprocessableEntity, none.Status);
        Assert.Contains("Wähle eine Datei.", none.Html);
    }

    [Fact]
    public async Task An_export_is_made_by_a_job_and_offered_once_and_asks_for_the_proof_first()
    {
        FinanceApp.SkipIfMissing();
        var p = await app.NewPersonAsync("export" + Guid.NewGuid().ToString("N")[..6]);
        await app.WorldAsync(p);
        var page = await GetAsync(p, "/settings/data");
        Assert.Equal(HttpStatusCode.OK, page.Status);
        Assert.Contains("Exportieren", page.Html);
        Assert.Contains("Bankverbindungen", page.Html);                                    // what the file does not hold
        // without a proof the post leads to the confirm page of the base and back, and makes nothing
        var refused = await PostAsync(p, "/settings/data");
        Assert.Equal(HttpStatusCode.SeeOther, refused.Status);
        Assert.StartsWith("/confirm?", refused.Location);
        Assert.Contains("purpose=export", refused.Location);
        Assert.Equal(0, await app.Db.ScalarAsync<long>("select count(*) from app_audit where user_id = $1 and action like 'export.%'", None, p.Id));
        await app.ConfirmAsync(p);
        var made = await PostAsync(p, "/settings/data");
        Assert.Equal(HttpStatusCode.SeeOther, made.Status);
        Assert.Matches(@"^/settings/data/export/[0-9a-f-]{36}$", made.Location!);
        var ready = await EndedAsync(p, made.Location!);
        Assert.Contains($"href=\"{made.Location}/file\"", ready);
        var file = await p.RawGetAsync(made.Location + "/file", withCookie: true);
        Assert.Equal("application/zip", file.Content.Headers.ContentType?.MediaType);
        Assert.True((await file.Content.ReadAsByteArrayAsync()).Length > 1000);
        // a reload after the download: the file is not offered again
        var again = await EndedAsync(p, made.Location!);
        Assert.DoesNotContain("/file\"", again);
    }

    [Fact]
    public async Task A_restore_asks_for_the_proof_before_the_file_and_has_its_dry_run_and_its_apply_as_jobs_with_the_same_file_sent_again()
    {
        FinanceApp.SkipIfMissing();
        var p = await app.NewPersonAsync("zurueck" + Guid.NewGuid().ToString("N")[..6]);
        await app.WorldAsync(p);
        var zip = await app.ExportAsync(p);
        await app.EraseAsync(p.Id);
        await app.Db.ExecAsync("update sessions set confirmed_at = null where user_id = $1", None, p.Id);
        // the proof comes first (a file does not survive a trip to the confirm page): the page of the file leads to it
        var gate = await GetAsync(p, "/settings/data/restore");
        Assert.Equal(HttpStatusCode.SeeOther, gate.Status);
        Assert.Contains("purpose=export.import", gate.Location);
        await app.ConfirmAsync(p);
        var choose = await GetAsync(p, "/settings/data/restore");
        Assert.Equal(HttpStatusCode.OK, choose.Status);
        Assert.Contains("class=\"drop-form\"", choose.Html);
        var checking = await PostFileAsync(p, "/settings/data/restore", "export.zip", zip);
        Assert.Equal(HttpStatusCode.SeeOther, checking.Status);
        Assert.Matches(@"^/settings/data/restore\?job=[0-9a-f-]{36}$", checking.Location!);
        var plan = await EndedAsync(p, checking.Location!);
        Assert.Contains("class=\"trio", plan);
        Assert.Equal(0, await app.Db.ScalarAsync<long>("select count(*) from bookings where user_id = $1", None, p.Id));      // a dry run writes nothing
        var digest = Regex.Match(plan, @"digest=([0-9a-f]{64})").Groups[1].Value;
        Assert.NotEmpty(digest);
        // the apply: the same file again, with the digest of the dry run, as a second job
        var applying = await PostFileAsync(p, "/settings/data/restore?digest=" + digest, "export.zip", zip);
        Assert.Equal(HttpStatusCode.SeeOther, applying.Status);
        var done = await EndedAsync(p, applying.Location!);
        Assert.Contains("Wiederhergestellt", done);
        Assert.True(await app.Db.ScalarAsync<long>("select count(*) from bookings where user_id = $1", None, p.Id) >= 8);
    }

    [Fact]
    public async Task The_settings_index_leads_to_import_and_data()
    {
        FinanceApp.SkipIfMissing();
        var page = await GetAsync(app.Anna, "/settings");
        Assert.Equal(HttpStatusCode.OK, page.Status);
        Assert.Contains("href=\"/settings/import\"", page.Html);
        Assert.Contains("href=\"/settings/data\"", page.Html);
        Assert.Contains("href=\"/settings/banks\"", page.Html);                             // 1.0.2 had no way to the bank connections from here
        Assert.Contains("href=\"/settings/tax\"", page.Html);
        Assert.Contains("href=\"/settings/sharing\"", page.Html);
        Assert.Contains("href=\"/settings/appearance\"", page.Html);                      // the base's areas are in the list too (the look has its own page)
    }
}

internal static class RequestExtensions
{
    /// <summary>The header the loader of the base sends when it asks for a part (a fragment, not a page).</summary>
    public static HttpRequestMessage WithPartMarker(this HttpRequestMessage request)
    {
        request.Headers.Add("X-Base-Part", "1");
        return request;
    }
}
