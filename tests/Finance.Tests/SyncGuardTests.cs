using System.Net;
using System.Reflection;
using Base.Data;
using Base.Service;
using Base.Ui;
using Finance.Banks;
using Finance.Services;
using Microsoft.Extensions.DependencyInjection;

namespace Finance.Tests;

/// <summary>What the move to the base's kit added and a page cannot show by itself: the one bounce of the bank callback, the hosts a person may be sent to, the tools that never cross from one person to another, and the tools' texts that the start checks.</summary>
public class SyncGuardTests(FinanceApp app) : IClassFixture<FinanceApp>
{
    private static readonly CancellationToken None = CancellationToken.None;

    [Fact]
    public async Task The_bank_callback_without_the_cookie_bounces_once_and_with_the_cookie_it_finishes()
    {
        FinanceApp.SkipIfMissing();
        var person = await app.NewPersonAsync("c" + Guid.NewGuid().ToString("N")[..8]);
        const string path = "/bank/callback?state=x&code=y";

        // a visit from the bank has no cookie (SameSite=Strict): one page that goes on to the same address, marked
        var first = await person.RawGetAsync(path, withCookie: false);
        Assert.Equal(HttpStatusCode.OK, first.StatusCode);
        Assert.Contains(PageAttribute.BounceMark + "=1", await first.Content.ReadAsStringAsync(None));

        // the second request still has none: the sign-in page, never a second bounce
        var second = await person.RawGetAsync(path + "&" + PageAttribute.BounceMark + "=1", withCookie: false);
        Assert.Equal(HttpStatusCode.SeeOther, second.StatusCode);
        Assert.StartsWith("/sign-in", second.Headers.Location?.OriginalString);

        // with the cookie the page is answered at once
        var signedIn = await person.RawGetAsync(path + "&" + PageAttribute.BounceMark + "=1", withCookie: true);
        Assert.Equal(HttpStatusCode.OK, signedIn.StatusCode);
    }

    [Fact]
    public async Task A_redirect_out_goes_only_to_a_host_of_the_list_of_the_bank()
    {
        Assert.Null(OutRedirect.Refusal(new Uri("https://auth.enablebanking.com/auth?x=1"), BankUrls.AuthHosts, development: false));
        Assert.Null(OutRedirect.Refusal(new Uri("https://tilisy.enablebanking.com/ais/start?x=1"), BankUrls.AuthHosts, development: false));   // Enable Banking's own page for some banks (PayPal)
        Assert.NotNull(OutRedirect.Refusal(new Uri("https://bank.example/authorize"), BankUrls.AuthHosts, development: false));
        Assert.NotNull(OutRedirect.Refusal(new Uri("https://auth.enablebanking.com.example/auth"), BankUrls.AuthHosts, development: false));
        Assert.NotNull(OutRedirect.Refusal(new Uri("http://127.0.0.1:9/authorize"), BankUrls.AuthHosts, development: false));    // loopback is for development only

        // and the page: an answer of the provider with another host ends in a refusal, not in a way on
        FinanceApp.SkipIfMissing();
        var person = await BankKit.PersonWithProfileAsync(app);
        await app.Db.ExecAsync("update sessions set confirmed_at = now() where user_id = $1", None, person.Id);
        app.Bank.AuthUrl = "https://bank.example/authorize?ref=2";
        try
        {
            var request = Person.Request(HttpMethod.Post, "/settings/banks/connect", null, person.Cookie);
            request.Content = new FormUrlEncodedContent([new("institution", "Beispielbank"), new("country", "DE"), new("psuType", "personal"), new("_", "1")]);
            var r = await person.SendRawAsync(request);
            Assert.Equal(HttpStatusCode.InternalServerError, r.StatusCode);
            Assert.DoesNotContain("bank.example", await r.Content.ReadAsStringAsync(None));
        }
        finally { app.Bank.AuthUrl = "http://127.0.0.1:9/authorize?ref=1"; }
    }

    [Fact]
    public async Task A_tool_that_reads_never_gives_a_person_the_rows_of_another()
    {
        FinanceApp.SkipIfMissing();
        Assert.NotNull(typeof(ReadBookings).GetCustomAttribute<ToolAttribute>());
        var word = "Tool" + Guid.NewGuid().ToString("N")[..10];
        var account = await app.Anna.AccountAsync("Annas Konto " + word);
        await app.Anna.OkAsync(app.Anna.Post("/api/bookings", new { accountId = account, day = "2026-11-02", amount = -5m, currency = "EUR", counterparty = word }));

        var query = new Finance.Bookings.BookingsQuery(Q: word);
        var annas = await ReadAsync(app.Anna.Cookie, query);
        Assert.Contains(annas.Rows, b => b.Counterparty == word);

        var bens = await ReadAsync(app.Ben.Cookie, query);
        Assert.Empty(bens.Rows);
        Assert.Empty(bens.Ahead);
        Assert.Null((await ReadAsync(app.Ben.Cookie, query with { AccountId = account })).Account);          // naming her account does not open it
    }

    private async Task<Finance.Bookings.BookingsView> ReadAsync(string cookie, Finance.Bookings.BookingsQuery query)
    {
        await using var owner = app.Services.CreateAsyncScope();
        var scope = owner.ServiceProvider.GetRequiredService<RequestScope>();
        await scope.ResolveCallerAsync(cookie[(cookie.IndexOf('=') + 1)..], None);
        var result = await scope.Run(owner.ServiceProvider.GetRequiredService<ReadBookings>(), query, None);
        return result.Ok ? result.Value : new([], [], null, null, [], "EUR", null);
    }

    [Fact]
    public void The_app_starts_with_the_texts_of_every_tool()
    {
        FinanceApp.SkipIfMissing();
        var type = typeof(Base.Web.BaseApp).Assembly.GetType("Base.Web.ToolCatalog")!;
        var catalog = app.Services.GetRequiredService(type);                       // built at the start: a tool without its text in Texts/tools.en.txt would have stopped it
        var all = (System.Collections.ICollection)type.GetProperty("All")!.GetValue(catalog)!;
        var marked = typeof(ReadBookings).Assembly.GetTypes().Count(t => t.GetCustomAttribute<ToolAttribute>() is not null);
        Assert.True(marked > 0);
        Assert.True(all.Count >= marked, $"{all.Count} tools for {marked} marked services");     // the base may add a tool of its own
    }
}
