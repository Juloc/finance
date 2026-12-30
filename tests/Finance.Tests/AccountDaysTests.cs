using System.Net;
using System.Text.RegularExpressions;
using Base.Core;
using Base.Data;
using Base.Service;
using Finance.Bookings;
using Finance.Services;
using Finance.Transfers;
using Microsoft.Extensions.DependencyInjection;

namespace Finance.Tests;

/// <summary>
/// The days of one account and of several (PAGES.md): the day's head stays on top with its balance, the page of an account is the list of Buchungen of it, everything to come belongs to an account, and a line says
/// whether the account is enough until the salary. Relative days; invented data only.
/// </summary>
public partial class AccountDaysTests(FinanceApp app) : IClassFixture<FinanceApp>
{
    private static readonly CancellationToken None = CancellationToken.None;
    private static readonly DateOnly Today = DateOnly.FromDateTime(DateTime.Now);
    private static string Day(int ahead) => Today.AddDays(ahead).ToString("yyyy-MM-dd");

    [GeneratedRegex(@"<section class=""day[^""]*"" data-day=""([0-9-]+)""[^>]*><h3 class=""day-head""[^>]*><span class=""day-label[^""]*"">[^<]*</span><span class=""day-value"">(.*?)</span></h3>", RegexOptions.Singleline)]
    private static partial Regex Head();

    private static string[] Heads(string html) => [.. Head().Matches(html).Select(m => m.Groups[1].Value + " " + Regex.Replace(m.Groups[2].Value, "<[^>]+>", ""))];

    private async Task<Person> PersonAsync() => await app.NewPersonAsync("d" + Guid.NewGuid().ToString("N")[..8]);

    private static async Task<string> HtmlAsync(Person p, string url)
    {
        var r = await p.RawGetAsync(url, withCookie: true);
        Assert.Equal(HttpStatusCode.OK, r.StatusCode);
        return await r.Content.ReadAsStringAsync(None);
    }

    private static async Task<Guid> AccountAsync(Person p, string name, decimal balance, string currency = "EUR")
    {
        var id = await p.AccountAsync(name, currency);
        await p.OkAsync(p.Post($"/api/accounts/{id}/balances", new { amount = balance, currency, asOf = Day(0) }));
        return id;
    }

    private static Task ContractAsync(Person p, string name, decimal amount, int ahead, Guid? account, string direction = "expense") =>
        p.OkAsync(p.Post("/api/contracts", new { name, amount, currency = "EUR", cycle = "monthly", anchorOn = Day(ahead), accountId = account, direction }));

    private async Task<Result<TOut>> RunAsync<TService, TIn, TOut>(Person p, TIn input) where TService : Service<TIn, TOut>
    {
        await using var request = app.Services.CreateAsyncScope();
        var sp = request.ServiceProvider;
        var scope = sp.GetRequiredService<RequestScope>();
        var read = await sp.GetRequiredService<ICallerReader>().ReadAsync(scope.Sql, p.Cookie[(p.Cookie.IndexOf('=') + 1)..], false, None);
        scope.UseCaller(read.Caller!);
        return await scope.Run(sp.GetRequiredService<TService>(), input, None);
    }

    private async Task<BookingsView> ViewAsync(Person p, BookingsQuery q) => (await RunAsync<ReadBookings, BookingsQuery, BookingsView>(p, q)).Value;

    [Fact]
    public async Task The_head_of_a_day_is_the_date_then_the_balance()
    {
        FinanceApp.SkipIfMissing();
        var p = await PersonAsync();
        var account = await AccountAsync(p, "Kopf Beispiel", 100);
        await p.BookingAsync(account, Day(0), -5m, "Laden Beispiel");
        var html = await HtmlAsync(p, "/bookings");
        Assert.Contains(Day(0) + " 100,00", string.Join('|', Heads(html)));
    }

    [Fact]
    public async Task One_account_is_the_same_list_on_its_page_and_filtered_with_what_is_noted_and_to_come()
    {
        FinanceApp.SkipIfMissing();
        var p = await PersonAsync();
        var account = await AccountAsync(p, "Gleich Beispiel", 500);
        await AccountAsync(p, "Daneben Beispiel", 900);
        await p.BookingAsync(account, Day(-2), -7m, "Gebucht Gleich");
        var noted = await p.BookingAsync(account, Day(0), -14m, "Vorgemerkt Gleich");
        await app.Db.ExecAsync("update bookings set status = 'pending' where id = $1", None, noted);
        await ContractAsync(p, "Miete Gleich", 100m, 3, account);
        var details = await HtmlAsync(p, $"/accounts/{account}/details");
        var list = await HtmlAsync(p, $"/accounts/{account}");
        var filtered = await HtmlAsync(p, $"/bookings?accountIds={account}");
        foreach (var html in new[] { details, list, filtered })
        {
            Assert.Contains("Vorgemerkt Gleich", html);
            Assert.Contains("Miete Gleich", html);
            Assert.Contains("Gebucht Gleich", html);
            Assert.Contains("data-day=\"" + Day(3) + "\"", html);
            Assert.Contains($"href=\"/forecast?q=acc%3D{account}\"", html);       // the line until the salary
        }
        Assert.NotEmpty(Heads(list));
        // on the page of an account the days folded away say their expected balance as the figure alone
        static string[] Figures(string html) => [.. Heads(html).Select(h => h.Replace("voraussichtlich ", "", StringComparison.Ordinal))];
        Assert.Equal(Figures(list), Figures(details));
        Assert.Equal(Heads(list), Heads(filtered));
        // several accounts: their sum per day; a chosen account in another currency leaves the heads without a figure
        var other = await AccountAsync(p, "Franken Beispiel", 50, "CHF");
        var both = await ViewAsync(p, new BookingsQuery(AccountIds: [account, other]));
        Assert.All(both.DayEnds, e => Assert.Null(e.Amount));
    }

