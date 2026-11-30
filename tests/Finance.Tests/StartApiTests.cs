using System.Globalization;
using System.Net;
using System.Text.Json;
using Base.Data;
using Finance.Hints;
using Microsoft.Extensions.DependencyInjection;

namespace Finance.Tests;

/// <summary>
/// The hints and the start page on a real PostgreSQL (ARCHITECTURE 16.4, 16.8): a budget near and over, the forecast going below zero, the dismissal (30 days, its own key, isolated, purged by the job), the pages of the
/// list, and the start page equal to the single functions that own each figure. Days relative to the clock of the run; invented data only (SEC-06).
/// </summary>
public class StartApiTests(FinanceApp app) : IClassFixture<FinanceApp>
{
    private static readonly CancellationToken None = CancellationToken.None;
    private static DateOnly Today => DateOnly.FromDateTime(DateTime.Now);
    private static string Day(int ahead) => Today.AddDays(ahead).ToString("yyyy-MM-dd");

    private async Task<Person> PersonAsync() => await app.NewPersonAsync("s" + Guid.NewGuid().ToString("N")[..8]);
    private static decimal Num(JsonElement e, string name) => decimal.Parse(e.GetProperty(name).GetString()!, CultureInfo.InvariantCulture);
    private static string[] Codes(JsonElement hints) => [.. hints.EnumerateArray().Select(h => h.GetProperty("code").GetString()!)];

    private static async Task<(Guid Account, Guid Budget)> BudgetedAsync(Person p, decimal spent)
    {
        var account = await p.AccountAsync("Giro");
        await p.OkAsync(p.Post($"/api/accounts/{account}/balances", new { amount = 5000m, currency = "EUR", asOf = Day(0) }));
        var food = (await p.OkAsync(p.Get("/api/categories"))).GetProperty("items").EnumerateArray().Single(c => c.GetProperty("key").GetString() == "food").GetProperty("id").GetGuid();
        var budget = (await p.OkAsync(p.Post("/api/budgets", new { name = "Essen", amount = 100m, currency = "EUR", period = "monthly", carry = "off", categories = new[] { new { id = food, includeChildren = true } } }))).GetProperty("id").GetGuid();
        var booking = await p.BookingAsync(account, Day(0), -spent, "Markt Beispiel");
        await p.OkAsync(p.Put($"/api/bookings/{booking}/category", new { categoryId = food }));
        return (account, budget);
    }

    [Fact]
    public async Task A_budget_is_a_hint_from_80_percent_and_louder_from_100()
    {
        FinanceApp.SkipIfMissing();
        var near = await PersonAsync();
        await BudgetedAsync(near, 85m);
        var hints = (await near.OkAsync(near.Get("/api/hints"))).GetProperty("items");
        Assert.Contains("hint.budget.near", Codes(hints));
        var over = await PersonAsync();
        await BudgetedAsync(over, 120m);
        Assert.Contains("hint.budget.over", Codes((await over.OkAsync(over.Get("/api/hints"))).GetProperty("items")));
        var fine = await PersonAsync();
        await BudgetedAsync(fine, 79m);
        Assert.DoesNotContain(Codes((await fine.OkAsync(fine.Get("/api/hints"))).GetProperty("items")), c => c.StartsWith("hint.budget"));
    }

    [Fact]
    public async Task A_category_far_above_its_usual_is_a_hint_but_only_with_a_history()
    {
        FinanceApp.SkipIfMissing();
        var p = await PersonAsync();
        var account = await p.AccountAsync("Giro");
        var food = (await p.OkAsync(p.Get("/api/categories"))).GetProperty("items").EnumerateArray().Single(c => c.GetProperty("key").GetString() == "food").GetProperty("id").GetGuid();
        async Task SpendAsync(DateOnly day, decimal amount)
        {
            var id = await p.BookingAsync(account, day.ToString("yyyy-MM-dd"), -amount, "Markt Beispiel");
            await p.OkAsync(p.Put($"/api/bookings/{id}/category", new { categoryId = food }));
        }
        await SpendAsync(Today, 400m);
        Assert.DoesNotContain("hint.spending", Codes((await p.OkAsync(p.Get("/api/hints"))).GetProperty("items")));      // no history yet
        var first = new DateOnly(Today.Year, Today.Month, 1);
        for (var i = 1; i <= 3; i++) await SpendAsync(first.AddMonths(-i).AddDays(4), 100m);
        var hint = (await p.OkAsync(p.Get("/api/hints"))).GetProperty("items").EnumerateArray().Single(h => h.GetProperty("code").GetString() == "hint.spending");
        Assert.Equal(food.ToString("N"), hint.GetProperty("args").GetProperty("categoryId").GetString()!.Replace("-", ""));
        Assert.Equal("50", hint.GetProperty("args").GetProperty("usual").GetString());      // the median of six months, three of them empty
    }

    [Fact]
    public async Task The_forecast_going_below_zero_is_a_hint_with_its_day()
    {
        FinanceApp.SkipIfMissing();
        var p = await PersonAsync();
        var account = await p.AccountAsync("Giro");
        await p.OkAsync(p.Post($"/api/accounts/{account}/balances", new { amount = 100m, currency = "EUR", asOf = Day(0) }));
        await p.OkAsync(p.Post("/api/contracts", new { direction = "expense", name = "Miete Beispiel", amount = 500m, currency = "EUR", cycle = "monthly", interval = 1, anchorOn = Day(10), accountId = account }));
        var hint = (await p.OkAsync(p.Get("/api/hints"))).GetProperty("items").EnumerateArray().Single(h => h.GetProperty("code").GetString() == "hint.forecast");
        Assert.Equal(Day(10), hint.GetProperty("args").GetProperty("day").GetString());
        Assert.Equal("-400", hint.GetProperty("args").GetProperty("amount").GetString());
        Assert.Equal("#/forecast", hint.GetProperty("link").GetString());
    }

