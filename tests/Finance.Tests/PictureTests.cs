using System.Net;
using Finance.Bookings;
using Finance.Merchants;
using Microsoft.Extensions.Logging.Abstractions;

namespace Finance.Tests;

/// <summary>
/// The merchant picture and the logo fetch without a network (ARCHITECTURE 13.7, DECISIONS): the bytes decide the type, the limits, which addresses are
/// public, how the person's typed website becomes a host, and the whole fetch against a fake site: the fixed paths in order, every redirect checked again, the
/// limits of time and size, and a name that resolves to a private address never connected to. All pictures are generated (SEC-06).
/// </summary>
public class PictureTests
{
    // ---- which addresses are public

    [Theory]
    // public means public: documentation ranges are refused by design, so the true cases are well-known public resolvers, never a site's address (SEC-06, DECISIONS)
    [InlineData("8.8.8.8", true)]
    [InlineData("1.1.1.1", true)]
    [InlineData("2606:4700:4700::1111", true)]
    [InlineData("127.0.0.1", false)]
    [InlineData("127.255.255.254", false)]
    [InlineData("0.0.0.0", false)]
    [InlineData("0.1.2.3", false)]
    [InlineData("10.0.0.5", false)]
    [InlineData("172.16.0.1", false)]
    [InlineData("172.31.255.255", false)]
    [InlineData("172.15.0.1", true)]
    [InlineData("172.32.0.1", true)]
    [InlineData("192.168.1.1", false)]
    [InlineData("169.254.169.254", false)]                    // the cloud metadata address
    [InlineData("100.64.0.1", false)]
    [InlineData("100.127.255.255", false)]
    [InlineData("100.128.0.1", true)]
    [InlineData("198.18.0.1", false)]
    [InlineData("198.19.255.255", false)]
    [InlineData("192.0.2.1", false)]                          // documentation
    [InlineData("198.51.100.7", false)]
    [InlineData("203.0.113.9", false)]
    [InlineData("224.0.0.1", false)]                          // multicast
    [InlineData("255.255.255.255", false)]
    [InlineData("::1", false)]
    [InlineData("::", false)]
    [InlineData("fc00::1", false)]
    [InlineData("fd12:3456::1", false)]
    [InlineData("fe80::1", false)]
    [InlineData("ff02::1", false)]
    [InlineData("2001:db8::1", false)]
    [InlineData("::ffff:127.0.0.1", false)]                   // an IPv4 address in an IPv6 coat is judged by the IPv4 inside
    [InlineData("::ffff:10.0.0.5", false)]
    [InlineData("::ffff:169.254.169.254", false)]
    [InlineData("::ffff:8.8.8.8", true)]
    [InlineData("::10.0.0.5", false)]                         // IPv4-compatible
    [InlineData("::8.8.8.8", true)]
    [InlineData("64:ff9b::808:808", true)]                    // NAT64 is judged by the IPv4 inside (8.8.8.8) ...
    [InlineData("64:ff9b::7f00:1", false)]                    // ... 127.0.0.1
    [InlineData("64:ff9b::a00:5", false)]                     // ... 10.0.0.5
    [InlineData("64:ff9b::a9fe:a9fe", false)]                 // ... the metadata address
    [InlineData("64:ff9b:1::808:808", false)]                 // the local-use NAT64 prefix is refused outright
    [InlineData("64:ff9b:1:ffff::1", false)]
    public void Only_a_public_address_is_one_the_app_connects_to(string address, bool isPublic) =>
        Assert.Equal(isPublic, PublicAddress.Is(IPAddress.Parse(address)));

    // ---- the bytes decide

