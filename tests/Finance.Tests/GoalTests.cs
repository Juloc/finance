using System.Net;
using Base.Core;
using Base.Data;
using Base.Service;
using Finance.Goals;
using Finance.Services;
using Finance.Wealth;
using Microsoft.Extensions.DependencyInjection;

namespace Finance.Tests;

/// <summary>
/// Savings goals and the spending summary (docs/plans/AI-TOOLS-GOALS.md): a person sees only their own rows and a summary never adds currencies.
/// </summary>
public class GoalTests(FinanceApp app) : IClassFixture<FinanceApp>
{
    private static readonly CancellationToken None = CancellationToken.None;
    private static readonly DateOnly Today = DateOnly.FromDateTime(DateTime.Now);

    private static string Ago(int days) => Today.AddDays(-days).ToString("yyyy-MM-dd");

    private async Task<Person> PersonAsync() => await app.NewPersonAsync("goal" + Guid.NewGuid().ToString("N")[..8]);

    /// <summary>One service as the person calls it: <paramref name="via"/> says how the call came (a page is <see cref="Via.Browser"/>, the tool door a token or the hub).</summary>
    private async Task<Result<TOut>> RunAsync<TService, TIn, TOut>(Person p, TIn input, Via via = Via.Browser) where TService : Service<TIn, TOut>
    {
        await using var scopeOfRequest = app.Services.CreateAsyncScope();
        var sp = scopeOfRequest.ServiceProvider;
        var scope = sp.GetRequiredService<RequestScope>();
        var read = await sp.GetRequiredService<ICallerReader>().ReadAsync(scope.Sql, p.Cookie[(p.Cookie.IndexOf('=') + 1)..], false, None);
        scope.UseCaller(read.Caller! with { Via = via });
        return await scope.Run(app.Services.GetRequiredService<TService>(), input, None);
    }

    private static async Task<(HttpStatusCode Status, string Html, string? Location)> PostAsync(Person p, string url, params (string, string)[] fields)
    {
        var request = Person.Request(HttpMethod.Post, url, null, p.Cookie);
        request.Content = new FormUrlEncodedContent([.. fields.Select(f => new KeyValuePair<string, string>(f.Item1, f.Item2)), new("_", "1")]);
        var r = await p.SendRawAsync(request);
        return (r.StatusCode, await r.Content.ReadAsStringAsync(None), r.Headers.Location?.OriginalString);
    }

    private static async Task<(HttpStatusCode Status, string Html)> GetAsync(Person p, string url)
    {
        var r = await p.RawGetAsync(url, withCookie: true);
        return (r.StatusCode, await r.Content.ReadAsStringAsync(None));
    }

    private async Task<Guid> AddGoalAsync(Person p, string name, decimal target, decimal? saved = null, DateOnly? due = null, string? currency = null)
    {
        var made = await RunAsync<AddSavingsGoal, GoalAdd, Guid>(p, new(name, target, currency, saved, due));
        Assert.True(made.Ok, made.Error?.Code);
        return made.Value;
    }