    [Fact]
    public async Task A_dismissal_hides_for_30_days_by_its_key_and_is_only_the_persons_own_and_the_job_purges_it()
    {
        FinanceApp.SkipIfMissing();
        var (anna, ben) = (await PersonAsync(), await PersonAsync());
        foreach (var p in new[] { anna, ben }) await BudgetedAsync(p, 120m);
        var key = (await anna.OkAsync(anna.Get("/api/hints"))).GetProperty("items")[0].GetProperty("key").GetString()!;
        await anna.DoneAsync(anna.Post("/api/hints/dismiss", new { key }));
        await anna.DoneAsync(anna.Post("/api/hints/dismiss", new { key }));      // again: still one row
        Assert.Equal(0, (await anna.OkAsync(anna.Get("/api/hints"))).GetProperty("items").GetArrayLength());
        Assert.Equal(1, (await ben.OkAsync(ben.Get("/api/hints"))).GetProperty("items").GetArrayLength());      // his own hint is not hidden by hers
        Assert.Equal(Today.AddDays(30), await app.Db.ScalarAsync<DateOnly>("select until from hint_dismissals where user_id = $1", None, anna.Id));
        Assert.Equal(HttpStatusCode.BadRequest, (await anna.Post("/api/hints/dismiss", new { key = "" })).Status);
        // another key shows again; the day passes and the job deletes the row, the hint is back
        await app.Db.ExecAsync("update hint_dismissals set until = $2 where user_id = $1", None, anna.Id, Today);
        await app.Services.GetRequiredService<HintStore>().PurgeAsync(None);
        Assert.Equal(0, await app.Db.ScalarAsync<long>("select count(*) from hint_dismissals where user_id = $1", None, anna.Id));
        Assert.Equal(1, (await anna.OkAsync(anna.Get("/api/hints"))).GetProperty("items").GetArrayLength());
    }

    [Fact]
    public async Task The_list_is_paged_and_a_bank_first_means_rank_order()
    {
        FinanceApp.SkipIfMissing();
        var p = await PersonAsync();
        await BudgetedAsync(p, 120m);
        await p.OkAsync(p.Post("/api/contracts", new { direction = "expense", name = "Miete Beispiel", amount = 9000m, currency = "EUR", cycle = "monthly", interval = 1, anchorOn = Day(10) }));
        var first = await p.OkAsync(p.Get("/api/hints?limit=1"));
        Assert.Equal("hint.budget.over", Codes(first.GetProperty("items"))[0]);
        var second = await p.OkAsync(p.Get($"/api/hints?limit=1&cursor={Uri.EscapeDataString(first.GetProperty("next").GetString()!)}"));
        Assert.Equal("hint.forecast", Codes(second.GetProperty("items"))[0]);
    }

    [Fact]
    public async Task The_start_page_is_the_answer_of_the_single_functions()
    {
        FinanceApp.SkipIfMissing();
        var empty = await PersonAsync();
        var none = await empty.OkAsync(empty.Get("/api/start"));
        Assert.False(none.GetProperty("hasAccounts").GetBoolean());

        var p = await PersonAsync();
        await BudgetedAsync(p, 85m);
        var start = await p.OkAsync(p.Get("/api/start"));
        Assert.True(start.GetProperty("hasAccounts").GetBoolean());
        var wealth = await p.OkAsync(p.Get("/api/wealth"));
        Assert.Equal(wealth.GetProperty("total").GetProperty("amount").GetString(), start.GetProperty("wealth").GetProperty("today").GetProperty("total").GetProperty("amount").GetString());
        var month = await p.OkAsync(p.Get("/api/analysis?period=month"));
        Assert.Equal(month.GetProperty("figures").GetProperty("spending").GetProperty("amount").GetString(), start.GetProperty("thisMonth").GetProperty("figures").GetProperty("spending").GetProperty("amount").GetString());
        var budget = (await p.OkAsync(p.Get("/api/budgets"))).GetProperty("items")[0];
        var tile = start.GetProperty("budgets")[0];
        Assert.Equal((budget.GetProperty("id").GetGuid(), budget.GetProperty("left").GetString()), (tile.GetProperty("id").GetGuid(), tile.GetProperty("left").GetString()));
        var forecast = await p.OkAsync(p.Get($"/api/forecast?to={new DateOnly(Today.Year, Today.Month, 1).AddMonths(1).AddDays(-1):yyyy-MM-dd}"));
        Assert.Equal(forecast.GetProperty("startTotal").GetString(), start.GetProperty("available").GetProperty("now").GetString());
        Assert.Equal(forecast.GetProperty("points").EnumerateArray().Last().GetProperty("plan").GetString(), start.GetProperty("available").GetProperty("endOfMonth").GetString());
        var hints = await p.OkAsync(p.Get("/api/hints"));
        Assert.Equal(hints.GetProperty("items").GetArrayLength(), start.GetProperty("hints").GetProperty("total").GetInt32());
    }

    [Fact]
    public async Task Ben_sees_nothing_of_Anna_on_the_start_page()
    {
        FinanceApp.SkipIfMissing();
        var anna = await PersonAsync();
        var (account, _) = await BudgetedAsync(anna, 120m);
        var ben = await PersonAsync();
        var his = await ben.OkAsync(ben.Get("/api/start"));
        Assert.False(his.GetProperty("hasAccounts").GetBoolean());
        Assert.DoesNotContain(account.ToString(), his.GetRawText());
        Assert.Equal(0, (await ben.OkAsync(ben.Get("/api/hints"))).GetProperty("items").GetArrayLength());
    }
}
