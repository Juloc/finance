using System.Net;
using System.Text.Json;
using Base.Data;
using Finance.Budgets;
using Microsoft.Extensions.DependencyInjection;

namespace Finance.Tests;

/// <summary>
/// Budgets on a real PostgreSQL (ARCHITECTURE 14.2): the status of a period equals a hand sum over a fixture, each kind of scope and its subtree, a refund inside and outside
/// an account's scope, another currency named and not counted, a pending row not spent, the carry-over in its modes read through the API, the suggestion, what a booking
/// counts toward, and what a merge or a delete of a category does to a scope. Fixed past days, so the figures are the same on every day the tests run. Invented data only (SEC-06).
/// </summary>
public class BudgetApiTests(FinanceApp app) : IClassFixture<FinanceApp>
{
    private static readonly CancellationToken None = CancellationToken.None;

    private async Task<Person> PersonAsync() => await app.NewPersonAsync("b" + Guid.NewGuid().ToString("N")[..8]);

    private static async Task<Dictionary<string, Guid>> TreeAsync(Person p) =>
        (await p.OkAsync(p.Get("/api/categories"))).GetProperty("items").EnumerateArray().ToDictionary(c => c.GetProperty("key").GetString()!, c => c.GetProperty("id").GetGuid());

    private static async Task<Guid> SpendAsync(Person p, Guid account, string day, decimal amount, Guid? category, string counterparty = "Posten Beispiel")
    {
        var id = await p.BookingAsync(account, day, amount, counterparty);
        if (category is { } c) await p.OkAsync(p.Put($"/api/bookings/{id}/category", new { categoryId = c }));
        else await p.OkAsync(p.Put($"/api/bookings/{id}/category", new { categoryId = (Guid?)null }));
        return id;
    }

    private static Task<JsonElement> BudgetAsync(Person p, object body) => p.OkAsync(p.Post("/api/budgets", body));

    private static object Food(Guid category, bool children = true) => new[] { new { id = category, includeChildren = children } };

    private static string Text(JsonElement e, string name) => e.GetProperty(name).GetString()!;

    /// <summary>The fixture of two months: October and November 2026, in two categories, with a refund, a split, an ignored row, an incoming one and a second currency.</summary>
    private async Task<(Person P, Guid Account, Guid Other, Dictionary<string, Guid> Tree, Guid Original)> FixtureAsync()
    {
        var p = await PersonAsync();
        var (account, other) = (await p.AccountAsync("Giro"), await p.AccountAsync("Zweitkonto"));
        var tree = await TreeAsync(p);
        var (food, groceries, leisure) = (tree["food"], tree["food.groceries"], tree["leisure"]);
        // October: 100 + 30 + 77 + 5; November: 50 + 20.50; a refund of 10 on the 50; an ignored 999; an incoming 1000 that is no refund; a split of 40 (30 food, 10 leisure)
        await SpendAsync(p, account, "2026-10-05", -100m, food);
        await SpendAsync(p, account, "2026-10-20", -30m, groceries);
        await SpendAsync(p, account, "2026-10-21", -77m, leisure);
        await SpendAsync(p, account, "2026-10-22", -5m, null);
        var original = await SpendAsync(p, account, "2026-11-03", -50m, food);
        await SpendAsync(p, account, "2026-11-10", -20.5m, groceries);
        var refund = await p.BookingAsync(account, "2026-11-12", 10m, "Erstattung Beispiel");
        await p.DoneAsync(p.Put($"/api/bookings/{refund}/refund-of", new { id = original }));
        var ignored = await SpendAsync(p, account, "2026-11-14", -999m, food);
        await p.OkAsync(p.Put($"/api/bookings/{ignored}", new { note = "", isIgnored = true }));
        await p.BookingAsync(account, "2026-11-15", 1000m, "Gehalt Beispiel");
        var split = await SpendAsync(p, account, "2026-11-16", -40m, food);
        await p.DoneAsync(p.Put($"/api/bookings/{split}/lines", new { lines = new[] { new { amount = -30m, categoryId = groceries, note = "" }, new { amount = -10m, categoryId = leisure, note = "" } } }));
        return (p, account, other, tree, original);
    }

    // ---- what a period counts

