using System.Globalization;
using System.Net;
using Base.Data;
using Finance.Analysis;

namespace Finance.Tests;

/// <summary>The twelve months of a merchant and of a category (their pages): which side they speak of, the average, and which bookings count. Invented data only (SEC-06).</summary>
public class ThingMonthsTests(FinanceApp app) : IClassFixture<FinanceApp>
{
    private static readonly CancellationToken None = CancellationToken.None;

    private static ThingMonths Of(long received, params (decimal In, decimal Out, long N)[] months)
    {
        var first = new DateOnly(2026, 1, 1);
        return new("EUR", [.. months.Select((m, i) => new LookMonth(first.AddMonths(i), m.In, m.Out, m.N))], [], [], received);
    }

    [Fact]
    public void The_average_is_of_the_months_that_are_over_from_the_first_booking_on()
    {
        var m = Of(0, (0, 0, 0), (0, 10m, 1), (0, 0, 0), (0, 15.01m, 2), (0, 99m, 1));
        Assert.Equal((8.34m, 3), m.Average);    // 25.01 over three months, half away from zero
        Assert.Equal(99m, m.ThisMonth);
        Assert.Equal(124.01m, m.Year);
        Assert.Equal(4, m.Bookings);
    }

    [Fact]
    public void Without_a_month_that_is_over_there_is_no_average() => Assert.Null(Of(0, (0, 0, 0), (0, 5m, 1)).Average);

    [Fact]
    public void One_large_repayment_does_not_make_a_shop_an_income()
    {
        var shop = Of(1, (1000m, 20m, 3), (0, 30m, 1));
        Assert.False(shop.Incoming);
        Assert.Equal((50m, 1000m), (shop.Year, shop.Other));
        var work = Of(2, (1000m, 0, 1), (1000m, 5m, 2));
        Assert.True(work.Incoming);
        Assert.Equal((2000m, 5m), (work.Year, work.Other));
    }

    [Fact]
    public async Task A_category_takes_what_lies_under_it_and_leaves_out_what_does_not_count()
    {
        FinanceApp.SkipIfMissing();
        var p = await app.NewPersonAsync("thm" + Guid.NewGuid().ToString("N")[..8]);
        var account = await p.AccountAsync();
        var above = (await p.OkAsync(p.Post("/api/categories", new { name = "Oben Beispiel" }))).GetProperty("id").GetGuid();
        var under = (await p.OkAsync(p.Post("/api/categories", new { name = "Unten Beispiel", parentId = above }))).GetProperty("id").GetGuid();
        var merchant = (await p.OkAsync(p.Post("/api/merchants", new { name = "Laden Beispiel", spellings = new[] { "LADEN BEISPIEL" } }))).GetProperty("merchant").GetProperty("id").GetGuid();
        var day = DateOnly.FromDateTime(DateTime.Now).AddMonths(-1).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        var a = await p.BookingAsync(account, day, -1200m, "LADEN BEISPIEL");
        var b = await p.BookingAsync(account, day, -300m, "ANDERER BEISPIEL");
        var ignored = await p.BookingAsync(account, day, -7000m, "LADEN BEISPIEL");
        await app.Db.ExecAsync("update bookings set category_source = 'manual', category_id = $2 where id = $1", None, a, above);
        await app.Db.ExecAsync("update bookings set category_source = 'manual', category_id = $2 where id = $1", None, b, under);
        await app.Db.ExecAsync("update bookings set category_source = 'manual', category_id = $2, is_ignored = true where id = $1", None, ignored, above);

        var top = await HtmlAsync(p, $"/categories/{above}");
        Assert.Contains("1.500", top.Replace("1,500", "1.500"));
        Assert.Contains($"href=\"/categories/{under}\"", top);
        Assert.DoesNotContain("8.500", top.Replace("8,500", "8.500"));
        var shop = await HtmlAsync(p, $"/merchants/{merchant}");
        Assert.Contains("1.200", shop.Replace("1,200", "1.200"));
        Assert.DoesNotContain("ANDERER BEISPIEL", shop);

        // a collection: both under the one main category, what is ignored left out
        var trip = (await p.OkAsync(p.Post("/api/collections", new { name = "Reise Beispiel" }))).GetProperty("id").GetGuid();
        await p.OkAsync(p.Post($"/api/collections/{trip}/bookings", new { ids = new[] { a, b, ignored } }));
        var page = await HtmlAsync(p, $"/collections/{trip}");
        Assert.Contains("1.500,00", page.Replace("1,500.00", "1.500,00"));
        Assert.Contains("Oben Beispiel", page);
        Assert.DoesNotContain("Unten Beispiel", page);

        // the page of another person's merchant or category is not there
        var other = await app.NewPersonAsync("thn" + Guid.NewGuid().ToString("N")[..8]);
        foreach (var url in new[] { $"/categories/{above}", $"/categories/{above}/edit", $"/merchants/{merchant}", $"/merchants/{merchant}/edit", $"/merchants/{merchant}/spelling", $"/collections/{trip}" })
            Assert.Equal(HttpStatusCode.NotFound, (await other.RawGetAsync(url, withCookie: true)).StatusCode);
    }

    private static async Task<string> HtmlAsync(Person p, string url)
    {
        var r = await p.RawGetAsync(url, withCookie: true);
        Assert.Equal(HttpStatusCode.OK, r.StatusCode);
        return await r.Content.ReadAsStringAsync(None);
    }
}
