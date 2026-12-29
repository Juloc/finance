using System.Globalization;
using System.Net;
using System.Text.Json;
using Finance.Accounts;
using Finance.Expected;
using Finance.Forecast;
using Finance.Owed;
using Finance.Rates;

namespace Finance.Tests;

/// <summary>What is left of a budget goes off its accounts: by what each had in the last three closed periods, evenly while there is nothing, and the accounts together hold the budget to the cent. Invented data only.</summary>
public class BudgetShareTests(FinanceApp app) : IClassFixture<FinanceApp>
{
    private static readonly Guid A = new("00000000-0000-0000-0000-00000000000a"), B = new("00000000-0000-0000-0000-00000000000b"), C = new("00000000-0000-0000-0000-00000000000c");

    private static Account Acc(Guid id, string kind = "current", bool active = true) => new(id, null, kind, "Konto Beispiel", "Beispielbank", "EUR", null, "manual", active, true, null, default, default);

    private static Dictionary<Guid, decimal> Had(decimal a, decimal b, decimal c) => new() { [A] = a, [B] = b, [C] = c };

    private static decimal[] Split(decimal amount, IReadOnlyList<BudgetShare> shares, int digits = 2)
    {
        var parts = BudgetShares.Split(amount, shares, digits);
        return [parts.GetValueOrDefault(A), parts.GetValueOrDefault(B), parts.GetValueOrDefault(C)];
    }

    [Fact]
    public void Several_accounts_share_by_what_each_had_and_the_cents_add_up()
    {
        Account[] all = [Acc(A), Acc(B), Acc(C)];
        var shares = BudgetShares.Of([A, B, C], all, Had(600m, 300m, 100m));
        Assert.Equal([-60m, -30m, -10m], Split(-100m, shares));
        Assert.Equal([-49.99m, -30m, -20m], Split(-99.99m, BudgetShares.Of([A, B, C], all, Had(500m, 300m, 200m))));
        // nothing counted yet: evenly, and the cent that is left goes to one
        var even = BudgetShares.Of([A, B, C], all, Had(0m, 0m, 0m));
        Assert.Equal([-33.34m, -33.33m, -33.33m], Split(-100m, even));
        Assert.Equal([-4m, -3m, -3m], Split(-10m, even, 0));
        // an account that got back more than it spent has none of it
        Assert.Equal([0m, -75m, -25m], Split(-100m, BudgetShares.Of([A, B, C], all, Had(-20m, 30m, 10m))));
    }

    [Fact]
    public void One_account_takes_all_and_a_budget_without_accounts_goes_over_those_one_spends_from()
    {
        Account[] all = [Acc(A), Acc(B, "depot"), Acc(C, active: false)];
        Assert.Equal([0m, -80m, 0m], Split(-80m, BudgetShares.Of([B], all, Had(900m, 0m, 0m))));
        Assert.Equal([-80m, 0m, 0m], Split(-80m, BudgetShares.Of([], all, Had(1m, 500m, 500m))));
        Assert.Equal([-40m, 0m, -40m], Split(-80m, BudgetShares.Of([], [Acc(A), Acc(B, "loan"), Acc(C, "cash")], Had(0m, 0m, 0m))));
    }

    [Fact]
    public void A_warning_takes_the_accounts_part_of_a_budget_and_nothing_of_a_budget_on_another()
    {
        var today = new DateOnly(2026, 12, 10);
        var (mine, other, all) = (Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());
        Move Budget(Guid id, decimal amount, Guid? account) => new(ExpectedGenerator.BudgetSource, id, today.AddDays(10), "Budget Beispiel", amount, "EUR", false, true, false, today.AddDays(-9), account);
        ForecastPlan Plan(params Move[] moves) => new("EUR", today, today.AddDays(90), [new(A, 100m, "EUR", false)], moves, new RateBook([]), [], [Acc(A), Acc(B)], [], false)
        {
            Shares = new Dictionary<Guid, IReadOnlyList<BudgetShare>> { [mine] = [new(A, 1m)], [other] = [new(B, 1m)], [all] = [new(A, 0.5m), new(B, 0.5m)] },
        };
        Assert.Empty(ShortAccounts.Of(Plan(Budget(other, -5000m, B))));
        Assert.Equal(50m, Assert.Single(ShortAccounts.Of(Plan(Budget(mine, -150m, A), Budget(other, -5000m, B)))).Missing);
        var half = Assert.Single(ShortAccounts.Of(Plan(Budget(all, -300m, null))));
        Assert.Equal((today.AddDays(10), 50m), (half.Day, half.Missing));
    }

