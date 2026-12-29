using System.Net;
using Base.Core;
using Base.Data;
using Base.Service;
using Finance.Accounts;
using Finance.Expected;
using Finance.Forecast;
using Finance.Owed;
using Finance.Rates;
using Finance.Services;
using Microsoft.Extensions.DependencyInjection;

namespace Finance.Tests;

/// <summary>A warning says which account it is about, and the forecast of that account says what goes off it, with the figures of the warning. Invented data only (SEC-06).</summary>
public class ShortAccountNameTests(FinanceApp app) : IClassFixture<FinanceApp>
{
    private static readonly CancellationToken None = CancellationToken.None;
    private static readonly DateOnly Day0 = new(2026, 12, 10);
    private static readonly DateOnly Today = DateOnly.FromDateTime(DateTime.Now);

    private static Account Acc(string name, string bank = "", string? last = null, Guid? id = null) =>
        new(id ?? Guid.NewGuid(), null, "current", name, bank, "EUR", last, "manual", true, true, null, default, default);

    [Theory]
    [InlineData("Alltag Beispiel", "Beispielbank", "9012", "Alltag Beispiel")]
    [InlineData("Girokonto", "Beispielbank", "9012", "Girokonto · Beispielbank …9012")]
    [InlineData("extra-konto", "", "9012", "extra-konto · …9012")]
    [InlineData("Konto", "Beispielbank", null, "Konto · Beispielbank")]
    [InlineData("Konto", "", null, "Konto")]
    public void An_account_carries_its_bank_where_its_name_does_not_say_which_it_is(string name, string bank, string? last, string said)
    {
        var a = Acc(name, bank, last);
        Assert.Equal(said, AccountStore.Alone([a, Acc("Sparen Beispiel")])(a));
    }

    [Fact]
    public void Two_of_one_name_are_told_apart_and_a_long_name_stays_whole()
    {
        var (one, other) = (Acc("Haushalt", "Beispielbank", "1111"), Acc("haushalt ", "Zweitbank", "2222"));
        var alone = AccountStore.Alone([one, other]);
        Assert.Equal("Haushalt · Beispielbank …1111", alone(one));
        Assert.Equal("haushalt  · Zweitbank …2222", alone(other));
        var longName = Acc(new string('a', 120), "Beispielbank", "1111");
        Assert.Equal(longName.Name, AccountStore.Alone([longName])(longName));
    }

    [Fact]
    public void The_forecast_of_one_account_reaches_to_a_salary_on_another_and_has_the_figures_of_the_warning()
    {
        var (mine, other, job) = (Acc("Girokonto", "Beispielbank", "9012"), Acc("Lohnkonto Beispiel"), Guid.NewGuid());
        ExpectedItem Comes(Guid id, int day, decimal amount, Account to) => new(ExpectedGenerator.ContractSource, id, Day0.AddDays(day), amount, "EUR", to.Id, null, "x", false);
        ExpectedItem[] contracts = [Comes(job, 25, 2000m, other), Comes(Guid.NewGuid(), 3, -150m, mine), Comes(Guid.NewGuid(), 3, 20m, mine), Comes(Guid.NewGuid(), 20, -30m, mine), Comes(Guid.NewGuid(), 30, -500m, mine)];
        ForecastPlan Plan(params ExpectedItem[] rows) => new("EUR", Day0, Day0.AddDays(90), [new(mine.Id, 100m, "EUR", false)],
            [.. rows.Select(r => new Move(r.Source, r.RefId, r.Day, r.Label, r.Amount, r.Currency, false, true, true, null, r.AccountId))], new RateBook([]), [], [mine, other], [], false);
        var warning = Assert.Single(ShortAccounts.Of(Plan(contracts)));
        var one = AccountAhead.Of(Plan([.. contracts.Where(r => r.AccountId == mine.Id)]), contracts, mine.Id)!;
        Assert.Equal(warning, one.Short);
        Assert.Equal((Day0.AddDays(24), "Girokonto · Beispielbank …9012", 60m), (one.End, one.Short!.Name, one.Short.Missing));
        // of one day what comes in stands first; the line that takes it below zero is the first with a minus
        Assert.Equal([(20m, 120m), (-150m, -30m), (-30m, -60m)], one.Lines.Select(l => (l.Amount!.Value, l.Left!.Value)));
        Assert.Equal(100m, one.Balance);
    }

    private async Task<Result<TOut>> RunAsync<TService, TIn, TOut>(Person p, TIn input) where TService : Service<TIn, TOut>
    {
        await using var request = app.Services.CreateAsyncScope();
        var sp = request.ServiceProvider;
        var scope = sp.GetRequiredService<RequestScope>();
        var read = await sp.GetRequiredService<ICallerReader>().ReadAsync(scope.Sql, p.Cookie[(p.Cookie.IndexOf('=') + 1)..], false, None);
        scope.UseCaller(read.Caller!);
        return await scope.Run(sp.GetRequiredService<TService>(), input, None);
    }