    [Fact]
    public void A_png_a_jpeg_and_the_three_kinds_of_webp_are_read_by_their_own_header()
    {
        Assert.Equal(new PictureFacts("image/png", 300, 200), PictureCheck.Read(Images.Png(300, 200)));
        Assert.Equal(new PictureFacts("image/jpeg", 640, 480), PictureCheck.Read(Images.Jpeg(640, 480)));
        Assert.Equal(new PictureFacts("image/webp", 512, 400), PictureCheck.Read(Images.WebpLossy(512, 400)));
        Assert.Equal(new PictureFacts("image/webp", 1000, 77), PictureCheck.Read(Images.WebpLossless(1000, 77)));
        Assert.Equal(new PictureFacts("image/webp", 1024, 1), PictureCheck.Read(Images.WebpExtended(1024, 1)));
        Assert.Equal(new PictureFacts("image/png", 64, 64), PictureCheck.Read(Images.RealPng(64)));
    }

    [Fact]
    public void An_svg_a_gif_text_and_a_cut_off_file_are_refused_whatever_they_are_called()
    {
        Assert.Equal("picture.type_refused", PictureCheck.Check(System.Text.Encoding.UTF8.GetBytes(Images.Svg), fetched: false).Refusal);
        Assert.Equal("picture.type_refused", PictureCheck.Check(Images.Gif, fetched: false).Refusal);
        Assert.Equal("picture.type_refused", PictureCheck.Check("<html>"u8, fetched: false).Refusal);
        Assert.Equal("picture.type_refused", PictureCheck.Check(Images.Png(64, 64)[..20], fetched: false).Refusal);
        Assert.Equal("picture.type_refused", PictureCheck.Check([], fetched: false).Refusal);
        Assert.Equal("picture.type_refused", PictureCheck.Check(Images.Jpeg(64, 64)[..12], fetched: false).Refusal);
    }

    [Fact]
    public void The_limits_are_256_KB_and_1024_by_1024_and_a_fetched_logo_must_also_be_a_mark()
    {
        Assert.NotNull(PictureCheck.Check(Images.Png(1024, 1024, padTo: 262144), fetched: false).Facts);
        Assert.Equal("picture.too_large", PictureCheck.Check(Images.Png(100, 100, padTo: 262145), fetched: false).Refusal);
        Assert.Equal("picture.dimensions", PictureCheck.Check(Images.Png(1025, 100), fetched: false).Refusal);
        Assert.Equal("picture.dimensions", PictureCheck.Check(Images.Jpeg(4000, 4000), fetched: false).Refusal);
        Assert.Equal("picture.dimensions", PictureCheck.Check(Images.Png(0, 10), fetched: false).Refusal);
        // a person's own picture may be a wide wordmark or a small one: it is their choice; a logo that was fetched must read in a circle of 40 px
        Assert.NotNull(PictureCheck.Check(Images.Png(800, 100), fetched: false).Facts);
        Assert.NotNull(PictureCheck.Check(Images.Png(32, 32), fetched: false).Facts);
        Assert.Equal("picture.not_a_mark", PictureCheck.Check(Images.Png(800, 100), fetched: true).Refusal);
        Assert.Equal("picture.not_a_mark", PictureCheck.Check(Images.Png(32, 32), fetched: true).Refusal);
        Assert.Equal("picture.not_a_mark", PictureCheck.Check(Images.Png(160, 100), fetched: true).Refusal);       // 1.6 : 1
        Assert.NotNull(PictureCheck.Check(Images.Png(125, 100), fetched: true).Facts);                              // 1.25 : 1 is allowed
        Assert.NotNull(PictureCheck.Check(Images.Png(64, 64), fetched: true).Facts);
    }

    // ---- the website a person types

