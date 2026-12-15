using System.Net;
using System.Text.RegularExpressions;
using Base.Data;
using Finance.Accounts;
using Finance.Secrets;
using Finance.Tests.Fixtures;
using Microsoft.Extensions.DependencyInjection;

namespace Finance.Tests;

/// <summary>
/// The wizard's pages as the browser gets them, with no script: Doppelte (both bookings side by side, the answers as submit buttons that leave the decisions in the address) and what the decisions do in the apply. All values are invented.
/// </summary>
public partial class ImportWizardPagesTests(FinanceApp app) : IClassFixture<FinanceApp>
{
    private static readonly CancellationToken None = CancellationToken.None;

    [GeneratedRegex(@"name=""(?<n>[a-z.0-9]+)"" value=""(?<v>[^""]*)""")]
    private static partial Regex Hidden();

    private static async Task<(HttpStatusCode Status, string Html, string? Location)> GetAsync(Person p, string url)
    {
        var r = await p.RawGetAsync(url, withCookie: true);
        return (r.StatusCode, System.Net.WebUtility.HtmlDecode(await r.Content.ReadAsStringAsync(None)), r.Headers.Location?.OriginalString);
    }

    private static async Task<(HttpStatusCode Status, string Html, string? Location)> PostAsync(Person p, string url, params (string, string)[] fields)
    {
        var request = Person.Request(HttpMethod.Post, url, null, p.Cookie);
        request.Content = new FormUrlEncodedContent([.. fields.Select(f => new KeyValuePair<string, string>(f.Item1, f.Item2)), new("_", "1")]);
        var r = await p.SendRawAsync(request);
        return (r.StatusCode, System.Net.WebUtility.HtmlDecode(await r.Content.ReadAsStringAsync(None)), r.Headers.Location?.OriginalString);
    }

    private static async Task<string> EndedAsync(Person p, string url)
    {
        for (var i = 0; i < 600; i++)
        {
            var (status, html, location) = await GetAsync(p, url);
            Assert.True(status == HttpStatusCode.OK, $"{url} answered {(int)status} {location}");
            if (!html.Contains("data-job=\"running\"")) return html;
            await Task.Delay(20);
        }
        throw new TimeoutException(url);
    }

    private static string Field(string html, string name) => Hidden().Matches(html).First(m => m.Groups["n"].Value == name).Groups["v"].Value;

    /// <summary>A person with an account that has an IBAN and one booking of the day before the file's row, so that the file's row is probably the same (the near day, another name).</summary>
    private async Task<(Person Person, Guid Account, string Upload)> WithADoubleAsync()
    {
        var person = await app.NewPersonAsync("dopp" + Guid.NewGuid().ToString("N")[..8]);
        var iban = AccountIds.GermanIban("60070080", "4545454545");
        var account = await person.AccountAsync("Girokonto");
        await app.Db.ExecAsync("update accounts set iban_token = $2, iban_last4 = '4545' where id = $1", None, account, Convert.FromHexString(app.Services.GetRequiredService<IbanToken>().Of(iban)));
        await person.OkAsync(person.Post("/api/bookings", new { accountId = account, day = "2026-09-11", amount = -9.99m, currency = "EUR", counterparty = "Bahnhof Apotheke Beispiel", purpose = "VISA Karte" }));
        var dry = await person.OkAsync(person.UploadAsync("finanzguru.xlsx", FinanzguruWorkbook.Create(
            FinanzguruWorkbook.Row("12.09.2026", -9.99m, "Laden Nebenan", "Kartenzahlung", "Gesundheit", "Apotheke", "fg-d1", reference: iban, referenceName: "Girokonto"))));
        return (person, account, "/settings/import/" + dry.GetProperty("id").GetGuid());
    }

