using System.Net;
using System.Text.Json;
using Base.Data;
using Finance.Accounts;
using Finance.Forecast;
using Finance.Free;
using Finance.Goals;
using Finance.Rates;

namespace Finance.Tests;

/// <summary>"Frei bis zum Gehalt" (ARCHITECTURE 16.12): every rule of the figure without a database, then the page and its choice with one. Invented data only.</summary>
public class FreeMoneyTests(FinanceApp app) : IClassFixture<FinanceApp>
{
    private static DateOnly D(string s) => DateOnly.Parse(s);
    private static readonly DateOnly Today = D("2026-12-10");
    private static readonly Guid Daily = Guid.NewGuid(), Savings = Guid.NewGuid(), Pay = Guid.NewGuid(), Rent = Guid.NewGuid(), Food = Guid.NewGuid();
    private static readonly RateBook Rates = new([(Today, "USD", 2m)]);

    private static Account Acc(Guid id, string kind) => new(id, null, kind, kind, "", "EUR", null, "manual", true, true, null, default, default);
    private static Move Contract(Guid id, string day, decimal amount, bool late = false, Guid? account = null, string currency = "EUR") => new("contract", id, D(day), "x", amount, currency, late, !(late && amount > 0), true, null, account);
    private static Move Budget(string from, string to, decimal rest) => new("budget", Food, D(to), "Essen", -rest, "EUR", false, true, false, D(from));

    private static FreeMoney Of(IReadOnlyList<Move> moves, FreeChoice? choice = null, IReadOnlyList<FreeGoal>? goals = null, decimal daily = 1000m, decimal savings = 5000m) =>
        FreeMoney.Of(new ForecastPlan("EUR", Today, Today.AddDays(FreeMoney.SalaryDays), [new(Daily, daily, "EUR", false), new(Savings, savings, "EUR", false)], moves, Rates, [], [Acc(Daily, "current"), Acc(Savings, "savings")], [], false), goals ?? [], choice ?? FreeChoice.Usual)!;

    [Fact]
    public void It_reaches_to_the_day_before_the_salary_and_takes_off_what_is_due_until_then()
    {
        var f = Of([Contract(Pay, "2026-12-30", 2500m), Contract(Guid.NewGuid(), "2026-12-15", 20m), Contract(Rent, "2026-12-28", -400m), Contract(Rent, "2027-01-28", -400m)]);
        Assert.Equal((D("2026-12-29"), "salary", D("2026-12-30"), 20), (f.Until, f.End, f.Payday, f.Days));
        Assert.Equal((620m, 1000m, 20m, 31m), (f.Free, f.Held, f.In, f.PerDay));            // the savings account does not count, the rent of January neither
        Assert.Equal(f.Free, f.Held + f.Groups.Sum(g => g.Sum));
        Assert.Null(f.Lowest);
    }

    [Fact]
    public void A_salary_that_is_late_is_waited_for_a_few_days_and_never_counted_and_without_one_the_month_ends_it()
    {
        var late = Of([Contract(Pay, "2026-12-10", 2500m, late: true), Contract(Pay, "2027-01-09", 2500m)]);
        Assert.Equal((D("2026-12-13"), "late", 1000m), (late.Until, late.End, late.Free));
        var none = Of([Contract(Rent, "2026-12-28", -400m)]);
        Assert.Equal((D("2026-12-31"), "none", 600m), (none.Until, none.End, none.Free));
    }

    [Fact]
    public void The_person_chooses_the_end()
    {
        Move[] moves = [Contract(Pay, "2026-12-30", 2500m)];
        Assert.Equal((D("2026-12-31"), 3500m), (Of(moves, new(Until: FreeChoice.Month)).Until, Of(moves, new(Until: FreeChoice.Month)).Free));
        Assert.Equal(D("2026-12-14"), Of(moves, new(Until: FreeChoice.OwnDay, Day: 15)).Until);
        Assert.Equal(D("2027-01-09"), Of(moves, new(Until: FreeChoice.OwnDay, Day: 10)).Until);       // today is the day: the next one is a month away
        Assert.Equal(D("2026-12-30"), Of(moves, new(Until: FreeChoice.OwnDay, Day: 31)).Until);
    }

    [Fact]
    public void A_budget_takes_only_the_share_of_the_days_until_then()
    {
        var f = Of([Contract(Pay, "2026-12-21", 2500m), Budget("2026-12-11", "2026-12-30", 200m)]);    // 20 days, 10 of them before the salary
        Assert.Equal((-100m, 900m), (f.Groups.Single().Sum, f.Free));
    }

    [Fact]
    public void A_goal_takes_what_was_not_put_aside_yet_since_the_last_salary()
    {
        DateTimeOffset At(string day) => new(D(day).ToDateTime(new TimeOnly(12, 0)), TimeSpan.Zero);
        var goal = new FreeGoal(Guid.NewGuid(), "Reise", "EUR", 150m, [new(default, At("2026-10-01"), 300m), new(default, At("2026-12-05"), 350m)]);
        Move[] pay = [Contract(Pay, "2026-12-30", 2500m)];
        Assert.Equal(900m, Of(pay, goals: [goal]).Free);
        Assert.Equal(850m, Of(pay, goals: [goal with { Steps = [] }]).Free);
        Assert.Equal(1000m, Of(pay, goals: [goal with { Steps = [.. goal.Steps, new(default, At("2026-12-06"), 600m)] }]).Free);                 // more than enough: nothing is taken off, nothing given back
    }

