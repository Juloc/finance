using System.Globalization;
using System.Net;
using System.Text.Json;
using Base.Data;

namespace Finance.Tests;

/// <summary>
/// The forecast on a real PostgreSQL (ARCHITECTURE 16.3, 16.8): the series from a fixture equals a hand sum, the start is the booked balance and an available-only account is said, a late expense and a late income are in the two lines
/// differently, the two scenarios live in the address, ten years is the cap, and everything of Anna's is "not found" for Ben. Days relative to the clock of the run; invented data only (SEC-06).
/// </summary>
public class ForecastApiTests(FinanceApp app) : IClassFixture<FinanceApp>
{
    private static readonly CancellationToken None = CancellationToken.None;
    private static DateOnly Today => DateOnly.FromDateTime(DateTime.Now);
    private static string Day(int ahead) => Today.AddDays(ahead).ToString("yyyy-MM-dd");

    private async Task<Person> PersonAsync() => await app.NewPersonAsync("f" + Guid.NewGuid().ToString("N")[..8]);
    private static decimal Num(JsonElement e, string name) => decimal.Parse(e.GetProperty(name).GetString()!, CultureInfo.InvariantCulture);

    private static async Task<(Guid Account, Guid Rent)> BaseAsync(Person p, decimal balance = 1000m)
    {
        var account = await p.AccountAsync("Giro");
        await p.OkAsync(p.Post($"/api/accounts/{account}/balances", new { amount = balance, currency = "EUR", asOf = Day(0) }));
        var rent = (await p.OkAsync(p.Post("/api/contracts", new { direction = "expense", name = "Miete Beispiel", amount = 100m, currency = "EUR", cycle = "monthly", interval = 1, anchorOn = Day(5), accountId = account }))).GetProperty("id").GetGuid();
        return (account, rent);
    }

    [Fact]
    public async Task The_series_from_a_fixture_equals_the_hand_sum_and_the_scenarios_live_in_the_address()
    {
        FinanceApp.SkipIfMissing();
        var p = await PersonAsync();
        var (account, rent) = await BaseAsync(p);
        var f = await p.OkAsync(p.Get($"/api/forecast?to={Day(40)}"));
        Assert.Equal(("EUR", "booked"), (f.GetProperty("currency").GetString(), f.GetProperty("start")[0].GetProperty("kind").GetString()));
        var points = f.GetProperty("points").EnumerateArray().ToDictionary(x => x.GetProperty("day").GetString()!, x => Num(x, "plan"));
        Assert.Equal((1000m, 1000m, 900m, 900m, 800m), (points[Day(0)], points[Day(4)], points[Day(5)], points[Day(34)], points[Day(40)]));      // 1000, then the rent on the 5th day and a month later
        Assert.Equal(41, points.Count);
        Assert.Equal((Today.AddDays(5).AddMonths(1).ToString("yyyy-MM-dd"), 800m), (f.GetProperty("lowest").GetProperty("day").GetString(), Num(f.GetProperty("lowest"), "plan")));
        Assert.False(f.TryGetProperty("firstNegative", out var n) && n.ValueKind != JsonValueKind.Null);

        var without = await p.OkAsync(p.Get($"/api/forecast?to={Day(40)}&skip={rent}"));
        Assert.Equal(1000m, Num(without.GetProperty("points").EnumerateArray().Last(), "plan"));
        var once = await p.OkAsync(p.Get($"/api/forecast?to={Day(40)}&extra={Day(10)}:-50"));
        Assert.Equal(750m, Num(once.GetProperty("points").EnumerateArray().Last(), "plan"));
        // nothing was kept: the plain answer is as before
        Assert.Equal(800m, Num((await p.OkAsync(p.Get($"/api/forecast?to={Day(40)}"))).GetProperty("points").EnumerateArray().Last(), "plan"));

        var day = await p.OkAsync(p.Get($"/api/forecast/day?day={Day(5)}"));
        var move = day.GetProperty("items").EnumerateArray().Single();
        Assert.Equal((rent, "contract", "-100"), (move.GetProperty("refId").GetGuid(), move.GetProperty("source").GetString(), move.GetProperty("amount").GetString()));
        Assert.Equal(0, (await p.OkAsync(p.Get($"/api/forecast/day?day={Day(6)}"))).GetProperty("items").GetArrayLength());
    }

