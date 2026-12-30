using Base.Data;
using System.Globalization;
using System.Net;
using System.Text.RegularExpressions;
using Finance.Start;
using Microsoft.Extensions.DependencyInjection;

namespace Finance.Tests;

/// <summary>The start page B "Banking" as the browser gets it (plans/START-B.md): the empty state, the figures the owning services give, the seven days, the five last bookings, and no link that is a hash route. Invented data only.</summary>
public partial class StartPageTests(FinanceApp app) : IClassFixture<FinanceApp>
{
    private static readonly CancellationToken None = CancellationToken.None;
    private static readonly DateOnly Today = DateOnly.FromDateTime(DateTime.Now);
    private static string Day(int ahead) => Today.AddDays(ahead).ToString("yyyy-MM-dd");

    private async Task<Person> PersonAsync() => await app.NewPersonAsync("start" + Guid.NewGuid().ToString("N")[..8]);

    private static async Task<string> HtmlAsync(Person p)
    {
        var r = await p.RawGetAsync("/", withCookie: true);
        Assert.Equal(HttpStatusCode.OK, r.StatusCode);
        return await r.Content.ReadAsStringAsync(None);
    }

    /// <summary>The page of a person who arranged it before the cards of the draft: the five cards of then.</summary>
    private static async Task OldCardsAsync(Person p) => await p.DoneAsync(p.SendAsync(HttpMethod.Put, "/api/start/layout-setting?key=start.layout", new object[]
    {
        new { id = "w1", kind = "available", width = 2, settings = new { } }, new { id = "w2", kind = "hints", width = 2, settings = new { rows = "5" } },
        new { id = "w3", kind = "month", width = 1, settings = new { } }, new { id = "w4", kind = "upcoming", width = 1, settings = new { rows = "5", days = "7" } },
        new { id = "w5", kind = "recent", width = 2, settings = new { rows = "5" } },
    }));

    [GeneratedRegex("[0-9]\\s*€")]
    private static partial Regex ShownAmount();

    [GeneratedRegex("href=\"/bookings/[0-9a-f]{8}-")]
    private static partial Regex BookingLink();

    [GeneratedRegex("href=\"#")]
    private static partial Regex HashLink();

    [Fact]
    public async Task A_person_without_accounts_sees_the_empty_state_with_its_two_links_and_nothing_else()
    {
        FinanceApp.SkipIfMissing();
        var html = await HtmlAsync(await PersonAsync());
        Assert.Contains("href=\"/accounts/new\"", html);
        Assert.Contains("href=\"/settings/import\"", html);
        Assert.DoesNotContain("hero2", html);
        Assert.DoesNotContain("class=\"trio", html);
        Assert.DoesNotContain("Letzte Buchungen", html);
    }