    [Fact]
    public async Task The_status_of_a_period_equals_a_hand_sum_and_leaves_out_what_does_not_count()
    {
        FinanceApp.SkipIfMissing();
        var (p, _, _, tree, _) = await FixtureAsync();

        var food = await BudgetAsync(p, new { name = "Essen", amount = 300m, currency = "EUR", period = "monthly", categories = Food(tree["food"]) });
        var november = await p.OkAsync(p.Get($"/api/budgets/{food.GetProperty("id").GetGuid()}?at=2026-11-15"));
        var october = await p.OkAsync(p.Get($"/api/budgets/{food.GetProperty("id").GetGuid()}?at=2026-10-15"));

        // November: 50 + 20.50 + 30 (the split's line) - 10 (the refund, under its original's category); the 999 is ignored, the 1000 is no refund, the 10 of leisure is another category
        Assert.Equal(new[] { "2026-11-01", "2026-11-30", "90.5", "0", "300", "209.5", "ok" }, new[] {"periodStart", "periodEnd", "spent", "carriedIn", "effective", "left", "state" }.Select(n => Text(november, n)));
        Assert.Equal((30.17m, 16), (november.GetProperty("percent").GetDecimal(), november.GetProperty("daysLeft").GetInt32()));
        Assert.Equal("13.09", Text(november, "perDay"));                                                // 209.50 / 16 days, to the cent
        Assert.Equal("130", Text(october, "spent"));                                                    // 100 + 30; the 77 of leisure and the uncategorised 5 are not food
        Assert.Equal(6, november.GetProperty("history").GetArrayLength());
        Assert.Equal(["130", "90.5"], november.GetProperty("history").EnumerateArray().TakeLast(2).Select(h => Text(h, "spent")));
        // the same through the list
        var listed = (await p.OkAsync(p.Get("/api/budgets?at=2026-11-15"))).GetProperty("items").EnumerateArray().Single();
        Assert.Equal("90.5", Text(listed, "spent"));
        Assert.False(listed.TryGetProperty("history", out _));
    }

    [Fact]
    public async Task A_budget_without_a_scope_counts_all_spending_and_a_category_without_its_children_counts_only_itself()
    {
        FinanceApp.SkipIfMissing();
        var (p, _, _, tree, _) = await FixtureAsync();

        var all = await BudgetAsync(p, new { name = "Alles", amount = 500m, currency = "EUR", period = "monthly" });
        var alone = await BudgetAsync(p, new { name = "Nur Essen", amount = 500m, currency = "EUR", period = "monthly", categories = Food(tree["food"], false) });
        var near = await BudgetAsync(p, new { name = "Knapp", amount = 100m, currency = "EUR", period = "monthly", categories = Food(tree["food"]) });
        string At(JsonElement b, string day) => Text(p.OkAsync(p.Get($"/api/budgets/{b.GetProperty("id").GetGuid()}?at={day}")).Result, "spent");

        // all spending of October: 100 + 30 + 77 + 5 = 212; of November: 50 + 20.5 + 40 (the split's lines) - 10 = 100.5, not the 999 and not the 1000
        Assert.Equal(("212", "100.5"), (At(all, "2026-10-15"), At(all, "2026-11-15")));
        // food alone, without its groceries: October 100, November 50 - 10 (the refund follows its original's category)
        Assert.Equal(("100", "40"), (At(alone, "2026-10-15"), At(alone, "2026-11-15")));
        var status = await p.OkAsync(p.Get($"/api/budgets/{near.GetProperty("id").GetGuid()}?at=2026-11-15"));
        Assert.Equal(("90.5", 90.5m, "near"), (Text(status, "spent"), status.GetProperty("percent").GetDecimal(), Text(status, "state")));
        // more spent than the budget: over, and the remainder is negative
        var tight = await p.OkAsync(p.Put($"/api/budgets/{near.GetProperty("id").GetGuid()}", new { name = "Knapp", amount = 60m, currency = "EUR", period = "monthly", categories = Food(tree["food"]) }));
        var over = await p.OkAsync(p.Get($"/api/budgets/{tight.GetProperty("id").GetGuid()}?at=2026-11-15"));
        Assert.Equal(("over", "-30.5", 150.83m), (Text(over, "state"), Text(over, "left"), over.GetProperty("percent").GetDecimal()));
        Assert.False(over.TryGetProperty("perDay", out _));
    }

