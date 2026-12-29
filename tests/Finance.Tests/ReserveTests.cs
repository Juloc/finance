using System.Net;
using System.Text.Json;
using Finance.Contracts;
using Finance.Goals;
using Finance.Rates;

namespace Finance.Tests;

/// <summary>The sum of the "Notgroschen" (<see cref="Reserve"/>), pure: invented figures, no database.</summary>
public class ReserveSumTests
{
    private static readonly DateOnly Today = new(2026, 7, 15);

    private static ReserveAccount Account(decimal amount, string currency = "EUR", string name = "Tagesgeld") => new(Guid.NewGuid(), name, [(currency, amount)]);

    private static ReserveNeed Month(decimal perMonth) => new(perMonth, 6, [], []);

    private static Reserve Of(decimal held, ReserveNeed need, decimal? saving = null, IReadOnlyList<ReserveGoal>? goals = null, ReserveChoice? choice = null) =>
        Reserve.Of(choice ?? ReserveChoice.Usual, "EUR", [Account(held)], goals ?? [], need, saving is null ? [] : [new SavingsFigures("EUR", saving)], RateBook.Empty, Today);

    [Fact]
    public void The_months_are_the_last_six_closed_ones_from_the_first_whole_month_on()
    {
        Assert.Equal((new DateOnly(2026, 1, 1), new DateOnly(2026, 6, 30), 6), Reserve.Window(Today, new(2020, 3, 4)));
        Assert.Equal((new DateOnly(2026, 5, 1), new DateOnly(2026, 6, 30), 2), Reserve.Window(Today, new(2026, 5, 1)));
        Assert.Equal((new DateOnly(2026, 6, 1), new DateOnly(2026, 6, 30), 1), Reserve.Window(Today, new(2026, 5, 20)));      // May began halfway: it would make the need too small
        Assert.Null(Reserve.Window(Today, new(2026, 6, 15)));
        Assert.Null(Reserve.Window(Today, new(2026, 7, 1)));
        Assert.Null(Reserve.Window(Today, null));
    }

    [Fact]
    public void All_spending_is_the_average_of_the_months_largest_first()
    {
        var categories = Enumerable.Range(1, 6).Select(n => ((Guid?)Guid.NewGuid(), n * 100m)).ToList();
        var need = Reserve.Spending("EUR", 2, 2100m, categories, []);
        Assert.Equal(1050m, need.PerMonth);
        Assert.Equal([300m, 250m, 200m, 150m, 100m, 50m], need.Parts.Select(p => p.PerMonth));
        // what pays a loan back is no spending, but it falls due: it is in the month and a part of its own
        var owing = Reserve.Spending("EUR", 2, 2100m, categories, [], repaid: 500m);
        Assert.Equal((1300m, 250m), (owing.PerMonth, owing.Repaid));
        Assert.Null(Reserve.Spending("EUR", 0, 0m, [], []).PerMonth);
        Assert.Null(Reserve.Spending("EUR", 6, 100m, [], ["CHF"]).PerMonth);
    }

    [Fact]
    public void Fixed_costs_are_the_monthly_amounts_of_the_contracts_and_a_missing_rate_is_named()
    {
        var home = Guid.NewGuid();
        var need = Reserve.Contracts("EUR", [new(home, "EUR", 800m), new(null, "EUR", 45.50m)], RateBook.Empty, Today);
        Assert.Equal(845.50m, need.PerMonth);
        Assert.Equal(0, need.Months);
        Assert.Equal([800m, 45.50m], need.Parts.Select(p => p.PerMonth));
        var foreign = Reserve.Contracts("EUR", [new(home, "CHF", 10m)], RateBook.Empty, Today);
        Assert.Null(foreign.PerMonth);
        Assert.Equal(["CHF"], foreign.Missing);
    }

