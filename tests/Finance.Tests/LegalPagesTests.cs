using System.Net;
using Base.Data;
using Finance.Legal;
using Microsoft.Extensions.DependencyInjection;

namespace Finance.Tests;

/// <summary>
/// The privacy page and the terms page of each person (Einstellungen › Rechtstexte): the prepared text with the entries in it, the public page that shows the text and nothing else to somebody who is not signed in, one person's id showing that person's
/// texts only, an unknown id as "not found", and one person never changing another's texts.
/// </summary>
public class LegalPagesTests(FinanceApp app) : IClassFixture<FinanceApp>
{
    private static readonly CancellationToken None = CancellationToken.None;

    private static async Task<(HttpStatusCode Status, string Html, string? Location)> GetAsync(Person p, string url, bool signedIn)
    {
        var r = await p.RawGetAsync(url, signedIn);
        return (r.StatusCode, await r.Content.ReadAsStringAsync(None), r.Headers.Location?.OriginalString);
    }

    private static async Task<HttpStatusCode> PostAsync(Person p, string url, params (string, string)[] fields)
    {
        var request = Person.Request(HttpMethod.Post, url, null, p.Cookie);
        request.Content = new FormUrlEncodedContent([.. fields.Select(f => new KeyValuePair<string, string>(f.Item1, f.Item2)), new("_", "1")]);
        return (await p.SendRawAsync(request)).StatusCode;
    }

    private static (string, string)[] Form(string name, string address, string email, string lang = "de", string privacy = "", string terms = "") =>
        [("lang", lang), ("name", name), ("address", address), ("email", email), ("privacy", privacy), ("terms", terms)];

    private async Task<LegalRow> RowAsync(Person p) => await app.Services.GetRequiredService<LegalStore>().GetAsync(p.Id, None);

    [Fact]
    public void The_prepared_texts_have_the_placeholders_and_they_are_filled_from_the_entries()
    {
        foreach (var lang in new[] { "de", "en" })
            foreach (var kind in new[] { "privacy", "terms" })
            {
                var text = LegalTemplates.Default(kind, lang);
                Assert.Contains("[Name]", text);
                Assert.Contains("[E-", text);
                var filled = LegalTemplates.Fill(text, "Max Beispiel", "Beispielweg 1\n12345 Beispielstadt", "max@example.com");
                Assert.DoesNotContain("[Name]", filled);
                Assert.DoesNotContain("[Adresse]", filled);
                Assert.DoesNotContain("[Address]", filled);
                Assert.DoesNotContain("[E-Mail]", filled);
                Assert.DoesNotContain("[E-mail]", filled);
                Assert.Contains("Max Beispiel", filled);
                Assert.Contains("max@example.com", filled);
            }
        // an entry that is empty leaves its placeholder
        Assert.Contains("[Adresse]", LegalTemplates.Fill(LegalTemplates.Default("privacy", "de"), "Max Beispiel", "", "max@example.com"));
    }

    [Fact]
    public async Task A_public_page_shows_the_text_with_the_entries_to_somebody_who_is_not_signed_in_and_nothing_of_the_person_besides()
    {
        FinanceApp.SkipIfMissing();
        var anna = app.Anna;
        Assert.Equal(HttpStatusCode.SeeOther, await PostAsync(anna, "/settings/legal", Form("Max Beispiel", "Beispielweg 1\n12345 Beispielstadt", "max@example.com")));
        var row = await RowAsync(anna);
        Assert.Matches("^[0-9a-f]{20}$", row.Slug);
        Assert.NotNull(row.Slug);

        var (status, html, _) = await GetAsync(anna, $"/legal/{row.Slug}/privacy", signedIn: false);
        Assert.Equal(HttpStatusCode.OK, status);
        Assert.Contains("Datenschutzerklärung", html);
        Assert.Contains("Max Beispiel", html);
        Assert.Contains("Beispielweg 1", html);
        Assert.Contains("12345 Beispielstadt", html);
        Assert.Contains("max@example.com", html);
        Assert.DoesNotContain("[Name]", html);
        Assert.DoesNotContain("[E-Mail]", html);
        // nothing of the person or the app besides the text: no id, no sign-in name, no menu, no link into the app
        Assert.DoesNotContain(anna.Id.ToString(), html);
        Assert.DoesNotContain(anna.Cookie.Split('=')[1], html);
        Assert.DoesNotContain("href=\"/accounts", html);
        Assert.DoesNotContain("href=\"/settings", html);
        Assert.DoesNotContain("<nav", html);

        var (tStatus, terms, _) = await GetAsync(anna, $"/legal/{row.Slug}/terms", signedIn: false);
        Assert.Equal(HttpStatusCode.OK, tStatus);
        Assert.Contains("Nutzungsbedingungen", terms);
        Assert.Contains("Max Beispiel", terms);
    }

