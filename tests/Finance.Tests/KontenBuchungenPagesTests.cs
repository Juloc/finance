using System.Net;
using System.Text.RegularExpressions;
using Base.Data;

namespace Finance.Tests;

/// <summary>
/// The pages of Konten and Buchungen as the browser gets them (M1): the HTML the server writes, with no script. A list comes in whole days with a cursor link in its address, a form is a post that ends in a redirect or comes back with
/// its wrong fields, a person with a share sees what the share allows and a stranger finds nothing. The rules under the pages are held by the tests of the services; this holds what only a page can get wrong.
/// </summary>
public partial class KontenBuchungenPagesTests(FinanceApp app) : IClassFixture<FinanceApp>
{
    private static readonly CancellationToken None = CancellationToken.None;

    [GeneratedRegex(@"href=""(/accounts/[0-9a-f-]+\?[^""]*after=[^""]+|/bookings\?[^""]*after=[^""]+)""")]
    private static partial Regex Earlier();

    [GeneratedRegex(@"href=""(/accounts/[0-9a-f-]+\?[^""]*before=[^""]+|/bookings\?[^""]*before=[^""]+)""")]
    private static partial Regex Later();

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

    /// <summary>The text of the sum on top of Konten, without its tags.</summary>
    private static string SumOf(string html) => Regex.Replace(Regex.Match(html, @"data-swap=""sum"">(.*?)</div></div>", RegexOptions.Singleline).Groups[1].Value, "<[^>]+>", " ").Replace('\u00a0', ' ').Replace("&#160;", " ").Trim();

    [Fact]
    public async Task Konten_shows_a_card_per_account_the_sum_per_currency_and_the_hidden_accounts_apart()
    {
        FinanceApp.SkipIfMissing();
        var p = await app.NewPersonAsync("konten" + Guid.NewGuid().ToString("N")[..6]);
        var giro = await p.AccountAsync("Girokonto Seite", "EUR");
        var franc = await p.AccountAsync("Franken Seite", "CHF");
        var bare = await p.AccountAsync("Leeres Seite", "EUR");
        await p.OkAsync(p.Post($"/api/accounts/{giro}/balances", new { amount = 100.5m, currency = "EUR", asOf = "2026-11-10" }));
        await p.OkAsync(p.Post($"/api/accounts/{franc}/balances", new { amount = 7m, currency = "CHF", asOf = "2026-11-10" }));
        var (status, html) = await GetAsync(p, "/accounts");
        Assert.Equal(HttpStatusCode.OK, status);
        Assert.Equal(3, Regex.Matches(html, @"<section class=""ak-card").Count);
        Assert.Contains($"href=\"/accounts/{giro}#today\"", html);                  // a tap on a card leads to the bookings of the account
        Assert.Contains($"href=\"/accounts/{bare}/balance\"", html);                // an account without a figure offers the way to enter one
        Assert.Contains("100,50", SumOf(html));                                      // the currencies stand beside each other and are never added
        Assert.Contains("7,00", SumOf(html));
        Assert.DoesNotContain("107,50", html);
        // a currency with nothing in it is left out as long as another one holds something
        var empty = await p.AccountAsync("Rupien Seite", "IDR");
        await p.OkAsync(p.Post($"/api/accounts/{empty}/balances", new { amount = 0m, currency = "IDR", asOf = "2026-11-10" }));
        Assert.DoesNotContain("0,00", SumOf((await GetAsync(p, "/accounts")).Html).Replace("100,50", ""));
        await PostAsync(p, "/accounts", ("do", "hide"), ("id", empty.ToString()));
        // hiding goes through the page's own form and ends in a redirect; the account then stands apart, without a card, and counts in no sum
        var hidden = await PostAsync(p, "/accounts", ("do", "hide"), ("id", franc.ToString()));
        Assert.Equal(HttpStatusCode.SeeOther, hidden.Status);
        var (_, after) = await GetAsync(p, "/accounts");
        Assert.Contains("Franken Seite", after);
        Assert.Contains("id=\"hidden\"", after);
        Assert.Equal(2, Regex.Matches(after, @"<section class=""ak-card").Count);
        Assert.DoesNotContain("7,00", SumOf(after));
    }