    [Fact]
    public async Task The_hero_is_the_available_figure_the_next_card_keeps_seven_days_and_the_last_card_holds_the_five_newest_rows_a_pending_one_included()
    {
        FinanceApp.SkipIfMissing();
        var p = await PersonAsync();
        await OldCardsAsync(p);
        var account = await p.AccountAsync("Giro Start");
        await p.OkAsync(p.Post($"/api/accounts/{account}/balances", new { amount = 1234.56m, currency = "EUR", asOf = Day(0) }));
        for (var i = 0; i < 7; i++) await p.BookingAsync(account, Day(-i), -(10 + i), $"Laden{i} Beispiel");
        var pending = await p.BookingAsync(account, Day(0), -7m, "Vorgemerkt Beispiel");
        await app.Db.ExecAsync("update bookings set status = 'pending' where id = any($1)", None, new[] { pending });
        var future = await p.BookingAsync(account, Day(0), -8m, "Zukunft Beispiel");
        await app.Db.ExecAsync("update bookings set booking_day = $2 where id = $1", None, future, Today.AddDays(2));
        await p.OkAsync(p.Post("/api/contracts", new { name = "Vertrag Drei", amount = 9.99m, currency = "EUR", cycle = "monthly", anchorOn = Day(3) }));
        await p.OkAsync(p.Post("/api/contracts", new { name = "Vertrag Zehn", amount = 5m, currency = "EUR", cycle = "monthly", anchorOn = Day(10) }));

        var html = await HtmlAsync(p);
        var answer = await app.Services.GetRequiredService<StartService>().AnswerAsync(p.Id, None);
        var german = new NumberFormatInfo { NumberGroupSeparator = ".", NumberDecimalSeparator = "," };
        Assert.Contains(decimal.Parse(answer.Available!.Now, CultureInfo.InvariantCulture).ToString("#,##0.00", german), html);

        var last = html.IndexOf("Letzte Buchungen", StringComparison.Ordinal);
        Assert.True(last > 0);
        var (before, after) = (html[..last], html[last..]);
        Assert.Contains("Vertrag Drei", before);
        Assert.DoesNotContain("Vertrag Zehn", html);
        Assert.Equal(5, BookingLink().Matches(after).Count);
        // a pending payment of today has happened: it is the newest of the last bookings, not something coming (DECISIONS)
        Assert.Contains("Vorgemerkt Beispiel", after);
        Assert.DoesNotContain("Vorgemerkt Beispiel", before);
        var at = Enumerable.Range(0, 7).Select(i => after.IndexOf($"Laden{i} Beispiel", StringComparison.Ordinal)).ToArray();
        Assert.All(at.Take(4), x => Assert.True(x > 0));
        Assert.Equal(at.Take(4).Order(), at.Take(4));
        Assert.All(at.Skip(4), x => Assert.Equal(-1, x));
        Assert.DoesNotContain("Zukunft Beispiel", after);
    }

    [Fact]
    public async Task The_line_under_the_available_figure_has_one_dot_between_its_parts()
    {
        FinanceApp.SkipIfMissing();
        var p = await PersonAsync();
        await OldCardsAsync(p);
        var account = await p.AccountAsync("Giro Zeile");
        await p.OkAsync(p.Post($"/api/accounts/{account}/balances", new { amount = 100m, currency = "EUR", asOf = Day(0) }));
        var html = WebUtility.HtmlDecode(await HtmlAsync(p));
        var from = html.IndexOf("Bis Monatsende", StringComparison.Ordinal);
        var line = html[from..html.IndexOf("Ausblick", from, StringComparison.Ordinal)];
        Assert.Contains("Vermögen", line);
        Assert.Equal(2, line.Count(c => c == '·'));      // end of month · wealth · outlook
    }

    [Fact]
    public async Task No_link_of_the_page_starts_with_a_hash_not_even_a_hint()
    {
        FinanceApp.SkipIfMissing();
        var p = await PersonAsync();
        var account = await p.AccountAsync("Giro Hash");
        await p.OkAsync(p.Post($"/api/accounts/{account}/balances", new { amount = 50m, currency = "EUR", asOf = Day(0) }));
        var food = (await p.OkAsync(p.Get("/api/categories"))).GetProperty("items").EnumerateArray().Single(c => c.GetProperty("key").GetString() == "food").GetProperty("id").GetGuid();
        await p.OkAsync(p.Post("/api/budgets", new { name = "Essen Hash", amount = 100m, currency = "EUR", period = "monthly", carry = "off", categories = new[] { new { id = food, includeChildren = true } } }));
        var booking = await p.BookingAsync(account, Day(0), -120m, "Markt Beispiel");
        await p.OkAsync(p.Put($"/api/bookings/{booking}/category", new { categoryId = food }));
        var html = await HtmlAsync(p);
        Assert.Contains("Essen Hash", html);
        var main = html[html.IndexOf("<main", StringComparison.Ordinal)..];
        Assert.Empty(HashLink().Matches(main));
    }