    [Fact]
    public async Task A_text_that_was_edited_is_shown_and_one_that_equals_the_prepared_one_stays_the_prepared_one()
    {
        FinanceApp.SkipIfMissing();
        var person = await app.NewPersonAsync("legal-edit-" + Guid.NewGuid().ToString("N")[..6]);
        var edited = "# Meine Erklärung\n\nNur für [Name], erreichbar unter [E-Mail].";
        await PostAsync(person, "/settings/legal", Form("Max Beispiel", "Beispielweg 1", "max@example.com", privacy: edited, terms: LegalTemplates.Default("terms", "de").Replace("\n", "\r\n")));
        var row = await RowAsync(person);
        Assert.Equal(edited, row.Privacy);
        Assert.Null(row.Terms);                                                            // the prepared text, line breaks of a browser or not
        var html = (await GetAsync(person, $"/legal/{row.Slug}/privacy", false)).Html;
        Assert.Contains("Meine Erklärung", html);
        Assert.Contains("Nur für Max Beispiel, erreichbar unter max@example.com.", html);

        // back to the prepared text
        Assert.Equal(HttpStatusCode.SeeOther, await PostAsync(person, "/settings/legal", ("do", "reset"), ("kind", "privacy")));
        Assert.Null((await RowAsync(person)).Privacy);
        Assert.Contains("Datenschutzerklärung", (await GetAsync(person, $"/legal/{row.Slug}/privacy", false)).Html);
    }

    [Fact]
    public async Task The_language_of_the_prepared_texts_follows_the_choice()
    {
        FinanceApp.SkipIfMissing();
        var person = await app.NewPersonAsync("legal-lang-" + Guid.NewGuid().ToString("N")[..6]);
        await PostAsync(person, "/settings/legal", Form("Max Beispiel", "Beispielweg 1", "max@example.com", lang: "en"));
        var row = await RowAsync(person);
        var html = (await GetAsync(person, $"/legal/{row.Slug}/terms", false)).Html;
        Assert.Contains("Terms of use", html);
        Assert.Contains("Max Beispiel", html);
        Assert.Contains("Beispielweg 1", html);
    }

    [Fact]
    public async Task Another_persons_id_shows_that_persons_texts_and_an_unknown_id_is_not_found()
    {
        FinanceApp.SkipIfMissing();
        var (a, b) = (await app.NewPersonAsync("legal-a-" + Guid.NewGuid().ToString("N")[..6]), await app.NewPersonAsync("legal-b-" + Guid.NewGuid().ToString("N")[..6]));
        await PostAsync(a, "/settings/legal", Form("Anna Beispiel", "Weg 1", "anna@example.com"));
        await PostAsync(b, "/settings/legal", Form("Ben Beispiel", "Weg 2", "ben@example.com"));
        var (slugA, slugB) = ((await RowAsync(a)).Slug, (await RowAsync(b)).Slug);
        Assert.NotEqual(slugA, slugB);

        var viewA = (await GetAsync(a, $"/legal/{slugA}/privacy", false)).Html;
        var viewB = (await GetAsync(a, $"/legal/{slugB}/privacy", false)).Html;        // asked by A's client without a session: the same as anybody
        Assert.Contains("Anna Beispiel", viewA);
        Assert.DoesNotContain("Ben Beispiel", viewA);
        Assert.Contains("Ben Beispiel", viewB);
        Assert.DoesNotContain("Anna Beispiel", viewB);

        foreach (var url in new[] { "/legal/00000000000000000000/privacy", "/legal/xyz/privacy", $"/legal/{slugA}/other", "/legal/" + a.Id.ToString("N") + "/privacy", "/legal/" + a.Id + "/terms" })
            Assert.Equal(HttpStatusCode.NotFound, (await GetAsync(a, url, false)).Status);
    }