    [Fact]
    public async Task Every_kind_of_scope_narrows_and_the_kinds_are_combined_with_and()
    {
        FinanceApp.SkipIfMissing();
        var (p, account, other, tree, _) = await FixtureAsync();
        var (merchant, collection) = ((await p.OkAsync(p.Post("/api/merchants", new { name = "Wochenmarkt Beispiel" }))).GetProperty("merchant").GetProperty("id").GetGuid(),
            (await p.OkAsync(p.Post("/api/collections", new { name = "Urlaub" }))).GetProperty("id").GetGuid());
        var market = await SpendAsync(p, other, "2026-11-20", -12m, tree["food.groceries"], "Wochenmarkt Beispiel");
        await p.OkAsync(p.Post($"/api/collections/{collection}/bookings", new { ids = new[] { market } }));
        async Task<string> Of(object body)
        {
            var made = await BudgetAsync(p, body);
            return Text(await p.OkAsync(p.Get($"/api/budgets/{made.GetProperty("id").GetGuid()}?at=2026-11-20")), "spent");
        }

        Assert.Equal("12", await Of(new { name = "Zweitkonto", amount = 1000m, currency = "EUR", period = "monthly", accounts = new[] { other } }));
        Assert.Equal("100.5", await Of(new { name = "Giro", amount = 1000m, currency = "EUR", period = "monthly", accounts = new[] { account } }));
        Assert.Equal("12", await Of(new { name = "Markt", amount = 1000m, currency = "EUR", period = "monthly", merchants = new[] { merchant } }));
        Assert.Equal("12", await Of(new { name = "Urlaub", amount = 1000m, currency = "EUR", period = "monthly", collections = new[] { collection } }));
        // AND between kinds: groceries on the second account is the market's 12; food on the first account is November's food there (90.5 with the split's line)
        Assert.Equal("12", await Of(new { name = "Essen Zweitkonto", amount = 1000m, currency = "EUR", period = "monthly", categories = Food(tree["food"]), accounts = new[] { other } }));
        Assert.Equal("90.5", await Of(new { name = "Essen Giro", amount = 1000m, currency = "EUR", period = "monthly", categories = Food(tree["food"]), accounts = new[] { account } }));
        Assert.Equal("0", await Of(new { name = "Leer", amount = 1000m, currency = "EUR", period = "monthly", categories = Food(tree["leisure"]), accounts = new[] { other } }));
        // OR inside a kind: the two accounts together
        Assert.Equal("112.5", await Of(new { name = "Beide", amount = 1000m, currency = "EUR", period = "monthly", accounts = new[] { account, other } }));
    }

    [Fact]
    public async Task A_refund_counts_only_when_the_account_of_its_original_does_and_never_widens_a_scope()
    {
        FinanceApp.SkipIfMissing();
        var p = await PersonAsync();
        var (a, b) = (await p.AccountAsync("A"), await p.AccountAsync("B"));
        var food = (await TreeAsync(p))["food"];
        var original = await SpendAsync(p, a, "2026-11-03", -50m, food);
        var refund = await p.BookingAsync(b, "2026-11-12", 10m, "Erstattung Beispiel");                       // the money came back on the other account
        await p.DoneAsync(p.Put($"/api/bookings/{refund}/refund-of", new { id = original }));

        async Task<string> Of(Guid account) => Text(await p.OkAsync(p.Get($"/api/budgets/{(await BudgetAsync(p, new { name = "K" + account, amount = 100m, currency = "EUR", period = "monthly", accounts = new[] { account } })).GetProperty("id").GetGuid()}?at=2026-11-20")), "spent");

        Assert.Equal("40", await Of(a));            // the original's account: the refund counts
        Assert.Equal("0", await Of(b));             // the refund's own account has nothing to reduce, and a refund never counts as spending
    }

    [Fact]
    public async Task Another_currency_is_not_counted_and_named_and_a_pending_row_is_not_spent_yet()
    {
        FinanceApp.SkipIfMissing();
        var p = await PersonAsync();
        var (eur, usd) = (await p.AccountAsync("Euro"), await p.AccountAsync("Dollar", "USD"));
        var food = (await TreeAsync(p))["food"];
        await SpendAsync(p, eur, "2026-11-03", -50m, food);
        var pending = await SpendAsync(p, eur, "2026-11-04", -25m, food);
        foreach (var amount in new[] { -7m, -8m, -9m })
        {
            var id = (await p.OkAsync(p.Post("/api/bookings", new { accountId = usd, day = "2026-11-05", amount, currency = "USD", counterparty = "Posten Dollar" }))).GetProperty("id").GetGuid();
            await p.OkAsync(p.Put($"/api/bookings/{id}/category", new { categoryId = food }));
        }
        await app.Db.ExecAsync("update bookings set status = 'pending' where id = $1", None, pending);
        var made = await BudgetAsync(p, new { name = "Essen", amount = 200m, currency = "EUR", period = "monthly", categories = Food(food) });

        var status = await p.OkAsync(p.Get($"/api/budgets/{made.GetProperty("id").GetGuid()}?at=2026-11-20"));

        Assert.Equal("50", Text(status, "spent"));                                                       // not the 25 that is only announced, not the dollars at 1:1
        var others = status.GetProperty("otherCurrencies").EnumerateArray().Single();
        Assert.Equal(("USD", 3L), (Text(others, "currency"), others.GetProperty("bookings").GetInt64()));
    }