    [Fact]
    public void What_goals_hold_is_taken_off_also_of_a_reached_one_and_the_months_are_rounded_down()
    {
        List<ReserveGoal> goals = [new(Guid.NewGuid(), "Urlaub", 2000m, 500m, "EUR"), new(Guid.NewGuid(), "Fahrrad", 800m, 800m, "EUR")];
        var r = Of(4699m, Month(1000m), saving: 250m, goals: goals);
        Assert.Equal((4699m, 1300m, 3399m), (r.OnAccounts, r.InGoals, r.Held));
        Assert.Equal(3.3m, r.Covered);
        Assert.Equal(0m, r.Missing);
        Assert.Null(r.ReachedIn);
        Assert.Equal(["Urlaub", "Fahrrad"], r.TakenByGoals.Select(t => t.Name));

        // a goal that is the reserve itself is what is counted: by its name, or as the person said
        ReserveGoal own = new(Guid.NewGuid(), "Mein Notgroschen", 5000m, 3000m, "EUR");
        Assert.Equal(3399m, Of(4699m, Month(1000m), saving: 250m, goals: [.. goals, own]).Held);
        Assert.False(new ReserveChoice { Goals = [] }.IsReserve(own.Id, own.Name));
        Assert.True(new ReserveChoice { Goals = [goals[0].Id] }.IsReserve(goals[0].Id, "Urlaub"));
        Assert.Equal([goals[0].Id], ReserveChoice.Read(new ReserveChoice { Goals = [goals[0].Id] }.Write()).Goals);
        Assert.Empty(ReserveChoice.Read(new ReserveChoice { Goals = [] }.Write()).Goals!);
    }

    [Fact]
    public void Nothing_is_below_zero_and_the_aim_is_reached_in_the_month_the_saving_makes_it()
    {
        var r = Of(100m, Month(1000m), saving: 400m, goals: [new(Guid.NewGuid(), "Urlaub", 2000m, 500m, "EUR")]);
        Assert.Equal((0m, 0m, 3000m), (r.Held, r.Covered, r.Missing));
        Assert.Equal(new DateOnly(2027, 3, 1), r.ReachedIn);       // 3000 / 400: eight months
        Assert.Null(Of(100m, Month(1000m), saving: 0m).ReachedIn);
        Assert.Null(Of(100m, Month(1000m), saving: -50m).ReachedIn);
        Assert.Null(Of(100m, Month(1000m)).ReachedIn);
    }

    [Fact]
    public void Without_a_month_or_a_rate_nothing_is_guessed_and_a_left_out_account_does_not_count()
    {
        var none = Of(5000m, ReserveNeed.NoMonth);
        Assert.Equal((5000m, null, null, null), (none.Held, none.Aim, none.Covered, none.Missing));
        var (kept, left) = (Account(1000m), Account(700m));
        var r = Reserve.Of(new(Months: 2, Off: [left.Id]), "EUR", [kept, left], [], Month(500m), [], RateBook.Empty, Today);
        Assert.Equal((1000m, 1000m, 2m, 0m), (r.Held, r.Aim, r.Covered, r.Missing));
        var foreign = Reserve.Of(ReserveChoice.Usual, "EUR", [Account(1000m), Account(5m, "CHF")], [], Month(500m), [], RateBook.Empty, Today);
        Assert.Null(foreign.Held);
        Assert.Null(foreign.Covered);
        Assert.Equal(["CHF"], foreign.MissingRates);
    }

    [Fact]
    public void The_shown_parts_accounts_goals_and_what_is_missing_add_up_to_the_unit()
    {
        var need = Reserve.Spending("EUR", 3, 3000.10m, [(Guid.NewGuid(), 1000.40m), (Guid.NewGuid(), 1000.35m), (null, 999.35m)], [], repaid: 1200.50m);
        ReserveGoal trip = new(Guid.NewGuid(), "Urlaub", 2000m, 500.50m, "EUR");
        var r = Reserve.Of(new(Months: 12), "EUR", [Account(6000.40m), Account(3800.45m), Account(0.45m)], [trip], need, [], RateBook.Empty, Today);

        var (costs, rest) = r.MonthRows();
        Assert.Equal(0m, rest);
        Assert.Equal(Reserve.Whole(need.PerMonth!.Value), costs.Sum(c => c.Amount));
        Assert.True(costs[0].Repaid);       // largest first, what is paid back among them
        Assert.All(costs, c => Assert.Equal(decimal.Truncate(c.Amount), c.Amount));

        var (holdings, over) = r.HeldRows();
        Assert.Equal(0m, over);
        Assert.Equal(Reserve.Whole(r.Held!.Value), holdings.Sum(x => x.Amount));
        Assert.Equal(Reserve.Whole(r.Aim!.Value), Reserve.Whole(r.Held.Value) + r.Lacking);
    }