    [Fact]
    public async Task Doppelte_shows_a_card_per_pair_with_two_tiles_and_what_differs_and_works_without_script()
    {
        FinanceApp.SkipIfMissing();
        var (person, _, upload) = await WithADoubleAsync();
        var page = (await GetAsync(person, upload)).Html;                                   // the account is found by its IBAN: the first step with something to decide is Doppelte
        Assert.Contains("1 von 1 noch offen.", page);
        Assert.Contains("class=\"card pad stack pair-card\"", page);
        Assert.Contains("Girokonto", page);                                                    // the account, the day under it, the amount at the right
        Assert.Contains("12.09.2026", page);
        Assert.Contains("-9,99 €", page);
        Assert.DoesNotContain("2026-09-1", page.Split("Gleicher Betrag")[1]);
        Assert.Contains("name=\"d0\" value=\"same\"", page);                                   // the two tiles are radio buttons of the form ...
        Assert.Contains("name=\"d0\" value=\"new\"", page);
        Assert.Contains("Nicht doppelt anlegen", page);
        Assert.Contains("Zusätzlich übernehmen", page);
        Assert.DoesNotContain("checked", page.Split("Gleicher Betrag")[1].Split("Auswahl übernehmen")[0].Replace("checked=\"\"", "").Split("pair-card")[1].Split("Gleich:")[0]);   // nothing is chosen while open
        Assert.Contains("<b>Laden Nebenan</b>", page);                                         // what differs: the file's text in bold, the bank's behind it
        Assert.Contains("Bank: Bahnhof Apotheke Beispiel", page);
        Assert.Contains("Gleich: Betrag, Konto", page);
        Assert.Contains("Alle als dieselbe", page);
    }

    [Fact]
    public async Task Dieselbe_asks_per_differing_field_and_the_defaults_are_who_from_the_file_the_day_from_the_bank()
    {
        FinanceApp.SkipIfMissing();
        var (person, _, upload) = await WithADoubleAsync();
        var page = (await GetAsync(person, upload)).Html;
        var at = upload + "?back=%2Fsettings&step=dups";
        var picked = await PostAsync(person, at, ("_form", "dups"), ("digest", Field(page, "digest")), ("n", "1"), ("from", "0"), ("dec", Field(page, "dec")), ("d0", "same"), ("pick", "save"));
        Assert.Equal(HttpStatusCode.SeeOther, picked.Status);
        var again = (await GetAsync(person, picked.Location!)).Html;
        Assert.Contains("Alle entschieden.", again);
        Assert.Contains("aus der Datei", again);
        Assert.Contains("von der Bank", again);
        Assert.Matches("name=\"wer0\" value=\"f\" checked", again);                           // who: the file's name ...
        Assert.Matches("name=\"datum0\" value=\"b\" checked", again);                         // ... the day: the bank's ...
        Assert.Matches("name=\"zweck0\" value=\"b\" checked", again);                         // ... the purpose: the bank's when both have one
        Assert.Contains("immer als „Laden Nebenan“ zeigen", again);                             // a shop that is no provider: the spelling box, on
        Assert.Matches("name=\"a0\" value=\"1\" checked", again);
        Assert.Contains("Die Bank hat am 11.09.2026 gebucht, die Datei nennt den 12.09.2026.", again);
        Assert.Contains("Gleich: Betrag, Konto", again);
        // the picks stay in the address: who from the bank, no alias
        var again2 = await PostAsync(person, at, ("_form", "dups"), ("digest", Field(page, "digest")), ("n", "1"), ("from", "0"), ("dec", Field(again, "dec")), ("d0", "same"), ("f0", "1"), ("wer0", "b"), ("datum0", "f"), ("zweck0", "f"), ("pick", "save"));
        var page2 = (await GetAsync(person, again2.Location!)).Html;
        Assert.Matches("name=\"wer0\" value=\"b\" checked", page2);
        Assert.Matches("name=\"datum0\" value=\"f\" checked", page2);
        Assert.Matches("name=\"zweck0\" value=\"f\" checked", page2);
        Assert.Contains("Noch nicht gespeichert", page2);                                      // the file's purpose is a choice that is not stored yet, said so
        Assert.DoesNotContain("immer als", page2);
    }

