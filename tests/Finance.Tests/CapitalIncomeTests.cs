using System.Net;
using Base.Data;
using Finance.Depot;
using Finance.Rates;
using Finance.Tax;

namespace Finance.Tests;

/// <summary>The capital income of a year from the ledger and the interest bookings: sales first in, first out, what is unknown, and the rate of each day. Invented data only (SEC-06).</summary>
public class CapitalIncomeTests
{
    private static readonly Guid Giro = Guid.NewGuid(), DepotA = Guid.NewGuid(), DepotB = Guid.NewGuid(), Fund = Guid.NewGuid();
    private static int _order;

    private static DateOnly Day(string text) => DateOnly.ParseExact(text, "yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture);

    private static Trade T(string type, string day, decimal? quantity = null, decimal? amount = null, decimal fees = 0m, decimal taxes = 0m, Guid? depot = null, string currency = "EUR", decimal? costPrice = null, Guid? booking = null) =>
        new(Guid.NewGuid(), depot ?? DepotA, type is "interest" or "tax" ? null : Fund, type, Day(day), quantity, null, amount, fees, taxes, currency, costPrice, "manual", booking, "", DateTimeOffset.UnixEpoch.AddSeconds(++_order));

    private static CapitalReport Report(int year, IReadOnlyList<Trade> trades, IReadOnlyList<InterestBooking>? bookings = null, params (string Day, string Currency, decimal Rate)[] rates) =>
        CapitalIncome.Of(year, trades, bookings ?? [], new RateBook(rates.Select(r => (Day(r.Day), r.Currency, r.Rate))));

    private static decimal Gain(CapitalSale s) => s.Gain!.Value!.Value.Amount;

    [Fact]
    public void Two_purchases_and_a_partial_sale_are_matched_first_in_first_out_with_fees()
    {
        var report = Report(2026, [T("buy", "2026-01-05", 10, 1000, fees: 10), T("buy", "2026-02-05", 10, 1500, fees: 10), T("sell", "2026-03-05", 15, 2400, fees: 15, taxes: 50)]);
        var sale = Assert.Single(report.Sales);
        Assert.Equal(2385m, sale.Proceeds!.Value!.Value.Amount);                       // 2400 less 15 fees, never less the taxes
        Assert.Equal([10m, 5m], sale.Purchases.Select(p => p.Quantity));
        Assert.Equal([1010m, 755m], sale.Purchases.Select(p => p.Cost!.Value!.Value.Amount));   // 1000+10, and half of 1500+10
        Assert.Equal(620m, Gain(sale));
        Assert.Equal(50m, report.TaxTotal.Amount);
        Assert.Equal(620m, report.IncomeTotal.Amount);
    }

    [Fact]
    public void A_loss_is_negative_and_lowers_the_income()
    {
        var report = Report(2026, [T("buy", "2026-01-05", 4, 400, fees: 2), T("sell", "2026-03-05", 4, 300, fees: 3), T("dividend", "2026-04-05", amount: 20)]);
        Assert.Equal(-105m, report.GainTotal.Amount);     // 297 - 402
        Assert.Equal(-85m, report.IncomeTotal.Amount);    // 20 - 105
    }

    [Fact]
    public void Pieces_the_bank_showed_without_a_purchase_are_sold_first_and_their_cost_is_unknown()
    {
        BankPieces Shown(string day, decimal pieces) => new(DepotA, Fund, Day(day), pieces);
        CapitalReport With(IReadOnlyList<Trade> trades, params BankPieces[] shown) => CapitalIncome.Of(2026, trades, [], new RateBook([]), shown);
        List<Trade> trades = [T("buy", "2026-01-05", 10, 1000), T("sell", "2026-03-05", 8, 960)];

        Assert.Equal(160m, Gain(Assert.Single(With(trades, Shown("2026-02-01", 10)).Sales)));          // the bank and the ledger agree
        var older = With(trades, Shown("2026-02-01", 15));                                             // 5 pieces are older than the ledger
        Assert.Equal((1, 0m), (older.UnknownSales, older.GainTotal.Amount));
        Assert.Equal([5m, 3m], Assert.Single(older.Sales).Purchases.Select(p => p.Quantity));
        Assert.Null(older.Sales[0].Purchases[0].TradeId);
        Assert.Equal(1, With(trades, Shown("2026-06-01", 7)).UnknownSales);                            // it also shows later: 2 are left of the ledger, the bank has 7

        Assert.Equal(160m, Gain(Assert.Single(With(trades, Shown("2026-03-06", 10)).Sales)));          // the sale is booked a day later at the bank: no difference
        Assert.Equal(1, With(trades, Shown("2026-03-20", 10)).UnknownSales);                           // two weeks later it is one
        // after a split of 2 the bank shows 20: that is what the 10 have become
        List<Trade> split = [T("buy", "2026-01-05", 10, 1000), T("split", "2026-02-05", 2), T("sell", "2026-03-05", 5, 300)];
        Assert.Equal(50m, Gain(Assert.Single(With(split, Shown("2026-02-20", 20)).Sales)));
        Assert.Equal([5m], Assert.Single(With(split, Shown("2026-02-20", 26)).Sales).Purchases.Select(p => p.Quantity));   // 3 older ones are 6 after the split
    }

    [Fact]
    public void A_split_between_purchase_and_sale_changes_the_pieces_not_the_cost()
    {
        var report = Report(2026, [T("buy", "2026-01-05", 10, 1000), T("split", "2026-02-05", 2), T("sell", "2026-03-05", 5, 300)]);
        Assert.Equal(50m, Gain(Assert.Single(report.Sales)));   // 5 of 20 pieces cost 250
    }

    [Fact]
    public void A_sale_whose_purchase_has_no_price_is_unknown_and_in_no_sum()
    {
        var report = Report(2026, [T("buy", "2026-01-05", 5), T("buy", "2026-01-06", 5, 500), T("sell", "2026-02-05", 7, 900), T("sell", "2026-03-05", 3, 360)]);
        Assert.Equal(1, report.UnknownSales);
        Assert.True(report.Sales.Single(s => s.Quantity == 7).Unknown);
        Assert.Equal(60m, report.GainTotal.Amount);       // only the sale of 3 (cost 300)
        Assert.Equal(60m, report.IncomeTotal.Amount);
        Assert.True(report.GainTotal.Complete);
    }

    [Fact]
    public void A_transfer_between_own_depots_takes_the_purchases_along()
    {
        var report = Report(2026, [T("buy", "2026-01-05", 10, 1000, fees: 5), T("transfer_out", "2026-02-02", 10), T("transfer_in", "2026-02-04", 10, depot: DepotB), T("sell", "2026-03-05", 10, 1200, depot: DepotB)]);
        var sale = Assert.Single(report.Sales);
        Assert.Equal(195m, Gain(sale));
        Assert.Equal((DepotA, Day("2026-01-05")), (sale.Purchases[0].AccountId, sale.Purchases[0].Day));

        // the other side is missing: unknown without a cost price, else the cost price
        Assert.True(Assert.Single(Report(2026, [T("transfer_in", "2026-02-04", 10), T("sell", "2026-03-05", 10, 1200)]).Sales).Unknown);
        Assert.Equal(300m, Gain(Assert.Single(Report(2026, [T("transfer_in", "2026-02-04", 10, costPrice: 90), T("sell", "2026-03-05", 10, 1200)]).Sales)));
    }

    [Fact]
    public void Two_depots_with_the_same_security_stay_apart()
    {
        var report = Report(2026, [T("buy", "2026-01-05", 10, 1000), T("buy", "2026-01-06", 10, 2000, depot: DepotB), T("sell", "2026-03-05", 10, 2100, depot: DepotB)]);
        Assert.Equal(100m, Gain(Assert.Single(report.Sales)));
    }

    [Fact]
    public void Foreign_currency_is_converted_at_the_rate_of_each_day_and_a_missing_rate_leaves_no_figure()
    {
        (string, string, decimal)[] rates = [("2026-01-05", "USD", 1.25m), ("2026-03-05", "USD", 1.10m)];
        var report = Report(2026, [T("buy", "2026-01-05", 10, 1000, currency: "USD"), T("sell", "2026-03-05", 10, 1100, currency: "USD"), T("dividend", "2026-03-05", amount: 11, taxes: 2.75m, currency: "USD")], rates: rates);
        Assert.Equal(200m, Gain(Assert.Single(report.Sales)));     // 1100 / 1.10 - 1000 / 1.25
        Assert.Equal(10m, report.DividendTotal.Amount);
        Assert.Equal(2.5m, report.TaxTotal.Amount);
        Assert.True(report.IncomeTotal.Complete);

        var missing = Report(2026, [T("dividend", "2026-03-05", amount: 11, currency: "CHF"), T("interest", "2026-03-06", amount: 1)], rates: rates);
        Assert.False(missing.DividendTotal.Complete);
        Assert.False(missing.IncomeTotal.Complete);
        Assert.Contains("CHF", missing.IncomeTotal.Missing.Keys);
        Assert.Null(Assert.Single(missing.Dividends).Amount.Value);
        Assert.True(missing.InterestTotal.Complete);
    }

    [Fact]
    public void A_sale_in_January_of_what_was_bought_the_year_before_counts_in_its_own_year()
    {
        Trade[] trades = [T("buy", "2025-11-03", 10, 1000), T("dividend", "2025-12-01", amount: 7), T("sell", "2026-01-07", 10, 1100)];
        var report = Report(2026, trades);
        Assert.Equal(100m, Gain(Assert.Single(report.Sales)));
        Assert.Empty(report.Dividends);
        var before = Report(2025, trades);
        Assert.Empty(before.Sales);
        Assert.Equal(7m, before.IncomeTotal.Amount);
    }

    [Fact]
    public void Interest_that_a_trade_of_the_ledger_names_counts_once()
    {
        var booking = Guid.NewGuid();
        var report = Report(2026, [T("interest", "2026-06-30", amount: 12.50m, booking: booking)],
            [new(booking, Giro, Day("2026-06-30"), 12.50m, "EUR"), new(Guid.NewGuid(), Giro, Day("2026-09-30"), 3m, "EUR")]);
        Assert.Equal(15.50m, report.InterestTotal.Amount);
        Assert.Equal(2, report.Interest.Count);
    }
}

/// <summary>The page of the capital income on a real database: own figures only, and a year without anything.</summary>
public class CapitalIncomePageTests(FinanceApp app) : IClassFixture<FinanceApp>
{
    private static async Task<string> PageAsync(Person p, string url)
    {
        var r = await p.RawGetAsync(url, withCookie: true);
        Assert.Equal(HttpStatusCode.OK, r.StatusCode);
        return WebUtility.HtmlDecode(await r.Content.ReadAsStringAsync(CancellationToken.None)).Replace('\u00a0', ' ');
    }