    [Fact]
    public void A_refund_and_goals_over_the_accounts_have_a_row_of_their_own_so_the_sum_holds()
    {
        // a category that got back more than it cost is no part, the month is still less by it
        var need = Reserve.Spending("EUR", 1, 900m, [(Guid.NewGuid(), 1000m), (Guid.NewGuid(), -100m)], []);
        var r = Of(100m, need, goals: [new(Guid.NewGuid(), "Urlaub", 2000m, 500m, "EUR")]);
        var (costs, refunds) = r.MonthRows();
        Assert.Equal(900m, costs.Sum(c => c.Amount) + refunds);
        Assert.Equal(-100m, refunds);
        var (holdings, over) = r.HeldRows();
        Assert.Equal(0m, holdings.Sum(x => x.Amount) + over);
        Assert.Equal(400m, over);
    }

    [Fact]
    public void Another_currency_counts_at_its_rate_and_without_one_no_row_is_made_up()
    {
        var book = new RateBook([(Today, "CHF", 0.9m)]);
        var r = Reserve.Of(ReserveChoice.Usual, "EUR", [Account(1000m), Account(100m, "CHF")], [], Month(500m), [], book, Today);
        var (holdings, rest) = r.HeldRows();
        Assert.Equal(0m, rest);
        Assert.Equal(Reserve.Whole(r.Held!.Value), holdings.Sum(x => x.Amount));
        Assert.Equal(Reserve.Whole(r.Aim!.Value), Reserve.Whole(r.Held.Value) + r.Lacking);

        var without = Reserve.Of(ReserveChoice.Usual, "EUR", [Account(1000m), Account(100m, "CHF")], [], Month(500m), [], RateBook.Empty, Today);
        Assert.Equal([1000m, null], without.HeldRows().Rows.Select(x => x.Amount));
        Assert.Null(without.Lacking);
    }

    [Fact]
    public void Aim_reached_nothing_saved_and_no_costs()
    {
        var reached = Of(7000m, Month(1000m));
        Assert.Equal((0m, 0m), (reached.Missing, reached.Lacking));
        Assert.True(reached.Covered > reached.Choice.Months);
        var empty = Of(0m, Month(1000m));
        Assert.Equal((0m, 3000m), (empty.Covered, empty.Lacking));
        var free = Of(500m, Month(0m));
        Assert.Null(free.Covered);      // nothing to divide by
        Assert.Empty(free.MonthRows().Rows);
        var unknown = Of(500m, ReserveNeed.NoMonth);
        Assert.Null(unknown.Lacking);
        Assert.Empty(unknown.MonthRows().Rows);
        Assert.Equal(500m, unknown.HeldRows().Rows.Sum(x => x.Amount));
    }

    [Theory]
    [InlineData("""{"months":13}""")]
    [InlineData("""{"months":0}""")]
    [InlineData("""{"basis":"half"}""")]
    [InlineData("""{"off":["x"]}""")]
    [InlineData("""{"other":1}""")]
    public void A_choice_that_is_not_valid_is_refused(string json)
    {
        using var d = JsonDocument.Parse(json);
        Assert.Null(ReserveChoice.Normalize(d.RootElement));
        Assert.Equal(ReserveChoice.Usual, ReserveChoice.Read(json));
    }
}

/// <summary>The page of the "Notgroschen": the person's own figures, and only a person who may write saves.</summary>
public class ReservePageTests(FinanceApp app) : IClassFixture<FinanceApp>
{
    private static readonly CancellationToken None = CancellationToken.None;

