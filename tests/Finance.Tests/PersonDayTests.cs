using System.Text.Json;
using Base.Core;
using Base.Data;
using Base.Service;
using Finance.Notices;
using Finance.Services;
using Finance.Transfers;
using Finance.Wealth;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;

namespace Finance.Tests;

/// <summary>
/// "Today" is the person's day (IMP-11): the server runs in UTC, the clock of these tests stands half an hour before midnight there, which is already the next year in Berlin and not yet in New York.
/// </summary>
public class PersonDayTests(FinanceApp app) : IClassFixture<FinanceApp>
{
    private static readonly CancellationToken None = CancellationToken.None;
    private const string Berlin = "Europe/Berlin", NewYork = "America/New_York";

    private async Task<Person> PersonAsync(string zone)
    {
        var p = await app.NewPersonAsync("z" + Guid.NewGuid().ToString("N")[..8]);
        await p.DoneAsync(p.Put("/api/settings/zone", new { value = zone }));
        return p;
    }

    private void Request(HttpContext? context)
    {
        if (app.Services.GetService<IHttpContextAccessor>() is { } accessor) accessor.HttpContext = context;
    }

    // one service as this person's request calls it
    private async Task<Result<TOut>> RunAsync<TService, TIn, TOut>(Person p, TIn input) where TService : Service<TIn, TOut>
    {
        await using var owner = app.Services.CreateAsyncScope();
        var scope = owner.ServiceProvider.GetRequiredService<RequestScope>();
        await scope.ResolveCallerAsync(p.Cookie[(p.Cookie.IndexOf('=') + 1)..], None);
        Request(new DefaultHttpContext { RequestServices = owner.ServiceProvider });
        return await scope.Run(owner.ServiceProvider.GetRequiredService<TService>(), input, None);
    }

    private static string Day(JsonElement e, params string[] path) => path.Aggregate(e, (at, name) => at.GetProperty(name)).GetString()!;

    [Fact]
    public async Task At_half_past_midnight_in_Berlin_the_figures_are_of_the_new_year_and_in_New_York_still_of_the_old()
    {
        FinanceApp.SkipIfMissing();
        app.Clock.At = new DateTimeOffset(2026, 12, 31, 23, 30, 0, TimeSpan.Zero);
        foreach (var (zone, today, month, end) in new[] { (Berlin, new DateOnly(2027, 1, 1), "2027-01-01", "2027-01-31"), (NewYork, new DateOnly(2026, 12, 31), "2026-12-01", "2026-12-31") })
        {
            var p = await PersonAsync(zone);
            var account = await p.AccountAsync("Giro");
            var other = await p.AccountAsync("Extra");
            await p.OkAsync(p.Post($"/api/accounts/{account}/balances", new { amount = 500m, currency = "EUR", asOf = "2026-12-31" }));
            await p.BookingAsync(account, today.ToString("yyyy-MM-dd"), -10m, "Markt Beispiel");
            await p.OkAsync(p.Post("/api/budgets", new { name = "Essen", amount = 100m, currency = "EUR", period = "monthly", carry = "off" }));

            var budget = (await p.OkAsync(p.Get("/api/budgets"))).GetProperty("items")[0];
            Assert.Equal(month, Day(budget, "periodStart"));
            var start = await p.OkAsync(p.Get("/api/start"));
            Assert.Equal(month, Day(start, "thisMonth", "period", "from"));
            Assert.Equal(end, Day(start, "available", "monthEnd"));
            Assert.Equal(today.ToString("yyyy-MM-dd"), Day(await p.OkAsync(p.Get("/api/forecast?to=2027-03-01")), "from"));

            var free = await RunAsync<ReadFree, None, FreeView>(p, new());
            Assert.Equal(today, free.Value.Money!.Today);       // the reach until the salary starts here too
            var notices = await RunAsync<ReadNoticePlan, NoticeChoice, NoticeOutlook>(p, NoticeChoice.Read(null));
            Assert.Equal(today, notices.Value.Today);

            // a transfer of the last day of the year is past for Berlin and still to come in New York
            var once = new TransferPlanRequest("Silvester", account, "once", OnceOn: new DateOnly(2026, 12, 31), Parts: [new TransferPartRequest(other, "fixed", 5m)]);
            Assert.Equal(zone == NewYork, (await RunAsync<SaveTransferPlan, TransferPlanSave, Guid>(p, new(null, once))).Ok);
        }
    }

    [Fact]
    public async Task The_tax_year_that_has_begun_is_offered_to_whom_it_has_begun()
    {
        FinanceApp.SkipIfMissing();
        app.Clock.At = new DateTimeOffset(2025, 12, 31, 23, 30, 0, TimeSpan.Zero);
        var (here, there) = (await PersonAsync(Berlin), await PersonAsync(NewYork));
        static int[] Years(JsonElement e) => [.. e.GetProperty("years").EnumerateArray().Select(y => y.GetInt32())];
        var (berlin, newYork) = (Years(await here.OkAsync(here.Get("/api/tax/settings"))), Years(await there.OkAsync(there.Get("/api/tax/settings"))));
        Assert.Equal(new[] { 2026, 2025 }, berlin);
        Assert.Equal(new[] { 2025 }, newYork);
    }

    [Fact]
    public async Task A_job_without_a_request_takes_the_day_of_the_person_it_works_for()
    {
        FinanceApp.SkipIfMissing();
        app.Clock.At = new DateTimeOffset(2026, 12, 31, 23, 30, 0, TimeSpan.Zero);
        var p = await PersonAsync(Berlin);
        var account = await p.AccountAsync("Giro");
        await p.OkAsync(p.Post($"/api/accounts/{account}/balances", new { amount = 500m, currency = "EUR", asOf = "2026-12-31" }));
        Request(null);
        await app.Services.GetRequiredService<WealthService>().CaptureAsync(p.Id, None);
        Assert.Equal(new DateOnly(2027, 1, 1), await app.Db.ScalarAsync<DateOnly>("select max(day) from net_worth_parts where user_id = $1", None, p.Id));
    }
}
