using System.Globalization;
using System.Net;
using System.Text.Json;
using Base.Data;
using Finance.Analysis;
using Finance.Categories;
using Microsoft.Extensions.DependencyInjection;

namespace Finance.Tests;

/// <summary>
/// The analysis on a real PostgreSQL (ARCHITECTURE 16.1, 16.8): the money rules in their analysis form (a transfer and an ignored row never in a figure, a refund reduces its original's category and never widens an
/// account-filtered report, a split's lines and not the booking, a pending row not counted and said, a foreign booking at its own day's rate, a missing rate incomplete and named with the rate and the change null),
/// the drilldown equality (the list a figure opens sums to the figure, to the cent), the pay-cycle period and the isolation. Fixed past days; invented data only (SEC-06).
/// </summary>
public class AnalysisApiTests(FinanceApp app) : IClassFixture<FinanceApp>
{
    private static readonly CancellationToken None = CancellationToken.None;
    private const string Range = "period=custom&from=2026-10-01&to=2026-11-30&compare=0";

    private async Task<Person> PersonAsync() => await app.NewPersonAsync("a" + Guid.NewGuid().ToString("N")[..8]);
    private static string Text(JsonElement e, string name) => e.GetProperty(name).GetString()!;
    private static decimal Num(JsonElement total) => decimal.Parse(Text(total, "amount"), CultureInfo.InvariantCulture);

    private static async Task<Dictionary<string, Guid>> TreeAsync(Person p) =>
        (await p.OkAsync(p.Get("/api/categories"))).GetProperty("items").EnumerateArray().ToDictionary(c => c.GetProperty("key").GetString()!, c => c.GetProperty("id").GetGuid());

    private static async Task<Guid> SpendAsync(Person p, Guid account, string day, decimal amount, Guid? category, string counterparty = "Posten Beispiel")
    {
        var id = await p.BookingAsync(account, day, amount, counterparty);
        await p.OkAsync(p.Put($"/api/bookings/{id}/category", new { categoryId = category }));
        return id;
    }

    /// <summary>October and November 2026: spending in food (with groceries below it), leisure and none, a refund, an ignored row, income, a transfer and, when asked, a split. Spending: 212 in October, 60.5 in November (50 less the refund of 10, and 20.5), and 40 more with the split.</summary>
    private async Task<(Person P, Guid Account, Guid Other, Dictionary<string, Guid> Tree)> FixtureAsync(bool split)
    {
        var p = await PersonAsync();
        var (account, other) = (await p.AccountAsync("Giro"), await p.AccountAsync("Zweitkonto"));
        var tree = await TreeAsync(p);
        var (food, groceries, leisure) = (tree["food"], tree["food.groceries"], tree["leisure"]);
        await SpendAsync(p, account, "2026-10-05", -100m, food, "Markt Beispiel");
        await SpendAsync(p, account, "2026-10-20", -30m, groceries, "Markt Beispiel");
        await SpendAsync(p, account, "2026-10-21", -77m, leisure, "Kino Beispiel");
        await SpendAsync(p, account, "2026-10-22", -5m, null);
        var original = await SpendAsync(p, account, "2026-11-03", -50m, food, "Markt Beispiel");
        await SpendAsync(p, account, "2026-11-10", -20.5m, groceries, "Markt Beispiel");
        var refund = await p.BookingAsync(account, "2026-11-12", 10m, "Erstattung Beispiel");
        await p.DoneAsync(p.Put($"/api/bookings/{refund}/refund-of", new { id = original }));
        var ignored = await SpendAsync(p, account, "2026-11-14", -999m, food);
        await p.OkAsync(p.Put($"/api/bookings/{ignored}", new { note = "", isIgnored = true }));
        await p.BookingAsync(account, "2026-11-15", 1000m, "Gehalt Beispiel");
        var transfer = await SpendAsync(p, account, "2026-11-17", -300m, food);
        await p.DoneAsync(p.Put($"/api/bookings/{transfer}/transfer", new { mark = true, targetAccountId = other }));
        if (split)
        {
            var line = await SpendAsync(p, account, "2026-11-16", -40m, food);
            await p.DoneAsync(p.Put($"/api/bookings/{line}/lines", new { lines = new[] { new { amount = -30m, categoryId = groceries, note = "" }, new { amount = -10m, categoryId = leisure, note = "" } } }));
        }
        return (p, account, other, tree);
    }

