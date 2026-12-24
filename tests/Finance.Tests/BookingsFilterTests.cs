using System.Net;
using System.Text.RegularExpressions;
using Base.Data;
using Finance.Expected;

namespace Finance.Tests;

/// <summary>
/// The filter of Buchungen as the browser gets it, without script: every choice is a link to the dialog with that choice made, the number on its key is the number of bookings the list then has, the sum leaves out transfers, and the key leads to
/// the list with the address the list reads.
/// </summary>
public class BookingsFilterTests(FinanceApp app) : IClassFixture<FinanceApp>
{
    private static readonly CancellationToken None = CancellationToken.None;
    private static readonly DateOnly Today = DateOnly.FromDateTime(DateTime.Today), Month = new(Today.Year, Today.Month, 1);

    private static string Iso(DateOnly d) => d.ToString("yyyy-MM-dd");

    private static async Task<(HttpStatusCode Status, string Html, string? Location)> GetAsync(Person p, string url)
    {
        var r = await p.RawGetAsync(url, withCookie: true);
        return (r.StatusCode, WebUtility.HtmlDecode(await r.Content.ReadAsStringAsync(None)), r.Headers.Location?.OriginalString);
    }

    private static async Task<string> FilterAsync(Person p, string query = "")
    {
        var (status, html, _) = await GetAsync(p, "/bookings/filter" + query);
        Assert.Equal(HttpStatusCode.OK, status);
        return html;
    }

    /// <summary>The number on the key of the dialog; none is "Nichts gefunden".</summary>
    private static int Count(string html) => Regex.Match(html, @"(\d+) zeigen") is { Success: true } m ? int.Parse(m.Groups[1].Value) : html.Contains("Nichts gefunden", StringComparison.Ordinal) ? 0 : throw new InvalidOperationException("no key");

    private static string Sum(string html) => Regex.Replace(Regex.Match(html, @"<p class=""bf-sum"">(.*?)</p>", RegexOptions.Singleline).Groups[1].Value, "<[^>]+>", "").Replace('\u00a0', ' ').Trim();

    private static async Task<int> ListedAsync(Person p, string query) => (await p.OkAsync(p.Get("/api/bookings?limit=200" + query))).GetProperty("items").GetArrayLength();

    /// <summary>The link of a choice: the address behind the words.</summary>
    private static string LinkOf(string html, string words) => Regex.Matches(html, @"<a [^>]*?href=""(/bookings/filter[^""]*)""[^>]*>((?:(?!</a>).)*)</a>", RegexOptions.Singleline)
        .First(m => Regex.Replace(m.Groups[2].Value, "<[^>]+>", " ").Contains(words, StringComparison.Ordinal)).Groups[1].Value;

    private static string MonthLink(string html, DateOnly month) =>
        Regex.Matches(html, @"href=""(/bookings/filter[^""]*)"" title=""([^""]*)""").Select(m => (Href: m.Groups[1].Value, Title: m.Groups[2].Value)).Reverse().ToList()[12 - ((Today.Year - month.Year) * 12 + Today.Month - month.Month)].Href;

    private async Task<(Person P, Guid Giro, Guid Card, Guid Food)> SampleAsync()
    {
        var p = await app.NewPersonAsync("filter" + Guid.NewGuid().ToString("N")[..6]);
        var (giro, card) = (await p.AccountAsync("Girokonto Filter", "EUR"), await p.AccountAsync("Kreditkarte Filter", "EUR"));
        await p.OkAsync(p.Get("/api/categories"));                       // a person's own categories are made when they are first read
        var food = await app.Db.ScalarAsync<Guid>("select id from categories where user_id = $1 and parent_id is null order by sort, name limit 1", None, p.Id);
        await p.BookingAsync(giro, Iso(Month), -12.50m, "Markt Beispiel");
        await p.BookingAsync(giro, Iso(Month.AddMonths(-1)), -80m, "Laden Beispiel");
        await p.BookingAsync(giro, Iso(Month.AddMonths(-2)), 2000m, "Lohn Beispiel");
        await p.BookingAsync(card, Iso(Month.AddMonths(-1).AddDays(3)), -30m, "Kino Beispiel");
        var moved = await p.BookingAsync(giro, Iso(Month.AddMonths(-1).AddDays(4)), -500m, "Umbuchung Beispiel");
        await app.Db.ExecAsync("update bookings set category_id = null, category_source = null where user_id = $1", None, p.Id);
        await app.Db.ExecAsync("update bookings set is_transfer = true, transfer_source = 'manual' where id = $1", None, moved);
        await app.Db.ExecAsync("update bookings set category_id = $2, category_source = 'manual' where user_id = $1 and counterparty = 'Markt Beispiel'", None, p.Id, food);
        return (p, giro, card, food);
    }