    /// <summary>A person with something to show on every card: a balance, a budget nearly used up, a payment of the month before.</summary>
    private async Task<Person> FilledAsync()
    {
        var p = await PersonAsync();
        var account = await p.AccountAsync("Giro Voll");
        await p.OkAsync(p.Post($"/api/accounts/{account}/balances", new { amount = 7654.32m, currency = "EUR", asOf = Day(0) }));
        var food = (await p.OkAsync(p.Get("/api/categories"))).GetProperty("items").EnumerateArray().Single(c => c.GetProperty("key").GetString() == "food").GetProperty("id").GetGuid();
        await p.OkAsync(p.Post("/api/budgets", new { name = "Essen Voll", amount = 143m, currency = "EUR", period = "monthly", carry = "off", categories = new[] { new { id = food, includeChildren = true } } }));
        foreach (var (day, amount) in new[] { (Day(0), -123.45m), (Day(-40), -67.89m), (Day(-40), 2345.67m) })
        {
            var booking = await p.BookingAsync(account, day, amount, "Markt Beispiel");
            if (amount < 0) await p.OkAsync(p.Put($"/api/bookings/{booking}/category", new { categoryId = food }));
        }
        await p.OkAsync(p.Post("/api/contracts", new { name = "Vertrag Voll", amount = 9.99m, currency = "EUR", cycle = "monthly", anchorOn = Day(3), accountId = account }));
        return p;
    }

    [Fact]
    public async Task A_new_person_sees_the_page_of_the_draft_in_at_most_ten_trips()
    {
        FinanceApp.SkipIfMissing();
        var p = await FilledAsync();
        var response = await p.RawGetAsync("/", withCookie: true);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var html = WebUtility.HtmlDecode(await response.Content.ReadAsStringAsync(None));
        foreach (var words in new[] { "Vermögen", "Einnahmen", "Ausgaben", "Übrig", "Wichtig", "Essen Voll fast aufgebraucht", "Alle Budgets", "Ausgaben nach Kategorie", "Einnahmen und Ausgaben", "Vermögen, 12 Monate", "Beträge verbergen", "Anpassen" })
            Assert.Contains(words, html);
        Assert.DoesNotContain("Letzte Buchungen", html);
        var counts = response.Headers.GetValues("X-Base-Counts").Single();
        var trips = PageBudgetTests.TripsOf(counts);
        Assert.True(trips <= 10, $"/ made {trips} trips to the database: {counts}");
    }

    [Fact]
    public async Task A_person_who_changed_the_old_page_keeps_their_cards()
    {
        FinanceApp.SkipIfMissing();
        var p = await FilledAsync();
        await OldCardsAsync(p);
        var html = WebUtility.HtmlDecode(await HtmlAsync(p));
        Assert.Contains("Letzte Buchungen", html);
        Assert.DoesNotContain("Ausgaben nach Kategorie", html);
        await p.OkAsync(p.Post("/api/start/layout", new { @do = "reset" }));
        Assert.Contains("Ausgaben nach Kategorie", WebUtility.HtmlDecode(await HtmlAsync(p)));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task With_the_amounts_hidden_no_amount_is_in_the_page(bool oldCards)
    {
        FinanceApp.SkipIfMissing();
        var p = await FilledAsync();
        if (oldCards) await OldCardsAsync(p);
        var shown = WebUtility.HtmlDecode(await HtmlAsync(p));
        Assert.Matches(ShownAmount(), shown);
        var response = await p.RawGetAsync("/", "fin_hide=1");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var html = WebUtility.HtmlDecode(await response.Content.ReadAsStringAsync(None));
        // the ids in the addresses are random and may hold any four figures: they are no amount
        var main = System.Text.RegularExpressions.Regex.Replace(html[html.IndexOf("<main", StringComparison.Ordinal)..], "[0-9a-f]{8}-?[0-9a-f]{4}-?[0-9a-f]{4}-?[0-9a-f]{4}-?[0-9a-f]{12}", "id");
        Assert.Contains("•••• €", main);
        Assert.DoesNotMatch(ShownAmount(), main);
        foreach (var amount in new[] { "7654", "7.654", "7,654", "123,45", "123.45", "2.345", "2345", "67,89", "67.89", "9,99", "9.99" }) Assert.DoesNotContain(amount, main);
        Assert.Contains("Beträge zeigen", html);
    }
}
