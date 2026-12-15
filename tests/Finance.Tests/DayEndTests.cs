using System.Net;
using Finance.Balances;

namespace Finance.Tests;

/// <summary>The balance at the end of a day (ARCHITECTURE 4): the walk through the booked rows, the anchor of a past day, a missing figure, the person's own rows only, and the filters of the booking list.</summary>
public class DayEndTests(FinanceApp app) : IClassFixture<FinanceApp>
{
    private static DateOnly D(int day) => new(2026, 11, day);

    [Fact]
    public void The_walk_goes_back_from_the_next_figure_and_forward_when_none_follows()
    {
        (DateOnly, decimal)[] measured = [(D(10), 1000m)];
        (DateOnly, decimal)[] daily = [(D(5), -100m), (D(8), 50m), (D(10), -20m)];

        Assert.Equal(1000m, BalanceHistory.At(measured, daily, D(10)));       // the figure's own day includes its bookings
        Assert.Equal(1020m, BalanceHistory.At(measured, daily, D(9)));
        Assert.Equal(970m, BalanceHistory.At(measured, daily, D(5)));
        Assert.Equal(1070m, BalanceHistory.At(measured, daily, D(4)));
        Assert.Equal(1000m, BalanceHistory.At(measured, daily, D(12)));       // after the figure: nothing booked since
        Assert.Equal(900m, BalanceHistory.At(measured, [.. daily, (D(11), -100m)], D(12)));
    }

    [Fact]
    public void A_measured_figure_of_a_past_day_is_what_the_days_before_it_count_from_and_none_is_not_zero()
    {
        (DateOnly, decimal)[] measured = [(D(10), 1000m), (D(20), 5000m)];       // the person corrected the balance later, without bookings in between
        (DateOnly, decimal)[] daily = [(D(5), -100m)];

        Assert.Equal(1100m, BalanceHistory.At(measured, daily, D(4)));           // from the figure of the 10th, not from the 20th
        Assert.Equal(5000m, BalanceHistory.At(measured, daily, D(15)));
        Assert.Null(BalanceHistory.At([], daily, D(4)));
    }

    [Fact]
    public async Task The_day_ends_of_an_account_and_of_all_accounts_in_a_currency()
    {
        FinanceApp.SkipIfMissing();
        var anna = app.Anna;
        // francs, so that the accounts of the other tests of this class are not added in
        var giro = await anna.AccountAsync("Girokonto", "CHF");
        await anna.OkAsync(anna.Post($"/api/accounts/{giro}/balances", new { amount = 1000m, currency = "CHF", asOf = "2026-11-10" }));
        foreach (var (booked, amount) in new[] { ("2026-11-05", -100m), ("2026-11-08", 50m), ("2026-11-10", -20m) })
            await anna.OkAsync(anna.Post("/api/bookings", new { accountId = giro, day = booked, amount, currency = "CHF" }));
        var empty = await anna.AccountAsync("Ohne Stand", "CHF");
        var dollars = await anna.AccountAsync("Dollar", "USD");
        await anna.OkAsync(anna.Post($"/api/accounts/{dollars}/balances", new { amount = 7m, currency = "USD", asOf = "2026-11-10" }));

        var one = await anna.OkAsync(anna.Get($"/api/balances/day-ends?accountId={giro}&days=2026-11-04,2026-11-05,2026-11-09,2026-11-10,2026-11-12"));
        var all = await anna.OkAsync(anna.Get("/api/balances/day-ends?currency=CHF&days=2026-11-09"));
        await anna.OkAsync(anna.Post($"/api/accounts/{empty}/hide"));
        var visible = await anna.OkAsync(anna.Get("/api/balances/day-ends?currency=CHF&days=2026-11-09"));

        Assert.Equal("CHF", one.GetProperty("currency").GetString());
        Assert.Equal(["1070", "970", "1020", "1000", "1000"], one.GetProperty("days").EnumerateArray().Select(d => d.GetProperty("amount").GetString()).ToArray());
        Assert.All(one.GetProperty("days").EnumerateArray(), d => Assert.True(d.GetProperty("complete").GetBoolean()));
        // the account without a figure makes the total incomplete (and adds nothing); the dollar account is not added to francs; a hidden one is not in the total
        var day = all.GetProperty("days").EnumerateArray().Single();
        Assert.Equal("1020", day.GetProperty("amount").GetString());
        Assert.False(day.GetProperty("complete").GetBoolean());
        Assert.True(visible.GetProperty("days").EnumerateArray().Single().GetProperty("complete").GetBoolean());
    }