    [Fact]
    public async Task A_person_sees_only_their_own_goals_on_the_page_and_in_the_service()
    {
        FinanceApp.SkipIfMissing();
        var p = await PersonAsync();
        var stranger = await PersonAsync();
        var id = await AddGoalAsync(p, "Urlaub Seite", 3000m, 1240m, Today.AddMonths(10));
        var mine = await RunAsync<ReadSavingsGoals, Base.Service.None, GoalsView>(p, new());
        Assert.Single(mine.Value.Goals);
        Assert.Equal("41.3", mine.Value.Goals[0].Percent.ToString(System.Globalization.CultureInfo.InvariantCulture));
        Assert.Empty((await RunAsync<ReadSavingsGoals, Base.Service.None, GoalsView>(stranger, new())).Value.Goals);
        Assert.Contains("Urlaub Seite", (await GetAsync(p, "/goals")).Html);
        Assert.DoesNotContain("Urlaub Seite", (await GetAsync(stranger, "/goals")).Html);
        Assert.Equal(HttpStatusCode.OK, (await GetAsync(p, $"/goals/{id}")).Status);
        Assert.Equal(HttpStatusCode.NotFound, (await GetAsync(stranger, $"/goals/{id}")).Status);
        Assert.Equal(HttpStatusCode.NotFound, (await GetAsync(stranger, $"/goals/{id}/edit")).Status);
        Assert.Equal(HttpStatusCode.NotFound, (await GetAsync(stranger, $"/goals/{id}/delete")).Status);
        Assert.Equal(HttpStatusCode.NotFound, (await PostAsync(stranger, $"/goals/{id}/delete")).Status);
        Assert.Equal(HttpStatusCode.NotFound, (await PostAsync(stranger, $"/goals/{id}/edit", ("name", "Fremd"), ("target", "10"))).Status);
        var update = await RunAsync<UpdateSavingsGoal, GoalChange, Base.Service.None>(stranger, new(id, "Fremd", null, null, null, null));
        Assert.Equal("not_found", update.Error?.Code);
        Assert.Equal("Urlaub Seite", (await RunAsync<ReadSavingsGoals, Base.Service.None, GoalsView>(p, new())).Value.Goals[0].Name);
    }

    [Fact]
    public async Task The_pages_make_change_and_delete_a_goal_and_an_amount_that_is_no_number_comes_back_at_its_field()
    {
        FinanceApp.SkipIfMissing();
        var p = await PersonAsync();
        var made = await PostAsync(p, "/goals/new", ("name", "Rad Seite"), ("target", "1.500,50"), ("currency", "EUR"), ("saved", "100"), ("due", ""));
        Assert.Equal(HttpStatusCode.SeeOther, made.Status);
        Assert.Equal("/goals", made.Location);
        var goal = (await RunAsync<ReadSavingsGoals, Base.Service.None, GoalsView>(p, new())).Value.Goals.Single();
        Assert.Equal("1500.50", goal.Target);
        Assert.Equal("100", goal.Saved);
        var bad = await PostAsync(p, "/goals/new", ("name", "Kaputt Seite"), ("target", "abc"), ("currency", "EUR"));
        Assert.NotEqual(HttpStatusCode.SeeOther, bad.Status);
        var changed = await PostAsync(p, $"/goals/{goal.Id}/edit", ("name", "Rad Seite 2"), ("target", "2000"), ("saved", "500"), ("due", Today.AddMonths(4).ToString("yyyy-MM-dd")));
        Assert.Equal(HttpStatusCode.SeeOther, changed.Status);
        var after = (await RunAsync<ReadSavingsGoals, Base.Service.None, GoalsView>(p, new())).Value.Goals.Single();
        Assert.Equal("Rad Seite 2", after.Name);
        Assert.Equal("500", after.Saved);
        Assert.NotNull(after.PerMonth);
        Assert.Equal(HttpStatusCode.OK, (await GetAsync(p, $"/goals/{goal.Id}/delete")).Status);
        Assert.Equal(HttpStatusCode.SeeOther, (await PostAsync(p, $"/goals/{goal.Id}/delete")).Status);
        Assert.Empty((await RunAsync<ReadSavingsGoals, Base.Service.None, GoalsView>(p, new())).Value.Goals);
    }

    [Fact]
    public async Task A_goal_is_checked_before_it_is_kept()
    {
        FinanceApp.SkipIfMissing();
        var p = await PersonAsync();
        foreach (var bad in new GoalAdd[] { new("", 10m, null, null, null), new("x", 0m, null, null, null), new("x", -5m, null, null, null), new("x", 10m, null, -1m, null), new("x", 10.005m, "EUR", null, null), new("x", 10m, "euro", null, null), new("x", 10m, null, null, new DateOnly(1990, 1, 1)), new(new string('n', 81), 10m, null, null, null) })
        {
            var r = await RunAsync<AddSavingsGoal, GoalAdd, Guid>(p, bad);
            Assert.False(r.Ok);
            Assert.Equal("invalid", r.Error!.Code);
        }
        Assert.Empty((await RunAsync<ReadSavingsGoals, Base.Service.None, GoalsView>(p, new())).Value.Goals);
    }

