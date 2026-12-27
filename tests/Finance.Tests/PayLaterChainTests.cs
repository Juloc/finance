using Base.Data;
using Finance.Transfers;
using Microsoft.Extensions.DependencyInjection;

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

    private Task<(bool Transfer, string? Source, Guid? TransferId)> MarkAsync(Guid booking) =>
        app.Db.QueryAsync("select is_transfer, transfer_source, transfer_id from bookings where id = $1", r => (r.GetBoolean(0), r.IsDBNull(1) ? null : r.GetString(1), r.IsDBNull(2) ? (Guid?)null : r.GetGuid(2)), None, booking)
            .ContinueWith(t => t.Result.Single());

    private static async Task<string> PageAsync(Person p, Guid booking) => await (await p.RawGetAsync($"/bookings/{booking}", withCookie: true)).Content.ReadAsStringAsync(None);

    [Fact]
    public async Task The_debit_that_arrives_before_the_purchase_is_marked_when_the_purchase_comes_and_counts_again_when_it_is_hidden()
    {
        var (p, bank, paypal) = await SetupAsync();
        var debit = await p.BookingAsync(bank, "2026-10-03", -42.50m, Bank);
        Assert.Equal((false, null, null), await MarkAsync(debit));

        var purchase = await p.BookingAsync(paypal, "2026-09-03", -42.50m, "Beispielladen");

        Assert.Equal((true, "auto", null), await MarkAsync(debit));
        await p.OkAsync(p.Put($"/api/bookings/{purchase}", new { note = "", isIgnored = true }));
        Assert.Equal((false, null, null), await MarkAsync(debit));
        await p.OkAsync(p.Put($"/api/bookings/{purchase}", new { note = "", isIgnored = false }));
        Assert.Equal((true, "auto", null), await MarkAsync(debit));
        await p.DoneAsync(p.Delete($"/api/bookings/{purchase}"));
        Assert.Equal((false, null, null), await MarkAsync(debit));
    }

    [Fact]
    public async Task No_transfer_said_on_the_debit_stays_whatever_looks_again()
    {
        var (p, bank, paypal) = await SetupAsync();
        await p.BookingAsync(paypal, "2026-09-03", -42.50m, "Beispielladen");
        var debit = await p.BookingAsync(bank, "2026-10-03", -42.50m, Bank);

        await p.DoneAsync(p.Put($"/api/bookings/{debit}/transfer", new { mark = false }));
        await p.OkAsync(p.Post("/api/transfers/detect", new { apply = true }));
        await app.Services.GetRequiredService<TransferService>().PayLaterForAllAsync(None);

        Assert.Equal((false, "none", null), await MarkAsync(debit));
    }

    [Fact]
    public async Task Taking_a_late_pair_apart_is_a_no_that_stays()
    {
        var (p, bank, paypal) = await SetupAsync();
        await p.BookingAsync(paypal, "2026-09-03", -42.50m, "Beispielladen");
        var plus = await p.BookingAsync(paypal, "2026-09-03", 42.50m, "Girokonto");
        var debit = await p.BookingAsync(bank, "2026-10-03", -42.50m, Bank);
        Assert.NotNull((await MarkAsync(debit)).TransferId);

        await p.DoneAsync(p.Post("/api/transfers/unlink", new { id = debit }));
        await app.Services.GetRequiredService<TransferService>().PayLaterForAllAsync(None);

        Assert.Equal((false, "none", null), await MarkAsync(debit));
        Assert.Null((await MarkAsync(plus)).TransferId);
    }

    [Fact]
    public async Task What_was_there_before_is_judged_once_by_the_job_and_running_it_again_writes_nothing()
    {
        var (p, bank, paypal) = await SetupAsync();
        var purchase = await p.BookingAsync(paypal, "2026-09-03", -42.50m, "Beispielladen");
        var debit = await p.BookingAsync(bank, "2026-10-03", -42.50m, Bank);
        await app.Db.ExecAsync("update bookings set is_transfer = false, transfer_source = null where user_id = $1", None, p.Id);
        var changed = await app.Db.ScalarAsync<DateTime>("select updated_at from bookings where id = $1", None, debit);
        var transfers = app.Services.GetRequiredService<TransferService>();

        await transfers.PayLaterForAllAsync(None);
        await transfers.PayLaterForAllAsync(None);

        Assert.Equal((true, "auto", null), await MarkAsync(debit));
        Assert.Equal(changed, await app.Db.ScalarAsync<DateTime>("select updated_at from bookings where id = $1", None, debit));
        Assert.Equal((false, null, null), await MarkAsync(purchase));
    }

    [Fact]
    public async Task The_two_bookings_say_what_happened_and_lead_to_each_other()
    {
        var (p, bank, paypal) = await SetupAsync();
        var purchase = await p.BookingAsync(paypal, "2026-09-03", -42.50m, "Beispielladen");
        var debit = await p.BookingAsync(bank, "2026-10-03", -42.50m, Bank);

        var (onDebit, onPurchase) = (await PageAsync(p, debit), await PageAsync(p, purchase));

        Assert.Contains("Bezahlt den Kauf vom", onDebit);
        Assert.Contains($"/bookings/{purchase}", onDebit);
        Assert.Contains("über PayPal", onDebit);
        Assert.Contains("Beispielladen", onDebit);
        Assert.Contains("Abgebucht am", onPurchase);
        Assert.Contains($"/bookings/{debit}", onPurchase);
    }

    [Fact]
    public async Task A_refund_of_the_purchase_lowers_the_spending_and_the_debit_stays_uncounted()
    {
        var (p, bank, paypal) = await SetupAsync();
        var purchase = await p.BookingAsync(paypal, "2026-09-03", -42.50m, "Beispielladen");
        var back = await p.BookingAsync(paypal, "2026-09-20", 12.50m, "Beispielladen");
        await p.DoneAsync(p.Put($"/api/bookings/{back}/refund-of", new { id = purchase }));
        await p.BookingAsync(bank, "2026-10-03", -42.50m, Bank);

        Assert.Equal(30m, await SpentAsync(p, "2026-01-01", "2026-12-31"));
    }

    [Fact]
    public async Task Another_persons_paypal_account_pays_nothing()
    {
        var (p, bank, _) = await SetupAsync();
        var (other, _, theirs) = await SetupAsync();
        await other.BookingAsync(theirs, "2026-09-03", -42.50m, "Beispielladen");

        var debit = await p.BookingAsync(bank, "2026-10-03", -42.50m, Bank);

        Assert.Equal((false, null, null), await MarkAsync(debit));
    }

    [Fact]
    public async Task Looking_again_over_many_bookings_takes_seconds()
    {
        var (p, bank, paypal) = await SetupAsync();
        await app.Db.ExecAsync(
            """
            insert into bookings (id, user_id, account_id, key, status, booking_day, amount, currency, counterparty, counterparty_norm, first_seen_at, updated_at)
            select gen_random_uuid(), $1, case when n % 2 = 0 then $2 else $3 end, 'k' || n, 'booked', date '2016-01-01' + (n % 3650), -(100 + (n * 7919) % 30000) / 100.0, 'EUR',
                   case when n % 10 = 0 then 'PayPal' else 'Laden' end, case when n % 10 = 0 then 'PAYPAL' else 'LADEN' end, now(), now()
            from generate_series(1, 50000) n
            """, None, p.Id, bank, paypal);
        var clock = System.Diagnostics.Stopwatch.StartNew();

        await app.Services.GetRequiredService<TransferService>().PayLaterAsync(p.Id, None);

        Assert.True(clock.Elapsed < TimeSpan.FromSeconds(20), $"took {clock.Elapsed}");
    }
}

