using System.Net;
using Base.Data;

namespace Finance.Tests;

/// <summary>The booking list in pages (LIST-01), bookings by hand only on manual accounts, and the owner fields, on a real PostgreSQL.</summary>
public class BookingApiTests(FinanceApp app) : IClassFixture<FinanceApp>
{
    [Fact]
    public async Task The_list_comes_in_pages_by_day_then_id_and_bookings_without_a_day_come_last()
    {
        FinanceApp.SkipIfMissing();
        var anna = app.Anna;
        var account = await anna.AccountAsync("Seitenkonto");
        var oldest = await anna.BookingAsync(account, "2026-10-01", -1m);
        var sameDayFirst = await anna.BookingAsync(account, "2026-10-15", -2m);
        var sameDaySecond = await anna.BookingAsync(account, "2026-10-15", -3m);
        var newest = await anna.BookingAsync(account, "2026-11-01", -4m);
        // a file can bring a booking without any day (O-1); the timeline puts it last, and the cursor has to walk past it too
        var noDay = new[] { Guid.CreateVersion7(), Guid.CreateVersion7() };
        foreach (var id in noDay)
            await app.Db.ExecAsync("insert into bookings (id, user_id, account_id, key, status, amount, currency, first_seen_at, updated_at) values ($1, $2, $3, $4, 'booked', -5, 'EUR', now(), now())",
                CancellationToken.None, id, anna.Id, account, "file:" + id.ToString("N"));

        var seen = new List<Guid>();
        string? cursor = null;
        var pages = 0;
        do
        {
            var page = await anna.OkAsync(anna.Get($"/api/bookings?accountId={account}&limit=2" + (cursor is null ? "" : "&cursor=" + Uri.EscapeDataString(cursor))));
            seen.AddRange(page.GetProperty("items").EnumerateArray().Select(b => b.GetProperty("id").GetGuid()));
            cursor = page.TryGetProperty("next", out var next) ? next.GetString() : null;
            pages++;
        }
        while (cursor is not null);

        // within a day the newer id comes first; ids made in the same millisecond are not ordered by time, so the test orders them as PostgreSQL does
        Guid[] Desc(params Guid[] ids) => [.. ids.OrderByDescending(id => id.ToString("N"), StringComparer.Ordinal)];
        Assert.Equal([newest, .. Desc(sameDayFirst, sameDaySecond), oldest, .. Desc(noDay)], seen);
        Assert.Equal(3, pages);
    }

    [Fact]
    public async Task The_page_size_is_clamped_and_a_foreign_cursor_starts_from_the_top()
    {
        FinanceApp.SkipIfMissing();
        var anna = app.Anna;
        var account = await anna.AccountAsync();
        var booking = await anna.BookingAsync(account, "2026-11-01", -1m);

        var tiny = await anna.OkAsync(anna.Get($"/api/bookings?accountId={account}&limit=0"));
        var garbage = await anna.OkAsync(anna.Get($"/api/bookings?accountId={account}&cursor=not-a-cursor"));

        Assert.Single(tiny.GetProperty("items").EnumerateArray());
        Assert.Equal(booking, garbage.GetProperty("items").EnumerateArray().Single().GetProperty("id").GetGuid());
    }

    /// <summary>Cash that came with a file takes the next bookings by hand (no bank ever brings them); its balance counts them, and an account of a bank still takes none.</summary>
    [Theory]
    [InlineData("file", "cash", true)]
    [InlineData("file", "wallet", false)]
    [InlineData("enable_banking", "cash", false)]
    public async Task Cash_from_a_file_takes_a_booking_by_hand(string source, string kind, bool takes)
    {
        FinanceApp.SkipIfMissing();
        var anna = app.Anna;
        var purse = Guid.CreateVersion7();
        await app.Db.ExecAsync("insert into accounts (id, user_id, kind, name, currency, source, created_at, updated_at) values ($1, $2, $3, 'Geldbeutel', 'EUR', $4, now(), now())",
            CancellationToken.None, purse, anna.Id, kind, source);

        var made = await anna.Post("/api/bookings", new { accountId = purse, day = "2026-11-02", amount = -4.5m, currency = "EUR", counterparty = "Marktstand" });

        if (takes) Assert.True(made.Status is HttpStatusCode.Created or HttpStatusCode.OK, made.Status.ToString());
        else Assert.Equal("booking.account_not_manual", made.Body.GetProperty("error").GetString());
        Assert.Equal(takes ? 1 : 0, await app.Db.ScalarAsync<long>("select count(*) from bookings where account_id = $1 and amount = -4.5", CancellationToken.None, purse));
    }