    [Fact]
    public async Task What_is_to_come_of_all_accounts_together_is_all_of_it_less_what_names_no_account()
    {
        FinanceApp.SkipIfMissing();
        var p = await PersonAsync();
        var a = await AccountAsync(p, "Erstes Beispiel", 500);
        var b = await AccountAsync(p, "Zweites Beispiel", 700);
        await ContractAsync(p, "Vertrag A", 10m, 2, a);
        await ContractAsync(p, "Vertrag B", 20m, 3, b);
        await ContractAsync(p, "Vertrag Ohne", 120m, 4, null);
        await p.OkAsync(p.Post("/api/budgets", new { name = "Alles", amount = 301m, currency = "EUR", period = "monthly" }));
        Assert.True((await RunAsync<PlanPayment, Finance.Planned.PlannedRequest, Guid>(p, new("expense", "Geplant A", 33m, Day: Today.AddDays(5), AccountId: a))).Ok);
        Assert.True((await RunAsync<PlanPayment, Finance.Planned.PlannedRequest, Guid>(p, new("expense", "Geplant Ohne", 7m, Day: Today.AddDays(6)))).Ok);
        Assert.True((await RunAsync<SaveTransferPlan, TransferPlanSave, Guid>(p, new(null, new("Umzug", a, "once", OnceOn: Today.AddDays(7), Parts: [new(b, "fixed", 40m)])))).Ok);
        var booked = await p.BookingAsync(a, Day(0), -5m, "Vorgemerkt A");
        await app.Db.ExecAsync("update bookings set status = 'pending' where id = $1", None, booked);
        var to = Today.AddDays(45);
        static decimal Sum(BookingsView v) => (v.Plan ?? []).Sum(r => r.Amount) + v.Ahead.Sum(x => x.Value);
        var all = await ViewAsync(p, new BookingsQuery(To: to));
        var first = await ViewAsync(p, new BookingsQuery(a, To: to));
        var second = await ViewAsync(p, new BookingsQuery(b, To: to));
        var without = all.Plan!.Where(r => r.AccountId is null && r.Source != "budget").ToList();
        Assert.Contains(without, r => r.Label == "Vertrag Ohne");
        Assert.Contains(without, r => r.Label == "Geplant Ohne");
        Assert.Equal(Sum(all) - without.Sum(r => r.Amount), Sum(first) + Sum(second));
        Assert.DoesNotContain(first.Plan!, r => r.Label is "Vertrag Ohne" or "Geplant Ohne" or "Vertrag B");
        // one row each in the line above the days, on both accounts
        Assert.Equal(["Vertrag Ohne", "Geplant Ohne"], first.Unassigned.Select(r => r.Label));
        Assert.Equal(-127m, first.Unassigned.Sum(r => r.Amount));
        Assert.Empty(all.Unassigned);
        var html = await HtmlAsync(p, $"/accounts/{a}/details");
        Assert.Contains("/bookings/unassigned?accountId=" + a, html);
        Assert.Contains("2 ohne Konto", html);
        var page = await HtmlAsync(p, $"/bookings/unassigned?accountId={a}");
        Assert.Contains("Vertrag Ohne", page);
        Assert.DoesNotContain("Vertrag A", page);
    }