    private static async Task<HttpResponseMessage> PostAsync(Person p, string url, params (string, string)[] fields)
    {
        var request = Person.Request(HttpMethod.Post, url, null, p.Cookie);
        request.Content = new FormUrlEncodedContent([.. fields.Select(f => new KeyValuePair<string, string>(f.Item1, f.Item2)), new("_", "1")]);
        return await p.SendRawAsync(request);
    }

    private static async Task<string> HtmlAsync(Person p, string url) => await (await p.RawGetAsync(url, withCookie: true)).Content.ReadAsStringAsync(None);

    private static async Task<Guid> SavingsAsync(Person p, string name, decimal amount)
    {
        var id = await p.AccountAsync(name);
        await p.OkAsync(p.Put($"/api/accounts/{id}", new { name, kind = "savings" }));
        await p.OkAsync(p.Post($"/api/accounts/{id}/balances", new { amount, currency = "EUR", asOf = DateTime.Today.ToString("yyyy-MM-dd") }));
        return id;
    }

    [Fact]
    public async Task The_figures_are_the_persons_own_and_another_persons_account_cannot_be_chosen()
    {
        FinanceApp.SkipIfMissing();
        var mine = await app.NewPersonAsync("reserve-mine");
        var other = await app.NewPersonAsync("reserve-other");
        var account = await SavingsAsync(mine, "Ruecklage Eins", 3210m);
        var foreign = await SavingsAsync(other, "Fremdes Konto", 98765m);
        var current = await mine.AccountAsync();
        var lastMonth = new DateOnly(DateTime.Today.Year, DateTime.Today.Month, 1).AddMonths(-1);
        await mine.BookingAsync(current, lastMonth.ToString("yyyy-MM-dd"), -1000m);

        var html = (await HtmlAsync(mine, "/goals/reserve")).Replace("3,210", "3.210", StringComparison.Ordinal);
        Assert.Contains("3.210", html);
        Assert.Contains("Ruecklage Eins", html);
        Assert.Contains("/goals/reserve/edit", html);
        Assert.DoesNotContain("Fremdes Konto", html);
        Assert.DoesNotContain("98.765", html.Replace("98,765", "98.765", StringComparison.Ordinal));
        Assert.Contains("/goals/reserve", await HtmlAsync(mine, "/goals"));

        var forged = await PostAsync(mine, "/goals/reserve/edit", ("months", "4"), ("basis", "all"), ("account", foreign.ToString()));
        Assert.NotEqual(HttpStatusCode.SeeOther, forged.StatusCode);
        var saved = await PostAsync(mine, "/goals/reserve/edit", ("months", "6"), ("basis", "all"), ("account", account.ToString()));
        Assert.Equal(HttpStatusCode.SeeOther, saved.StatusCode);
        Assert.Equal("/goals/reserve", saved.Headers.Location?.OriginalString);
        Assert.Contains("name=\"months\"", await HtmlAsync(mine, "/goals/reserve/edit"));
        Assert.Contains("value=\"6\"", await HtmlAsync(mine, "/goals/reserve/edit"));
        Assert.Contains("value=\"3\"", await HtmlAsync(other, "/goals/reserve/edit"));
    }

    [Fact]
    public async Task Without_costs_the_page_says_so_in_words()
    {
        FinanceApp.SkipIfMissing();
        var p = await app.NewPersonAsync("reserve-new");
        await SavingsAsync(p, "Ruecklage Zwei", 500m);
        var response = await p.RawGetAsync("/goals/reserve", withCookie: true);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var html = await response.Content.ReadAsStringAsync(None);
        Assert.Contains("href=\"/goals/reserve/edit\"", html);
        Assert.DoesNotContain("rv-segments", html);
    }

    [Fact]
    public async Task A_person_without_the_right_to_write_cannot_save()
    {
        FinanceApp.SkipIfMissing();
        var reader = await app.NewPersonWithoutRightsAsync("reserve-reader");
        var answer = await PostAsync(reader, "/goals/reserve/edit", ("months", "6"), ("basis", "all"));
        Assert.Equal(HttpStatusCode.Forbidden, answer.StatusCode);
    }
}
