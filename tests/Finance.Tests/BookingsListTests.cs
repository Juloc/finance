using System.Net;
using System.Text.Json;

namespace Finance.Tests;

/// <summary>
/// The list of Buchungen in both directions (the service the page and the part call): a cursor that pages among the rows of one day, the page that ends at the end of a day, "before" that walks back to the later days, and the same
/// for a person who has a share of the account (the rows of the shared view).
/// </summary>
public class BookingsListTests(FinanceApp app) : IClassFixture<FinanceApp>
{
    private static async Task<(Guid[] Ids, string? Older, string? Newer)> PageAsync(Person p, string query)
    {
        var body = await p.OkAsync(p.Get("/api/bookings?past=true&" + query));
        return ([.. body.GetProperty("items").EnumerateArray().Select(b => b.GetProperty("id").GetGuid())], Text(body, "next"), Text(body, "newer"));
    }

    private static string? Text(JsonElement body, string name) => body.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

    [Fact]
    public async Task A_page_that_ends_among_the_rows_of_one_day_goes_on_from_that_row_and_before_walks_back_the_same_way()
    {
        FinanceApp.SkipIfMissing();
        var p = await app.NewPersonAsync("cursor" + Guid.NewGuid().ToString("N")[..6]);
        var account = await p.AccountAsync("Ein Tag");
        var same = new List<Guid>();
        for (var i = 0; i < 7; i++) same.Add(await p.BookingAsync(account, "2026-10-10", -1m - i, "Laden " + i));
        var older = await p.BookingAsync(account, "2026-10-01", -50m, "Früher");
        var newest = await p.BookingAsync(account, "2026-10-20", -60m, "Später");

        // newest first, three at a time, and the cursor sits inside the day of the seven: nothing twice, nothing missed
        var seen = new List<Guid>();
        string? cursor = null;
        var pages = new List<(Guid[] Ids, string? Newer)>();
        do
        {
            var page = await PageAsync(p, $"accountId={account}&limit=3" + (cursor is null ? "" : "&cursor=" + Uri.EscapeDataString(cursor)));
            seen.AddRange(page.Ids);
            pages.Add((page.Ids, page.Newer));
            cursor = page.Older;
        } while (cursor is not null);
        Assert.Equal(9, seen.Count);
        Assert.Equal(9, seen.Distinct().Count());
        Assert.Equal(newest, seen[0]);
        Assert.Equal(older, seen[^1]);
        Assert.Equal(same.OrderDescending().ToArray(), seen.Skip(1).Take(7).ToArray());                // the rows of one day come by id, newest first

        // and back: from the last page "before" gives the page that was above it, up to the newest
        var back = new List<Guid[]>();
        var before = pages[^1].Newer;
        Assert.NotNull(before);
        while (before is not null)
        {
            var page = await PageAsync(p, $"accountId={account}&limit=3&before=" + Uri.EscapeDataString(before));
            back.Add(page.Ids);
            before = page.Newer;
        }
        Assert.Equal(pages.Count - 1, back.Count);
        Assert.Equal(pages[0].Ids, back[^1]);
        Assert.Equal(seen.Take(seen.Count - pages[^1].Ids.Length).Order().ToArray(), back.SelectMany(x => x).Order().ToArray());
    }

    [Fact]
    public async Task A_page_ends_at_the_end_of_a_day_and_never_splits_one_unless_the_whole_page_is_one_day()
    {
        FinanceApp.SkipIfMissing();
        var p = await app.NewPersonAsync("tage" + Guid.NewGuid().ToString("N")[..6]);
        var account = await p.AccountAsync("Drei Tage");
        var days = new[] { "2026-09-01", "2026-09-02", "2026-09-03" };
        foreach (var day in days) { await p.BookingAsync(account, day, -1m, "A " + day); await p.BookingAsync(account, day, -2m, "B " + day); }

        // three rows fit one whole day and a half: the half is left for the next page
        var first = await PageAsync(p, $"accountId={account}&limit=3&wholeDays=1");
        Assert.Equal(2, first.Ids.Length);
        var second = await PageAsync(p, $"accountId={account}&limit=3&wholeDays=1&cursor=" + Uri.EscapeDataString(first.Older!));
        Assert.Equal(2, second.Ids.Length);
        var third = await PageAsync(p, $"accountId={account}&limit=3&wholeDays=1&cursor=" + Uri.EscapeDataString(second.Older!));
        Assert.Equal(2, third.Ids.Length);
        Assert.Null(third.Older);
        Assert.Equal(6, first.Ids.Concat(second.Ids).Concat(third.Ids).Distinct().Count());

        // one day that is longer than the page stays one page: it is cut by the row, not left out
        var crowded = await p.AccountAsync("Ein langer Tag");
        for (var i = 0; i < 5; i++) await p.BookingAsync(crowded, "2026-09-05", -1m - i, "Dicht " + i);
        var only = await PageAsync(p, $"accountId={crowded}&limit=3&wholeDays=1");
        Assert.Equal(3, only.Ids.Length);
        Assert.NotNull(only.Older);
    }

    [Fact]
    public async Task A_person_with_a_share_pages_to_the_earlier_days_and_back_to_the_later_ones()
    {
        FinanceApp.SkipIfMissing();
        var w = await ShareWorld.MakeAsync(app);
        foreach (var guest in w.Guests)
        {
            var first = await PageAsync(guest, $"accountId={w.Shared}&limit=1");
            Assert.Equal([w.Booking], first.Ids);
            var second = await PageAsync(guest, $"accountId={w.Shared}&limit=1&cursor=" + Uri.EscapeDataString(first.Older!));
            Assert.Equal([w.Split], second.Ids);
            Assert.NotNull(second.Newer);
            // "Later" from the second page was a 500 for a guest
            var back = await PageAsync(guest, $"accountId={w.Shared}&limit=1&before=" + Uri.EscapeDataString(second.Newer!));
            Assert.Equal([w.Booking], back.Ids);
            Assert.Equal(HttpStatusCode.OK, (await guest.Get($"/api/bookings?past=true&accountId={w.Shared}&limit=1&before=" + Uri.EscapeDataString(second.Newer!))).Status);
        }
    }
}
