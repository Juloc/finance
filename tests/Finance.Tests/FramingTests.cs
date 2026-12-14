namespace Finance.Tests;

/// <summary>
/// Finanzen may be shown in a frame by the linked hub only (Embeddable, SEC-01): without a linked hub no page may be framed at all, and the page that hands an
/// account to another person is never framed, not even by the hub.
/// </summary>
public class FramingTests(FinanceApp app) : IClassFixture<FinanceApp>
{
    [Fact]
    public async Task Without_a_linked_hub_no_page_may_be_framed_and_the_share_page_never()
    {
        FinanceApp.SkipIfMissing();
        var p = await app.NewPersonAsync("frame" + Guid.NewGuid().ToString("N")[..6]);
        var account = await p.AccountAsync("Girokonto Rahmen");
        foreach (var url in new[] { "/", "/accounts", $"/accounts/{account}/share" })
        {
            var r = await p.RawGetAsync(url, withCookie: true);
            var csp = string.Join(" ", r.Headers.TryGetValues("Content-Security-Policy", out var v) ? v : []);
            Assert.Contains("frame-ancestors 'none'", csp);
        }
    }
}
