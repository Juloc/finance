using Base.Data;

namespace Finance.Tests;

/// <summary>The whole chain of a bank debit to PayPal (ARCHITECTURE 13.2, "A payment provider"): linked by itself, named by the payment it paid for, counted once. Invented data only (SEC-06).</summary>
public class TransferProviderChainTests(FinanceApp app) : IClassFixture<FinanceApp>
{
    private static readonly CancellationToken None = CancellationToken.None;

    [Fact]
    public Task A_debit_to_paypal_is_linked_named_by_its_payment_and_counted_once() => RunAsync("PayPal");

    [Fact]
    public Task A_paypal_account_named_by_an_email_address_links_the_same_way() => RunAsync("max@example.com");

    [Fact]
    public Task A_payment_two_days_before_the_funding_still_names_the_debit() => RunAsync("PayPal", debitDay: "2026-11-12");

    [Fact]
    public async Task Without_a_covered_payment_the_funding_rows_shop_names_the_debit()
    {
        FinanceApp.SkipIfMissing();
        var p = await app.NewPersonAsync("pp" + Guid.NewGuid().ToString("N")[..8]);
        var bank = await p.AccountAsync("Girokonto");
        var paypal = await p.AccountAsync("PayPal");
        var debit = await p.BookingAsync(bank, "2026-11-10", -23m, "PayPal Europe S.a.r.l. et Cie S.C.A.");
        var funding = await p.BookingAsync(paypal, "2026-11-11", 23m, "Skinport");

        // a shop's name without its purchase is asked, not linked by itself
        await p.OkAsync(p.Post("/api/transfers/detect", new { apply = true }));
        await p.DoneAsync(p.Post("/api/transfers/link", new { firstId = debit, secondId = funding }));

        var list = await (await p.RawGetAsync($"/bookings?accountId={bank}", withCookie: true)).Content.ReadAsStringAsync(None);
        Assert.Contains("Skinport", list);
    }

    private async Task RunAsync(string paypalName, string debitDay = "2026-11-10")
    {
        FinanceApp.SkipIfMissing();
        var p = await app.NewPersonAsync("pp" + Guid.NewGuid().ToString("N")[..8]);
        var bank = await p.AccountAsync("Girokonto");
        var paypal = await p.AccountAsync(paypalName);
        const string Bank = "PayPal Europe S.a.r.l. et Cie S.C.A.";
        var debit = await p.BookingAsync(bank, debitDay, -19m, Bank);
        var funding = await p.BookingAsync(paypal, debitDay, 19m, "Girokonto");
        var payment = await p.BookingAsync(paypal, "2026-11-10", -19m, "Spotify AB");

        await p.OkAsync(p.Post("/api/transfers/detect", new { apply = true }));

        var (t1, t2) = (await app.Db.ScalarAsync<Guid?>("select transfer_id from bookings where id = $1", None, debit), await app.Db.ScalarAsync<Guid?>("select transfer_id from bookings where id = $1", None, funding));
        Assert.NotNull(t1);
        Assert.Equal(t1, t2);
        Assert.Null(await app.Db.ScalarAsync<Guid?>("select transfer_id from bookings where id = $1", None, payment));
        Assert.Equal(Bank, await app.Db.ScalarAsync<string>("select counterparty from bookings where id = $1", None, debit));

        var list = await (await p.RawGetAsync($"/bookings?accountId={bank}", withCookie: true)).Content.ReadAsStringAsync(None);
        var page = await (await p.RawGetAsync($"/bookings/{debit}", withCookie: true)).Content.ReadAsStringAsync(None);
        foreach (var html in new[] { list, page })
        {
            Assert.Contains("Spotify AB", html);
            Assert.Contains("über PayPal", html);
        }
        Assert.Contains("PayPal Europe", page);

        // spending is the payment in the PayPal account, once: the debit and the funding are transfers
        Assert.Equal(-19m, await app.Db.ScalarAsync<decimal>("select coalesce(sum(amount), 0) from counted_rows where user_id = $1", None, p.Id));
        Assert.Equal(1L, await app.Db.ScalarAsync<long>("select count(*) from counted_rows where user_id = $1", None, p.Id));
    }
}
