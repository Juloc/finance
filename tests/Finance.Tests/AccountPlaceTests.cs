using System.Net;
using Base.Data;

namespace Finance.Tests;

/// <summary>The page of one account as the browser gets it: its figures, its three parts, the switch that counts it in the sum, and what is offered at its end.</summary>
public class AccountPlaceTests(FinanceApp app) : IClassFixture<FinanceApp>
{
    private static readonly CancellationToken None = CancellationToken.None;

    private static async Task<(HttpStatusCode Status, string Html)> GetAsync(Person p, string url)
    {
        var r = await p.RawGetAsync(url, withCookie: true);
        return (r.StatusCode, await r.Content.ReadAsStringAsync(None));
    }

    private static async Task<HttpStatusCode> PostAsync(Person p, string url, params (string, string)[] fields)
    {
        var request = Person.Request(HttpMethod.Post, url, null, p.Cookie);
        request.Content = new FormUrlEncodedContent([.. fields.Select(f => new KeyValuePair<string, string>(f.Item1, f.Item2)), new("_", "1")]);
        return (await p.SendRawAsync(request)).StatusCode;
    }

    [Fact]
    public async Task The_page_shows_balance_noted_and_available_the_noted_bookings_apart_and_the_ways_on()
    {
        FinanceApp.SkipIfMissing();
        var p = await app.NewPersonAsync("place" + Guid.NewGuid().ToString("N")[..6]);
        var account = await p.AccountAsync("Girokonto Einzeln");
        await p.OkAsync(p.Post($"/api/accounts/{account}/balances", new { amount = 100m, currency = "EUR", asOf = "2026-11-10" }));
        await p.BookingAsync(account, "2026-11-09", -7m, "Gebucht Einzeln");
        var noted = await p.BookingAsync(account, "2026-11-10", -14.25m, "Vorgemerkt Einzeln");
        await app.Db.ExecAsync("update bookings set status = 'pending' where id = $1", None, noted);
        var (status, html) = await GetAsync(p, $"/accounts/{account}/details");
        Assert.Equal(HttpStatusCode.OK, status);
        Assert.Contains("85,75", html);
        Assert.Contains("100,00", html);
        Assert.True(html.IndexOf("Vorgemerkt Einzeln", StringComparison.Ordinal) < html.IndexOf("Gebucht Einzeln", StringComparison.Ordinal));     // what is noted stands first
        Assert.Contains($"href=\"/bookings/{noted}\"", html);
        Assert.Contains($"href=\"/accounts/{account}#today\"", html);                  // all bookings: the list an account has always had
        Assert.Contains("ak-place show-bookings", html);
        Assert.Contains("ak-place show-fetch", (await GetAsync(p, $"/accounts/{account}/details?part=fetch")).Html);
        Assert.Contains("ak-place show-bookings", (await GetAsync(p, $"/accounts/{account}/details?part=nothing")).Html);   // an unknown part is the first one
        Assert.Contains($"/accounts/{account}/details\"", (await GetAsync(p, "/accounts")).Html);     // the gear of its card leads here
        // an account with bookings cannot be deleted: it can be hidden, and an empty one by hand has the red key
        Assert.DoesNotContain($"href=\"/accounts/{account}/delete\"", html);
        var empty = await p.AccountAsync("Leer Einzeln");
        Assert.Contains($"href=\"/accounts/{empty}/delete\"", (await GetAsync(p, $"/accounts/{empty}/details")).Html);
        // another person's account is not found
        var stranger = await app.NewPersonAsync("fremd" + Guid.NewGuid().ToString("N")[..6]);
        Assert.Equal(HttpStatusCode.NotFound, (await GetAsync(stranger, $"/accounts/{account}/details")).Status);
        Assert.Equal(HttpStatusCode.NotFound, await PostAsync(stranger, $"/accounts/{account}/details", ("inSum", "1")));
    }

    [Fact]
    public async Task The_switch_is_the_check_mark_of_Konten()
    {
        FinanceApp.SkipIfMissing();
        var p = await app.NewPersonAsync("schalter" + Guid.NewGuid().ToString("N")[..6]);
        var account = await p.AccountAsync("Schalter Einzeln");
        async Task<bool> Counts() => await app.Db.ScalarAsync<bool>("select in_sum from accounts where id = $1", None, account);
        Assert.True(await Counts());
        Assert.Equal(HttpStatusCode.SeeOther, await PostAsync(p, $"/accounts/{account}/details"));                         // a switch that is off posts nothing
        Assert.False(await Counts());
        Assert.Equal(HttpStatusCode.SeeOther, await PostAsync(p, $"/accounts/{account}/details", ("inSum", "1")));
        Assert.True(await Counts());
    }
}
