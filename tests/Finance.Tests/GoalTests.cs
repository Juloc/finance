using System.Net;
using Base.Core;
using Base.Service;
using Finance.Goals;
using Finance.Services;
using Finance.Wealth;
using Microsoft.Extensions.DependencyInjection;

namespace Finance.Tests;

/// <summary>
/// Savings goals, the spending summary and the switch of the AI (docs/plans/AI-TOOLS-GOALS.md): a person sees only their own rows, a summary never adds currencies, a call through the tool door
/// (a caller that came with a token or the hub) answers <c>ai_off</c> while the person's switch is off and answers once it is on, and the person's own pages work either way.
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
        var read = await sp.GetRequiredService<ICallerReader>().ReadAsync(scope.Sql, p.Cookie[(p.Cookie.IndexOf('=') + 1)..], None);
        scope.UseCaller(read.Caller! with { Via = via });
        return await scope.Run(app.Services.GetRequiredService<TService>(), input, None);
    }

    private async Task SwitchAsync(Person p, bool on) =>
        Assert.True((await RunAsync<SaveAiAccess, AiAccess, Base.Service.None>(p, new AiAccess(on))).Ok);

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
        Assert.Equal(HttpStatusCode.NotFound, (await GetAsync(stranger, $"/goals/{id}/delete")).Status);
        Assert.Equal(HttpStatusCode.NotFound, (await PostAsync(stranger, $"/goals/{id}/delete")).Status);
        Assert.Equal(HttpStatusCode.NotFound, (await PostAsync(stranger, $"/goals/{id}", ("name", "Fremd"), ("target", "10"))).Status);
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
        var changed = await PostAsync(p, $"/goals/{goal.Id}", ("name", "Rad Seite 2"), ("target", "2000"), ("saved", "500"), ("due", Today.AddMonths(4).ToString("yyyy-MM-dd")));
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

    [Fact]
    public async Task A_tool_call_answers_ai_off_until_the_person_turns_the_switch_on_and_the_pages_work_either_way()
    {
        FinanceApp.SkipIfMissing();
        var p = await PersonAsync();
        var other = await PersonAsync();
        await AddGoalAsync(p, "Schalter Seite", 100m);
        foreach (var via in new[] { Via.Token, Via.Hub })
        {
            var read = await RunAsync<ReadSavingsGoals, Base.Service.None, GoalsView>(p, new(), via);                                    // a read on the request's connection
            Assert.Equal(AiSwitch.Code, read.Error?.Code);
            Assert.Equal(AiSwitch.Off.Message, read.Error!.Message);
            Assert.Equal(AiSwitch.Code, (await RunAsync<AddSavingsGoal, GoalAdd, Guid>(p, new("Nein", 5m, null, null, null), via)).Error?.Code);       // a write in its transaction
            Assert.Equal(AiSwitch.Code, (await RunAsync<ReadNetWorth, CurrencyQuery, WealthToday>(p, new(null), via)).Error?.Code);               // a service on a connection of its own
        }
        Assert.Single((await RunAsync<ReadSavingsGoals, Base.Service.None, GoalsView>(p, new())).Value.Goals);                              // the person's own call is never touched
        Assert.Equal(HttpStatusCode.OK, (await GetAsync(p, "/goals")).Status);
        Assert.Equal(HttpStatusCode.OK, (await GetAsync(p, "/settings/ai-access")).Status);

        await SwitchAsync(other, true);                                                                                                       // another person's switch does not count
        Assert.Equal(AiSwitch.Code, (await RunAsync<ReadSavingsGoals, Base.Service.None, GoalsView>(p, new(), Via.Token)).Error?.Code);

        var saved = await PostAsync(p, "/settings/ai-access", ("enabled", "1"));
        Assert.Equal(HttpStatusCode.SeeOther, saved.Status);
        foreach (var via in new[] { Via.Token, Via.Hub })
        {
            Assert.Single((await RunAsync<ReadSavingsGoals, Base.Service.None, GoalsView>(p, new(), via)).Value.Goals);
            Assert.True((await RunAsync<AddSavingsGoal, GoalAdd, Guid>(p, new("Ja " + via, 5m, null, null, null), via)).Ok);
            Assert.True((await RunAsync<ReadNetWorth, CurrencyQuery, WealthToday>(p, new(null), via)).Ok);
        }
        Assert.Contains("checked", (await GetAsync(p, "/settings/ai-access")).Html);
        Assert.Equal(HttpStatusCode.SeeOther, (await PostAsync(p, "/settings/ai-access")).Status);                                           // no field: off again
        Assert.Equal(AiSwitch.Code, (await RunAsync<ReadSavingsGoals, Base.Service.None, GoalsView>(p, new(), Via.Token)).Error?.Code);
        Assert.Equal(HttpStatusCode.OK, (await GetAsync(p, "/goals")).Status);
    }

    [Fact]
    public void Every_tool_service_of_the_app_derives_from_the_gate()
    {
        var tools = typeof(FinanzenHost).Assembly.GetTypes().Where(t => !t.IsAbstract && IsService(t) && t.GetCustomAttributes(typeof(ToolAttribute), false).Length > 0).ToList();
        Assert.True(tools.Count > 30, "found only " + tools.Count);
        var open = tools.Where(t => !Gated(t)).Select(t => t.Name).ToList();
        Assert.True(open.Count == 0, "These [Tool] services do not derive from AiService and would answer through the tool door while the switch is off: " + string.Join(", ", open));
        Assert.Contains(typeof(AddSavingsGoal), tools);
        Assert.Contains(typeof(ReadSpendingSummary), tools);
    }

    private static bool IsService(Type t)
    {
        for (var b = t.BaseType; b is not null; b = b.BaseType)
            if (b.IsGenericType && b.GetGenericTypeDefinition() == typeof(Service<,>)) return true;
        return false;
    }

    private static bool Gated(Type t)
    {
        for (var b = t.BaseType; b is not null; b = b.BaseType)
            if (b.IsGenericType && b.GetGenericTypeDefinition() == typeof(AiService<,>)) return true;
        return false;
    }
}