    [Fact]
    public async Task The_number_is_the_lists_own_and_the_sum_leaves_out_transfers()
    {
        FinanceApp.SkipIfMissing();
        var (p, giro, card, food) = await SampleAsync();
        var plain = await FilterAsync(p);
        Assert.Equal(5, Count(plain));
        Assert.Equal("Summe +1.877,50 €", Sum(plain));                    // 2000 - 12.50 - 80 - 30; the transfer is shown and counted, and in no sum
        foreach (var query in new[] { $"&accountId={giro}", $"&accountIds={giro},{card}", $"&categoryIds={food}", "&uncategorised=1", "&direction=out", "&transfers=1", "&min=30", "&max=30", "&noTransfers=1", "&withContract=1", "&min=12.5&max=80", $"&from={Iso(Month.AddMonths(-1))}&to={Iso(Month.AddDays(-1))}", "&q=kino" })
            Assert.Equal((query, await ListedAsync(p, query)), (query, Count(await FilterAsync(p, "?" + query[1..]))));
        Assert.Equal(4, Count(await FilterAsync(p, "?min=30")));           // the amount is meant without its sign, and the end of a span belongs to it
        Assert.Equal(2, Count(await FilterAsync(p, "?max=30")));
        Assert.Equal("Summe −500 €", Sum(await FilterAsync(p, "?transfers=1")));
        Assert.Equal(0, Count(await FilterAsync(p, "?q=gibtesnicht")));
    }

    [Fact]
    public async Task A_payment_the_bank_has_only_noted_and_one_of_a_day_to_come_are_in_the_number()
    {
        FinanceApp.SkipIfMissing();
        var (p, giro, _, _) = await SampleAsync();
        var (noted, coming) = (await p.BookingAsync(giro, Iso(Today), -7m, "Vorgemerkt Beispiel"), await p.BookingAsync(giro, Iso(Today), -9m, "Kommend Beispiel"));
        await app.Db.ExecAsync("update bookings set status = 'pending' where id = $1", None, noted);
        await app.Db.ExecAsync("update bookings set booking_day = $2 where id = $1", None, coming, Today.AddDays(5));
        Assert.Equal(7, Count(await FilterAsync(p)));
        var (_, list, _) = await GetAsync(p, "/bookings");
        Assert.Contains("Vorgemerkt Beispiel", list);
        Assert.Contains("Kommend Beispiel", list);
    }

    [Fact]
    public async Task One_tap_is_a_month_a_second_one_a_span_and_the_same_month_again_is_every_day()
    {
        FinanceApp.SkipIfMissing();
        var (p, _, _, _) = await SampleAsync();
        var (last, earlier) = (Month.AddMonths(-1), Month.AddMonths(-3));
        var one = MonthLink(await FilterAsync(p), last);
        Assert.Contains($"from={Iso(last)}&to={Iso(Month.AddDays(-1))}", one);
        var html = await FilterAsync(p, one["/bookings/filter".Length..]);
        Assert.Equal(3, Count(html));
        Assert.Contains($"from={Iso(earlier)}&to={Iso(Month.AddDays(-1))}", MonthLink(html, earlier));
        Assert.DoesNotContain("from=", MonthLink(html, last));
        // a third tap begins again with a month alone
        var span = await FilterAsync(p, MonthLink(html, earlier)["/bookings/filter".Length..]);
        Assert.Contains($"from={Iso(Month)}&to={Iso(Month.AddMonths(1).AddDays(-1))}", MonthLink(span, Month));
    }

    [Fact]
    public async Task The_choices_add_up_and_the_key_leads_to_the_list_with_them()
    {
        FinanceApp.SkipIfMissing();
        var (p, giro, card, food) = await SampleAsync();
        var one = LinkOf(await FilterAsync(p), "Girokonto Filter");
        Assert.Contains($"accountId={giro}", one);
        var two = LinkOf(await FilterAsync(p, one["/bookings/filter".Length..]), "Kreditkarte Filter");
        Assert.Contains($"accountIds={giro},{card}", Uri.UnescapeDataString(two));
        // a category and "without a category" exclude each other: together no booking could fit
        var uncategorised = LinkOf(await FilterAsync(p, $"?categoryIds={food}"), "Ohne Kategorie");
        Assert.Contains("uncategorised=1", uncategorised);
        Assert.DoesNotContain("categoryIds", uncategorised);
        // the amounts typed as a person writes them, the wrong way round; the words searched stay
        var sent = await GetAsync(p, $"/bookings/filter?q=Beispiel&accountId={giro}&at=%2Fbookings&go=1&from=&to=&min=1.000,50&max=12,5");
        Assert.Equal((HttpStatusCode.SeeOther, $"/bookings?accountId={giro}&q=Beispiel&min=12.5&max=1000.5"), (sent.Status, sent.Location));
        var (_, list, _) = await GetAsync(p, sent.Location!);
        Assert.Contains("12,50 € – 1000,50 €", list.Replace('\u00a0', ' '));
        Assert.Contains("Markt Beispiel", list);
        Assert.DoesNotContain("Lohn Beispiel", list);
        // what is no amount comes back with its field marked
        var wrong = await GetAsync(p, "/bookings/filter?go=1&min=abc");
        Assert.Equal(HttpStatusCode.OK, wrong.Status);
        Assert.Contains("value=\"abc\"", wrong.Html);
        Assert.Contains("aria-invalid", wrong.Html);
    }