    [Fact]
    public async Task A_budget_is_counted_only_between_its_own_start_and_end_days()
    {
        FinanceApp.SkipIfMissing();
        var (p, _, _, tree, _) = await FixtureAsync();
        var made = await BudgetAsync(p, new { name = "Kurz", amount = 100m, currency = "EUR", period = "monthly", startsOn = "2026-11-08", endsOn = "2026-11-20", categories = Food(tree["food"]) });
        var id = made.GetProperty("id").GetGuid();

        // from the 8th to the 20th only: the 20.50 of the 10th, the refund of the 12th and the split line of the 16th (the 50 of the 3rd is before the start)
        Assert.Equal("40.5", Text(await p.OkAsync(p.Get($"/api/budgets/{id}?at=2026-11-15")), "spent"));
        // after its end the period is the last one it had
        var later = await p.OkAsync(p.Get($"/api/budgets/{id}?at=2026-12-20"));
        Assert.Equal(("2026-11-01", "40.5"), (Text(later, "periodStart"), Text(later, "spent")));
    }

    // ---- carry-over

    [Fact]
    public async Task Carry_over_adds_what_was_left_in_the_modes_and_from_the_start_it_names()
    {
        FinanceApp.SkipIfMissing();
        var (p, _, _, tree, _) = await FixtureAsync();
        async Task<JsonElement> StatusOf(object body, string at = "2026-11-15") =>
            await p.OkAsync(p.Get($"/api/budgets/{(await BudgetAsync(p, body)).GetProperty("id").GetGuid()}?at={at}"));
        object Body(decimal amount, string carry, string start = "from_date", string from = "2026-10-01") =>
            new { name = $"U{Guid.NewGuid():N}"[..12], amount, currency = "EUR", period = "monthly", categories = Food(tree["food"]), carry, carryStart = start, carryFrom = start == "from_date" ? from : null };

        // October's food was 130; with 300 a month 170 is left; November's 90.50 are spent of 470
        var full = await StatusOf(Body(300m, "full"));
        Assert.Equal(("170", "470", "90.5", "379.5", 19.26m), (Text(full, "carriedIn"), Text(full, "effective"), Text(full, "spent"), Text(full, "left"), full.GetProperty("percent").GetDecimal()));
        // 100 a month: October overspent by 30; full carries the deficit, positive forgets it, off has none
        Assert.Equal(("-30", "70"), (Text(await StatusOf(Body(100m, "full")), "carriedIn"), Text(await StatusOf(Body(100m, "full")), "effective")));
        Assert.Equal(("0", "100"), (Text(await StatusOf(Body(100m, "positive")), "carriedIn"), Text(await StatusOf(Body(100m, "positive")), "effective")));
        Assert.Equal("0", Text(await StatusOf(Body(300m, "off")), "carriedIn"));
        // the starts: this period ignores October; a date inside October takes the whole of October; the first start is the day it was made (November): nothing before
        Assert.Equal("0", Text(await StatusOf(Body(300m, "full", "this_period")), "carriedIn"));
        Assert.Equal("170", Text(await StatusOf(Body(300m, "full", "from_date", "2026-10-17")), "carriedIn"));
        Assert.Equal("0", Text(await StatusOf(Body(300m, "full", "first")), "carriedIn"));
        // and a budget that starts in September has September (nothing spent: 300) and October (130 of 600): 470 carried into November
        var early = await StatusOf(new { name = "Frueh", amount = 300m, currency = "EUR", period = "monthly", categories = Food(tree["food"]), carry = "full", startsOn = "2026-09-01" });
        Assert.Equal("470", Text(early, "carriedIn"));
        // the carry is a calculation: correcting a booking changes the next answer and nothing is written
        var id = early.GetProperty("id").GetGuid();
        Assert.Equal(0L, await app.Db.ScalarAsync<long>("select count(*) from information_schema.columns where table_name = 'budgets' and column_name in ('spent', 'carried_in')", None));
        Assert.Equal("470", Text(await p.OkAsync(p.Get($"/api/budgets/{id}?at=2026-11-15")), "carriedIn"));
    }