    [Fact]
    public async Task A_decision_for_new_reaches_the_apply_and_one_for_the_same_names_the_booking_only_when_who_comes_from_the_file()
    {
        FinanceApp.SkipIfMissing();
        foreach (var answer in new[] { "new", "same", "same-bank" })
        {
            var (person, _, upload) = await WithADoubleAsync();
            var page = (await GetAsync(person, upload)).Html;
            var form = ("digest", Field(page, "digest"));
            var at = upload + "?back=%2Fsettings&step=dups";
            // going on with a row still open is refused with a word
            var open = await PostAsync(person, at, ("_form", "dups"), form, ("n", "1"), ("from", "0"), ("dec", Field(page, "dec")), ("pick", "next"));
            Assert.Equal(HttpStatusCode.UnprocessableEntity, open.Status);
            Assert.Contains("Entscheide erst alle Doppelten", open.Html);
            // the answer: the tile and, for the same, what is shown; a redirect to the same page with the decision in the address
            List<(string, string)> fields = [("_form", "dups"), form, ("n", "1"), ("from", "0"), ("dec", Field(page, "dec")), ("d0", answer == "new" ? "new" : "same"), ("pick", "next")];
            if (answer == "same-bank") fields.AddRange([("f0", "1"), ("wer0", "b")]);
            var onward = await PostAsync(person, at, [.. fields]);                                  // "Weiter" posts the tiles and, all decided, goes on to Prüfen
            Assert.Equal(HttpStatusCode.SeeOther, onward.Status);
            Assert.Contains("step=dry", onward.Location);
            Assert.Contains("dec=", onward.Location);
            var review = (await GetAsync(person, onward.Location!)).Html;
            var apply = (await PostAsync(person, upload + "?back=%2Fsettings&step=dry", [("_form", "apply"), ("run.0", Field(review, "run.0")), ("digest.0", Field(review, "digest.0")), .. Hidden().Matches(review).Where(m => m.Groups["n"].Value is "keep" or "same").Select(m => (m.Groups["n"].Value, m.Groups["v"].Value))]));
            Assert.Equal(answer == "new" ? 1 : 0, Hidden().Matches(review).Count(m => m.Groups["n"].Value == "keep"));
            Assert.Equal(answer == "same" ? 1 : 0, Hidden().Matches(review).Count(m => m.Groups["n"].Value == "same"));
            if (apply.Status == HttpStatusCode.SeeOther) await EndedAsync(person, apply.Location!);
            Assert.Equal(answer == "new" ? 2 : 1, await app.Db.ScalarAsync<long>("select count(*) from bookings where user_id = $1", None, person.Id));
            // who from the file: the existing booking has the file's name as its merchant and keeps the bank's text
            Assert.Equal(answer == "same" ? 1 : 0, await app.Db.ScalarAsync<long>("select count(*) from bookings b join merchants m on m.id = b.merchant_id where b.user_id = $1 and m.name = 'Laden Nebenan' and b.counterparty = 'Bahnhof Apotheke Beispiel'", None, person.Id));
        }
    }

    [Fact]
    public async Task All_as_the_same_decides_every_open_one_at_once()
    {
        FinanceApp.SkipIfMissing();
        var (person, _, upload) = await WithADoubleAsync();
        var page = (await GetAsync(person, upload)).Html;
        var done = await PostAsync(person, upload + "?back=%2Fsettings&step=dups", ("_form", "dups"), ("digest", Field(page, "digest")), ("n", "1"), ("from", "0"), ("dec", Field(page, "dec")), ("pick", "all:same"));
        Assert.Equal(HttpStatusCode.SeeOther, done.Status);
        var again = (await GetAsync(person, done.Location!)).Html;
        Assert.Contains("Alle entschieden.", again);
        Assert.DoesNotContain("Alle als dieselbe", again);
    }