    private Task<List<decimal>> StepsAsync(Person p, Guid goal) =>
        app.Db.QueryAsync("select saved from savings_goal_steps where user_id = $1 and goal_id = $2 order by at, id", r => r.GetDecimal(0), None, p.Id, goal);

    [Fact]
    public async Task The_sign_of_a_goal_is_chosen_in_its_form_and_comes_back_with_an_export()
    {
        FinanceApp.SkipIfMissing();
        var p = await PersonAsync();
        Assert.Equal(HttpStatusCode.SeeOther, (await PostAsync(p, "/goals/new", ("name", "Reise Zeichen"), ("target", "900"), ("currency", "EUR"), ("saved", ""), ("due", ""), ("icon", "plane"))).Status);
        var goal = (await RunAsync<ReadSavingsGoals, Base.Service.None, GoalsView>(p, new())).Value.Goals.Single();
        Assert.Equal("plane", goal.Icon);

        // left out it stays, a name that is no symbol is refused
        await RunAsync<UpdateSavingsGoal, GoalChange, Base.Service.None>(p, new(goal.Id, "Reise Zeichen 2", null, null, null, null));
        Assert.Equal("invalid", (await RunAsync<UpdateSavingsGoal, GoalChange, Base.Service.None>(p, new(goal.Id, null, null, null, null, null, "nothing-such"))).Error?.Code);
        Assert.Equal("plane", await app.Db.ScalarAsync<string>("select icon from savings_goals where id = $1", None, goal.Id));

        var zip = await app.ExportAsync(p);
        await app.Db.ExecAsync("delete from savings_goals where user_id = $1", None, p.Id);
        await app.ApplyAsync(p, zip);
        Assert.Equal("plane", await app.Db.ScalarAsync<string>("select icon from savings_goals where user_id = $1", None, p.Id));

        // the piggy bank again: nothing is kept
        var back = (await RunAsync<ReadSavingsGoals, Base.Service.None, GoalsView>(p, new())).Value.Goals.Single();
        Assert.Equal(HttpStatusCode.SeeOther, (await PostAsync(p, $"/goals/{back.Id}/edit", ("name", back.Name), ("target", "900"), ("saved", "0"), ("due", ""), ("icon", ""))).Status);
        Assert.Equal(1L, await app.Db.ScalarAsync<long>("select count(*) from savings_goals where user_id = $1 and icon is null", None, p.Id));
    }

    [Fact]
    public async Task A_goal_gets_a_step_when_it_is_made_and_when_its_saved_figure_really_changes()
    {
        FinanceApp.SkipIfMissing();
        var p = await PersonAsync();
        var id = await AddGoalAsync(p, "Stufen", 1000m, 100m);
        Assert.Equal([100m], await StepsAsync(p, id));
        await RunAsync<UpdateSavingsGoal, GoalChange, Base.Service.None>(p, new(id, "Stufen 2", null, null, null, null));
        await RunAsync<UpdateSavingsGoal, GoalChange, Base.Service.None>(p, new(id, null, null, 100.00m, null, null));
        Assert.Equal([100m], await StepsAsync(p, id));
        await RunAsync<UpdateSavingsGoal, GoalChange, Base.Service.None>(p, new(id, null, null, 250m, null, null));
        Assert.Equal([100m, 250m], await StepsAsync(p, id));
        var view = (await RunAsync<ReadSavingsGoals, Base.Service.None, GoalsView>(p, new())).Value;
        Assert.Equal(150m, Assert.Single(view.Courses[id].Moves).Amount);
        await RunAsync<DeleteSavingsGoal, ById, Base.Service.None>(p, new(id));
        Assert.Empty(await StepsAsync(p, id));
    }