    // ---- the suggestion

    [Fact]
    public async Task The_suggestion_is_made_from_the_closed_periods_after_the_first_booking_and_rounds_up()
    {
        FinanceApp.SkipIfMissing();
        var p = await PersonAsync();
        var account = await p.AccountAsync();
        var food = (await TreeAsync(p))["food"];
        var first = new DateOnly(DateTime.Now.Year, DateTime.Now.Month, 1);
        DateOnly Back(int months) => first.AddMonths(-months);
        // the three months before this one, on their first day: 90, 100 and 110, oldest first; a month before them there is no booking at all
        await SpendAsync(p, account, Back(3).ToString("yyyy-MM-dd"), -90m, food);
        await SpendAsync(p, account, Back(2).ToString("yyyy-MM-dd"), -100m, food);
        await SpendAsync(p, account, Back(1).ToString("yyyy-MM-dd"), -110m, food);
        await SpendAsync(p, account, first.ToString("yyyy-MM-dd"), -999m, food);                      // this month is not closed: it must not count

        var s = await p.OkAsync(p.Post("/api/budgets/suggest", new { currency = "EUR", period = "monthly", categories = Food(food) }));

        Assert.Equal(("103.33", "110", 3, 0), (Text(s, "average"), Text(s, "suggested"), s.GetProperty("periodsUsed").GetInt32(), s.GetProperty("outliersDamped").GetInt32()));      // (90 + 2 × 100 + 3 × 110) / 6
        Assert.Equal(["90", "100", "110"], s.GetProperty("periods").EnumerateArray().Select(x => Text(x, "spent")));
        var none = await p.OkAsync(p.Post("/api/budgets/suggest", new { currency = "USD", period = "monthly" }));
        Assert.Equal(("0", 0), (Text(none, "suggested"), none.GetProperty("periodsUsed").GetInt32()));
        Assert.Equal(HttpStatusCode.BadRequest, (await p.Post("/api/budgets/suggest", new { currency = "EUR", period = "custom" })).Status);
    }

    // ---- by hand

    [Fact]
    public async Task A_budget_is_validated_changed_and_deleted_and_its_bookings_are_the_ones_it_counts()
    {
        FinanceApp.SkipIfMissing();
        var (p, _, _, tree, original) = await FixtureAsync();

        var bad = await p.Post("/api/budgets", new { name = "", amount = -1m, currency = "EU", period = "daily", carry = "x", carryStart = "from_date", startsOn = "2026-11-10", endsOn = "2026-11-01" });
        Assert.Equal(HttpStatusCode.BadRequest, bad.Status);
        Assert.Equal(new[] { "amount", "carryFrom", "carry", "currency", "endsOn", "name", "period" }.Order(), bad.Body.GetProperty("fields").EnumerateObject().Select(f => f.Name).Order());
        Assert.Equal(["anchorOn", "lengthDays"], (await p.Post("/api/budgets", new { name = "x", amount = 1m, currency = "EUR", period = "custom" })).Body.GetProperty("fields").EnumerateObject().Select(f => f.Name).Order());
        Assert.Equal(["anchorOn"], (await p.Post("/api/budgets", new { name = "x", amount = 1m, currency = "EUR", period = "pay_cycle" })).Body.GetProperty("fields").EnumerateObject().Select(f => f.Name));

        var made = await BudgetAsync(p, new { name = "Essen", amount = 300m, currency = "EUR", period = "pay_cycle", anchorOn = "2026-01-25", categories = Food(tree["food"]) });
        var id = made.GetProperty("id").GetGuid();
        Assert.Equal(("2026-10-25", "2026-11-24"), (Text(await p.OkAsync(p.Get($"/api/budgets/{id}?at=2026-11-15")), "periodStart"), Text(await p.OkAsync(p.Get($"/api/budgets/{id}?at=2026-11-15")), "periodEnd")));

        var counted = (await p.OkAsync(p.Get($"/api/budgets/{id}/bookings?at=2026-11-15"))).GetProperty("items").EnumerateArray().Select(b => b.GetProperty("id").GetGuid()).ToHashSet();
        Assert.Contains(original, counted);
        Assert.Equal(4, counted.Count);                                                               // the 50, the 20.50, the refund and the split of November; October's are before the 25th, the ignored one is out

        var monthly = await p.OkAsync(p.Put($"/api/budgets/{id}", new { name = "Essen", amount = 250m, currency = "EUR", period = "monthly", categories = Food(tree["food"]), isActive = false }));
        Assert.Equal((false, "250"), (monthly.GetProperty("isActive").GetBoolean(), Text(monthly, "amount")));
        Assert.Equal(HttpStatusCode.NoContent, (await p.Delete($"/api/budgets/{id}")).Status);
        Assert.Equal(HttpStatusCode.NotFound, (await p.Get($"/api/budgets/{id}")).Status);
        Assert.Equal(0L, await app.Db.ScalarAsync<long>("select count(*) from budget_categories where budget_id = $1", None, id));
        Assert.Equal(["budget.created", "budget.deleted"], await app.Db.QueryAsync("select action from app_audit where user_id = $1 and action like 'budget.%' order by at", r => r.GetString(0), None, p.Id));
    }

