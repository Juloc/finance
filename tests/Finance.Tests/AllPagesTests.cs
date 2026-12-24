using System.Net;
using System.Text.RegularExpressions;
using Base.Data;

namespace Finance.Tests;

/// <summary>
/// Every page of the walkthrough (scripts/walkthrough-pages.txt) opens with the made-up rows of scripts/walkthrough-seed.sql: budgets that are over, a bank that failed, a contract to cancel.
/// A page that is an error with real data and fine without any is what the tests of the single pages miss.
/// </summary>
public sealed partial class AllPagesTests(FinanceApp app) : IClassFixture<FinanceApp>
{
    private static CancellationToken None => CancellationToken.None;

    [GeneratedRegex(@"\{\{(.+?)\}\}")]
    private static partial Regex Asked();

    [Fact]
    public async Task Every_page_opens_with_filled_data()
    {
        FinanceApp.SkipIfMissing();
        await using (var seed = app.Db.CreateCommand(await File.ReadAllTextAsync(Path.Combine(Repository.Root, "scripts", "walkthrough-seed.sql"), None))) await seed.ExecuteNonQueryAsync(None);
        await app.Db.ExecAsync("analyze", None);                                                    // the server does it by itself within a minute; without it the forecast's reads are planned blind

        string[] places = ["/", "/accounts", "/bookings", "/contracts", "/budgets", "/goals", "/forecast", "/wealth", "/analysis", "/categories", "/merchants", "/rules", "/collections", "/tax"];
        var listed = (await File.ReadAllLinesAsync(Path.Combine(Repository.Root, "scripts", "walkthrough-pages.txt"), None)).Select(l => l.Trim()).Where(l => l.StartsWith('/'));
        var (opened, broken) = (0, new List<string>());
        foreach (var line in places.Concat(listed).Distinct())
        {
            var path = line;
            foreach (Match ask in Asked().Matches(line)) path = path.Replace(ask.Value, (await app.Db.ScalarAsync<object?>(ask.Groups[1].Value, None))?.ToString() ?? "none", StringComparison.Ordinal);
            var status = (await app.Anna.RawGetAsync(path, withCookie: true)).StatusCode;
            if (status == HttpStatusCode.OK) opened++;
            else if (status >= HttpStatusCode.InternalServerError) broken.Add($"{(int)status} {path}");
        }
        Assert.True(broken.Count == 0, "pages that are an error: " + string.Join(", ", broken));
        Assert.True(opened > 100, $"only {opened} pages opened: the rows did not go in for the person who looks");
    }

    [Fact]
    public async Task Kategorien_opens_when_the_budget_of_a_category_is_over()
    {
        FinanceApp.SkipIfMissing();
        var p = await app.NewPersonAsync("k" + Guid.NewGuid().ToString("N")[..8]);
        var account = await p.AccountAsync("Konto Kategorien");
        await p.RawGetAsync("/categories", withCookie: true);                                      // the first visit makes the default set
        var food = await app.Db.ScalarAsync<Guid>("select id from categories where user_id = $1 and key = 'food'", None, p.Id);
        var today = DateOnly.FromDateTime(DateTime.Now).ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture);
        var booking = await p.BookingAsync(account, today, -50m, "HOFLADEN BEISPIEL");
        await p.OkAsync(p.Put($"/api/bookings/{booking}/category", new { categoryId = food }));
        await p.OkAsync(p.Post("/api/budgets", new { name = "Essen", amount = 20m, currency = "EUR", period = "monthly", categories = new[] { new { id = food, includeChildren = true } } }));
        var page = await p.RawGetAsync("/categories", withCookie: true);
        Assert.Equal(HttpStatusCode.OK, page.StatusCode);
        Assert.Contains("überzogen um", await page.Content.ReadAsStringAsync(None));
    }
}
