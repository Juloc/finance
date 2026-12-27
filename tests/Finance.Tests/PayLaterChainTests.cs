using Base.Data;

namespace Finance.Tests;

/// <summary>PayPal "pay in 30 days" (ARCHITECTURE 13.2, "A payment provider"): the purchase counts once, the later debit of the bank does not. Invented data only (SEC-06).</summary>
public class PayLaterChainTests(FinanceApp app) : IClassFixture<FinanceApp>
{
    private static readonly CancellationToken None = CancellationToken.None;
    private const string Bank = "PayPal Europe S.a.r.l. et Cie S.C.A.";

    private async Task<(Person P, Guid Bank, Guid PayPal)> SetupAsync()
    {
        FinanceApp.SkipIfMissing();
        var p = await app.NewPersonAsync("pl" + Guid.NewGuid().ToString("N")[..8]);
        return (p, await p.AccountAsync("Girokonto"), await p.AccountAsync("PayPal"));
    }

    private Task<decimal> SpentAsync(Person p, string from, string to) =>
        app.Db.ScalarAsync<decimal>("select coalesce(-sum(amount), 0) from counted_rows where user_id = $1 and day between $2::date and $3::date", None, p.Id, DateOnly.Parse(from), DateOnly.Parse(to));

    [Fact]
    public async Task A_purchase_paid_thirty_days_later_counts_once_in_its_month_and_in_the_year()
    {
        var (p, bank, paypal) = await SetupAsync();
        await p.BookingAsync(paypal, "2026-09-03", -42.50m, "Beispielladen");
        await p.BookingAsync(bank, "2026-10-03", -42.50m, Bank);

        Assert.Equal(42.50m, await SpentAsync(p, "2026-09-01", "2026-09-30"));
        Assert.Equal(0m, await SpentAsync(p, "2026-10-01", "2026-10-31"));
        Assert.Equal(42.50m, await SpentAsync(p, "2026-01-01", "2026-12-31"));
    }

    [Fact]
    public async Task A_plus_row_on_the_day_of_the_purchase_does_not_make_the_later_debit_count()
    {
        var (p, bank, paypal) = await SetupAsync();
        await p.BookingAsync(paypal, "2026-09-03", -42.50m, "Beispielladen");
        await p.BookingAsync(paypal, "2026-09-03", 42.50m, "Girokonto");
        await p.BookingAsync(bank, "2026-10-03", -42.50m, Bank);

        Assert.Equal(42.50m, await SpentAsync(p, "2026-01-01", "2026-12-31"));
        Assert.Equal(0m, await app.Db.ScalarAsync<decimal>("select coalesce(sum(amount), 0) from counted_rows where user_id = $1 and amount > 0", None, p.Id));
    }
}
