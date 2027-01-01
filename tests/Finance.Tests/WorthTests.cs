using System.Net;
using Base.Core;
using Base.Data;
using Base.Service;
using Finance.Rates;
using Finance.Services;
using Finance.Worth;
using Microsoft.Extensions.DependencyInjection;

namespace Finance.Tests;

/// <summary>"Hat es sich gelohnt?" against the database: what waits, what an answer changes, whose bookings, the sums of the year, the export, the migration and the pages. Invented rows.</summary>
public class WorthTests : IClassFixture<FinanceApp>
{
    private readonly FinanceApp app;

    public WorthTests(FinanceApp app)
    {
        this.app = app;
        Today = app.Stand(2026, 12, 15);
    }

    private static readonly CancellationToken None = CancellationToken.None;
    private DateOnly Today;

    private string Day(int ago) => Today.AddDays(-ago).ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture);

    private async Task<(Person P, Guid Account)> PersonAsync()
    {
        var p = await app.NewPersonAsync("w" + Guid.NewGuid().ToString("N")[..8]);
        return (p, await p.AccountAsync("Girokonto"));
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

    private async Task<WorthView> ViewAsync(Person p)
    {
        var r = await RunAsync<ReadWorth, Base.Service.None, WorthView>(p, new());
        Assert.True(r.Ok, r.Error?.Code);
        return r.Value;
    }

    private Task<Result<WorthDone>> RateAsync(Person p, Guid booking, string? rating) => RunAsync<RateBooking, WorthAnswer, WorthDone>(p, new(booking, rating));

    private async Task<Dictionary<string, Guid>> TreeAsync(Person p) =>
        (await p.OkAsync(p.Get("/api/categories"))).GetProperty("items").EnumerateArray().ToDictionary(c => c.GetProperty("key").GetString()!, c => c.GetProperty("id").GetGuid());

    private Task<long> RatingsAsync(Person p) => app.Db.ScalarAsync<long>("select count(*) from booking_ratings where user_id = $1", None, p.Id);

    [Fact]
    public async Task What_waits_is_the_persons_purchases_newest_first_with_what_the_sums_keep_of_them()
    {
        FinanceApp.SkipIfMissing();
        var (p, account) = await PersonAsync();
        var tree = await TreeAsync(p);
        var plain = await p.BookingAsync(account, Day(5), -49.90m, "Elektromarkt Beispiel");
        var split = await p.BookingAsync(account, Day(3), -100m, "Kaufhaus Muster");
        await p.DoneAsync(p.Put($"/api/bookings/{split}/lines", new { lines = new object[] { new { amount = -70m, categoryId = tree["food.groceries"] }, new { amount = -30m, categoryId = tree["shopping.clothing"] } } }));
        var partly = await p.BookingAsync(account, Day(10), -80m, "Modehaus Muster");
        await p.DoneAsync(p.Put($"/api/bookings/{await p.BookingAsync(account, Day(2), 25m, "Modehaus Muster")}/refund-of", new { id = partly }));
        var wholly = await p.BookingAsync(account, Day(11), -40m, "Versand Beispiel");
        await p.DoneAsync(p.Put($"/api/bookings/{await p.BookingAsync(account, Day(1), 40m, "Versand Beispiel")}/refund-of", new { id = wholly }));
        var groceries = await p.BookingAsync(account, Day(4), -60m, "Markthalle");
        await p.OkAsync(p.Put($"/api/bookings/{groceries}/category", new { categoryId = tree["food.groceries"] }));
        await p.BookingAsync(account, Day(61), -90m, "Zu alt Beispiel");
        await p.BookingAsync(account, Day(1), -19.99m, "Zu klein Beispiel");

        var view = await ViewAsync(p);

        Assert.Equal([split, plain, partly], view.Waiting.Select(w => w.Id));
        Assert.Equal([30m, 49.90m, 55m], view.Waiting.Select(w => w.Amount));
        Assert.Equal("Modehaus Muster", view.Waiting[2].Payee);
    }

    [Fact]
    public async Task At_most_thirty_wait()
    {
        FinanceApp.SkipIfMissing();
        var (p, account) = await PersonAsync();
        for (var i = 0; i < WorthRules.Most + 2; i++) await p.BookingAsync(account, Day(i), -30m, "Laden " + i);
        Assert.Equal(WorthRules.Most, (await ViewAsync(p)).Waiting.Count);
    }

    [Fact]
    public async Task An_answer_is_set_changed_taken_away_and_the_sums_of_the_year_are_the_answers()
    {
        FinanceApp.SkipIfMissing();
        var (p, account) = await PersonAsync();
        var tree = await TreeAsync(p);
        var a = await p.BookingAsync(account, Day(5), -50m, "Modehaus Muster");
        var b = await p.BookingAsync(account, Day(6), -70m, "Modehaus Muster");
        var c = await p.BookingAsync(account, Day(7), -30m, "Blumen Muster");
        var rent = await p.BookingAsync(account, Day(8), -500m, "Hausverwaltung Muster");
        await p.OkAsync(p.Put($"/api/bookings/{rent}/category", new { categoryId = tree["housing.rent"] }));
        var before = await app.Db.ScalarAsync<DateTime>("select updated_at from bookings where id = $1", None, a);

        Assert.Null((await RateAsync(p, a, "yes")).Value.Before);
        Assert.Equal("yes", (await RateAsync(p, a, "no")).Value.Before);
        await RateAsync(p, b, "no");
        await RateAsync(p, c, "so");
        await RateAsync(p, rent, "yes");                                   // not asked about, answered on its page

        var view = await ViewAsync(p);
        Assert.Empty(view.Waiting);
        Assert.Equal(4, view.Answered.Count);
        Assert.Equal(view.Yes.Amount + view.So.Amount + view.No.Amount, view.Answered.Sum(x => x.Amount));
        Assert.Equal(new WorthSum(500m, 1), view.Yes);
        Assert.Equal(new WorthSum(30m, 1), view.So);
        Assert.Equal(new WorthSum(120m, 2), view.No);
        Assert.Equal(before, await app.Db.ScalarAsync<DateTime>("select updated_at from bookings where id = $1", None, a));

        Assert.Equal("no", (await RateAsync(p, b, null)).Value.Before);     // taken away
        Assert.True((await RateAsync(p, b, null)).Ok);
        Assert.Equal(new WorthSum(50m, 1), (await ViewAsync(p)).No);
        Assert.Equal([b], (await ViewAsync(p)).Waiting.Select(w => w.Id));

        // an ignored booking is in no sum, its answer stays
        await p.OkAsync(p.Put($"/api/bookings/{a}", new { note = "", isIgnored = true }));
        Assert.Equal(new WorthSum(0m, 0), (await ViewAsync(p)).No);
        Assert.Equal(3L, await RatingsAsync(p));
    }

    [Fact]
    public async Task On_new_years_day_the_sums_are_the_new_years_and_last_years_answers_stay_listed()
    {
        FinanceApp.SkipIfMissing();
        Today = app.Stand(2027, 1, 1);
        var (p, account) = await PersonAsync();
        var last = await p.BookingAsync(account, Day(1), -45m, "Laden Alt");
        var now = await p.BookingAsync(account, Day(0), -25m, "Laden Neu");
        Assert.Equal([now, last], (await ViewAsync(p)).Waiting.Select(w => w.Id));
        await RateAsync(p, last, "yes");
        await RateAsync(p, now, "yes");

        var view = await ViewAsync(p);

        Assert.Equal((2027, new WorthSum(25m, 1)), (view.Year, view.Yes));
        Assert.Equal([now, last], view.Answered.Select(x => x.Id));
    }

    [Fact]
    public async Task Money_that_came_in_and_a_word_that_is_no_answer_are_refused()
    {
        FinanceApp.SkipIfMissing();
        var (p, account) = await PersonAsync();
        var salary = await p.BookingAsync(account, Day(1), 2000m, "Arbeitgeber Beispiel");
        var bought = await p.BookingAsync(account, Day(1), -30m, "Laden Beispiel");
        Assert.Equal("worth.not_out", (await RateAsync(p, salary, "yes")).Error!.Code);
        Assert.False((await RateAsync(p, bought, "maybe")).Ok);
        Assert.Equal(0L, await RatingsAsync(p));
    }

    [Fact]
    public async Task Only_the_owner_answers_a_shared_account_is_not_the_guests_and_a_deleted_booking_takes_its_answer_along()
    {
        FinanceApp.SkipIfMissing();
        var (owner, account) = await PersonAsync();
        var (guest, _) = await PersonAsync();
        var (stranger, _) = await PersonAsync();
        var booking = await owner.BookingAsync(account, Day(2), -45m, "Laden Beispiel");
        await app.ShareAsync(owner, account, guest, "editor");

        Assert.Equal(ErrorKind.NotFound, (await RateAsync(guest, booking, "no")).Error!.Kind);
        Assert.Equal(ErrorKind.NotFound, (await RateAsync(stranger, booking, "no")).Error!.Kind);
        Assert.Empty((await ViewAsync(guest)).Waiting);
        Assert.True((await RateAsync(owner, booking, "no")).Ok);
        Assert.Equal(new WorthSum(0m, 0), (await ViewAsync(guest)).No);
        var page = await (await guest.RawGetAsync("/bookings/" + booking, withCookie: true)).Content.ReadAsStringAsync(None);
        Assert.DoesNotContain("seg-post", page, StringComparison.Ordinal);

        await owner.DoneAsync(owner.Delete($"/api/bookings/{booking}"));
        Assert.Equal(0L, await RatingsAsync(owner));
    }

    [Fact]
    public async Task The_answers_are_in_the_export_and_come_back_with_their_bookings()
    {
        FinanceApp.SkipIfMissing();
        var (p, account) = await PersonAsync();
        var booking = await p.BookingAsync(account, Day(2), -45m, "Laden Beispiel");
        await RateAsync(p, booking, "so");
        var file = await app.ExportAsync(p);
        Assert.Single(ExportKit.Unzip(file).Lines("data/booking_ratings.ndjson"));

        await app.EraseAsync(p.Id);
        Assert.Equal(0L, await RatingsAsync(p));
        var done = await app.ApplyAsync(p, file);

        Assert.Equal(1, done.Kind("booking_ratings").GetProperty("new").GetInt32());
        Assert.Equal("so", await app.Db.ScalarAsync<string>("select rating from booking_ratings where user_id = $1 and booking_id = $2", None, p.Id, booking));
    }

    [Fact]
    public async Task The_migration_runs_on_a_database_with_bookings_and_changes_none()
    {
        FinanceApp.SkipIfMissing();
        var (p, account) = await PersonAsync();
        var booking = await p.BookingAsync(account, Day(2), -45m, "Laden Beispiel");
        var rows = await app.Db.ScalarAsync<long>("select count(*) from bookings", None);
        var sql = await File.ReadAllTextAsync(Path.Combine(Repository.Root, "src", "Finance", "Migrations", "080_booking_ratings.sql"), None);

        await app.Db.ExecAsync("drop table booking_ratings", None);
        await app.Db.ExecAsync(sql, None);

        Assert.Equal(rows, await app.Db.ScalarAsync<long>("select count(*) from bookings", None));
        Assert.True((await RateAsync(p, booking, "yes")).Ok);
    }

    [Fact]
    public async Task The_sums_take_a_refund_off_and_count_another_currency_at_its_days_rate()
    {
        FinanceApp.SkipIfMissing();
        var (p, account) = await PersonAsync();
        await new RateStore(app.Db).StoreAsync([new RateRow(Today.AddDays(-4), "USD", 2m)], new DateTimeOffset(Today.ToDateTime(TimeOnly.MinValue), TimeSpan.Zero), None);
        var partly = await p.BookingAsync(account, Day(4), -80m, "Modehaus Muster");
        await p.DoneAsync(p.Put($"/api/bookings/{await p.BookingAsync(account, Day(2), 25m, "Modehaus Muster")}/refund-of", new { id = partly }));
        var usd = await p.AccountAsync("Reisekonto Beispiel", "USD");
        var abroad = (await p.OkAsync(p.Post("/api/bookings", new { accountId = usd, day = Day(4), amount = -30m, currency = "USD", counterparty = "Laden Beispiel" }))).GetProperty("id").GetGuid();
        await RateAsync(p, partly, "no");
        await RateAsync(p, abroad, "no");

        var view = await ViewAsync(p);

        Assert.Equal(new WorthSum(70m, 2), view.No);                       // 80 - 25, and 30 USD at 2 USD a euro
        Assert.Equal([15m, 55m], view.Answered.Select(x => x.Amount).Order());
    }

    private static async Task<HttpResponseMessage> PostAsync(Person p, string url, params (string, string)[] fields)
    {
        var request = Person.Request(HttpMethod.Post, url, null, p.Cookie);
        request.Content = new FormUrlEncodedContent([.. fields.Select(f => new KeyValuePair<string, string>(f.Item1, f.Item2)), new("_", "1")]);
        return await p.SendRawAsync(request);
    }

    private static async Task<string> HtmlAsync(Person p, string url)
    {
        var page = await p.RawGetAsync(url, withCookie: true);
        Assert.Equal(HttpStatusCode.OK, page.StatusCode);
        return WebUtility.HtmlDecode(await page.Content.ReadAsStringAsync(None));
    }

    private Task<string?> RatingOfAsync(Guid booking) => app.Db.ScalarAsync<string?>("select rating from booking_ratings where booking_id = $1", None, booking);

    [Fact]
    public async Task The_keys_of_the_page_answer_the_row_stays_and_Rueckgaengig_takes_it_back()
    {
        FinanceApp.SkipIfMissing();
        var (p, account) = await PersonAsync();
        var empty = await HtmlAsync(p, "/worth");
        Assert.Contains("Nichts wartet", empty, StringComparison.Ordinal);
        Assert.Contains("noch nichts beantwortet", empty, StringComparison.Ordinal);
        var newer = await p.BookingAsync(account, Day(1), -45m, "Neuer Laden Beispiel");
        var older = await p.BookingAsync(account, Day(2), -35m, "Alter Laden Beispiel");

        var first = await HtmlAsync(p, "/worth");
        Assert.Contains("noch nichts beantwortet", first, StringComparison.Ordinal);
        Assert.Contains("Neuer Laden Beispiel", first, StringComparison.Ordinal);
        Assert.Contains("Alter Laden Beispiel", first, StringComparison.Ordinal);

        var sent = await PostAsync(p, $"/worth?keep={newer}", ("booking", newer.ToString()), ("chosen", ""), ("rating", "no"));
        Assert.Equal(HttpStatusCode.SeeOther, sent.StatusCode);
        Assert.Equal("no", await RatingOfAsync(newer));
        var kept = await HtmlAsync(p, $"/worth?keep={newer}");
        Assert.True(kept.IndexOf("Neuer Laden Beispiel", StringComparison.Ordinal) < kept.IndexOf("Alter Laden Beispiel", StringComparison.Ordinal), "the answered row keeps its place");
        Assert.Contains("aria-pressed=\"true\"", kept, StringComparison.Ordinal);
        Assert.Contains("Neuer Laden Beispiel", await HtmlAsync(p, "/worth?answer=no"), StringComparison.Ordinal);
        Assert.DoesNotContain("Neuer Laden Beispiel", await HtmlAsync(p, "/worth?answer=yes"), StringComparison.Ordinal);

        // changed in its month, then taken back
        var month = Today.AddDays(-1).ToString("yyyy-MM", System.Globalization.CultureInfo.InvariantCulture);
        await PostAsync(p, $"/worth?month={month}", ("booking", newer.ToString()), ("chosen", "no"), ("rating", "yes"));
        Assert.Equal("yes", await RatingOfAsync(newer));
        await PostAsync(p, $"/worth?month={month}&undo={newer}&was=no");
        Assert.Equal("no", await RatingOfAsync(newer));
        Assert.Equal(HttpStatusCode.SeeOther, (await PostAsync(p, $"/worth?keep={newer}&undo={newer}&was=none")).StatusCode);
        Assert.Null(await RatingOfAsync(newer));

        // the page of the booking: a press sets, a press on the chosen one takes away, and the way back restores it
        Assert.Contains("seg-post", await HtmlAsync(p, "/bookings/" + older), StringComparison.Ordinal);
        await PostAsync(p, "/bookings/" + older, ("chosen", ""), ("rating", "yes"));
        Assert.Equal("yes", await RatingOfAsync(older));
        await PostAsync(p, "/bookings/" + older, ("chosen", "yes"), ("rating", "yes"));
        Assert.Null(await RatingOfAsync(older));
        await PostAsync(p, $"/bookings/{older}?undo=1&was=yes");
        Assert.Equal("yes", await RatingOfAsync(older));
    }
}