    [Fact]
    public async Task A_budget_is_spread_over_the_rest_of_its_period_and_only_the_plan_sees_it()
    {
        FinanceApp.SkipIfMissing();
        var p = await PersonAsync();
        var account = await p.AccountAsync("Giro");
        await p.OkAsync(p.Post($"/api/accounts/{account}/balances", new { amount = 1000m, currency = "EUR", asOf = Day(0) }));
        await p.OkAsync(p.Post("/api/budgets", new { name = "Alles", amount = 300m, currency = "EUR", period = "weekly", carry = "off", carryStart = "first" }));
        // a week of this app starts on a Monday: the horizon is the end of NEXT week (the Sunday after next), so it holds exactly two whole periods whatever day the test runs on (a horizon of a fixed number of days
        // reaches into a third week on most days, and the share of that week is only a part of 300)
        var toThisSunday = ((int)DayOfWeek.Sunday - (int)Today.DayOfWeek + 7) % 7;
        var f = await p.OkAsync(p.Get($"/api/forecast?to={Day(toThisSunday + 7)}"));
        var last = f.GetProperty("points").EnumerateArray().Last();
        // the rest of this week (300 spread over the days that are left) and next week (300): the plan has used 600, the upper edge has not touched the balance
        Assert.Equal(1000m, Num(last, "fixed"));
        Assert.Equal(400m, Num(last, "plan"));
        var today = await p.OkAsync(p.Get($"/api/forecast/day?day={Day(0)}"));
        Assert.True(today.GetProperty("items")[0].GetProperty("spread").GetBoolean());
        Assert.Equal("budget", today.GetProperty("items")[0].GetProperty("source").GetString());
    }

    [Fact]
    public async Task A_late_expense_counts_in_both_lines_and_a_late_salary_only_in_the_upper_one()
    {
        FinanceApp.SkipIfMissing();
        var p = await PersonAsync();
        var account = await p.AccountAsync("Giro");
        await p.OkAsync(p.Post($"/api/accounts/{account}/balances", new { amount = 1000m, currency = "EUR", asOf = Day(0) }));
        await p.OkAsync(p.Post("/api/contracts", new { direction = "expense", name = "Strom Beispiel", amount = 60m, currency = "EUR", cycle = "monthly", interval = 1, anchorOn = Day(-2), accountId = account }));
        await p.OkAsync(p.Post("/api/contracts", new { direction = "income", name = "Gehalt Beispiel", amount = 2000m, currency = "EUR", cycle = "monthly", interval = 1, anchorOn = Day(-2), accountId = account }));
        // a contract only expects what is due after it was made: made ten days ago, its payment of two days ago is late
        await app.Db.ExecAsync("update contracts set created_at = created_at - interval '10 days' where user_id = $1", None, p.Id);
        var f = await p.OkAsync(p.Get($"/api/forecast?to={Day(10)}"));
        var first = f.GetProperty("points")[0];
        Assert.Equal((Today.ToString("yyyy-MM-dd"), 940m, 2940m), (first.GetProperty("day").GetString(), Num(first, "plan"), Num(first, "fixed")));
        Assert.Contains(f.GetProperty("assumptions").EnumerateArray(), a => a.GetProperty("code").GetString() == "late_income_not_trusted");
    }

    [Fact]
    public async Task A_pending_row_older_than_14_days_is_left_out_and_counted_in_a_note()
    {
        FinanceApp.SkipIfMissing();
        var p = await PersonAsync();
        var (account, _) = await BaseAsync(p);
        const string sql = "insert into bookings (id, user_id, account_id, key, status, booking_day, amount, currency, counterparty, counterparty_norm, purpose, first_seen_at, updated_at) values (gen_random_uuid(), $1, $2, $3, 'pending', $4, $5, 'EUR', 'Vorgemerkt Beispiel', 'VORGEMERKT BEISPIEL', '', now(), now())";
        await app.Db.ExecAsync(sql, None, p.Id, account, "stale", Today.AddDays(-20), -30m);
        await app.Db.ExecAsync(sql, None, p.Id, account, "fresh", Today.AddDays(1), -10m);
        var f = await p.OkAsync(p.Get($"/api/forecast?to={Day(3)}"));
        Assert.Equal(990m, Num(f.GetProperty("points").EnumerateArray().Last(), "plan"));      // only the fresh one counts
        var note = f.GetProperty("assumptions").EnumerateArray().Single(a => a.GetProperty("code").GetString() == "pending_dropped");
        Assert.Equal("1", note.GetProperty("name").GetString());
    }

