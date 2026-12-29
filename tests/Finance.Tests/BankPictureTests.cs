using System.Net;
using Base.Data;
using Base.Service;
using Base.Web.Settings;
using Finance.Banks;
using Finance.Merchants;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;

namespace Finance.Tests;

/// <summary>
/// The pictures of the banks (ARCHITECTURE 13.7): only the websites of the app's own table are asked, the setting switches the asking off, a failed try waits 30 days, the address needs a session, and the plate
/// shows a picture only when there is one. The other side is <see cref="FakeLogoSite"/>; the pictures are generated (SEC-06).
/// </summary>
public sealed class BankPictureTests(FinanceApp app) : IClassFixture<FinanceApp>
{
    private static readonly CancellationToken None = CancellationToken.None;

    private BankPictures Pictures => app.Services.GetRequiredService<BankPictures>();

    private BankPictures At(TimeProvider time) =>
        new(app.Db, new PictureFetcher(app.Logos.Http, time, NullLogger<PictureFetcher>.Instance), app.Services.GetRequiredService<SettingsStore>(), time, NullLogger<BankPictures>.Instance);

    private async Task CleanAsync(params string[] institutions)
    {
        await app.Db.ExecAsync("delete from bank_pictures", None);
        await app.Db.ExecAsync("delete from accounts", None);
        await Pictures.LoadAsync(None);
        app.Logos.Reset();
        foreach (var institution in institutions)
            await app.Db.ExecAsync("update accounts set institution = $1 where id = $2", None, institution, await app.Anna.AccountAsync("Konto " + Guid.NewGuid().ToString("N")[..8]));
    }

    private Task<long> RowsAsync(string where) => app.Db.ScalarAsync<long>("select count(*) from bank_pictures where " + where, None);

    private IEnumerable<string> AskedHosts => app.Logos.Asked.Select(u => new Uri(u).Host).Distinct().Order();

    [Fact]
    public async Task Only_the_websites_of_the_table_are_asked_never_a_name_that_holds_a_host()
    {
        FinanceApp.SkipIfMissing();
        await CleanAsync("Nordbank evil.example", "https://evil.example/logo.png", "Sparkasse evil.example", "N26", "DKB");

        await At(TimeProvider.System).FetchDueAsync(None);

        Assert.Equal(["n26.com", "www.sparkasse.de"], AskedHosts);                                 // DKB has no picture of its own: its sign stays
        Assert.Equal(2, await RowsAsync("bytes is null"));
    }