    private async Task<(Person P, Guid Depot)> PersonAsync(decimal dividend)
    {
        var p = await app.NewPersonAsync("c" + Guid.NewGuid().ToString("N")[..8]);
        var depot = (await p.OkAsync(p.Post("/api/accounts", new { name = "Depot Beispiel", kind = "depot", currency = "EUR" }))).GetProperty("id").GetGuid();
        await p.OkAsync(p.Post($"/api/depots/{depot}/trades", new { type = "dividend", day = "2026-05-04", amount = dividend, currency = "EUR", isin = "XS0000000017", name = "Beispiel-ETF" }));
        return (p, depot);
    }

    [Fact]
    public async Task The_page_shows_the_own_figures_only_and_says_when_a_year_has_none()
    {
        FinanceApp.SkipIfMissing();
        var (p, depot) = await PersonAsync(31.11m);
        await PersonAsync(4242.42m);
        var account = await p.AccountAsync("Tagesgeld");
        await p.OkAsync(p.Get("/api/categories"));
        var booking = (await p.OkAsync(p.Post("/api/bookings", new { accountId = account, day = "2026-06-30", amount = 8.09m, currency = "EUR", counterparty = "Bank Beispiel" }))).GetProperty("id").GetGuid();
        await app.Db.ExecAsync("update bookings set category_id = (select id from categories where user_id = $1 and key = 'income.interest'), category_source = 'manual' where id = $2", CancellationToken.None, p.Id, booking);

        var html = await PageAsync(p, "/tax/2026/capital");
        Assert.Contains("39,20 €", html);                  // 31,11 + 8,09
        Assert.Contains("/bookings/" + booking.ToString("D"), html);
        Assert.Contains("/wealth/depots/" + depot.ToString("D") + "/trades/", html);
        Assert.DoesNotContain("4.242,42", html);
        Assert.Contains("href=\"/tax/2026/capital\"", await PageAsync(p, "/tax/2026"));

        var empty = await PageAsync(p, "/tax/2025/capital");
        Assert.DoesNotContain("31,11", empty);
        Assert.DoesNotContain("/trades/", empty);

        var nobody = await app.NewPersonAsync("c" + Guid.NewGuid().ToString("N")[..8]);
        Assert.DoesNotContain("/tax/2026/capital\"", await PageAsync(nobody, "/tax/2026"));
    }
}