    // ---- what a booking counts toward

    [Fact]
    public async Task A_booking_says_which_budgets_it_counts_toward_and_which_contract_it_pays()
    {
        FinanceApp.SkipIfMissing();
        var (p, _, _, tree, original) = await FixtureAsync();
        var food = await BudgetAsync(p, new { name = "Essen", amount = 300m, currency = "EUR", period = "monthly", categories = Food(tree["food"]) });
        await BudgetAsync(p, new { name = "Freizeit", amount = 100m, currency = "EUR", period = "monthly", categories = Food(tree["leisure"]) });
        await BudgetAsync(p, new { name = "Pausiert", amount = 100m, currency = "EUR", period = "monthly", isActive = false });
        await BudgetAsync(p, new { name = "Dollar", amount = 100m, currency = "USD", period = "monthly" });

        var detail = await p.OkAsync(p.Get($"/api/bookings/{original}"));

        var hits = detail.GetProperty("budgets").EnumerateArray().ToArray();
        Assert.Equal(["Essen"], hits.Select(h => Text(h, "name")));
        Assert.Equal(("2026-11-01", "2026-11-30", food.GetProperty("id").GetGuid()), (Text(hits[0], "periodStart"), Text(hits[0], "periodEnd"), hits[0].GetProperty("id").GetGuid()));
        Assert.False(detail.TryGetProperty("contract", out _));            // no contract: nothing is sent
        // an income that is no refund counts toward nothing
        var income = (await p.OkAsync(p.Get("/api/bookings?q=Gehalt"))).GetProperty("items")[0].GetProperty("id").GetGuid();
        Assert.Empty((await p.OkAsync(p.Get($"/api/bookings/{income}"))).GetProperty("budgets").EnumerateArray());
    }

    // ---- the rest of a period to a savings goal