    [Fact]
    public async Task The_page_says_what_is_free_on_the_savings_accounts_and_what_was_put_aside()
    {
        FinanceApp.SkipIfMissing();
        var p = await PersonAsync();
        var id = await AddGoalAsync(p, "Ziel Frei", 1000m, 100m);
        Assert.DoesNotContain("Tagesgeld frei", (await GetAsync(p, "/goals")).Html);
        var account = await p.AccountAsync("Sparkonto Frei");
        await app.Db.ExecAsync("update accounts set kind = 'savings' where id = $1", None, account);
        await p.OkAsync(p.Post($"/api/accounts/{account}/balances", new { amount = 40m, currency = "EUR", asOf = Ago(1) }));
        await RunAsync<UpdateSavingsGoal, GoalChange, Base.Service.None>(p, new(id, null, null, 340m, null, null));
        var view = (await RunAsync<ReadSavingsGoals, Base.Service.None, GoalsView>(p, new())).Value;
        Assert.Equal(40m, view.OnSavings["EUR"]);
        var html = (await GetAsync(p, "/goals")).Html;
        Assert.Contains("class=\"bg-red\">", html);
        Assert.Contains("240", html);
        Assert.Empty((await RunAsync<ReadSavingsGoals, Base.Service.None, GoalsView>(await PersonAsync(), new())).Value.OnSavings);
    }

    private static GoalStep Step(int month, int day, decimal saved) => new(Guid.Empty, new DateTimeOffset(new DateTime(2026, month, day, 12, 0, 0, DateTimeKind.Local)), saved);

    [Fact]
    public void A_month_before_the_first_step_has_no_figure_and_a_later_one_carries_the_last()
    {
        var today = new DateOnly(2026, 12, 12);
        Assert.Equal([null, null, 100m, 100m, 80m, 80m], GoalSteps.MonthEnds([Step(9, 3, 100m), Step(11, 30, 80m)], today));
        Assert.Equal([null, null, null, null, null, null], GoalSteps.MonthEnds([], today));
        Assert.Equal(new DateOnly(2026, 7, 1), GoalSteps.LastMonths(today)[0]);
    }

    [Fact]
    public void The_latest_steps_carry_their_difference_and_the_first_has_none()
    {
        var moves = GoalSteps.Moves([Step(9, 3, 100m), Step(10, 1, 150m), Step(10, 5, 150m), Step(11, 2, 90m)]);
        Assert.Equal([-60m, 50m], moves.Select(m => m.Amount));
        Assert.Equal(new DateOnly(2026, 11, 2), moves[0].Day);
        Assert.Empty(GoalSteps.Moves([Step(9, 3, 100m)]));
    }

    [Fact]
    public void The_average_counts_the_closed_months_after_the_first_step_at_most_three()
    {
        var today = new DateOnly(2026, 12, 12);
        Assert.Null(GoalSteps.PerMonth([], today, 2));
        Assert.Null(GoalSteps.PerMonth([Step(11, 3, 100m)], today, 2));
        Assert.Equal(40m, GoalSteps.PerMonth([Step(10, 3, 100m), Step(11, 3, 140m), Step(12, 3, 900m)], today, 2));
        Assert.Equal(33.33m, GoalSteps.PerMonth([Step(5, 3, 0m), Step(6, 3, 500m), Step(10, 3, 600m)], today, 2));
        Assert.Equal(-10m, GoalSteps.PerMonth([Step(10, 3, 100m), Step(11, 3, 90m)], today, 2));
    }