    /// <summary>In a window of the desk the session is the framed cookie: a picture answers it as the page does (404: let in, no such picture), and only when the browser says the request is of this origin.</summary>
    [Theory]
    [InlineData("/api/banks/pictures/nothing")]
    [InlineData("/api/merchants/00000000-0000-7000-8000-00000000abcd/picture")]
    public async Task A_picture_takes_the_session_of_a_framed_window(string url)
    {
        FinanceApp.SkipIfMissing();
        var framed = Cookies.FramedName(new AppId(FinanzenHost.AppIdValue), https: false) + app.Anna.Cookie[app.Anna.Cookie.IndexOf('=')..];
        async Task<HttpStatusCode> Ask(string? site)
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, url);
            request.Headers.Add("Cookie", framed);
            if (site is not null) request.Headers.Add("Sec-Fetch-Site", site);
            using var answer = await app.Anna.SendRawAsync(request, HttpCompletionOption.ResponseHeadersRead, None);
            return answer.StatusCode;
        }
        Assert.Equal(HttpStatusCode.NotFound, await Ask("same-origin"));
        Assert.Equal(HttpStatusCode.Unauthorized, await Ask("cross-site"));
        Assert.Equal(HttpStatusCode.Unauthorized, await Ask(null));
    }

    [Fact]
    public async Task With_the_logo_fetch_switched_off_nothing_is_asked()
    {
        FinanceApp.SkipIfMissing();
        await CleanAsync("N26");
        Assert.Equal(HttpStatusCode.NoContent, (await app.Anna.Put("/api/instance-settings/merchants.logo_fetch", new { value = false })).Status);
        try
        {
            await At(TimeProvider.System).FetchDueAsync(None);

            Assert.Empty(app.Logos.Asked);
            Assert.Equal(0, await RowsAsync("true"));
        }
        finally { await app.Anna.Put("/api/instance-settings/merchants.logo_fetch", new { value = true }); }
    }

    [Fact]
    public async Task A_failed_try_is_not_repeated_within_30_days_and_a_run_takes_at_most_eight_banks()
    {
        FinanceApp.SkipIfMissing();
        await CleanAsync("Sparkasse", "ING", "N26", "Commerzbank", "Postbank", "Deutsche Bank", "Santander", "PayPal", "Revolut", "Klarna");
        var time = new StepTime(new DateTimeOffset(2026, 12, 1, 8, 0, 0, TimeSpan.Zero));
        var pictures = At(time);

        await pictures.FetchDueAsync(None);
        Assert.Equal(BankPictures.PerRun, AskedHosts.Count());
        await pictures.FetchDueAsync(None);
        Assert.Equal(10, AskedHosts.Count());                                                    // the two that were left
        app.Logos.Reset();

        time.Advance(TimeSpan.FromDays(29));
        await pictures.FetchDueAsync(None);
        Assert.Empty(app.Logos.Asked);
        time.Advance(TimeSpan.FromDays(2));
        await pictures.FetchDueAsync(None);
        Assert.Equal(BankPictures.PerRun, AskedHosts.Count());
    }

    [Fact]
    public async Task A_picture_is_served_with_the_guard_and_the_headers_and_shown_on_the_plate()
    {
        FinanceApp.SkipIfMissing();
        await CleanAsync("N26");
        var png = Images.RealPng(180);

        var without = await (await app.Anna.RawGetAsync("/accounts", withCookie: true)).Content.ReadAsStringAsync(None);
        Assert.Contains("ak-plate", without);
        Assert.DoesNotContain("/api/banks/pictures/", without);
        Assert.Equal(HttpStatusCode.NotFound, (await app.Anna.RawGetAsync("/api/banks/pictures/n26", withCookie: true)).StatusCode);

        app.Logos.Image("https://n26.com/_build/logo-256x256.png", png);
        await Pictures.FetchDueAsync(None);

        var version = Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(png).AsSpan(0, 4));
        Assert.Equal($"/api/banks/pictures/n26?v={version}", Pictures.AddressOf("N26"));
        // the page itself says that the bank has a picture and how large it is, so nothing moves when the bytes come
        var sized = await (await app.Anna.RawGetAsync("/accounts", withCookie: true)).Content.ReadAsStringAsync(None);
        Assert.Matches("<span class=\"ak-plate color-plate colc-pic [^>]*><img src=\"/api/banks/pictures/n26\\?v=" + version + "\" alt=\"\" width=\"26\" height=\"26\">", sized);
        var picture = await app.Anna.RawGetAsync($"/api/banks/pictures/n26?v={version}", withCookie: true);
        Assert.Equal(HttpStatusCode.OK, picture.StatusCode);
        Assert.Equal(png, await picture.Content.ReadAsByteArrayAsync(None));
        Assert.Equal("image/png", picture.Content.Headers.ContentType!.MediaType);
        Assert.Equal("nosniff", picture.Headers.GetValues("X-Content-Type-Options").Single());
        Assert.Equal("default-src 'none'; sandbox", picture.Headers.GetValues("Content-Security-Policy").Single());
        Assert.True(picture.Headers.CacheControl!.Private);
        var again = Person.Request(HttpMethod.Get, "/api/banks/pictures/n26", null, app.Anna.Cookie);
        again.Headers.IfNoneMatch.Add(picture.Headers.ETag!);
        Assert.Equal(HttpStatusCode.NotModified, (await app.Anna.SendRawAsync(again)).StatusCode);

        Assert.Equal(HttpStatusCode.Unauthorized, (await app.Anna.RawGetAsync("/api/banks/pictures/n26", withCookie: false)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await app.Anna.RawGetAsync("/api/banks/pictures/nordbank", withCookie: true)).StatusCode);

        var with = await (await app.Anna.RawGetAsync("/accounts", withCookie: true)).Content.ReadAsStringAsync(None);
        Assert.Contains($"src=\"/api/banks/pictures/n26?v={version}\"", with);
        Assert.Contains("<span class=\"sr-only\">N26</span>", with);                              // the small plate of "Verbindungen"
    }
}