    private static JsonElement Category(JsonElement list, Guid? id) =>
        list.EnumerateArray().Single(c => !c.TryGetProperty("id", out var x) || x.ValueKind == JsonValueKind.Null ? id is null : id == x.GetGuid());      // null is left out of the JSON

    private static bool IsNull(JsonElement e, string name) => !e.TryGetProperty(name, out var x) || x.ValueKind == JsonValueKind.Null;

    [Fact]
    public async Task Transfers_and_ignored_rows_never_count_a_refund_reduces_its_original_and_a_split_counts_its_lines()
    {
        FinanceApp.SkipIfMissing();
        var (p, account, other, tree) = await FixtureAsync(split: true);
        var a = await p.OkAsync(p.Get($"/api/analysis?{Range}"));
        var figures = a.GetProperty("figures");
        Assert.Equal(1000m, Num(figures.GetProperty("income")));                  // the salary; the refund is no income, the transfer and the ignored row are nothing
        Assert.Equal(312.5m, Num(figures.GetProperty("spending")));               // 212 + (50 - 10 refund) + 20.5 + 40 split
        Assert.Equal(687.5m, Num(figures.GetProperty("saved")));
        Assert.Equal("0.6875", Text(figures, "savingsRate"));
        var categories = a.GetProperty("categories");
        Assert.Equal(220.5m, Num(Category(categories, tree["food"]).GetProperty("total")));       // 100 + 30 + (50 - 10) + 20.5 + the split line of 30 groceries
        Assert.Equal(87m, Num(Category(categories, tree["leisure"]).GetProperty("total")));       // 77 + the split line of 10
        Assert.Equal(5m, Num(Category(categories, null).GetProperty("total")));
        Assert.True(IsNull(categories[categories.GetArrayLength() - 1], "id"));      // "Ohne Kategorie" last
        var food = Category(categories, tree["food"]);
        Assert.Equal(tree["food.groceries"], food.GetProperty("children")[0].GetProperty("id").GetGuid());
        Assert.Equal(80.5m, Num(food.GetProperty("children")[0].GetProperty("total")));            // 30 + 20.5 + 30
        Assert.Equal(["EUR"], new[] { Text(a, "currency") });
        Assert.True(a.GetProperty("incomplete").GetProperty("missing").GetArrayLength() == 0);

        // the refund of an account outside the filter does not widen it: the refund sits in Giro, its original too; Zweitkonto has nothing
        var empty = await p.OkAsync(p.Get($"/api/analysis?{Range}&accounts={other}"));
        Assert.Equal(0m, Num(empty.GetProperty("figures").GetProperty("spending")));
        var only = await p.OkAsync(p.Get($"/api/analysis?{Range}&accounts={account}"));
        Assert.Equal(312.5m, Num(only.GetProperty("figures").GetProperty("spending")));
    }

    [Fact]
    public async Task The_page_works_out_the_same_figures_as_the_answer_of_the_tool()
    {
        FinanceApp.SkipIfMissing();
        var (p, _, _, tree) = await FixtureAsync(split: true);
        var (from, to) = (new DateOnly(2026, 11, 1), new DateOnly(2026, 11, 30));
        var a = await p.OkAsync(p.Get("/api/analysis?period=custom&from=2026-11-01&to=2026-11-30&compare=1"));
        var categories = await app.Services.GetRequiredService<CategoryStore>().ListAsync(p.Id, None);
        var look = (await app.Services.GetRequiredService<AnalysisService>().LookAsync(p.Id, new AnalysisQuery("custom", null, from, to, null, null, true, null), categories, None))!;

        // the period: income, spending with the refund taken off, and the month of the picture that is the period
        Assert.Equal(Num(a.GetProperty("figures").GetProperty("income")), look.Figures.Income.Rounded);
        Assert.Equal(Num(a.GetProperty("figures").GetProperty("spending")), look.Figures.Spending.Rounded);
        Assert.Equal(100.5m, look.Figures.Spending.Rounded);                                       // 50 - 10 refund + 20.5 + 40 split
        Assert.Equal(12, look.Months.Count);
        Assert.Equal(look.Figures.Spending.Rounded, look.Months.Single(m => m.Month == from).Spending);
        Assert.Equal(212m, look.Months.Single(m => m.Month == new DateOnly(2026, 10, 1)).Spending);

        // the categories add up to the figure, each to its merchants and its last month
        Assert.Equal(look.Figures.Spending.Rounded, look.Categories.Sum(c => c.Total));
        foreach (var c in look.Categories)
        {
            Assert.Equal(c.Total, c.Merchants.Sum(m => m.Total));
            Assert.Equal(c.Total, c.Months[^1]);
        }
        Assert.Equal(Num(Category(a.GetProperty("categories"), tree["food"]).GetProperty("total")), look.Categories.Single(c => c.Id == tree["food"]).Total);
        Assert.Equal(50m, look.Largest[0].Amount * -1);                                            // the booking as it went out; the ignored row and the transfer are not in the list
        Assert.All(look.Largest, l => Assert.InRange(-l.Amount, 0.01m, 50m));

        // somebody else sees nothing of it
        var stranger = await PersonAsync();
        var theirs = (await app.Services.GetRequiredService<AnalysisService>().LookAsync(stranger.Id, new AnalysisQuery("custom", null, from, to, null, null, true, null), await app.Services.GetRequiredService<CategoryStore>().ListAsync(stranger.Id, None), None))!;
        Assert.Equal(0m, theirs.Figures.Spending.Rounded);
        Assert.Empty(theirs.Largest);
    }

