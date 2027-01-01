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
        app.Stand(2026, 12, 31);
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
        // what is certain is linked; "Tagesgeld" to "Eingang" and "Depot ... Sparplan" to "Sparplan" name somebody else on the arriving side, so they are asked and count until answered
        var asked = expected.Select(m => m with { Income = 3700m, Spending = 2160m }).ToList();
        Assert.Equal(asked, await Sums());

        // as it was before the update: nothing linked; the sums count every move twice; then the one run through the history
        await app.Db.ExecAsync("update bookings set transfer_id = null, is_transfer = false, transfer_source = null where user_id = $1", None, p.Id);
        await app.Db.ExecAsync("delete from transfer_runs where user_id = $1", None, p.Id);
        Assert.Equal(expected.Select(m => m with { Income = 4260m, Spending = 2720m }), await Sums());
        var transfers = app.Services.GetRequiredService<TransferService>();
        await transfers.HistoryForAllAsync(None);
        Assert.Equal(asked, await Sums());
        Task<long> Run() => app.Db.ScalarAsync<long>("select count(*) from transfer_run_pairs where user_id = $1", None, p.Id);
        Assert.Equal(3L * 24, await Run());
        var open = await p.OkAsync(p.Get("/api/transfers/candidates"));
        Assert.Equal(2 * 24, open.GetProperty("items").GetArrayLength());

        // the person says yes once to each of the two: the same other side is certain from then on
        async Task<Guid> First(Guid account, decimal amount) => await app.Db.ScalarAsync<Guid>("select id from bookings where account_id = $1 and amount = $2 order by day limit 1", None, account, amount);
        await p.DoneAsync(p.Post("/api/transfers/link", new { firstId = await First(giro, -500m), secondId = await First(savings, 500m) }));
        await p.DoneAsync(p.Post("/api/transfers/link", new { firstId = await First(giro, -200m), secondId = await First(depot, 200m) }));
        await transfers.DetectAsync(p.Id, null, true, None);
        Assert.Equal(expected, await Sums());

        // and had the person's word been there at the run, it would have linked all five of every month
        await app.Db.ExecAsync("update bookings set transfer_id = null, is_transfer = false, transfer_source = null where user_id = $1", None, p.Id);
        await app.Db.ExecAsync("delete from transfer_runs where user_id = $1", None, p.Id);
        await transfers.HistoryForAllAsync(None);
        Assert.Equal(expected, await Sums());
        Assert.Equal(5L * 24, await Run());

        foreach (var (account, amount) in new[] { (giro, 1000m), (house, 500m), (savings, 7000m) })
            await p.OkAsync(p.Post($"/api/accounts/{account}/balances", new { amount, currency = "EUR", asOf = "2026-12-31" }));

        // every place that shows a sum, for November and December. By hand: income 3000, spending 1460, saved 1540 (51.33 %)
        static string Amount(System.Text.Json.JsonElement figures, string of) => figures.GetProperty(of).GetProperty("amount").GetString()!;
        static (string, string, string) Of(System.Text.Json.JsonElement f) => (Amount(f, "income"), Amount(f, "spending"), f.GetProperty("savingsRate").GetString()!);
        // the forecast without a budget goes on as the last months did; the card has no balance and is left out, so 900 + 150 + 250 + 40 = 1340 a month
        var behaviour = (await p.OkAsync(p.Get("/api/forecast?to=2027-01-31"))).GetProperty("behaviour");
        Assert.Equal(("1340.00", "3000"), (behaviour.GetProperty("spendPerMonth").GetString(), behaviour.GetProperty("incomePerMonth").GetString()));
        var budget = await p.OkAsync(p.Post("/api/budgets", new { name = "Alles", amount = 2000m, currency = "EUR", period = "monthly" }));
        Assert.Equal(("1460", "540"), (budget.GetProperty("spent").GetString(), budget.GetProperty("left").GetString()));
        foreach (var at in new[] { "2026-11-15", "2026-12-15" })
            Assert.Equal("1460", (await p.OkAsync(p.Get($"/api/budgets/{budget.GetProperty("id").GetGuid()}?at={at}"))).GetProperty("spent").GetString());
        var start = await p.OkAsync(p.Get("/api/start"));
        Assert.Equal(("3000", "1460", "0.5133"), Of(start.GetProperty("thisMonth").GetProperty("figures")));
        Assert.Equal(("3000", "1460", "0.5133"), Of(start.GetProperty("thisMonth").GetProperty("previous")));
        // what is free: the three balances of 1000 + 500 + 7000, and at the month's end less the 540 the budget has left
        Assert.Equal(("8500", "7960"), (start.GetProperty("available").GetProperty("now").GetString(), start.GetProperty("available").GetProperty("endOfMonth").GetString()));
        foreach (var range in new[] { "from=2026-11-01&to=2026-11-30", "from=2026-12-01&to=2026-12-31" })
        {
            Assert.Equal(("3000", "1460", "0.5133"), Of((await p.OkAsync(p.Get($"/api/analysis?{range}"))).GetProperty("figures")));
            // one account's own figures: the giro pays the rent and the books
            var own = (await p.OkAsync(p.Get($"/api/analysis?{range}&accounts={giro}"))).GetProperty("figures");
            Assert.Equal(("3000", "1050"), (Amount(own, "income"), Amount(own, "spending")));
        }
        var tax = await p.OkAsync(p.Get("/api/tax/years/2026"));
        Assert.Equal((0, 0), (tax.GetProperty("confirmed").GetProperty("count").GetInt32(), tax.GetProperty("suggested").GetProperty("count").GetInt32()));
        // a person the giro is shared with sees the same moves as moves
        var guest = await app.NewPersonAsync("gast" + Guid.NewGuid().ToString("N")[..6]);
        await p.OkAsync(p.Post($"/api/accounts/{giro}/shares", new { person = await app.NameOfAsync(guest), mode = "viewer" }));
        await guest.DoneAsync(guest.Post($"/api/shares/{giro}/accept", new { mode = "viewer" }));
        var shared = (await guest.OkAsync(guest.Get($"/api/bookings?accountId={giro}&from=2026-11-01&to=2026-11-30&limit=100"))).GetProperty("items").EnumerateArray()
            .Where(b => !b.GetProperty("isTransfer").GetBoolean()).Select(b => b.GetProperty("amount").GetString()).Order().ToList();
        Assert.Equal(["-150", "-900", "3000"], shared);
        // "Aufräumen" asks no category of what is a transfer
        var tidy = await (await p.RawGetAsync("/tidy", withCookie: true)).Content.ReadAsStringAsync(None);
        Assert.Contains("Buchladen", tidy);
        Assert.DoesNotContain("Kartenabrechnung", tidy);
        var ownPage = await (await p.RawGetAsync($"/accounts/{giro}", withCookie: true)).Content.ReadAsStringAsync(None);
        Assert.Contains("→ Tagesgeld", ownPage);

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

        // the page: fifty at a time, newest first, searchable; "take all back" names the number and takes back just that
        var first = await p.OkAsync(p.Get("/api/transfers/candidates"));
        Assert.Equal((119, 50), (first.GetProperty("linkedCount").GetInt32(), first.GetProperty("linked").GetArrayLength()));
        var second = await p.OkAsync(p.Get("/api/transfers/candidates?after=" + Uri.EscapeDataString(first.GetProperty("next").GetString()!)));
        Assert.Equal(50, second.GetProperty("linked").GetArrayLength());
        Assert.Equal(24, (await p.OkAsync(p.Get("/api/transfers/candidates?q=paypal"))).GetProperty("linked").GetArrayLength());
        var ask = await (await p.RawGetAsync("/bookings/transfers/apart", withCookie: true)).Content.ReadAsStringAsync(None);
        Assert.Contains("119", ask);

        // the list over all accounts shows a linked move once, as one line with both accounts; one account's list shows its side
        var list = await (await p.RawGetAsync("/bookings", withCookie: true)).Content.ReadAsStringAsync(None);
        Assert.Contains("Giro → Haushalt", list);
        Assert.DoesNotContain("Haushalt ← Giro", list);
        // selecting the one line means both bookings, and the question says so
        var both = System.Text.RegularExpressions.Regex.Match(list, "value=\"([0-9a-f-]{36},[0-9a-f-]{36})\"").Groups[1].Value;
        var bulk = Person.Request(HttpMethod.Post, "/bookings/bulk", null, p.Cookie);
        bulk.Content = new FormUrlEncodedContent(new Dictionary<string, string> { ["do"] = "note", ["ids"] = both, ["_"] = "1" });
        Assert.Contains("1 Umbuchung(en), 2 Buchungen", await (await p.SendRawAsync(bulk)).Content.ReadAsStringAsync(None));
        Assert.Contains("← Giro", await (await p.RawGetAsync($"/accounts/{house}", withCookie: true)).Content.ReadAsStringAsync(None));
    }
}
