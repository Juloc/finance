using System.Net;
using System.Text.RegularExpressions;
using Base.Data;

namespace Finance.Tests;

/// <summary>
/// Every page of the walkthrough (scripts/walkthrough-pages.txt) opens with the made-up rows of scripts/walkthrough-seed.sql: budgets that are over, a bank that failed, a contract to cancel.
/// The rows are read at once, before the server has looked at them, as right after a large import. A page that is an error with real data and fine without any is what the tests of the single pages miss.
/// </summary>
public sealed partial class AllPagesTests(FinanceApp app) : IClassFixture<FinanceApp>
{
    private static CancellationToken None => CancellationToken.None;

    [GeneratedRegex(@"\{\{(.+?)\}\}")]
    private static partial Regex Asked();

    // one page part for one thing: a choice is the base's list or a pick field, never the browser's own list, and an amount of money is an AmountField, so a page cannot bring its own
    [GeneratedRegex("<select[^>]*?name=\"([^\"]*)\"")]
    private static partial Regex Choice();
    [GeneratedRegex("<input[^>]*inputmode=\"decimal\"[^>]*>")]
    private static partial Regex Figure();
    [GeneratedRegex("name=\"([^\"]*)\"")]
    private static partial Regex Name();
    // figures that are no money: a rate, a share of a whole, a count of papers
    private static readonly string[] NoMoney = ["interestRate", "sharePercent", "quantity", "percent"];

    /// <summary>The fields of a page that are not the app's own parts. The pages of the base (language, time zone) and its large field in the head of a booking are the base's matter.</summary>
    private static IEnumerable<string> Foreign(string path, string html)
    {
        if (path is "/settings/appearance" or "/settings/installation") yield break;
        foreach (Match m in Choice().Matches(html))
        {
            var (open, close) = (html.LastIndexOf("<b-dropdown", m.Index, StringComparison.Ordinal), html.LastIndexOf("</b-dropdown", m.Index, StringComparison.Ordinal));
            if (open < 0 || open < close) yield return $"{path}: the choice {m.Groups[1].Value} is the browser's list (Dropdown = true, FormSegmented or PickField)";
        }
        foreach (Match m in Figure().Matches(html))
        {
            var name = Name().Match(m.Value).Groups[1].Value;
            if (name.Length > 0 && !m.Value.Contains("am-in", StringComparison.Ordinal) && !m.Value.Contains("head-field", StringComparison.Ordinal) && !NoMoney.Contains(name.TrimEnd('0', '1', '2', '3', '4', '5', '6', '7', '8', '9')) && !name.StartsWith("loan_", StringComparison.Ordinal))
                yield return $"{path}: the amount {name} is no AmountField";
        }
    }

    [Fact]
    public async Task Every_page_opens_with_filled_data_and_asks_with_the_same_fields()
    {
        FinanceApp.SkipIfMissing();
        await using (var seed = app.Db.CreateCommand(await File.ReadAllTextAsync(Path.Combine(Repository.Root, "scripts", "walkthrough-seed.sql"), None))) await seed.ExecuteNonQueryAsync(None);

        string[] places = ["/", "/accounts", "/bookings", "/contracts", "/budgets", "/goals", "/forecast", "/wealth", "/analysis", "/categories", "/merchants", "/rules", "/collections", "/tax"];
        var listed = (await File.ReadAllLinesAsync(Path.Combine(Repository.Root, "scripts", "walkthrough-pages.txt"), None)).Select(l => l.Trim()).Where(l => l.StartsWith('/'));
        var (opened, broken, foreign) = (0, new List<string>(), new List<string>());
        foreach (var line in places.Concat(listed).Distinct())
        {
            var path = line;
            foreach (Match ask in Asked().Matches(line)) path = path.Replace(ask.Value, (await app.Db.ScalarAsync<object?>(ask.Groups[1].Value, None))?.ToString() ?? "none", StringComparison.Ordinal);
            var page = await app.Anna.RawGetAsync(path, withCookie: true);
            var status = page.StatusCode;
            if (status == HttpStatusCode.OK) { opened++; foreign.AddRange(Foreign(path, await page.Content.ReadAsStringAsync(None))); }
            else if (status >= HttpStatusCode.InternalServerError) broken.Add($"{(int)status} {path}");
        }
        Assert.True(broken.Count == 0, "pages that are an error: " + string.Join(", ", broken));
        Assert.True(foreign.Count == 0, string.Join("\n", foreign.Distinct()));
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
        Assert.Contains("30 € über 20 €", await page.Content.ReadAsStringAsync(None));
    }

    /// <summary>A budget that counts only a part of a category says so, or its figures do not fit the amount beside it; one over the whole category says nothing more.</summary>
    [Fact]
    public async Task Kategorien_says_when_a_budget_counts_only_a_part_of_the_category()
    {
        FinanceApp.SkipIfMissing();
        var p = await app.NewPersonAsync("t" + Guid.NewGuid().ToString("N")[..8]);
        var account = await p.AccountAsync("Konto Teil");
        await p.RawGetAsync("/categories", withCookie: true);
        var food = await app.Db.ScalarAsync<Guid>("select id from categories where user_id = $1 and key = 'food'", None, p.Id);
        var child = (await p.OkAsync(p.Post("/api/categories", new { name = "Hofladen", parentId = food }))).GetProperty("id").GetGuid();
        var today = DateOnly.FromDateTime(DateTime.Now).ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture);
        var booking = await p.BookingAsync(account, today, -50m, "HOFLADEN BEISPIEL");
        await p.OkAsync(p.Put($"/api/bookings/{booking}/category", new { categoryId = child }));
        async Task<string> PageAsync() => await (await p.RawGetAsync("/categories", withCookie: true)).Content.ReadAsStringAsync(None);

        await p.OkAsync(p.Post("/api/budgets", new { name = "Nur oben", amount = 80m, currency = "EUR", period = "monthly", categories = new[] { new { id = food, includeChildren = false } } }));
        var part = await PageAsync();
        Assert.Contains("noch 80 € von 80 €", part);
        Assert.Contains("ohne Unterkategorien", part);

        // a budget over all of it is the one that is shown
        await p.OkAsync(p.Post("/api/budgets", new { name = "Alles", amount = 70m, currency = "EUR", period = "monthly", categories = new[] { new { id = food, includeChildren = true } } }));
        var whole = await PageAsync();
        Assert.Contains("noch 20 € von 70 €", whole);
        Assert.DoesNotContain("ohne Unterkategorien", whole);
    }
}