    [Fact]
    public async Task A_refund_in_one_account_for_a_purchase_in_another_is_not_counted_when_the_report_is_narrowed()
    {
        FinanceApp.SkipIfMissing();
        var p = await PersonAsync();
        var (a, b) = (await p.AccountAsync("A"), await p.AccountAsync("B"));
        var food = (await TreeAsync(p))["food"];
        var original = await SpendAsync(p, a, "2026-10-05", -50m, food);
        var refund = await p.BookingAsync(b, "2026-10-12", 10m, "Erstattung Beispiel");
        await p.DoneAsync(p.Put($"/api/bookings/{refund}/refund-of", new { id = original }));
        Assert.Equal(40m, Num((await p.OkAsync(p.Get("period=custom&from=2026-10-01&to=2026-10-31&compare=0".Insert(0, "/api/analysis?")))).GetProperty("figures").GetProperty("spending")));
        Assert.Equal(50m, Num((await p.OkAsync(p.Get($"/api/analysis?period=custom&from=2026-10-01&to=2026-10-31&compare=0&accounts={a}"))).GetProperty("figures").GetProperty("spending")));     // narrowed to A: the refund of B is not there
        Assert.Equal(0m, Num((await p.OkAsync(p.Get($"/api/analysis?period=custom&from=2026-10-01&to=2026-10-31&compare=0&accounts={b}"))).GetProperty("figures").GetProperty("spending")));      // narrowed to B: the refund alone reduces nothing
    }

    [Fact]
    public async Task A_pending_row_is_not_counted_and_the_page_is_told_how_many()
    {
        FinanceApp.SkipIfMissing();
        var (p, account, _, _) = await FixtureAsync(split: false);
        var id = await p.BookingAsync(account, "2026-11-20", -77m, "Vorgemerkt Beispiel");
        await app.Db.ExecAsync("update bookings set status = 'pending' where id = $1", None, id);
        var a = await p.OkAsync(p.Get($"/api/analysis?{Range}"));
        Assert.Equal(1, a.GetProperty("pendingNotCounted").GetInt32());
        Assert.Equal(272.5m, Num(a.GetProperty("figures").GetProperty("spending")));       // 212 + (50 - 10 refund) + 20.5: the 77 is not in it
    }