    [Fact]
    public void A_goal_was_reached_at_the_first_step_it_stayed_at_the_target_and_unknown_when_that_is_the_first()
    {
        Assert.Equal(new DateOnly(2026, 9, 1), GoalSteps.Reached([Step(5, 1, 10m), Step(6, 1, 100m), Step(7, 1, 90m), Step(9, 4, 100m), Step(10, 1, 120m)], 100m));
        Assert.Null(GoalSteps.Reached([Step(6, 1, 100m), Step(7, 1, 120m)], 100m));
        Assert.Null(GoalSteps.Reached([Step(6, 1, 10m), Step(7, 1, 90m)], 100m));
        Assert.Null(GoalSteps.Reached([], 100m));
    }

    [Fact]
    public void What_has_to_be_put_aside_each_month_is_rounded_up_and_missing_when_it_cannot_be_said()
    {
        var today = new DateOnly(2026, 12, 12);
        Assert.Equal(1, SavingsGoals.MonthsLeft(today, new DateOnly(2026, 12, 31)));
        Assert.Equal(3, SavingsGoals.MonthsLeft(today, new DateOnly(2027, 3, 12)));
        Assert.Equal(2, SavingsGoals.MonthsLeft(today, new DateOnly(2027, 3, 11)));
        var open = new SavingsGoals.Raw(Guid.NewGuid(), "x", 1000m, 1m, "EUR", new DateOnly(2027, 3, 12), DateTimeOffset.UnixEpoch);
        Assert.Equal("333", SavingsGoals.Row(open, today).PerMonth);              // 999 / 3
        Assert.Equal("333.34", SavingsGoals.Row(open with { Saved = 0m }, today).PerMonth);        // 1000 / 3, rounded up to the cent
        Assert.Null(SavingsGoals.Row(open with { Due = null }, today).PerMonth);
        Assert.Null(SavingsGoals.Row(open with { Due = today.AddDays(-1) }, today).PerMonth);
        Assert.Null(SavingsGoals.Row(open with { Saved = 1000m }, today).PerMonth);
        Assert.Equal(125.5m, SavingsGoals.Row(open with { Saved = 1255m }, today).Percent);
    }

    [Fact]
    public async Task The_spending_summary_counts_only_the_persons_own_rows_and_never_adds_currencies()
    {
        FinanceApp.SkipIfMissing();
        var p = await PersonAsync();
        var stranger = await PersonAsync();
        var eur = await p.AccountAsync("Euro Seite");
        var usd = await p.AccountAsync("Dollar Seite", "USD");
        await p.BookingAsync(eur, Ago(3), -40m, "Markt Seite");
        await p.BookingAsync(eur, Ago(2), -10m, "Markt Seite");
        await p.OkAsync(p.Post("/api/bookings", new { accountId = usd, day = Ago(2), amount = -7m, currency = "USD", counterparty = "Shop Seite" }));
        await p.BookingAsync(eur, Ago(1), 500m, "Lohn Seite");
        await stranger.BookingAsync(await stranger.AccountAsync("Fremdkonto Seite"), Ago(2), -999m, "Fremd Seite");

        var spent = (await RunAsync<ReadSpendingSummary, SpendingQuery, SpendingSummary>(p, new(null, null, null, null))).Value;
        Assert.Equal("category", spent.Group);
        Assert.Equal("out", spent.Direction);
        Assert.Equal(2, spent.Groups.Count);                       // one group per currency, "Ohne Kategorie" in each: never 57
        var euro = spent.Groups.Single(g => g.Currency == "EUR");
        Assert.Equal("-50", euro.Sum);
        Assert.Equal(2, euro.Count);
        Assert.Equal("-7", spent.Groups.Single(g => g.Currency == "USD").Sum);
        Assert.DoesNotContain(spent.Groups, g => g.Sum.Contains("999"));

        var earned = (await RunAsync<ReadSpendingSummary, SpendingQuery, SpendingSummary>(p, new(null, null, "month", "in"))).Value;
        Assert.Equal("500", earned.Groups.Single().Sum);
        Assert.Equal(Today.AddDays(-1).ToString("yyyy-MM"), earned.Groups.Single().Key);
        var weekday = (await RunAsync<ReadSpendingSummary, SpendingQuery, SpendingSummary>(p, new(null, null, "weekday", "both"))).Value;
        Assert.All(weekday.Groups, g => Assert.Contains(g.Label, new[] { "Montag", "Dienstag", "Mittwoch", "Donnerstag", "Freitag", "Samstag", "Sonntag" }));
        var alone = (await RunAsync<ReadSpendingSummary, SpendingQuery, SpendingSummary>(stranger, new(null, null, null, null))).Value;
        Assert.Equal("-999", alone.Groups.Single().Sum);
    }