    [Fact]
    public async Task What_is_left_of_a_closed_period_goes_to_the_goal_once()
    {
        FinanceApp.SkipIfMissing();
        var (p, _, _, tree, _) = await FixtureAsync();
        var store = app.Services.GetRequiredService<BudgetStore>();
        var goal = Guid.NewGuid();
        await app.Db.ExecAsync("insert into savings_goals (id, user_id, name, target, currency, saved, created_at, updated_at) values ($1, $2, 'Ziel Beispiel', 5000, 'EUR', 10, now(), now())", None, goal, p.Id);
        object Body(string currency, Guid to) => new { name = "Essen", amount = 200m, currency, period = "monthly", categories = Food(tree["food"]), endsOn = "2026-11-30", restGoalId = to };

        Assert.Equal("budget.goal_currency", (await p.Post("/api/budgets", Body("USD", goal))).Body.GetProperty("fields").GetProperty("restGoalId").GetString());
        var id = (await BudgetAsync(p, Body("EUR", goal))).GetProperty("id").GetGuid();
        var stranger = await PersonAsync();
        Assert.Equal(HttpStatusCode.NotFound, (await stranger.Post("/api/budgets", new { name = "Fremd", amount = 1m, currency = "EUR", period = "monthly", restGoalId = goal })).Status);

        // chosen today: a period that closed before is never moved
        Task<decimal> Saved() => app.Db.ScalarAsync<decimal>("select saved from savings_goals where id = $1", None, goal);
        await app.Db.ExecAsync("update budgets set rest_since = '2026-12-10' where id = $1", None, id);
        Assert.Equal((0, 10m), (await store.SaveRestsAsync(p.Id, None), await Saved()));

        // from October on: 200 - 130 and 200 - 90.50 (the hand sums of the fixture), each once and with its step
        await app.Db.ExecAsync("update budgets set rest_since = '2026-10-07' where id = $1", None, id);
        Assert.Equal((2, 189.5m), (await store.SaveRestsAsync(p.Id, None), await Saved()));
        Assert.Equal((0, 189.5m), (await store.SaveRestsAsync(p.Id, None), await Saved()));
        Assert.Equal([70m, 109.5m], await app.Db.QueryAsync("select amount from budget_rests where budget_id = $1 order by period_start", r => r.GetDecimal(0), None, id));
        Assert.Equal(2L, await app.Db.ScalarAsync<long>("select count(*) from savings_goal_steps where goal_id = $1", None, goal));

        // without its goal the budget stays
        await app.Db.ExecAsync("delete from savings_goals where id = $1", None, goal);
        Assert.False((await p.OkAsync(p.Get($"/api/budgets/{id}"))).TryGetProperty("restGoalId", out var none) && none.ValueKind != JsonValueKind.Null);
    }

    [Fact]
    public async Task A_project_counts_all_of_its_span_and_shows_it_before_and_after()
    {
        FinanceApp.SkipIfMissing();
        var (p, _, _, tree, _) = await FixtureAsync();
        var id = (await BudgetAsync(p, new { name = "Umbau", amount = 300m, currency = "EUR", period = "project", startsOn = "2026-10-10", endsOn = "2026-11-10", categories = Food(tree["food"]) })).GetProperty("id").GetGuid();
        foreach (var at in new[] { "2026-09-01", "2026-10-20", "2026-12-20" })
        {
            var b = await p.OkAsync(p.Get($"/api/budgets/{id}?at={at}"));
            Assert.Equal(new[] { "2026-10-10", "2026-11-10" }, new[] { Text(b, "periodStart"), Text(b, "periodEnd") });
        }
        Assert.Equal("100.5", Text(await p.OkAsync(p.Get($"/api/budgets/{id}?at=2026-11-10")), "spent"));       // 30 + 50 + 20.50; the refund came two days after the end
    }

    // ---- categories

    [Fact]
    public async Task Merging_a_category_moves_the_scopes_that_name_it_and_a_category_a_budget_names_cannot_be_deleted()
    {
        FinanceApp.SkipIfMissing();
        var (p, _, _, tree, _) = await FixtureAsync();
        var (bakery, restaurants) = (tree["food.bakery"], tree["food.restaurants"]);
        var both = await BudgetAsync(p, new { name = "Beides", amount = 50m, currency = "EUR", period = "monthly", categories = new[] { new { id = bakery, includeChildren = false }, new { id = restaurants, includeChildren = true } } });
        var one = await BudgetAsync(p, new { name = "Eines", amount = 50m, currency = "EUR", period = "monthly", categories = new[] { new { id = bakery, includeChildren = false } } });

        Assert.Equal("category.in_use", (await p.Delete($"/api/categories/{bakery}")).Body.GetProperty("error").GetString());
        await p.DoneAsync(p.Post($"/api/categories/{bakery}/merge", new { targetId = restaurants, archive = false }));

        var moved = (await p.OkAsync(p.Get($"/api/budgets/{both.GetProperty("id").GetGuid()}"))).GetProperty("scope").GetProperty("categories").EnumerateArray().ToArray();
        Assert.Equal([(restaurants, true)], moved.Select(c => (c.GetProperty("id").GetGuid(), c.GetProperty("includeChildren").GetBoolean())));      // one row: a subtree wins over a lone category
        Assert.Equal([(restaurants, false)], (await p.OkAsync(p.Get($"/api/budgets/{one.GetProperty("id").GetGuid()}"))).GetProperty("scope").GetProperty("categories").EnumerateArray().Select(c => (c.GetProperty("id").GetGuid(), c.GetProperty("includeChildren").GetBoolean())));
        Assert.Equal(0L, await app.Db.ScalarAsync<long>("select count(*) from budget_categories where category_id = $1", None, bakery));
    }
}