    [Fact]
    public async Task A_foreign_booking_converts_at_its_own_days_rate_and_a_missing_rate_is_named_and_leaves_the_rate_and_the_change_out()
    {
        FinanceApp.SkipIfMissing();
        var p = await PersonAsync();
        var (eur, usd) = (await p.AccountAsync("Euro"), await p.AccountAsync("Dollar", "USD"));
        await p.BookingAsync(eur, "2026-10-02", 500m, "Gehalt Beispiel");
        await p.BookingAsync(eur, "2026-10-03", -100m);
        async Task<Guid> Dollar(string day, decimal amount) => (await p.OkAsync(p.Post("/api/bookings", new { accountId = usd, day, amount, currency = "USD", counterparty = "Posten Dollar" }))).GetProperty("id").GetGuid();
        await Dollar("2026-10-10", -110m);
        await Dollar("2026-10-11", -121m);
        // two days, two rates: 110 / 1.1 and 121 / 1.21 are both 100 euros; the day before the first rate has none within two weeks
        await app.Db.ExecAsync("delete from fx_rates where currency = 'USD'", None);
        await app.Db.ExecAsync("insert into fx_rates (day, currency, rate, fetched_at) values ('2026-10-10', 'USD', 1.1, now()), ('2026-10-11', 'USD', 1.21, now())", None);
        var a = await p.OkAsync(p.Get("/api/analysis?period=custom&from=2026-10-01&to=2026-10-31&compare=0&currency=EUR"));
        Assert.Equal(300m, Num(a.GetProperty("figures").GetProperty("spending")));
        Assert.True(a.GetProperty("figures").GetProperty("spending").GetProperty("complete").GetBoolean());
        await Dollar("2026-10-30", -50m);        // 19 days after the last fixing: no rate
        var b = await p.OkAsync(p.Get("/api/analysis?period=custom&from=2026-10-01&to=2026-10-31&compare=1&currency=EUR"));
        var spending = b.GetProperty("figures").GetProperty("spending");
        Assert.False(spending.GetProperty("complete").GetBoolean());
        Assert.Equal(300m, Num(spending));      // a lower bound, with its words
        Assert.Equal(["USD"], b.GetProperty("incomplete").GetProperty("missing").EnumerateArray().Select(m => m.GetString()).ToArray());
        Assert.True(IsNull(b.GetProperty("figures"), "savingsRate"));
        Assert.True(IsNull(b.GetProperty("change"), "spending"));
        await app.Db.ExecAsync("delete from fx_rates where currency = 'USD'", None);
    }

    /// <summary>The sum of every booking the list returns for a drilldown of a figure.</summary>
    private static async Task<decimal> ListSumAsync(Person p, string query)
    {
        decimal sum = 0;
        string? cursor = null;
        do
        {
            var page = await p.OkAsync(p.Get($"/api/bookings?counted=1&limit=100{query}" + (cursor is null ? "" : $"&cursor={cursor}")));
            sum += page.GetProperty("items").EnumerateArray().Sum(b => decimal.Parse(Text(b, "amount"), CultureInfo.InvariantCulture));
            cursor = page.TryGetProperty("next", out var n) && n.ValueKind == JsonValueKind.String ? n.GetString() : null;
        } while (cursor is not null);
        return sum;
    }

    [Fact]
    public async Task The_list_a_figure_opens_sums_to_the_figure_to_the_cent()
    {
        FinanceApp.SkipIfMissing();
        var (p, account, _, tree) = await FixtureAsync(split: false);
        var a = await p.OkAsync(p.Get($"/api/analysis?{Range}"));
        const string window = "&from=2026-10-01&to=2026-11-30";
        // a category row (with its children), the uncategorised row, the spending, the income: each opens Buchungen with its filter
        foreach (var key in new[] { "food", "leisure" })
        {
            var node = Category(a.GetProperty("categories"), tree[key]);
            Assert.Equal(-Num(node.GetProperty("total")), await ListSumAsync(p, $"{window}&direction=out&categoryIds={tree[key]}"));
        }
        Assert.Equal(-Num(Category(a.GetProperty("categories"), null).GetProperty("total")), await ListSumAsync(p, $"{window}&direction=out&uncategorised=1"));
        Assert.Equal(-Num(a.GetProperty("figures").GetProperty("spending")), await ListSumAsync(p, $"{window}&direction=out"));
        Assert.Equal(Num(a.GetProperty("figures").GetProperty("income")), await ListSumAsync(p, $"{window}&direction=in"));
        Assert.Equal(-Num(a.GetProperty("figures").GetProperty("spending")), await ListSumAsync(p, $"{window}&direction=out&accountIds={account}"));
        // every bucket opens its month (its day, in a short period)
        foreach (var bucket in a.GetProperty("byMonth").EnumerateArray())
        {
            var first = DateOnly.Parse(Text(bucket, "bucket"));
            var last = Text(a, "bucketUnit") == "day" ? first : first.AddMonths(1).AddDays(-1);
            // a bucket that holds only a refund is clamped to 0 (the list shows the refund): the figure is the list's net, never below 0
            Assert.Equal(Num(bucket.GetProperty("spending")), Math.Max(0m, -await ListSumAsync(p, $"&from={first:yyyy-MM-dd}&to={last:yyyy-MM-dd}&direction=out")));
        }
        // without counted the list shows what the timeline shows: the transfer and the ignored row are in it
        var plain = await p.OkAsync(p.Get($"/api/bookings?limit=100{window}"));
        Assert.True(plain.GetProperty("items").GetArrayLength() > (await p.OkAsync(p.Get($"/api/bookings?limit=100&counted=1{window}"))).GetProperty("items").GetArrayLength());
    }