    [Fact]
    public async Task The_sum_of_Konten_counts_booked_and_noted_of_the_accounts_with_a_check_mark_and_the_net_worth_stays()
    {
        FinanceApp.SkipIfMissing();
        var p = await app.NewPersonAsync("summe" + Guid.NewGuid().ToString("N")[..6]);
        var giro = await p.AccountAsync("Girokonto Summe", "EUR");
        var other = await p.AccountAsync("Zweites Summe", "EUR");
        await p.OkAsync(p.Post($"/api/accounts/{giro}/balances", new { amount = 100m, currency = "EUR", asOf = "2026-11-10" }));
        await p.OkAsync(p.Post($"/api/accounts/{other}/balances", new { amount = 40m, currency = "EUR", asOf = "2026-11-10" }));
        var noted = await p.BookingAsync(giro, "2026-11-10", -14.25m, "Vorgemerkt Summe");
        await app.Db.ExecAsync("update bookings set status = 'pending', booking_day = $2 where id = $1", None, noted, DateOnly.FromDateTime(DateTime.Today));
        var sum = SumOf((await GetAsync(p, "/accounts")).Html);
        Assert.Contains("140,00", sum);                                               // what the bank has booked, large
        Assert.Contains("125,75", sum);                                               // what is left after the noted booking
        Assert.Contains("14,25", sum);
        async Task<string> Worth() => (await p.OkAsync(p.Get("/api/wealth?currency=EUR"))).GetRawText();
        var worth = await Worth();
        // the check mark of a card takes the account out of the sum, and only out of it
        Assert.Equal(HttpStatusCode.SeeOther, (await PostAsync(p, "/accounts", ("do", "count"), ("id", giro.ToString()), ("done", "false"))).Status);
        var (_, html) = await GetAsync(p, "/accounts");
        Assert.Contains("40,00", SumOf(html));
        Assert.DoesNotContain("14,25", SumOf(html));
        Assert.Contains("85,75", html);                                               // the card itself keeps its figure
        Assert.Equal(worth, await Worth());
        Assert.Equal(HttpStatusCode.SeeOther, (await PostAsync(p, "/accounts", ("do", "count"), ("id", giro.ToString()), ("done", "true"))).Status);
        Assert.Contains("140,00", SumOf((await GetAsync(p, "/accounts")).Html));
        // somebody else's account is not found
        var stranger = await app.NewPersonAsync("fremd" + Guid.NewGuid().ToString("N")[..6]);
        Assert.Equal(HttpStatusCode.NotFound, (await stranger.Post($"/api/accounts/{giro}/uncount")).Status);
        Assert.True(await app.Db.ScalarAsync<bool>("select in_sum from accounts where id = $1", None, giro));
    }

    [Theory]
    [InlineData("current", true)]
    [InlineData("credit_card", true)]
    [InlineData("cash", true)]
    [InlineData("wallet", true)]
    [InlineData("savings", false)]
    [InlineData("loan", false)]
    [InlineData("depot", false)]
    public async Task A_new_account_starts_in_the_sum_when_its_money_is_for_every_day(string kind, bool counts)
    {
        FinanceApp.SkipIfMissing();
        var p = await app.NewPersonAsync("start" + Guid.NewGuid().ToString("N")[..6]);
        var made = await PostAsync(p, "/accounts/new", ("name", "Start Summe"), ("kind", kind), ("currency", "EUR"), ("inNetWorth", "on"));
        Assert.Equal(HttpStatusCode.SeeOther, made.Status);
        Assert.Equal(counts, await app.Db.ScalarAsync<bool>("select in_sum from accounts where user_id = $1", None, p.Id));
    }

    [Fact]
    public async Task A_new_account_comes_from_its_form_and_a_wrong_field_comes_back_with_its_words_and_what_was_typed()
    {
        FinanceApp.SkipIfMissing();
        var p = await app.NewPersonAsync("form" + Guid.NewGuid().ToString("N")[..6]);
        var wrong = await PostAsync(p, "/accounts/new", ("name", ""), ("kind", "current"), ("currency", "XX"), ("inNetWorth", "on"));
        Assert.Equal(HttpStatusCode.UnprocessableEntity, wrong.Status);
        Assert.Contains("f-name-error", wrong.Html);
        var made = await PostAsync(p, "/accounts/new", ("name", "Von Hand Seite"), ("kind", "wallet"), ("currency", "EUR"), ("inNetWorth", "on"));
        Assert.Equal(HttpStatusCode.SeeOther, made.Status);
        Assert.Contains("Von Hand Seite", (await GetAsync(p, "/accounts")).Html);
    }