    [Fact]
    public async Task An_account_in_another_currency_is_proposed_as_not_imported_and_posting_it_takes_none_of_its_rows_in()
    {
        FinanceApp.SkipIfMissing();
        var person = await app.NewPersonAsync("skip" + Guid.NewGuid().ToString("N")[..8]);
        var iban = AccountIds.GermanIban("60070080", "7171717171");
        var account = await person.AccountAsync("Konto Rupiah");
        await app.Db.ExecAsync("update accounts set iban_token = $2, iban_last4 = '7171', currency = 'IDR' where id = $1", None, account, Convert.FromHexString(app.Services.GetRequiredService<IbanToken>().Of(iban)));
        var other = AccountIds.GermanIban("60070080", "8181818181");
        var dry = await person.OkAsync(person.UploadAsync("finanzguru.xlsx", FinanzguruWorkbook.Create(
            FinanzguruWorkbook.Row("12.09.2026", -5m, "Laden Beispiel", "Einkauf", "Lebensmittel", "Supermarkt", "fg-x1", reference: iban, referenceName: "Euro aus der Datei"),
            FinanzguruWorkbook.Row("12.09.2026", -6m, "Laden Beispiel", "Einkauf", "Lebensmittel", "Supermarkt", "fg-x2", reference: other, referenceName: "Tagesgeld"))));
        var upload = "/settings/import/" + dry.GetProperty("id").GetGuid();

        var page = (await GetAsync(person, upload + "?step=accounts&all=1")).Html;
        Assert.Contains("<option value=\"skip\" selected", page);                          // proposed ...
        Assert.Contains("Nicht übernehmen", page);
        Assert.Contains("Vorschlag: nicht übernehmen.", page);

        var posted = await PostAsync(person, upload + "?back=%2Fsettings&step=accounts", ("_form", "accounts"),
            ("key.0", Field(page, "key.0")), ("was.0", Field(page, "was.0")), ("map.0", "skip"), ("key.1", Field(page, "key.1")), ("was.1", Field(page, "was.1")), ("map.1", ""));
        Assert.Equal(HttpStatusCode.SeeOther, posted.Status);
        var review = await EndedAsync(person, upload + "?back=%2Fsettings&step=dry");
        Assert.Contains("wird nicht übernommen", review);
        Assert.Contains("+0", review);
        Assert.Contains("1 Buchungen kommen neu dazu.", review);                                      // the bar counts the other account only
        Assert.Contains("1 übernehmen", review);

        var again = (await GetAsync(person, upload + "?step=accounts&all=1")).Html;           // the choice is kept: still "Nicht übernehmen"
        Assert.Contains("<option value=\"skip\" selected", again);

        var apply = await PostAsync(person, upload + "?back=%2Fsettings&step=dry", ("_form", "apply"),
            ("run.0", Field(review, "run.0")), ("digest.0", Field(review, "digest.0")), ("run.1", Field(review, "run.1")), ("digest.1", Field(review, "digest.1")));
        if (apply.Status == HttpStatusCode.SeeOther) await EndedAsync(person, apply.Location!);
        Assert.Equal(1, await app.Db.ScalarAsync<long>("select count(*) from bookings where user_id = $1", None, person.Id));        // the Tagesgeld row only
        Assert.Equal(0, await app.Db.ScalarAsync<long>("select count(*) from bookings where account_id = $1", None, account));
        Assert.Equal(0, await app.Db.ScalarAsync<long>("select count(*) from import_sources where user_id = $1 and account_id = $2", None, person.Id, account));      // a skip is not remembered
        Assert.Equal(0, await app.Db.ScalarAsync<long>("select count(*) from accounts where user_id = $1 and name = 'Euro aus der Datei'", None, person.Id));       // no account is made for it
    }

    private async Task<(Person Person, Guid Account, string Upload)> WithTheSampleAsync()
    {
        var person = await app.NewPersonAsync("pruef" + Guid.NewGuid().ToString("N")[..8]);
        var account = await person.AccountAsync("Girokonto Beispiel");
        await app.Db.ExecAsync("update accounts set iban_token = $2, iban_last4 = '3000' where id = $1", None, account, Convert.FromHexString(app.Services.GetRequiredService<IbanToken>().Of(FinanzguruWorkbook.SampleIban)));
        var dry = await person.OkAsync(person.UploadAsync("finanzguru.xlsx", FinanzguruWorkbook.Create(FinanzguruWorkbook.Sample)));
        return (person, account, "/settings/import/" + dry.GetProperty("id").GetGuid());
    }

    [Fact]
    public async Task Pruefen_says_what_comes_in_per_account_and_has_the_bar_last_with_no_table_or_day_list()
    {
        FinanceApp.SkipIfMissing();
        var (person, _, upload) = await WithTheSampleAsync();
        var page = (await GetAsync(person, upload)).Html;                                   // found by its IBAN, no doubles: it opens at Prüfen
        Assert.Matches(@"\d+ Buchungen kommen neu dazu\.", page);
        Assert.Contains("Noch ist nichts gespeichert.", page);
        Assert.Contains("<strong>Girokonto Beispiel</strong>", page);                          // the account of Finanzen in bold ...
        Assert.Matches("aus „Girokonto“ · von \\d+, \\d+ schon da · erkannt per IBAN", page);  // ... and under it where it came from and how it was recognised
        Assert.Matches(@"class=""money in"">\+\d+</span>", page);                              // "+N" at the end
        Assert.DoesNotContain("class=\"day-list", page);                                      // the long day list is gone ...
        Assert.DoesNotContain("<table", page);                                                // ... and so is any table
        var bar = page.IndexOf("class=\"action-bar float-bar foot-bar\"", StringComparison.Ordinal);
        Assert.True(bar > 0, "the bar is on the page");
        Assert.DoesNotContain("<table", page[bar..]);
        Assert.DoesNotContain("class=\"card", page[bar..]);                                   // nothing but the bar comes after it
        var barHtml = page[bar..];
        Assert.Contains("Zurück", barHtml);
        Assert.Matches(@"\d+ übernehmen", barHtml);
        Assert.Single(Regex.Matches(page, "class=\"action-bar float-bar foot-bar\""));
    }