    [Fact]
    public async Task The_summary_refuses_a_wrong_group_a_wrong_direction_and_a_period_of_more_than_three_years()
    {
        FinanceApp.SkipIfMissing();
        var p = await PersonAsync();
        foreach (var bad in new SpendingQuery[] { new(null, null, "year", null), new(null, null, null, "sideways"), new(Today.AddYears(-4), Today, null, null), new(Today, Today.AddDays(-1), null, null) })
        {
            var r = await RunAsync<ReadSpendingSummary, SpendingQuery, SpendingSummary>(p, bad);
            Assert.Equal("invalid", r.Error?.Code);
        }
    }

    /// <summary>"im Plan" is an even way from the day a goal was made to its due day; what came onto the savings accounts is the average over the three closed months.</summary>
    [Fact]
    public void Behind_follows_an_even_way_and_the_savings_accounts_average_the_closed_months()
    {
        var made = new DateOnly(2026, 1, 1);
        var due = made.AddDays(100);
        Assert.Equal(300m, SavingsGoals.Behind(1000m, 200m, made, due, made.AddDays(50), 2));
        Assert.Equal(0m, SavingsGoals.Behind(1000m, 600m, made, due, made.AddDays(50), 2));
        Assert.Equal(400m, SavingsGoals.Behind(1000m, 600m, made, due, due.AddDays(5), 2));       // the day has passed: all that is missing
        Assert.Null(SavingsGoals.Behind(1000m, 600m, made, null, made, 2));
        Assert.Null(SavingsGoals.Behind(1000m, 1000m, made, due, made, 2));

        var today = new DateOnly(2026, 12, 20);
        SavingsBooking On(int month, decimal amount) => new(new DateOnly(2026, month, 5), amount, "EUR");
        Assert.Equal(100m, Assert.Single(SavingsAccounts.Of([On(12, 500m), On(11, 300m), On(10, -60m), On(9, 60m), On(7, 90m)], today)).PerMonth);
        Assert.Null(Assert.Single(SavingsAccounts.Of([On(12, 5m)], today)).PerMonth);
    }

    /// <summary>AI-5: a text that is no number in the goal form saves nothing (it was saved as 0, or ignored, and the page said "added" / "changed").</summary>
    [Fact]
    public async Task A_wrong_number_in_the_goal_form_saves_nothing()
    {
        FinanceApp.SkipIfMissing();
        var p = await PersonAsync();
        var added = await PostAsync(p, "/goals/new", ("name", "Urlaub Zahl"), ("target", "1000"), ("currency", "EUR"), ("saved", "abc"), ("due", ""));
        Assert.DoesNotContain("goal.added", added.Location ?? "");
        Assert.Empty((await RunAsync<ReadSavingsGoals, Base.Service.None, GoalsView>(p, new())).Value.Goals);

        var id = await AddGoalAsync(p, "Rad Zahl", 800m, saved: 500m);
        foreach (var bad in new[] { ("saved", "1.2.3x"), ("target", "abc") })
        {
            var fields = new List<(string, string)> { ("name", "Rad Zahl"), ("target", "800"), ("saved", "500"), ("due", "") };
            fields.RemoveAll(f => f.Item1 == bad.Item1);
            fields.Add(bad);
            var changed = await PostAsync(p, $"/goals/{id}/edit", [.. fields]);
            Assert.DoesNotContain("goal.changed", changed.Location ?? "");
            var goal = (await RunAsync<ReadSavingsGoal, ById, GoalRow>(p, new(id))).Value;
            Assert.Equal("500", goal.Saved);
            Assert.Equal("800", goal.Target);
        }
    }