    [Fact]
    public async Task The_addresses_without_an_id_are_not_found_while_the_installation_has_several_people()
    {
        FinanceApp.SkipIfMissing();
        await app.NewPersonAsync("legal-more-" + Guid.NewGuid().ToString("N")[..6]);
        Assert.Equal(HttpStatusCode.NotFound, (await GetAsync(app.Anna, "/legal/privacy", false)).Status);
        Assert.Equal(HttpStatusCode.NotFound, (await GetAsync(app.Anna, "/legal/terms", false)).Status);
    }

    [Fact]
    public async Task The_settings_page_needs_a_session_and_one_person_never_changes_another_persons_texts()
    {
        FinanceApp.SkipIfMissing();
        var (a, b) = (await app.NewPersonAsync("legal-ia-" + Guid.NewGuid().ToString("N")[..6]), await app.NewPersonAsync("legal-ib-" + Guid.NewGuid().ToString("N")[..6]));
        Assert.NotEqual(HttpStatusCode.OK, (await GetAsync(a, "/settings/legal", signedIn: false)).Status);

        await PostAsync(a, "/settings/legal", Form("Anna Beispiel", "Weg 1", "anna@example.com", privacy: "# Annas Text\n\nNur von [Name]."));
        var before = await RowAsync(a);
        // Ben saves and resets: his own row changes, Anna's does not (no id travels in the form, the person is the session's)
        await PostAsync(b, "/settings/legal", Form("Ben Beispiel", "Weg 2", "ben@example.com", privacy: "# Bens Text"));
        await PostAsync(b, "/settings/legal", ("do", "reset"), ("kind", "privacy"), ("user", a.Id.ToString()), ("slug", before.Slug));
        var after = await RowAsync(a);
        Assert.Equal(before, after);
        Assert.Contains("Annas Text", (await GetAsync(b, $"/legal/{before.Slug}/privacy", false)).Html);
        // each sees only their own entries on the settings page
        var page = (await GetAsync(b, "/settings/legal", signedIn: true)).Html;
        Assert.Contains("Ben Beispiel", page);
        Assert.DoesNotContain("Anna Beispiel", page);
        Assert.DoesNotContain(before.Slug, page);
    }

    [Fact]
    public async Task The_look_flag_is_set_by_the_first_save_and_the_settings_page_shows_the_address_and_the_prepared_text()
    {
        FinanceApp.SkipIfMissing();
        var person = await app.NewPersonAsync("legal-flag-" + Guid.NewGuid().ToString("N")[..6]);
        var page = (await GetAsync(person, "/settings/legal", signedIn: true)).Html;
        var row = await RowAsync(person);
        Assert.False(row.Reviewed);
        Assert.Contains($"/legal/{row.Slug}/privacy", page);
        Assert.Contains($"/legal/{row.Slug}/terms", page);
        Assert.Contains("Datenschutzerklärung", page);                                       // the prepared text stands in the field
        Assert.Contains("Vorschau", page);
        Assert.Contains("Auf Vorlage zurücksetzen", page);
        await PostAsync(person, "/settings/legal", Form("Max Beispiel", "Weg 1", "max@example.com"));
        Assert.True((await RowAsync(person)).Reviewed);
    }

    [Fact]
    public async Task The_setup_names_the_two_public_addresses_once_the_texts_were_saved()
    {
        FinanceApp.SkipIfMissing();
        var person = await app.NewPersonAsync("legal-setup-" + Guid.NewGuid().ToString("N")[..6]);
        var links = app.Services.GetRequiredService<Finance.Setup.ILegalLinks>();
        Assert.Null(await links.ForAsync(person.Id, None));

        await PostAsync(person, "/settings/legal", Form("Max Beispiel", "Beispielweg 1", "max@example.com"));

        var urls = Assert.IsType<Finance.Setup.LegalUrls>(await links.ForAsync(person.Id, None));
        var slug = (await RowAsync(person)).Slug;
        Assert.EndsWith($"/legal/{slug}/privacy", urls.Privacy);
        Assert.EndsWith($"/legal/{slug}/terms", urls.Terms);
    }
}