    [Fact]
    public async Task Buchungen_comes_in_whole_days_with_a_link_to_the_earlier_days_and_the_part_answers_the_same_days()
    {
        FinanceApp.SkipIfMissing();
        var p = await app.NewPersonAsync("liste" + Guid.NewGuid().ToString("N")[..6]);
        var account = await p.AccountAsync("Liste Seite");
        for (var d = 0; d < 45; d++) await p.BookingAsync(account, DateOnly.FromDateTime(DateTime.Today.AddDays(-d - 1)).ToString("yyyy-MM-dd"), -1m - d, "Laden " + d);
        var (status, first) = await GetAsync(p, $"/accounts/{account}");
        Assert.Equal(HttpStatusCode.OK, status);
        var rows = Regex.Matches(first, @"class=""day-item").Count;
        Assert.InRange(rows, 30, 40);                                                 // a page holds at most forty rows and ends at the end of a day
        var link = Earlier().Match(first);
        Assert.True(link.Success, "no link to the earlier days");
        var next = System.Net.WebUtility.HtmlDecode(link.Groups[1].Value);
        var (_, second) = await GetAsync(p, next);
        Assert.Contains("Laden 44", second);                                          // the oldest day is on the second page
        Assert.DoesNotContain("Laden 0<", second);
        // and the way back to the later ones is followed, not only seen: it leads to the page above, whose newest day is the first page's
        var back = Later().Match(second);
        Assert.True(back.Success, "no link to the later days");
        var (backStatus, above) = await GetAsync(p, System.Net.WebUtility.HtmlDecode(back.Groups[1].Value));
        Assert.Equal(HttpStatusCode.OK, backStatus);
        Assert.Contains("Laden 0<", above);
        Assert.DoesNotContain("Laden 44", above);
        var cursor = System.Web.HttpUtility.ParseQueryString(new Uri("http://x" + next).Query)["after"]!;
        var (partStatus, part) = await GetAsync(p, "/bookings/days?after=" + Uri.EscapeDataString(cursor) + "&accountId=" + account);
        Assert.Equal(HttpStatusCode.OK, partStatus);
        Assert.Contains("day-fragment", part);
    }