    /// <summary>AI-6: the error of a goal's target names the field "target" (the form and the tool argument), never "amount".</summary>
    [Fact]
    public void The_error_of_a_goal_target_names_the_field_target()
    {
        var today = new DateOnly(2026, 12, 12);
        foreach (var target in new decimal?[] { null, 10.005m })
        {
            Assert.Null(SavingsGoals.Check("x", target, "EUR", null, null, today, out var error));
            Assert.Contains("target", error!.Fields!.Keys);
            Assert.DoesNotContain("amount", error.Fields.Keys);
        }
    }

    /// <summary>AI-9: a date at the edge of the calendar is answered "invalid" or taken, never an exception.</summary>
    [Fact]
    public void A_date_at_the_edge_of_the_calendar_does_not_throw_in_the_summary_check()
    {
        var today = new DateOnly(2026, 12, 12);
        Assert.Null(Record.Exception(() => SpendingSummaries.Check(new SpendingQuery(null, DateOnly.MinValue, null, null), today)));
        Assert.Null(Record.Exception(() => SpendingSummaries.Check(new SpendingQuery(DateOnly.MaxValue, DateOnly.MaxValue, null, null), today)));
        Assert.Null(SpendingSummaries.Check(new SpendingQuery(null, DateOnly.MaxValue, null, null), today));
    }

    /// <summary>AI-8: more than 60 groups of a currency are cut and the answer says so; a currency with small sums keeps its groups.</summary>
    [Fact]
    public async Task The_summary_says_when_groups_were_left_out_and_cuts_per_currency()
    {
        FinanceApp.SkipIfMissing();
        var p = await PersonAsync();
        var eur = await p.AccountAsync("Euro Schnitt");
        var jpy = await p.AccountAsync("Yen Schnitt", "JPY");
        for (var m = 0; m < 3; m++)
        {
            await p.BookingAsync(eur, new DateOnly(Today.Year, Today.Month, 1).AddMonths(-m).ToString("yyyy-MM-dd"), -3m, "Klein Schnitt");
            await p.OkAsync(p.Post("/api/bookings", new { accountId = jpy, day = new DateOnly(Today.Year, Today.Month, 1).AddMonths(-m).ToString("yyyy-MM-dd"), amount = -5000m, currency = "JPY", counterparty = "Gross Schnitt" }));
        }
        await using var scopeOfRequest = app.Services.CreateAsyncScope();
        var scope = scopeOfRequest.ServiceProvider.GetRequiredService<RequestScope>();
        var read = await scopeOfRequest.ServiceProvider.GetRequiredService<ICallerReader>().ReadAsync(scope.Sql, p.Cookie[(p.Cookie.IndexOf('=') + 1)..], false, None);
        var q = new SpendingQuery(Today.AddMonths(-4), Today, "month", null);
        var all = await SpendingSummaries.ReadAsync(scope.Sql, read.Caller!.UserId, "en", q, Today, None);
        Assert.False(all.Truncated);
        var cut = await SpendingSummaries.ReadAsync(scope.Sql, read.Caller!.UserId, "en", q, Today, None, max: 1);
        Assert.True(cut.Truncated);
        Assert.Equal(1, cut.Groups.Count(g => g.Currency == "EUR"));        // the yen months, large as they are, do not take the place of the euro months
        Assert.Equal(1, cut.Groups.Count(g => g.Currency == "JPY"));
    }
}