    [Fact]
    public async Task An_account_with_only_an_available_balance_starts_from_it_and_one_without_any_is_named()
    {
        FinanceApp.SkipIfMissing();
        var p = await PersonAsync();
        var (available, none) = (await p.AccountAsync("Nur verfügbar"), await p.AccountAsync("Ohne Stand"));
        await app.Db.ExecAsync("insert into balances (id, user_id, account_id, amount, currency, type, source, as_of, note, captured_at) values (gen_random_uuid(), $1, $2, 400, 'EUR', 'ITAV', 'enable_banking', $3, '', now())", None, p.Id, available, Today);
        var f = await p.OkAsync(p.Get($"/api/forecast?to={Day(5)}"));
        Assert.Equal(("available", "400"), (f.GetProperty("start")[0].GetProperty("kind").GetString(), f.GetProperty("start")[0].GetProperty("amount").GetString()));
        var codes = f.GetProperty("assumptions").EnumerateArray().Select(a => (a.GetProperty("code").GetString(), a.TryGetProperty("ref", out var r) ? r.GetString() : null)).ToArray();
        Assert.Contains(("account_available_only", available.ToString()), codes);
        Assert.Contains(("account_no_balance", none.ToString()), codes);       // not 0: named
        Assert.Equal(400m, Num(f.GetProperty("points")[0], "plan"));
    }

    [Fact]
    public async Task Ten_years_is_the_cap_and_a_bad_scenario_is_refused()
    {
        FinanceApp.SkipIfMissing();
        var p = await PersonAsync();
        await BaseAsync(p);
        Assert.Equal(HttpStatusCode.OK, (await p.Get($"/api/forecast?to={Today.AddDays(3650):yyyy-MM-dd}")).Status);
        Assert.Equal(HttpStatusCode.BadRequest, (await p.Get($"/api/forecast?to={Today.AddDays(3651):yyyy-MM-dd}")).Status);
        Assert.Equal(HttpStatusCode.BadRequest, (await p.Get("/api/forecast?extra=nonsense")).Status);
        Assert.Equal(HttpStatusCode.BadRequest, (await p.Get($"/api/forecast?extra={Day(3)}:0")).Status);
        Assert.Equal(HttpStatusCode.BadRequest, (await p.Get("/api/forecast?step=year")).Status);
        var tenYears = await p.OkAsync(p.Get($"/api/forecast?to={Today.AddDays(3650):yyyy-MM-dd}"));
        Assert.Equal("week", tenYears.GetProperty("step").GetString());
        Assert.True(tenYears.GetProperty("points").GetArrayLength() < 600);
    }

    [Fact]
    public async Task Ben_gets_not_found_for_the_accounts_and_contracts_of_Anna()
    {
        FinanceApp.SkipIfMissing();
        var (account, rent) = await BaseAsync(app.Anna);
        Assert.Equal(HttpStatusCode.NotFound, (await app.Ben.Get($"/api/forecast?accounts={account}")).Status);
        Assert.Equal(HttpStatusCode.NotFound, (await app.Ben.Get($"/api/forecast?skip={rent}")).Status);
        Assert.Equal(HttpStatusCode.NotFound, (await app.Ben.Get($"/api/forecast/day?day={Day(1)}&skip={rent}")).Status);
        var his = await app.Ben.OkAsync(app.Ben.Get("/api/forecast"));
        Assert.Equal(0, his.GetProperty("start").GetArrayLength());
        Assert.DoesNotContain(account.ToString(), his.GetRawText());
    }
}