    [Fact]
    public async Task The_search_the_selection_and_a_booking_by_hand_work_without_script()
    {
        FinanceApp.SkipIfMissing();
        var p = await app.NewPersonAsync("suche" + Guid.NewGuid().ToString("N")[..6]);
        var account = await p.AccountAsync("Suche Seite");
        var bread = await p.BookingAsync(account, "2026-11-10", -3.4m, "Bäckerei Seite");
        await p.BookingAsync(account, "2026-11-11", -80m, "Tankstelle Seite");
        var found = (await GetAsync(p, "/bookings?q=B%C3%A4ckerei")).Html;
        Assert.Contains("Bäckerei Seite", found);
        Assert.DoesNotContain("Tankstelle Seite", found);
        Assert.Contains("class=\"chip-x\"", (await GetAsync(p, "/bookings?direction=out")).Html);   // an active filter is a chip with its way out
        // the selection posts the chosen rows to the page that acts; ignoring is done there and ends on the list
        var ignored = await PostAsync(p, "/bookings/bulk?back=%2Fbookings", ("do", "ignore"), ("ids", bread.ToString()));
        Assert.Equal(HttpStatusCode.OK, ignored.Status);
        Assert.Contains("1 geändert, 0 behalten, 0 nicht möglich", ignored.Html);                    // the answer says what happened
        Assert.True(await app.Db.ScalarAsync<bool>("select is_ignored from bookings where id = $1", None, bread));
        // nothing chosen is said, not done; a deletion asks first
        var none = await PostAsync(p, "/bookings/bulk", ("do", "ignore"));
        Assert.Equal(HttpStatusCode.SeeOther, none.Status);
        Assert.Equal("/bookings", none.Location);
        var ask = await PostAsync(p, "/bookings/bulk", ("do", "delete"), ("ids", bread.ToString()));
        Assert.Equal(HttpStatusCode.OK, ask.Status);
        Assert.Contains("name=\"confirm\" value=\"1\"", ask.Html);                                   // the question posts the same ids again with confirm=1
        // a booking by hand: a day in the future is refused at its field, a good one is made
        var future = await PostAsync(p, "/bookings/new", ("accountId", account.ToString()), ("day", "2999-01-01"), ("amount", "-5,00"), ("counterparty", "Zukunft"));
        Assert.Equal(HttpStatusCode.UnprocessableEntity, future.Status);
        Assert.Contains("f-day-error", future.Html);
        // a day ahead that can be planned is offered as a planned payment with what was typed, and "Einplanen" stores it as one: no booking is made
        (string, string)[] ahead = [("accountId", account.ToString()), ("day", DateTime.Now.AddDays(20).ToString("yyyy-MM-dd")), ("amount", "-5,00"), ("counterparty", "Zukunft")];
        var offer = await PostAsync(p, "/bookings/new", ahead);
        Assert.Equal(HttpStatusCode.OK, offer.Status);
        Assert.Contains("value=\"Zukunft\"", offer.Html);
        Assert.Equal(0L, await app.Db.ScalarAsync<long>("select count(*) from planned_payments where user_id = $1", None, p.Id));
        Assert.Equal(HttpStatusCode.SeeOther, (await PostAsync(p, "/bookings/new", [.. ahead, ("do", "plan")])).Status);
        Assert.Equal(("expense", 5m), (await app.Db.QueryAsync("select direction, amount from planned_payments where user_id = $1", r => (r.GetString(0), r.GetDecimal(1)), None, p.Id)).Single());
        Assert.Equal(0L, await app.Db.ScalarAsync<long>("select count(*) from bookings where user_id = $1 and counterparty = 'Zukunft'", None, p.Id));
        var made = await PostAsync(p, "/bookings/new", ("accountId", account.ToString()), ("day", "2026-11-12"), ("amount", "-5,25"), ("counterparty", "Per Formular"));
        Assert.Equal(HttpStatusCode.SeeOther, made.Status);
        Assert.Equal(-5.25m, await app.Db.ScalarAsync<decimal>("select amount from bookings where user_id = $1 and counterparty = 'Per Formular'", None, p.Id));
    }

    [Fact]
    public async Task Buchungen_answers_with_a_booking_whose_bank_text_is_long_and_odd()
    {
        FinanceApp.SkipIfMissing();
        var p = await app.NewPersonAsync("lang" + Guid.NewGuid().ToString("N")[..6]);
        var account = await p.AccountAsync("Lange Seite");
        var id = await p.BookingAsync(account, "2026-11-10", -3.4m, "Lange Bank");
        await app.Db.ExecAsync("update bookings set counterparty = $2, purpose = $2 where id = $1", None, id, string.Concat(Enumerable.Repeat("- ( pendin ", 400)) + "Ende Lang");
        var list = await GetAsync(p, "/bookings");
        Assert.Equal(HttpStatusCode.OK, list.Status);
        Assert.Contains("Ende Lang", list.Html);
        Assert.Equal(HttpStatusCode.OK, (await GetAsync(p, "/bookings/" + id)).Status);
    }

    [Fact]
    public async Task The_page_of_a_booking_saves_its_note_and_a_person_with_a_share_sees_the_shared_list_while_a_stranger_finds_nothing()
    {
        FinanceApp.SkipIfMissing();
        var w = await ShareWorld.MakeAsync(app);
        var (status, html) = await GetAsync(w.Owner, $"/bookings/{w.Booking}");
        Assert.Equal(HttpStatusCode.OK, status);
        var saved = await PostAsync(w.Owner, $"/bookings/{w.Booking}/edit", ("note", "Mit Notiz Seite"), ("shared", "0"));
        Assert.Equal(HttpStatusCode.SeeOther, saved.Status);
        Assert.Equal($"/bookings/{w.Booking}", saved.Location);       // saving the form returns to the overview
        Assert.Equal("Mit Notiz Seite", await app.Db.ScalarAsync<string>("select note from bookings where id = $1", None, w.Booking));
        // the editor sees the shared account's rows through the shared view, and the owner's other account is not found for her
        Assert.Equal(HttpStatusCode.OK, (await GetAsync(w.Editor, $"/accounts/{w.Shared}")).Status);
        Assert.Equal(HttpStatusCode.NotFound, (await GetAsync(w.Editor, $"/accounts/{w.Private}")).Status);
        Assert.Equal(HttpStatusCode.NotFound, (await GetAsync(w.Stranger, $"/accounts/{w.Shared}")).Status);
        Assert.Equal(HttpStatusCode.NotFound, (await GetAsync(w.Stranger, $"/bookings/{w.Booking}")).Status);
        Assert.Equal(HttpStatusCode.OK, (await GetAsync(w.Viewer, $"/bookings/{w.Booking}")).Status);
    }

