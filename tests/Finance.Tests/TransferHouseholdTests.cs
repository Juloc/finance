using Base.Data;
using Finance.Transfers;
using Microsoft.Extensions.DependencyInjection;

namespace Finance.Tests;

/// <summary>
/// One made-up household over 24 months: three current and savings accounts, a card, PayPal and a depot with a savings plan. A move between them counts nowhere. Every month by hand: income 3000; spending 900 rent, 150 books,
/// 250 groceries, 120 on the card and 40 at PayPal = 1460. Moved between own accounts: 500 + 400 + 120 + 40 + 200 = 1260 each way. Invented data only (SEC-06).
/// </summary>
public class TransferHouseholdTests(FinanceApp app) : IClassFixture<FinanceApp>
{
    private static readonly CancellationToken None = CancellationToken.None;

    private sealed record Month(DateOnly First, decimal Income, decimal Spending);

    [Fact]
    public async Task The_sums_of_two_years_count_no_move_between_own_accounts_also_after_the_run_through_the_history()
    {
        FinanceApp.SkipIfMissing();
        app.Stand(2027, 1, 2);
        var p = await app.NewPersonAsync("haushalt");
        async Task<Guid> Account(string name, string kind) => (await p.OkAsync(p.Post("/api/accounts", new { name, kind, currency = "EUR" }))).GetProperty("id").GetGuid();
        var giro = await Account("Giro", "current");
        var savings = await Account("Tagesgeld", "savings");
        var house = await Account("Haushalt", "current");
        var card = await Account("Kreditkarte", "credit_card");
        var paypal = await Account("PayPal", "wallet");
        var depot = await Account("Depot Nordbroker", "depot");

        for (var i = 0; i < 24; i++)
        {
            var month = new DateOnly(2025, 1, 1).AddMonths(i);
            async Task Book(Guid account, int day, decimal amount, string who) => await p.BookingAsync(account, month.AddDays(day - 1).ToString("yyyy-MM-dd"), amount, who);
            await Book(giro, 1, 3000m, "Beispiel GmbH");
            await Book(giro, 2, -900m, "Vermietung Kiel");
            await Book(giro, 8, -150m, "Buchladen");
            await Book(giro, 5, -500m, "Tagesgeld");
            await Book(savings, 6, 500m, "Eingang");
            await Book(giro, 3, -400m, "Haushalt");
            await Book(house, 3, 400m, "");
            await Book(house, 12, -250m, "Marktladen");
            await Book(card, 10, -120m, "Schuhhaus");
            await Book(giro, 20, -120m, "Kreditkarte Kartenabrechnung");
            await Book(card, 21, 120m, "Einzug");
            await Book(giro, 14, -40m, "PayPal Europe");
            await Book(paypal, 14, 40m, "");
            await Book(paypal, 14, -40m, "Spieleshop");
            await Book(giro, 5, -200m, "Depot Nordbroker Sparplan");
            await Book(depot, 7, 200m, "Sparplan");
        }

        var expected = Enumerable.Range(0, 24).Select(i => new Month(new DateOnly(2025, 1, 1).AddMonths(i), 3000m, 1460m)).ToList();
        Task<List<Month>> Sums() => app.Db.QueryAsync(
            "select date_trunc('month', day)::date, sum(greatest(amount, 0)), sum(greatest(-amount, 0)) from counted_rows where user_id = $1 group by 1 order by 1",
            r => new Month(r.GetFieldValue<DateOnly>(0), r.GetDecimal(1), r.GetDecimal(2)), None, p.Id);
        Assert.Equal(expected, await Sums());

        // as it was before the update: nothing linked; the sums count every move twice; then the one run through the history
        await app.Db.ExecAsync("update bookings set transfer_id = null, is_transfer = false, transfer_source = null where user_id = $1", None, p.Id);
        await app.Db.ExecAsync("delete from transfer_runs where user_id = $1", None, p.Id);
        Assert.Equal(expected.Select(m => m with { Income = 4260m, Spending = 2720m }), await Sums());
        var transfers = app.Services.GetRequiredService<TransferService>();
        await transfers.HistoryForAllAsync(None);
        Assert.Equal(expected, await Sums());
        Assert.Equal(5L * 24, await app.Db.ScalarAsync<long>("select count(*) from transfer_run_pairs where user_id = $1", None, p.Id));

        // taken back on the page: the move counts again and is not linked by itself again
        var one = await app.Db.ScalarAsync<Guid>("select out_booking_id from transfer_run_pairs p join bookings b on b.id = p.out_booking_id where p.user_id = $1 and b.day = date '2026-12-05' and b.amount = -500", None, p.Id);
        var page = await (await p.RawGetAsync("/bookings/transfers", withCookie: true)).Content.ReadAsStringAsync(None);
        Assert.Contains("120 Umbuchungen verbunden", page);
        var request = Person.Request(HttpMethod.Post, "/bookings/transfers", null, p.Cookie);
        request.Content = new FormUrlEncodedContent(new Dictionary<string, string> { ["do"] = "apart", ["first"] = one.ToString("D"), ["_"] = "1" });
        await p.SendRawAsync(request);
        var apart = expected.Select(m => m.First == new DateOnly(2026, 12, 1) ? m with { Income = 3500m, Spending = 1960m } : m).ToList();
        Assert.Equal(apart, await Sums());
        await transfers.DetectAsync(p.Id, null, true, None);
        Assert.Equal(apart, await Sums());

        // the list over all accounts shows a linked move once, as one line with both accounts; one account's list shows its side
        var list = await (await p.RawGetAsync("/bookings", withCookie: true)).Content.ReadAsStringAsync(None);
        Assert.Contains("Giro → Haushalt", list);
        Assert.DoesNotContain("Haushalt ← Giro", list);
        Assert.Contains("← Giro", await (await p.RawGetAsync($"/accounts/{house}", withCookie: true)).Content.ReadAsStringAsync(None));
    }
}