    [Fact]
    public async Task A_depot_without_a_cash_balance_neither_adds_to_the_day_balance_nor_makes_it_incomplete()
    {
        FinanceApp.SkipIfMissing();
        var anna = app.Anna;
        // a currency no other test uses, so that only these accounts are in the total
        var giro = await anna.AccountAsync("Girokonto Sek", "SEK");
        await anna.OkAsync(anna.Post($"/api/accounts/{giro}/balances", new { amount = 500m, currency = "SEK", asOf = "2026-11-10" }));
        var depot = (await anna.OkAsync(anna.Post("/api/accounts", new { name = "Depot Sek", kind = "depot", currency = "SEK" }))).GetProperty("id").GetGuid();

        var day = (await anna.OkAsync(anna.Get("/api/balances/day-ends?currency=SEK&days=2026-11-10"))).GetProperty("days").EnumerateArray().Single();
        Assert.Equal("500", day.GetProperty("amount").GetString());
        Assert.True(day.GetProperty("complete").GetBoolean());          // the depot has no balance and that is no gap in a cash balance
        var alone = (await anna.OkAsync(anna.Get($"/api/balances/day-ends?accountId={depot}&days=2026-11-10"))).GetProperty("days").EnumerateArray().Single();
        Assert.False(alone.TryGetProperty("amount", out _));
    }

    [Fact]
    public async Task An_account_without_any_figure_gives_no_amount()
    {
        FinanceApp.SkipIfMissing();
        var anna = app.Anna;
        var account = await anna.AccountAsync("Leer");
        await anna.BookingAsync(account, "2026-11-05", -5m);
        await anna.OkAsync(anna.Post($"/api/accounts/{account}/hide"));         // out of the totals of the other tests

        var none = await anna.OkAsync(anna.Get($"/api/balances/day-ends?accountId={account}&days=2026-11-05"));
        var day = none.GetProperty("days").EnumerateArray().Single();

        Assert.False(day.TryGetProperty("amount", out _));                     // no figure is left out, never 0
        Assert.False(day.GetProperty("complete").GetBoolean());
    }

    [Fact]
    public async Task Nobody_reads_the_balance_of_somebody_elses_account_or_adds_it_to_his_own()
    {
        FinanceApp.SkipIfMissing();
        var (anna, ben) = (app.Anna, app.Ben);
        var annaAccount = await anna.AccountAsync("Annas Giro");
        await anna.OkAsync(anna.Post($"/api/accounts/{annaAccount}/balances", new { amount = 123m, currency = "EUR", asOf = "2026-11-10" }));
        var benAccount = await ben.AccountAsync("Bens Giro");
        await ben.OkAsync(ben.Post($"/api/accounts/{benAccount}/balances", new { amount = 5m, currency = "EUR", asOf = "2026-11-10" }));

        var stranger = await ben.Get($"/api/balances/day-ends?accountId={annaAccount}&days=2026-11-10");
        var own = await ben.OkAsync(ben.Get("/api/balances/day-ends?currency=EUR&days=2026-11-10"));

        Assert.Equal(HttpStatusCode.NotFound, stranger.Status);
        Assert.Equal("5", own.GetProperty("days").EnumerateArray().Single().GetProperty("amount").GetString());
    }

    [Fact]
    public async Task The_list_narrows_by_words_direction_and_period_and_only_among_the_persons_own_bookings()
    {
        FinanceApp.SkipIfMissing();
        var (anna, ben) = (app.Anna, app.Ben);
        var account = await anna.AccountAsync("Suchkonto");
        var bakery = await anna.BookingAsync(account, "2026-10-01", -3m, "Bäckerei Sonnenschein");
        var salary = await anna.BookingAsync(account, "2026-10-15", 2000m, "Arbeitgeber Beispiel");
        var late = await anna.BookingAsync(account, "2026-11-02", -9m, "Sonnenstudio");
        var benAccount = await ben.AccountAsync("Bens Suche");
        await ben.BookingAsync(benAccount, "2026-10-01", -1m, "Sonnenschein Bens");

        async Task<Guid[]> Ids(Person who, string query) =>
            [.. (await who.OkAsync(who.Get("/api/bookings?limit=100&" + query))).GetProperty("items").EnumerateArray().Select(b => b.GetProperty("id").GetGuid())];

        Assert.Equal([late, bakery], (await Ids(anna, $"accountId={account}&q=SONNEN")).ToArray());          // case does not matter
        Assert.Equal([salary], await Ids(anna, $"accountId={account}&direction=in"));
        Assert.Equal([late, bakery], await Ids(anna, $"accountId={account}&direction=out"));
        Assert.Equal([salary], await Ids(anna, $"accountId={account}&from=2026-10-10&to=2026-10-31"));
        Assert.DoesNotContain(bakery, await Ids(ben, "q=sonnenschein"));
        Assert.Equal(HttpStatusCode.BadRequest, (await anna.Get("/api/bookings?direction=sideways")).Status);
    }
}