    [Fact]
    public async Task The_line_says_whether_the_account_is_enough_until_the_salary_with_the_figure_of_the_warning()
    {
        FinanceApp.SkipIfMissing();
        var p = await PersonAsync();
        var account = await AccountAsync(p, "Knapp Beispiel", 100);
        await ContractAsync(p, "Gehalt Beispiel", 3000m, 20, account, "income");
        await ContractAsync(p, "Kleines Beispiel", 40m, 4, account);
        var enough = (await RunAsync<ReadAccountReach, ById, AccountReachView>(p, new(account))).Value.Reach!;
        Assert.Equal((true, 60m, Today.AddDays(4), Today.AddDays(19), (DateOnly?)Today.AddDays(20)), (enough.Enough, enough.Amount, enough.Day, enough.Until, enough.Payday));
        Assert.Contains("am wenigsten", await HtmlAsync(p, $"/accounts/{account}/details"));

        await ContractAsync(p, "Grosses Beispiel", 150m, 6, account);
        var short_ = (await RunAsync<ReadAccountReach, ById, AccountReachView>(p, new(account))).Value.Reach!;
        Assert.Equal((false, 90m, Today.AddDays(6)), (short_.Enough, short_.Amount, short_.Day));
        var html = await HtmlAsync(p, $"/bookings?accountId={account}");
        Assert.Contains("Reicht nicht", html);
        Assert.Contains($"href=\"/forecast?q=acc%3D{account}\"", html);
        Assert.Contains("fehlen 90", await HtmlAsync(p, $"/accounts/{account}/details"));
        // without a salary it says so
        var alone = await PersonAsync();
        var quiet = await AccountAsync(alone, "Ohne Gehalt", 100);
        var none = (await RunAsync<ReadAccountReach, ById, AccountReachView>(alone, new(quiet))).Value.Reach!;
        Assert.False(none.SalaryKnown);
        Assert.True(none.Until >= Today.AddDays(14));
        Assert.Contains("Kein Gehalt bekannt", await HtmlAsync(alone, $"/accounts/{quiet}/details"));
        // two accounts chosen: no line
        Assert.DoesNotContain("Kein Gehalt bekannt", await HtmlAsync(alone, "/bookings"));
    }

    [Fact]
    public async Task On_the_page_of_an_account_the_days_beyond_the_next_seven_are_folded_into_one_line()
    {
        FinanceApp.SkipIfMissing();
        var p = await PersonAsync();
        var account = await AccountAsync(p, "Später Beispiel", 5000);
        await ContractAsync(p, "Bald Beispiel", 10m, 6, account);
        await ContractAsync(p, "Fern Beispiel", 20m, 12, account);
        var page = await HtmlAsync(p, $"/accounts/{account}/details");
        var fold = page.IndexOf("Später: ", StringComparison.Ordinal);
        Assert.True(fold > 0);
        var far = page.IndexOf("data-day=\"" + Day(12) + "\"", StringComparison.Ordinal);
        var near = page.IndexOf("data-day=\"" + Day(6) + "\"", StringComparison.Ordinal);
        var end = page.IndexOf("</details>", fold, StringComparison.Ordinal);
        Assert.True(fold < far && far < end && end < near);
        // Buchungen itself stays as it is
        Assert.DoesNotContain("Später: ", await HtmlAsync(p, "/bookings"));
    }

    [Fact]
    public async Task The_line_speaks_of_the_next_salary_and_says_what_is_missing_after_it_and_that_a_salary_is_late()
    {
        FinanceApp.SkipIfMissing();
        var p = await PersonAsync();
        var account = await AccountAsync(p, "Nah Beispiel", 100);
        var other = await AccountAsync(p, "Lohn Beispiel", 0);
        await ContractAsync(p, "Gehalt Anderswo", 3000m, 3, other, "income");
        await ContractAsync(p, "Miete Danach", 190m, 10, account);
        var reach = (await RunAsync<ReadAccountReach, ById, AccountReachView>(p, new(account))).Value.Reach!;
        Assert.Equal((true, 100m, Today.AddDays(2), (DateOnly?)Today.AddDays(10), 90m), (reach.Enough, reach.Amount, reach.Until, reach.AfterDay, reach.AfterAmount));
        var page = await HtmlAsync(p, $"/accounts/{account}/details");
        Assert.Contains("Reicht bis zum Gehalt am ", page);
        Assert.Contains("Danach fehlen am ", page);

        var late = await PersonAsync();
        var waiting = await AccountAsync(late, "Warten Beispiel", 100);
        await ContractAsync(late, "Gehalt Spät", 3000m, -5, waiting, "income");
        // a contract made today has no past: this one was there before its day
        await app.Db.ExecAsync("update contracts set created_at = now() - interval '40 days' where account_id = $1", None, waiting);
        var overdue = (await RunAsync<ReadAccountReach, ById, AccountReachView>(late, new(waiting))).Value.Reach!;
        Assert.True(overdue.SalaryLate);
        Assert.True(overdue.Payday > Today);
        Assert.Contains("Gehalt überfällig.", await HtmlAsync(late, $"/accounts/{waiting}/details"));
    }

    [Fact]
    public async Task The_chip_of_one_chosen_account_is_its_name()
    {
        FinanceApp.SkipIfMissing();
        var p = await PersonAsync();
        var account = await AccountAsync(p, "Marke Beispiel", 10);
        var html = await HtmlAsync(p, $"/bookings?accountIds={account}");
        Assert.DoesNotContain("Mehrere Konten", html);
        Assert.Matches(@"list-bar-chip""[^>]*><span>Marke Beispiel</span>", html);
    }
}
