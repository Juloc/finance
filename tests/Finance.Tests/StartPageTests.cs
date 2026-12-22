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
}
