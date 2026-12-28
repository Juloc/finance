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

    private static Account Acc(Guid id, string kind, bool? free = null, string? name = null) => new(id, null, kind, name ?? kind, "", "EUR", null, "manual", true, true, null, default, default, InFree: free);
    private static Move Contract(Guid id, string day, decimal amount, bool late = false, Guid? account = null, string currency = "EUR") => new("contract", id, D(day), "x", amount, currency, late, !(late && amount > 0), true, null, account);
    private static Move Budget(string from, string to, decimal rest) => new("budget", Food, D(to), "Essen", -rest, "EUR", false, true, false, D(from));

    /// <summary>Every figure of these tests also has its course day by day: it ends at exactly the same sum.</summary>
    private static FreeMoney Of(IReadOnlyList<Move> moves, FreeChoice? choice = null, IReadOnlyList<FreeGoal>? goals = null, decimal daily = 1000m, decimal savings = 5000m,
        Account[]? accounts = null, IReadOnlyList<FreeTransfer>? transfers = null)
    {
        var f = FreeMoney.Of(new ForecastPlan("EUR", Today, Today.AddDays(FreeMoney.SalaryDays), [new(Daily, daily, "EUR", false), new(Savings, savings, "EUR", false)], moves, Rates, [], accounts ?? [Acc(Daily, "current"), Acc(Savings, "savings")], [], false), goals ?? [], transfers ?? [], choice ?? FreeChoice.Usual)!;
        Assert.Equal(f.Free, f.Held - f.Keep + f.Course.Sum(s => s.Amount));
        Assert.Equal(f.Course.Select(s => s.Day).Order(), f.Course.Select(s => s.Day));
        return f;
    }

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
    public void Money_that_comes_later_is_named_with_the_reason_why_it_does_not_count()
    {
        Guid second = Guid.NewGuid(), far = Guid.NewGuid();
        Move[] moves = [Contract(Pay, "2026-12-30", 2500m), Contract(Pay, "2027-01-30", 2500m), Contract(second, "2027-01-02", 900m), Contract(far, "2027-03-01", 70m), Contract(Rent, "2027-01-02", -400m)];
        var f = Of(moves);
        Assert.Equal([(Pay.ToString("D"), 2500m, "salary"), (second.ToString("D"), 900m, "after")], f.Waits.Select(w => (w.Id, w.Amount, w.Why)));
        Assert.Equal(1000m, f.Free);                                                        // naming it changes nothing
        Assert.Equal(["late"], Of([Contract(Pay, "2026-12-10", 2500m, late: true)]).Waits.Select(w => w.Why));
        Assert.Equal([second.ToString("D")], Of(moves, new(Until: FreeChoice.Month)).Waits.Select(w => w.Id));       // the first one counts now and is not named twice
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
    public void Only_current_accounts_count_until_the_person_says_otherwise()
    {
        Move[] moves = [Contract(Pay, "2026-12-30", 2500m), Contract(Rent, "2026-12-15", -400m, account: Savings), Contract(Food, "2026-12-15", -50m, account: Daily)];
        FreeMoney With(params Account[] accounts) => Of(moves, accounts: accounts);
        Assert.Equal(950m, Of(moves).Free);
        Assert.Equal(950m, With(Acc(Daily, "current"), Acc(Savings, "cash")).Free);                                          // the purse is not a current account
        Assert.Equal(950m, With(Acc(Daily, "current"), Acc(Savings, "current", name: "Tagesgeld Beispiel")).Free);           // the bank says current, the name says saving
        Assert.Equal(4600m, With(Acc(Daily, "current", false), Acc(Savings, "savings", true)).Free);
        Assert.Equal(5550m, With(Acc(Daily, "current"), Acc(Savings, "savings", true)).Free);
        Assert.Equal(4600m, With(Acc(Daily, "cash", false), Acc(Savings, "cash", true)).Free);
        Assert.Equal(5550m, With(Acc(Daily, "savings"), Acc(Savings, "savings")).Free);                                      // only savings accounts and nothing said: what there is
    }

    [Fact]
    public void What_goes_to_an_account_that_does_not_count_is_put_aside_and_goes_towards_the_goals()
    {
        Move[] pay = [Contract(Pay, "2026-12-30", 2500m)];
        FreeTransfer Order(string day, decimal amount, Guid from, Guid to) => new(from, to, "Sparkonto", D(day), amount, "EUR");
        FreeTransfer[] out200 = [Order("2026-12-20", 200m, Daily, Savings)];
        var f = Of(pay, transfers: out200);
        Assert.Equal((800m, FreeMoney.Saving, -200m), (f.Free, f.Groups.Single().Kind, f.Groups.Single().Sum));
        Assert.Equal(1000m, Of(pay, transfers: [Order("2026-12-30", 200m, Daily, Savings)]).Free);                           // on the day of the salary: that is the next month's money
        Assert.Equal(1000m, Of(pay, transfers: [Order("2026-12-20", 200m, Savings, Daily)]).Free);                           // what comes back is not counted on
        Assert.Equal(6000m, Of(pay, transfers: out200, accounts: [Acc(Daily, "current"), Acc(Savings, "savings", true)]).Free);
        Assert.Equal(1000m, Of(pay, new(Off: [FreeMoney.Saving]), transfers: out200).Free);
        // 200 are transferred: a goal of 150 is covered, of the next goal's 150 there are 100 left to put aside
        FreeGoal Goal(string name) => new(Guid.NewGuid(), name, "EUR", 150m, []);
        var goals = Of(pay, transfers: out200, goals: [Goal("Reise"), Goal("Rad")]);
        Assert.Equal((700m, -100m), (goals.Free, goals.Groups.Single(g => g.Kind == FreeMoney.Goals).Sum));
        Assert.Equal(850m, Of(pay, new(Off: [FreeMoney.Saving]), transfers: out200, goals: [Goal("Reise")]).Free);
        var low = Of([.. pay, Contract(Food, "2026-12-22", 300m)], transfers: [Order("2026-12-20", 1100m, Daily, Savings)]);
        Assert.Equal((200m, D("2026-12-20"), -100m), (low.Free, low.Lowest!.Day, low.Lowest.Amount));
    }

    [Fact]
    public void A_standing_order_is_seen_after_three_months_and_forgotten_when_it_stops()
    {
        FreeTransferRow Row(string day, decimal amount = 200m) => new(Daily, Savings, "Sparkonto", D(day), amount, "EUR");
        FreeTransferRow[] monthly = [Row("2026-09-15"), Row("2026-10-15"), Row("2026-11-16")];
        Assert.Equal(new FreeTransfer(Daily, Savings, "Sparkonto", D("2026-12-16"), 200m, "EUR"), Assert.Single(FreeTransfers.Next(monthly, Today)));
        Assert.Equal(D("2026-12-18"), Assert.Single(FreeTransfers.Next(monthly, D("2026-12-18"))).Day);                      // two days late: a weekend
        Assert.Empty(FreeTransfers.Next(monthly, D("2026-12-22")));                                                           // stopped
        Assert.Empty(FreeTransfers.Next(monthly[1..], Today));                                                                // twice is no habit
        Assert.Empty(FreeTransfers.Next([Row("2026-11-20"), Row("2026-11-27"), Row("2026-12-04")], Today));                   // by hand, week by week
        Assert.Empty(FreeTransfers.Next([Row("2026-09-15", 10m), Row("2026-10-15", 20m), Row("2026-11-16", 30m)], Today));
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
        var c = new FreeChoice(FreeChoice.OwnDay, 15, [FreeMoney.Goals, Rent.ToString("D")], 200.50m);
        Assert.Equal(c.Write(), Rule(c.Write()));
        Assert.Equal(c.Write(), FreeChoice.Read(c.Write()).Write());
        foreach (var wrong in new[] { "[]", "{\"until\":\"never\"}", "{\"day\":32}", "{\"off\":[\"x\"]}", "{\"keep\":\"-1\"}", "{\"keep\":5}", "{\"more\":1}" }) Assert.Null(Rule(wrong));
        Assert.Equal("{\"until\":\"month\"}", Rule("{\"accounts\":[\"x\"],\"until\":\"month\"}"));      // a file from before the accounts moved onto the account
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

        foreach (var page in new[] { "/", "/free" }) Assert.Matches("1[.,]23[45]", await HtmlAsync(mine, page));
        var saved = await PostAsync(mine, "/free/edit", [("until", "month"), ("keep", "34,50"), ("account", account.ToString()), .. FreeMoney.Kinds.Select(k => ("kind", k))]);
        Assert.StartsWith("/free", saved.Headers.Location?.OriginalString);
        foreach (var page in new[] { "/", "/free" }) Assert.Matches("1[.,]200", await HtmlAsync(mine, page));

        var none = await PostAsync(mine, "/free/edit", ("until", "month"), ("account", foreign.ToString()));   // none of the own ones: refused, and the other person's is not touched
        Assert.Null(none.Headers.Location);
        Assert.Null(await app.Db.ScalarAsync<bool?>("select in_free from accounts where id = $1", CancellationToken.None, foreign));
        var wrong = await PostAsync(mine, "/free/edit", ("until", "day"), ("day", "40"), ("account", account.ToString()));
        Assert.Null(wrong.Headers.Location);                                                               // the form again with its error, nothing saved
    }
}