    [Fact]
    public async Task A_booking_by_hand_needs_a_manual_account_and_only_a_booking_by_hand_can_be_deleted()
    {
        FinanceApp.SkipIfMissing();
        var anna = app.Anna;
        var fromFile = Guid.CreateVersion7();
        await app.Db.ExecAsync("insert into accounts (id, user_id, kind, name, currency, source, created_at, updated_at) values ($1, $2, 'current', 'Aus Datei', 'EUR', 'file', now(), now())",
            CancellationToken.None, fromFile, anna.Id);
        var imported = Guid.CreateVersion7();
        await app.Db.ExecAsync("insert into bookings (id, user_id, account_id, key, status, booking_day, amount, currency, first_seen_at, updated_at) values ($1, $2, $3, 'file:abc#1', 'booked', '2026-11-01', -7, 'EUR', now(), now())",
            CancellationToken.None, imported, anna.Id, fromFile);
        var manual = await anna.BookingAsync(await anna.AccountAsync(), "2026-11-01", -8m);

        var onFileAccount = await anna.Post("/api/bookings", new { accountId = fromFile, day = "2026-11-02", amount = -1m, currency = "EUR" });
        var deleteImported = await anna.Delete($"/api/bookings/{imported}");

        Assert.Equal(HttpStatusCode.Conflict, onFileAccount.Status);
        Assert.Equal("booking.account_not_manual", onFileAccount.Body.GetProperty("error").GetString());
        Assert.Equal("booking.not_manual", deleteImported.Body.GetProperty("error").GetString());
        Assert.Equal(HttpStatusCode.NoContent, (await anna.Delete($"/api/bookings/{manual}")).Status);
        Assert.True(await app.Db.ScalarAsync<bool>("select true from app_audit where user_id = $1 and action = 'booking.deleted' and subject = $2", CancellationToken.None, anna.Id, manual));
        Assert.True(await app.Db.ScalarAsync<bool>("select true from bookings where id = $1", CancellationToken.None, imported));
    }

    [Fact]
    public async Task A_booking_by_hand_of_nothing_or_in_the_future_is_refused()
    {
        FinanceApp.SkipIfMissing();
        var anna = app.Anna;
        var account = await anna.AccountAsync();
        // two days ahead, so the test does not depend on which side of midnight it runs
        var later = DateOnly.FromDateTime(TimeProvider.System.GetLocalNow().DateTime).AddDays(2).ToString("yyyy-MM-dd");

        var zero = await anna.Post("/api/bookings", new { accountId = account, day = "2026-11-01", amount = 0m, currency = "EUR" });
        var future = await anna.Post("/api/bookings", new { accountId = account, day = later, amount = -1m, currency = "EUR" });

        Assert.Equal(HttpStatusCode.BadRequest, zero.Status);
        Assert.Equal("booking.zero", zero.Body.GetProperty("fields").GetProperty("amount").GetString());
        Assert.Equal("booking.future", future.Body.GetProperty("fields").GetProperty("day").GetString());
        Assert.Equal(0L, await app.Db.ScalarAsync<long>("select count(*) from bookings where account_id = $1", CancellationToken.None, account));
    }

    [Fact]
    public async Task The_note_and_the_ignore_mark_of_a_booking_change_and_nothing_else()
    {
        FinanceApp.SkipIfMissing();
        var anna = app.Anna;
        var account = await anna.AccountAsync();
        var purchase = await anna.BookingAsync(account, "2026-11-01", -30m);

        var updated = await anna.OkAsync(anna.Put($"/api/bookings/{purchase}", new { note = "Rückgabe", isIgnored = true }));

        Assert.Equal("Rückgabe", updated.GetProperty("note").GetString());
        Assert.True(updated.GetProperty("isIgnored").GetBoolean());
        Assert.Equal("-30", updated.GetProperty("amount").GetString());
    }
}