    [Fact]
    public async Task A_day_field_left_as_it_was_filled_chooses_nothing()
    {
        FinanceApp.SkipIfMissing();
        var (p, _, _, _) = await SampleAsync();
        var (oldest, today) = (Iso(Month.AddMonths(-2)), Iso(Today));
        var html = await FilterAsync(p);
        Assert.Contains($"name=\"from0\" value=\"{oldest}\"", html);
        Assert.Contains($"name=\"to0\" value=\"{today}\"", html);
        var sent = await GetAsync(p, $"/bookings/filter?go=1&from={oldest}&from0={oldest}&to={today}&to0={today}");
        Assert.Equal("/bookings", sent.Location);
        // one field changed is a choice, the other still none
        Assert.Equal($"/bookings?from={Iso(Month)}", (await GetAsync(p, $"/bookings/filter?go=1&from={Iso(Month)}&from0={oldest}&to={today}&to0={today}")).Location);
    }

    [Fact]
    public async Task On_the_list_of_one_account_the_account_is_not_asked_and_the_way_back_is_that_list()
    {
        FinanceApp.SkipIfMissing();
        var (p, giro, card, _) = await SampleAsync();
        var html = await FilterAsync(p, $"?accountId={giro}&at=%2Faccounts%2F{giro}");
        Assert.Equal(4, Count(html));
        Assert.DoesNotContain("data-part=\"accounts\"", html);
        Assert.Contains("data-part=\"accounts\"", await FilterAsync(p));
        var sent = await GetAsync(p, $"/bookings/filter?accountId={card}&at=%2Faccounts%2F{giro}&go=1&direction=out");
        Assert.Equal($"/accounts/{giro}?direction=out", sent.Location);
        // another address than a list of bookings is never followed
        Assert.Equal("/bookings", (await GetAsync(p, "/bookings/filter?go=1&at=https%3A%2F%2Fexample.org")).Location);
    }

    [Fact]
    public void What_a_contract_or_a_budget_expects_obeys_the_amount_the_accounts_and_without_a_category()
    {
        var (giro, card, food) = (Guid.CreateVersion7(), Guid.CreateVersion7(), Guid.CreateVersion7());
        ExpectedItem Row(decimal amount, Guid? category = null) => new(ExpectedGenerator.ContractSource, Guid.CreateVersion7(), Today, amount, "EUR", giro, category, "Vertrag Beispiel", false);
        bool Kept(AheadFilter f, ExpectedItem r) => ExpectedStore.Keeps(f, new Dictionary<Guid, Finance.Budgets.ScopeSet>(), null)(r);
        Assert.True(Kept(new(Min: 30, Max: 30), Row(-30)));
        Assert.False(Kept(new(Min: 30.01m), Row(-30)));
        Assert.False(Kept(new(Max: 29.99m), Row(-30)));
        Assert.True(Kept(new(AccountIds: [card, giro]), Row(-30)));
        Assert.False(Kept(new(AccountIds: [card]), Row(-30)));
        Assert.True(Kept(new(Uncategorised: true), Row(-30)));
        Assert.False(Kept(new(Uncategorised: true), Row(-30, food)));
    }

    [Fact]
    public async Task What_belongs_to_somebody_else_is_not_found()
    {
        FinanceApp.SkipIfMissing();
        var (_, giro, _, food) = await SampleAsync();
        var other = await app.NewPersonAsync("fremd" + Guid.NewGuid().ToString("N")[..6]);
        Assert.Equal(HttpStatusCode.NotFound, (await GetAsync(other, $"/bookings/filter?accountId={giro}")).Status);
        Assert.Equal(HttpStatusCode.NotFound, (await GetAsync(other, $"/bookings/filter?categoryIds={food}")).Status);
        var html = await FilterAsync(other);
        Assert.Equal(0, Count(html));
        Assert.DoesNotContain("Girokonto Filter", html);
    }
}