    private static decimal End(JsonElement forecast) => decimal.Parse(forecast.GetProperty("points").EnumerateArray().Last().GetProperty("plan").GetString()!, CultureInfo.InvariantCulture);

    [Fact]
    public async Task The_accounts_of_a_forecast_together_hold_the_budget_as_the_usual_forecast_does()
    {
        FinanceApp.SkipIfMissing();
        var p = await app.NewPersonAsync("sh" + Guid.NewGuid().ToString("N")[..8]);
        var today = DateOnly.FromDateTime(DateTime.Now);
        var first = new DateOnly(today.Year, today.Month, 1);
        var end = first.AddMonths(1).AddDays(-1);
        string Iso(DateOnly d) => d.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        var (a, b, c) = (await p.AccountAsync("Eins Beispiel"), await p.AccountAsync("Zwei Beispiel"), await p.AccountAsync("Drei Beispiel"));
        foreach (var id in new[] { a, b, c }) await p.OkAsync(p.Post($"/api/accounts/{id}/balances", new { amount = 1000m, currency = "EUR", asOf = Iso(today) }));
        // the three closed months: 600 off the first of which 100 came back on the second, 300 off the second, 200 off the third; what is older does not count
        var original = await p.BookingAsync(a, Iso(first.AddMonths(-1)), -600m);
        var refund = await p.BookingAsync(b, Iso(first.AddMonths(-1).AddDays(1)), 100m, "Erstattung Beispiel");
        await p.DoneAsync(p.Put($"/api/bookings/{refund}/refund-of", new { id = original }));
        await p.BookingAsync(b, Iso(first.AddMonths(-2)), -300m);
        await p.BookingAsync(c, Iso(first.AddMonths(-3)), -200m);
        await p.BookingAsync(c, Iso(first.AddMonths(-4)), -9000m);
        var budget = (await p.OkAsync(p.Post("/api/budgets", new { name = "Alles Beispiel", amount = 99.99m, currency = "EUR", period = "monthly", carry = "off" }))).GetProperty("id").GetGuid();

        async Task<decimal> EndOf(params Guid[] accounts) => End(await p.OkAsync(p.Get($"/api/forecast?to={Iso(end)}" + (accounts.Length > 0 ? "&accounts=" + string.Join(',', accounts) : ""))));
        Assert.Equal(2900.01m, await EndOf());
        Assert.Equal(950.01m, await EndOf(a));
        Assert.Equal(970m, await EndOf(b));
        Assert.Equal(980m, await EndOf(c));
        Assert.Equal(1920.01m, await EndOf(a, b));
        Assert.Equal(2900.01m, await EndOf(a, b, c));

        var html = await (await p.RawGetAsync(new ForecastAddress { Accounts = [a] }.Href(), withCookie: true)).Content.ReadAsStringAsync();
        Assert.Contains("anteilig 50 %", html);
        Assert.Contains($"href=\"/budgets/{budget}\"", html);
        Assert.DoesNotContain("zählen hier ganz", html);

        // the choice of accounts is the field of several; the free accounts together are the usual forecast
        var chooser = await p.RawGetAsync($"/forecast/choose/accounts?go=1&acc={a}&acc={b}", withCookie: true);
        Assert.Equal(HttpStatusCode.SeeOther, chooser.StatusCode);
        var to = chooser.Headers.Location!.OriginalString;
        Assert.Equal(new[] { a, b }.Order(), ForecastAddress.Read(Uri.UnescapeDataString(to[(to.IndexOf("q=", StringComparison.Ordinal) + 2)..])).Accounts!.Order());
        var usual = await p.RawGetAsync($"/forecast/choose/accounts?go=1&acc={a}&acc={b}&acc={c}", withCookie: true);
        Assert.Equal("/forecast", usual.Headers.Location!.OriginalString);
    }
}