    [Fact]
    public async Task A_balance_that_would_change_the_account_is_a_line_of_its_row_in_the_number_format_of_the_person()
    {
        FinanceApp.SkipIfMissing();
        var (person, _, upload) = await WithTheSampleAsync();
        var page = (await GetAsync(person, upload)).Html;
        Assert.Matches(@"Stand \d{1,3}(\.\d{3})*,\d\d € am \d\d\.\d\d\.\d{4} wird übernommen\.", page);
        Assert.DoesNotMatch(@"\d\.\d\d €", page);
        Assert.DoesNotContain("{reason}", page);
        // the same file again: its balance is there already, so the row has no balance line
        var first = await PostAsync(person, upload + "?back=%2Fsettings&step=dry", [("_form", "apply"), ("run.0", Field(page, "run.0")), ("digest.0", Field(page, "digest.0"))]);
        await EndedAsync(person, first.Location!);
        var again = await person.OkAsync(person.UploadAsync("finanzguru.xlsx", FinanzguruWorkbook.Create(FinanzguruWorkbook.Sample)));
        var second = (await GetAsync(person, "/settings/import/" + again.GetProperty("id").GetGuid())).Html;
        Assert.DoesNotContain("wird übernommen.", second);
        Assert.Contains("Nichts Neues", second);
        Assert.DoesNotMatch(@"\d+ übernehmen", second);
    }

    [Fact]
    public async Task Tapping_an_account_row_shows_its_new_bookings()
    {
        FinanceApp.SkipIfMissing();
        var (person, _, upload) = await WithTheSampleAsync();
        var page = (await GetAsync(person, upload)).Html;
        var link = Regex.Match(page, @"href=""(/settings/import/[0-9a-f-]{36}\?[^""]*run=[^""]*)""").Groups[1].Value;
        Assert.NotEmpty(link);
        var sub = (await GetAsync(person, link)).Html;
        Assert.Contains("Wochenmarkt Beispielstadt", sub);
        Assert.Contains("class=\"day-list", sub);
        Assert.Contains("class=\"action-bar float-bar foot-bar\"", sub);
    }

    [Fact]
    public async Task Every_step_has_the_bar_with_Zurueck_and_its_main_action()
    {
        FinanceApp.SkipIfMissing();
        var (person, _, upload) = await WithADoubleAsync();
        var doubles = (await GetAsync(person, upload)).Html;
        Assert.Single(Regex.Matches(doubles, "class=\"action-bar float-bar foot-bar\""));
        Assert.Contains("Zurück", doubles[doubles.IndexOf("class=\"action-bar float-bar foot-bar\"", StringComparison.Ordinal)..]);
        Assert.Contains("Weiter", doubles[doubles.IndexOf("class=\"action-bar float-bar foot-bar\"", StringComparison.Ordinal)..]);
        var asked = await person.OkAsync(person.UploadAsync("zwei.xlsx", FinanzguruWorkbook.Create(FinanzguruWorkbook.Row("12.09.2026", -1m, "Laden", "Kauf", "Lebensmittel", "Supermarkt", "fg-b1", reference: AccountIds.GermanIban("70080090", "5151515151"), referenceName: "Tagesgeld"))));
        var assign = (await GetAsync(person, "/settings/import/" + asked.GetProperty("id").GetGuid())).Html;
        Assert.Single(Regex.Matches(assign, "class=\"action-bar float-bar foot-bar\""));
        Assert.Contains("Weiter", assign[assign.IndexOf("class=\"action-bar float-bar foot-bar\"", StringComparison.Ordinal)..]);
    }
}