    [Fact]
    public async Task A_person_with_a_share_follows_Earlier_and_Later_through_a_list_of_more_than_one_page()
    {
        FinanceApp.SkipIfMissing();
        var w = await ShareWorld.MakeAsync(app);
        for (var d = 0; d < 45; d++) await w.Owner.BookingAsync(w.Shared, DateOnly.FromDateTime(DateTime.Today.AddDays(-d - 20)).ToString("yyyy-MM-dd"), -1m - d, "Gemeinsam " + d);
        foreach (var guest in w.Guests)
        {
            var (_, first) = await GetAsync(guest, $"/accounts/{w.Shared}");
            var older = Earlier().Match(first);
            Assert.True(older.Success, "no link to the earlier days for the guest");
            var (secondStatus, second) = await GetAsync(guest, System.Net.WebUtility.HtmlDecode(older.Groups[1].Value));
            Assert.Equal(HttpStatusCode.OK, secondStatus);
            var later = Later().Match(second);
            Assert.True(later.Success, "no link to the later days for the guest");
            var (laterStatus, above) = await GetAsync(guest, System.Net.WebUtility.HtmlDecode(later.Groups[1].Value));
            Assert.Equal(HttpStatusCode.OK, laterStatus);
            Assert.Contains("Gemeinsam 0<", above);
        }
    }

    [GeneratedRegex(@"href=""(/accounts\?after=[^""]+)""")]
    private static partial Regex MoreAccounts();

    [Fact]
    public async Task Konten_shows_fifty_accounts_and_leads_to_the_next_ones_with_a_plain_link_while_the_sum_covers_all()
    {
        FinanceApp.SkipIfMissing();
        var p = await app.NewPersonAsync("seiten" + Guid.NewGuid().ToString("N")[..6]);
        await p.AccountAsync("Konto 100");
        await app.Db.ExecAsync("insert into accounts (id, user_id, group_id, kind, name, currency, source, created_at, updated_at) select gen_random_uuid(), user_id, group_id, kind, 'Konto ' || g, currency, source, created_at, updated_at from accounts, generate_series(101, 159) g where user_id = $1", None, p.Id);
        await app.Db.ExecAsync("insert into balances (id, user_id, account_id, amount, currency, type, source, as_of, captured_at) select gen_random_uuid(), user_id, id, 1, 'EUR', 'manual', 'manual', '2026-11-10', now() from accounts where user_id = $1", None, p.Id);
        var (status, first) = await GetAsync(p, "/accounts");
        Assert.Equal(HttpStatusCode.OK, status);
        Assert.Contains("60,00", SumOf(first));                                            // all of them, also those on the next page
        var more = MoreAccounts().Match(first);
        Assert.True(more.Success, "no link to the next accounts");
        var (_, second) = await GetAsync(p, System.Net.WebUtility.HtmlDecode(more.Groups[1].Value));
        Assert.DoesNotContain("data-swap=\"sum\"", second);
        Assert.Equal(60, Regex.Matches(first + second, @"class=""ak-name""[^>]*>Konto 1\d\d").Select(m => m.Value[^9..]).Distinct().Count());   // every account once
        // an account's form does not depend on the page of the list it stands on
        var last = await app.Db.ScalarAsync<Guid>("select id from accounts where user_id = $1 and name = 'Konto 159'", None, p.Id);
        Assert.Equal(HttpStatusCode.OK, (await GetAsync(p, $"/accounts/{last}/edit")).Status);
    }
}