    [Fact]
    public void What_is_left_out_stays_in_the_list_and_out_of_the_sum_and_what_is_kept_is_never_free()
    {
        Move[] moves = [Contract(Pay, "2026-12-30", 2500m), Contract(Rent, "2026-12-15", -400m), Contract(Food, "2026-12-15", -50m)];
        var line = Of(moves, new(Off: [Rent.ToString("D")], Keep: 200m));
        Assert.Equal((750m, -50m, 2), (line.Free, line.Groups.Single().Sum, line.Groups.Single().Lines.Count));
        var kind = Of(moves, new(Off: [FreeMoney.Contracts]));
        Assert.Equal((1000m, false, 0m), (kind.Free, kind.Groups.Single().On, kind.Groups.Single().Sum));
    }

    [Fact]
    public void Only_the_chosen_accounts_count_and_a_move_of_another_one_is_passed_over()
    {
        Move[] moves = [Contract(Pay, "2026-12-30", 2500m), Contract(Rent, "2026-12-15", -400m, account: Savings), Contract(Food, "2026-12-15", -50m, account: Daily)];
        Assert.Equal(950m, Of(moves).Free);
        Assert.Equal(4600m, Of(moves, new([Savings])).Free);
        Assert.Equal(950m, Of(moves, new([Guid.NewGuid()])).Free);       // an account that is gone: the usual ones again
    }

    [Fact]
    public void The_lowest_day_on_the_way_is_named_and_an_amount_without_a_rate_too()
    {
        var f = Of([Contract(Pay, "2026-12-30", 2500m), Contract(Rent, "2026-12-15", -1100m), Contract(Food, "2026-12-20", 300m), Contract(Guid.NewGuid(), "2026-12-21", -5m, currency: "CHF"), Contract(Guid.NewGuid(), "2026-12-22", -20m, currency: "USD")]);
        Assert.Equal((190m, D("2026-12-15"), -100m), (f.Free, f.Lowest!.Day, f.Lowest.Amount));
        Assert.Equal(["CHF"], f.Missing);
        Assert.Equal(0m, Of([Contract(Pay, "2026-12-30", 2500m), Contract(Rent, "2026-12-15", -1100m)]).PerDay);
    }

    [Fact]
    public void The_choice_reads_back_and_a_wrong_one_is_none()
    {
        static string? Rule(string json) { using var d = JsonDocument.Parse(json); return FreeChoice.Normalize(d.RootElement); }
        var c = new FreeChoice([Daily], FreeChoice.OwnDay, 15, [FreeMoney.Goals, Rent.ToString("D")], 200.50m);
        Assert.Equal(c.Write(), Rule(c.Write()));
        Assert.Equal(c.Write(), FreeChoice.Read(c.Write()).Write());
        foreach (var wrong in new[] { "[]", "{\"until\":\"never\"}", "{\"day\":32}", "{\"off\":[\"x\"]}", "{\"keep\":\"-1\"}", "{\"keep\":5}", "{\"accounts\":[\"1\"]}", "{\"more\":1}" }) Assert.Null(Rule(wrong));
        Assert.Equal(FreeChoice.Usual, FreeChoice.Read("nonsense"));
    }

    private static async Task<HttpResponseMessage> PostAsync(Person p, string url, params (string, string)[] fields)
    {
        var request = Person.Request(HttpMethod.Post, url, null, p.Cookie);
        request.Content = new FormUrlEncodedContent([.. fields.Select(f => new KeyValuePair<string, string>(f.Item1, f.Item2)), new("_", "1")]);
        return await p.SendRawAsync(request);
    }

    private static async Task<string> HtmlAsync(Person p, string url) =>
        WebUtility.HtmlDecode(await (await p.RawGetAsync(url, withCookie: true)).Content.ReadAsStringAsync(CancellationToken.None)).Replace('\u00a0', ' ');

    [Fact]
    public async Task The_page_and_Start_say_the_same_figure_the_choice_holds_and_another_persons_account_is_refused()
    {
        FinanceApp.SkipIfMissing();
        var (mine, other) = (await app.NewPersonAsync("fr" + Guid.NewGuid().ToString("N")[..8]), await app.NewPersonAsync("fr" + Guid.NewGuid().ToString("N")[..8]));
        Assert.Contains("/accounts", await HtmlAsync(mine, "/free"));                                       // nothing to work out yet, and no error
        var (account, foreign) = (await mine.AccountAsync("Alltag"), await other.AccountAsync("Fremd"));
        await mine.OkAsync(mine.Post($"/api/accounts/{account}/balances", new { amount = 1234.50m, currency = "EUR", asOf = DateTime.Today.ToString("yyyy-MM-dd") }));

        foreach (var page in new[] { "/", "/free" }) Assert.Matches("1[.,]234[.,]50", await HtmlAsync(mine, page));
        var saved = await PostAsync(mine, "/free/edit", [("until", "month"), ("keep", "34,50"), ("account", account.ToString()), .. FreeMoney.Kinds.Select(k => ("kind", k))]);
        Assert.StartsWith("/free", saved.Headers.Location?.OriginalString);
        foreach (var page in new[] { "/", "/free" }) Assert.Matches("1[.,]200[.,]00", await HtmlAsync(mine, page));

        await PostAsync(mine, "/free/edit", ("until", "month"), ("account", foreign.ToString()));
        Assert.DoesNotContain(foreign.ToString(), await app.Db.ScalarAsync<string>("select value::text from user_settings where user_id = $1 and key = 'free.choice'", CancellationToken.None, mine.Id));
        var wrong = await PostAsync(mine, "/free/edit", ("until", "day"), ("day", "40"));
        Assert.Null(wrong.Headers.Location);                                                               // the form again with its error, nothing saved
    }
}