    private static async Task<string> HtmlAsync(Person p, string url)
    {
        var response = await p.RawGetAsync(url, withCookie: true);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return WebUtility.HtmlDecode(await response.Content.ReadAsStringAsync(None));
    }

    [Fact]
    public async Task The_hint_Start_and_the_forecast_name_the_account_and_only_its_owner_sees_it()
    {
        FinanceApp.SkipIfMissing();
        var p = await app.NewPersonAsync("sn" + Guid.NewGuid().ToString("N")[..8]);
        var account = (await p.OkAsync(p.Post("/api/accounts", new { name = "Girokonto", kind = "current", currency = "EUR", iban = "1234569012" }))).GetProperty("id").GetGuid();
        await app.Db.ExecAsync("update accounts set institution = 'Beispielbank' where id = $1", None, account);
        await p.OkAsync(p.Post($"/api/accounts/{account}/balances", new { amount = 100m, currency = "EUR", asOf = Today.ToString("yyyy-MM-dd") }));
        var made = await RunAsync<PlanPayment, Finance.Planned.PlannedRequest, Guid>(p, new("expense", "Reparatur Fahrrad", 150m, Day: Today.AddDays(3), AccountId: account));
        Assert.True(made.Ok, made.Error?.Code);
        const string Named = "Girokonto · Beispielbank …9012";

        var hint = (await RunAsync<ReadHints, HintsQuery, HintsPage>(p, new())).Value.Items.Single(h => h.Code == "hint.short");
        Assert.Equal((Named, "50"), (hint.Args["name"], hint.Args["amount"]));
        Assert.Contains(Named, await HtmlAsync(p, "/"));

        var page = await HtmlAsync(p, hint.Link);
        // the head says the bank by its sign, not in a line of its own
        foreach (var said in new[] { "Girokonto", "title=\"Girokonto · Beispielbank …9012\"", "Reparatur Fahrrad", "href=\"/forecast?q=h%3D30\"" }) Assert.Contains(said, page);
        var sheet = (await RunAsync<ReadForecastSheet, ForecastQuestion, ForecastSheet>(p, new("acc=" + account))).Value;
        Assert.Equal((Today.AddDays(3), 50m, -50m), (sheet.Ahead!.Short!.Day, sheet.Ahead.Short.Missing, sheet.Ahead.Lines.Single().Left!.Value));
        Assert.DoesNotContain("ab- und eingeht", await HtmlAsync(p, "/forecast"));      // the list of one account is not on the page of all

        var ben = await app.NewPersonAsync("sb" + Guid.NewGuid().ToString("N")[..8]);
        Assert.Equal(HttpStatusCode.NotFound, (await ben.RawGetAsync(hint.Link, withCookie: true)).StatusCode);
    }

    [Fact]
    public async Task Warnings_says_on_top_about_this_device_and_Start_has_a_line_until_it_is_put_away()
    {
        FinanceApp.SkipIfMissing();
        var p = await app.NewPersonAsync("sd" + Guid.NewGuid().ToString("N")[..8]);
        var account = await p.AccountAsync();
        await p.OkAsync(p.Post($"/api/accounts/{account}/balances", new { amount = 100m, currency = "EUR", asOf = Today.ToString("yyyy-MM-dd") }));
        Assert.True((await RunAsync<PlanPayment, Finance.Planned.PlannedRequest, Guid>(p, new("expense", "Reparatur Fahrrad", 150m, Day: Today.AddDays(3), AccountId: account))).Ok);
        async Task<string> OffAsync(string url) => WebUtility.HtmlDecode(await (await p.RawGetAsync(url, "fin_push=off")).Content.ReadAsStringAsync(None));

        // no address: push cannot work, the page says why and Start keeps quiet
        var page = await OffAsync("/settings/notices");
        Assert.Contains("https-Adresse", page);
        Assert.Contains("href=\"/notifications\"", page);
        Assert.DoesNotContain("nicht als Mitteilung", await OffAsync("/"));

        app.Services.GetRequiredService<Base.Accounts.PasskeySite>().Apply("\"https://finance.example.com\"");
        Assert.Contains("<b-push", await OffAsync("/settings/notices"));
        Assert.Contains("nicht als Mitteilung", await OffAsync("/"));
        using var request = Person.Request(HttpMethod.Post, "/", null, p.Cookie);
        request.Content = new FormUrlEncodedContent([new("do", "noline")]);
        var put = await p.SendRawAsync(request);
        var cookie = put.Headers.GetValues("Set-Cookie").Single(c => c.StartsWith("fin_push_line=0", StringComparison.Ordinal)).Split(';')[0];
        var without = await (await p.RawGetAsync("/", "fin_push=off; " + cookie)).Content.ReadAsStringAsync(None);
        Assert.DoesNotContain("nicht als Mitteilung", WebUtility.HtmlDecode(without));
    }
}