    [Theory]
    [InlineData("supermarkt-nord.example", "supermarkt-nord.example")]
    [InlineData("  Supermarkt-Nord.EXAMPLE  ", "supermarkt-nord.example")]
    [InlineData("https://www.supermarkt-nord.example/seite?x=1#y", "www.supermarkt-nord.example")]
    [InlineData("bücher-nord.example", "xn--bcher-nord-9db.example")]
    [InlineData("shop.nord.example.", "shop.nord.example")]
    public void A_typed_website_becomes_its_host(string typed, string host) => Assert.Equal(host, PictureFetcher.Host(typed));

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("localhost")]
    [InlineData("example")]                                    // no dot
    [InlineData("127.0.0.1")]
    [InlineData("10.0.0.5")]
    [InlineData("[::1]")]
    [InlineData("https://[::1]/")]
    [InlineData("example.com:8443")]
    [InlineData("https://example.com:8443/")]
    [InlineData("http://example.com/")]
    [InlineData("user@example.com")]
    [InlineData("https://user:pw@example.com/")]
    [InlineData("drucker.local")]
    [InlineData("nas.internal")]
    [InlineData("foo.localhost")]
    [InlineData("foo.test")]
    [InlineData("foo.invalid")]
    [InlineData("fritz.lan")]
    [InlineData("a b.example")]
    [InlineData("-bad.example")]
    [InlineData("bad-.example")]
    [InlineData("under_score.example")]
    [InlineData("example..com")]
    [InlineData("1.2.3.4.5")]
    public void An_address_that_is_not_a_public_website_is_refused(string typed) => Assert.Null(PictureFetcher.Host(typed));

    [Fact]
    public void A_host_of_more_than_253_characters_is_refused() =>
        Assert.Null(PictureFetcher.Host(string.Join('.', Enumerable.Repeat(new string('a', 60), 5)) + ".example"));

    // ---- the fetch, against a fake site

    private static PictureFetcher Fetcher(FakeLogoSite site, TimeProvider? time = null) => new(site.Http, time ?? TimeProvider.System, NullLogger<PictureFetcher>.Instance);

    private static async Task<string?> CodeAsync(PictureFetcher fetcher, string typed = "markt.example")
    {
        var result = await fetcher.FetchAsync(Guid.NewGuid(), typed, CancellationToken.None);
        return result.Ok ? null : result.Error!.Code;
    }

    [Fact]
    public async Task The_fixed_paths_are_tried_in_their_order_and_the_first_usable_picture_wins()
    {
        var site = new FakeLogoSite();
        site.Image("https://markt.example/android-chrome-512x512.png", Images.Png(512, 512));
        site.Image("https://markt.example/favicon.png", Images.Png(300, 300));

        var result = await Fetcher(site).FetchAsync(Guid.NewGuid(), "https://www.markt.example/irgendwas", CancellationToken.None);
        var plain = await Fetcher(site).FetchAsync(Guid.NewGuid(), "markt.example", CancellationToken.None);

        Assert.False(result.Ok);                                                                // the host is www.markt.example: nothing answers there
        Assert.True(plain.Ok);
        Assert.Equal(("markt.example", 512), (plain.Value.Host, plain.Value.Facts.Width));
        Assert.Equal(["https://markt.example/apple-touch-icon.png", "https://markt.example/apple-touch-icon-precomposed.png", "https://markt.example/android-chrome-512x512.png"],
            site.Asked.Skip(PictureFetcher.Paths.Length).ToArray());                            // the first fetch asked all six, the second stopped at the third
        Assert.Equal(6, PictureFetcher.Paths.Length);
        Assert.All(PictureFetcher.Paths, p => Assert.DoesNotContain("svg", p));
    }

    [Fact]
    public async Task A_site_that_has_no_usable_picture_is_not_found()
    {
        var site = new FakeLogoSite();
        site.Answer("https://markt.example/apple-touch-icon.png", _ => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = FakeLogoSite.Body("<html>"u8.ToArray(), "text/html") }));

        Assert.Equal("picture.not_found", await CodeAsync(Fetcher(site)));                       // a page answered as the icon, the rest are 404
    }

    [Theory]
    [InlineData("http://markt.example/icon.png")]
    [InlineData("https://127.0.0.1/icon.png")]
    [InlineData("https://10.0.0.5/icon.png")]
    [InlineData("https://169.254.169.254/latest/meta-data")]
    [InlineData("https://[::1]/icon.png")]
    [InlineData("https://[::ffff:127.0.0.1]/icon.png")]
    [InlineData("https://markt.example:8443/icon.png")]
    [InlineData("https://user:pw@markt.example/icon.png")]
    [InlineData("https://localhost/icon.png")]
    [InlineData("https://intranet.local/icon.png")]
    [InlineData("ftp://markt.example/icon.png")]
    public async Task A_redirect_to_anything_that_is_not_a_public_https_site_ends_the_attempt(string target)
    {
        var site = new FakeLogoSite();
        site.Redirect("https://markt.example/apple-touch-icon.png", target);
        site.Image(target, Images.Png(300, 300));

        Assert.Equal("picture.address_refused", await CodeAsync(Fetcher(site)));
        Assert.DoesNotContain(target, site.Asked);                                              // it was never asked
    }

    [Fact]
    public async Task Up_to_three_redirects_are_followed_each_checked_again_and_a_fourth_is_not()
    {
        var site = new FakeLogoSite();
        site.Redirect("https://markt.example/apple-touch-icon.png", "https://cdn.markt.example/a");
        site.Redirect("https://cdn.markt.example/a", "/b");                                      // relative, resolved against the current address
        site.Redirect("https://cdn.markt.example/b", "https://cdn.markt.example/c", HttpStatusCode.PermanentRedirect);
        site.Image("https://cdn.markt.example/c", Images.Png(256, 256));
        var three = await Fetcher(site).FetchAsync(Guid.NewGuid(), "markt.example", CancellationToken.None);

        var longer = new FakeLogoSite();
        longer.Redirect("https://markt.example/apple-touch-icon.png", "https://a.markt.example/1");
        longer.Redirect("https://a.markt.example/1", "https://a.markt.example/2");
        longer.Redirect("https://a.markt.example/2", "https://a.markt.example/3");
        longer.Redirect("https://a.markt.example/3", "https://a.markt.example/4");
        longer.Image("https://a.markt.example/4", Images.Png(256, 256));

        Assert.True(three.Ok);
        Assert.Equal("picture.address_refused", await CodeAsync(Fetcher(longer)));
        Assert.DoesNotContain("https://a.markt.example/4", longer.Asked);
    }

    [Fact]
    public async Task A_name_that_resolves_to_a_private_address_is_never_connected_to_not_even_in_the_coat_of_IPv6()
    {
        foreach (var address in new[] { "10.0.0.5", "127.0.0.1", "169.254.169.254", "::ffff:10.0.0.5", "fd00::5" })
        {
            var resolver = new FixedResolver(IPAddress.Parse(address));
            var fetcher = new PictureFetcher(new PublicHttp(resolver), TimeProvider.System, NullLogger<PictureFetcher>.Instance);

            Assert.Equal("picture.address_refused", await CodeAsync(fetcher, "intern.markt.example"));
        }
        // a name with one public and one private address is refused as a whole: the answer of a resolver is not trusted by halves
        var mixed = new PictureFetcher(new PublicHttp(new FixedResolver(IPAddress.Parse("8.8.8.8"), IPAddress.Parse("10.0.0.5"))), TimeProvider.System, NullLogger<PictureFetcher>.Instance);
        Assert.Equal("picture.address_refused", await CodeAsync(mixed));
        var gone = new PictureFetcher(new PublicHttp(new FixedResolver()), TimeProvider.System, NullLogger<PictureFetcher>.Instance);
        Assert.Equal("picture.address_refused", await CodeAsync(gone));
    }

    private sealed class FixedResolver(params IPAddress[] answer) : IAddressResolver
    {
        public Task<IPAddress[]> ResolveAsync(string host, CancellationToken ct) => Task.FromResult(answer);
    }

    [Fact]
    public async Task A_body_one_byte_over_256_KB_or_a_declared_length_over_it_ends_the_attempt()
    {
        var site = new FakeLogoSite();
        site.Image("https://markt.example/apple-touch-icon.png", Images.Png(300, 300, padTo: PictureCheck.MaxBytes + 1));
        Assert.Equal("picture.too_large", await CodeAsync(Fetcher(site)));

        var exact = new FakeLogoSite();
        exact.Image("https://markt.example/apple-touch-icon.png", Images.Png(300, 300, padTo: PictureCheck.MaxBytes));
        Assert.Null(await CodeAsync(Fetcher(exact)));

        var declared = new FakeLogoSite();
        declared.Answer("https://markt.example/apple-touch-icon.png", _ =>
        {
            var content = new StreamContent(new MemoryStream(Images.Png(300, 300)));
            content.Headers.ContentType = new("image/png");
            content.Headers.ContentLength = 10_000_000;
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = content });
        });
        Assert.Equal("picture.too_large", await CodeAsync(Fetcher(declared)));
    }

    [Fact]
    public async Task An_svg_answered_as_a_png_a_png_answered_as_html_and_a_compressed_answer_are_not_pictures()
    {
        var svg = new FakeLogoSite();
        svg.Image("https://markt.example/apple-touch-icon.png", System.Text.Encoding.UTF8.GetBytes(Images.Svg), "image/png");
        Assert.Equal("picture.type_refused", await CodeAsync(Fetcher(svg)));

        var html = new FakeLogoSite();
        html.Image("https://markt.example/apple-touch-icon.png", Images.Png(300, 300), "text/html");
        Assert.Equal("picture.not_found", await CodeAsync(Fetcher(html)));

        var gzip = new FakeLogoSite();
        using (var packed = new MemoryStream())
        {
            await using (var z = new System.IO.Compression.GZipStream(packed, System.IO.Compression.CompressionLevel.Optimal, true)) await z.WriteAsync(Images.Png(300, 300));
            gzip.Image("https://markt.example/apple-touch-icon.png", packed.ToArray());
        }
        Assert.Equal("picture.type_refused", await CodeAsync(Fetcher(gzip)));
    }

    [Fact]
    public async Task A_picture_that_is_too_big_a_wordmark_or_a_tiny_icon_is_refused_with_its_reason()
    {
        static async Task<string?> Code(byte[] image)
        {
            var site = new FakeLogoSite();
            site.Image("https://markt.example/apple-touch-icon.png", image);
            return await CodeAsync(Fetcher(site));
        }

        Assert.Equal("picture.dimensions", await Code(Images.Jpeg(4000, 4000)));
        Assert.Equal("picture.not_a_mark", await Code(Images.Png(800, 100)));
        Assert.Equal("picture.not_a_mark", await Code(Images.Png(32, 32)));
        Assert.Null(await Code(Images.WebpLossy(256, 256)));
    }

    [Fact]
    public async Task A_slow_answer_ends_after_eight_seconds_and_a_whole_fetch_after_twenty()
    {
        var time = new StepTime(DateTimeOffset.UnixEpoch);
        var slow = new FakeLogoSite();
        foreach (var path in PictureFetcher.Paths)
            slow.Answer("https://markt.example" + path, _ => new TaskCompletionSource<HttpResponseMessage>().Task);

        var fetch = Fetcher(slow, time).FetchAsync(Guid.NewGuid(), "markt.example", CancellationToken.None);
        var guard = DateTime.UtcNow.AddSeconds(20);
        while (!fetch.IsCompleted && DateTime.UtcNow < guard)
        {
            if (time.Waiting > 0) time.Advance(TimeSpan.FromSeconds(9));
            await Task.Delay(5);
        }

        Assert.True(fetch.IsCompleted, "the clock moved past the limits and the fetch did not end");
        Assert.Equal("picture.unreachable", (await fetch).Error!.Code);
    }

    [Fact]
    public async Task At_most_ten_fetches_a_minute_for_a_person_and_the_eleventh_waits()
    {
        var time = new StepTime(DateTimeOffset.UnixEpoch);
        var fetcher = Fetcher(new FakeLogoSite(), time);
        var person = Guid.NewGuid();

        for (var i = 0; i < PictureFetcher.PerMinute; i++) Assert.Equal("picture.not_found", (await fetcher.FetchAsync(person, "markt.example", CancellationToken.None)).Error!.Code);
        var eleventh = await fetcher.FetchAsync(person, "markt.example", CancellationToken.None);
        var other = await fetcher.FetchAsync(Guid.NewGuid(), "markt.example", CancellationToken.None);
        time.Advance(TimeSpan.FromSeconds(61));
        var later = await fetcher.FetchAsync(person, "markt.example", CancellationToken.None);

        Assert.Equal(Base.Core.ErrorKind.TooMany, eleventh.Error!.Kind);
        Assert.Equal("picture.not_found", other.Error!.Code);
        Assert.Equal("picture.not_found", later.Error!.Code);
    }

    [Fact]
    public async Task A_person_holds_at_most_one_of_the_slots_so_the_others_still_get_one()
    {
        var site = new FakeLogoSite();
        var release = new TaskCompletionSource();
        site.Answer("https://markt.example/apple-touch-icon.png", async _ => { await release.Task; return new HttpResponseMessage(HttpStatusCode.NotFound); });
        var fetcher = Fetcher(site);
        var (greedy, other) = (Guid.NewGuid(), Guid.NewGuid());

        var first = fetcher.FetchAsync(greedy, "markt.example", CancellationToken.None);
        while (site.Asked.Count == 0) await Task.Delay(5);
        var second = await fetcher.FetchAsync(greedy, "markt.example", CancellationToken.None);
        var third = fetcher.FetchAsync(other, "markt.example", CancellationToken.None);          // a second slot is free for someone else
        while (site.Asked.Count < 2) await Task.Delay(5);
        release.SetResult();

        Assert.Equal(Base.Core.ErrorKind.TooMany, second.Error!.Kind);
        Assert.Equal("picture.not_found", (await first).Error!.Code);
        Assert.Equal("picture.not_found", (await third).Error!.Code);
        // the slot is free again once the fetch ended
        Assert.Equal("picture.not_found", (await fetcher.FetchAsync(greedy, "markt.example", CancellationToken.None)).Error!.Code);
    }

    [Fact]
    public async Task A_bad_website_is_refused_before_anything_is_asked()
    {
        var site = new FakeLogoSite();

        Assert.Equal("picture.domain_invalid", await CodeAsync(Fetcher(site), "localhost"));
        Assert.Equal("picture.domain_invalid", await CodeAsync(Fetcher(site), "10.0.0.5"));
        Assert.Empty(site.Asked);
    }

    // ---- the same provider (ported from FullWorth's ContractIdentity; contracts use it too)

    [Theory]
    [InlineData("Streaming Beispiel GmbH", "STREAMING BEISPIEL")]
    [InlineData("Müller & Söhne AG", "MUELLER SOEHNE")]
    [InlineData("Straße GmbH AG", "STRASSE")]
    [InlineData("GmbH", "GMBH")]
    [InlineData("", "")]
    public void The_provider_key_folds_umlauts_and_drops_legal_suffixes(string text, string key) => Assert.Equal(key, Counterparty.ProviderKey(text));

    [Theory]
    [InlineData("Streaming Beispiel GmbH", "STREAMING BEISPIEL AG", true)]
    [InlineData("SUPERMARKT NORD", "SUPERMARKT NORD SAGT DANKE", true)]       // one contains the other with the spaces taken out
    [InlineData("NORD", "SUPERMARKT NORD", false)]                            // shorter than six characters: no
    [InlineData("ALDI", "ALDIANA", false)]
    [InlineData("KIOSK ECKE", "BAECKEREI", false)]
    [InlineData("", "KIOSK ECKE", false)]
    public void Two_texts_are_the_same_provider_when_they_agree_or_contain_each_other(string a, string b, bool same)
    {
        Assert.Equal(same, Counterparty.SameProvider(a, b));
        Assert.Equal(same, Counterparty.SameProvider(b, a));
    }
}