    [Fact]
    public async Task A_split_booking_is_listed_whole_under_each_category_its_lines_are_in()
    {
        FinanceApp.SkipIfMissing();
        var (p, _, _, tree) = await FixtureAsync(split: true);
        var leisure = await p.OkAsync(p.Get($"/api/bookings?counted=1&direction=out&from=2026-11-01&to=2026-11-30&categoryIds={tree["leisure"]}"));
        // the figure counts the line (10); the list shows the booking that holds it (40): the page says so (PAGES), and the figures never read the list
        Assert.Equal(["-40"], leisure.GetProperty("items").EnumerateArray().Select(b => Text(b, "amount")).ToArray());
    }

    [Fact]
    public async Task The_months_of_a_period_and_the_comparison_with_the_previous_one()
    {
        FinanceApp.SkipIfMissing();
        var (p, _, _, _) = await FixtureAsync(split: false);
        var november = await p.OkAsync(p.Get("/api/analysis?period=month&at=2026-11-15"));
        Assert.Equal("day", Text(november, "bucketUnit"));
        var figures = november.GetProperty("figures");
        Assert.Equal(60.5m, Num(figures.GetProperty("spending")));        // 50 - 10 + 20.5
        var previous = november.GetProperty("previous");
        Assert.Equal(212m, Num(previous.GetProperty("spending")));      // October
        var change = november.GetProperty("change");
        Assert.Equal("-151.5", Text(change, "spending"));
        var year = await p.OkAsync(p.Get("/api/analysis?period=custom&from=2026-01-01&to=2026-11-30&compare=0"));
        Assert.Equal("month", Text(year, "bucketUnit"));
        Assert.Equal(["2026-10-01", "2026-11-01"], year.GetProperty("byMonth").EnumerateArray().Select(b => Text(b, "bucket")).ToArray());
        Assert.True(IsNull(year, "previous"));
    }

    [Fact]
    public async Task A_pay_cycle_needs_an_income_contract_and_a_bad_request_is_refused()
    {
        FinanceApp.SkipIfMissing();
        var p = await PersonAsync();
        Assert.Equal(HttpStatusCode.BadRequest, (await p.Get("/api/analysis?period=pay_cycle")).Status);
        Assert.Equal(HttpStatusCode.BadRequest, (await p.Get("/api/analysis?period=custom&from=2026-02-01")).Status);
        Assert.Equal(HttpStatusCode.BadRequest, (await p.Get("/api/analysis?period=decade")).Status);
        Assert.Equal(HttpStatusCode.BadRequest, (await p.Get("/api/analysis?currency=euro")).Status);
        var account = await p.AccountAsync();
        await p.OkAsync(p.Post("/api/contracts", new { direction = "income", name = "Gehalt Beispiel", amount = 3000m, currency = "EUR", cycle = "monthly", interval = 1, anchorOn = "2026-09-28", accountId = account }));
        var cycle = await p.OkAsync(p.Get("/api/analysis?period=pay_cycle&at=2026-11-30"));
        Assert.Equal(("2026-11-28", "2026-12-27"), (Text(cycle.GetProperty("period"), "from"), Text(cycle.GetProperty("period"), "to")));
        Assert.Equal(HttpStatusCode.OK, (await p.Get("/api/analysis?period=all")).Status);
    }

    [Fact]
    public async Task Ben_gets_nothing_of_Anna_not_even_her_ids()
    {
        FinanceApp.SkipIfMissing();
        var (anna, ben) = (app.Anna, app.Ben);
        var account = await anna.AccountAsync("Annas Analyse");
        await anna.BookingAsync(account, "2026-10-05", -12m);
        var collection = (await anna.OkAsync(anna.Post("/api/collections", new { name = "Annas Reise" }))).GetProperty("id").GetGuid();
        Assert.Equal(HttpStatusCode.NotFound, (await ben.Get($"/api/analysis?{Range}&accounts={account}")).Status);
        Assert.Equal(HttpStatusCode.NotFound, (await ben.Get($"/api/analysis?{Range}&collection={collection}")).Status);
        Assert.Equal(HttpStatusCode.NotFound, (await ben.Get($"/api/bookings?counted=1&accountIds={account}")).Status);
        var his = await ben.OkAsync(ben.Get($"/api/analysis?{Range}"));
        Assert.Equal(0m, Num(his.GetProperty("figures").GetProperty("spending")));
        Assert.DoesNotContain(account.ToString(), his.GetRawText());
    }
}
