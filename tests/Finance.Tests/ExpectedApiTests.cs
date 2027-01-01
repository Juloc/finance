using System.Net;
using System.Text.Json;
using Base.Data;

namespace Finance.Tests;

/// <summary>
/// The expected future on a real PostgreSQL (ARCHITECTURE 14.4): contracts and budgets as rows of the same list as the real bookings, a booking that arrives taking the
/// place of its row, a budget and its contracts never counted twice, the pending and future-dated bookings first in their day, the pages, the horizon in years and its cap,
/// the filters, and the per-day sums. The app's clock stands on a named day. Invented data only (SEC-06).
/// </summary>
public class ExpectedApiTests : IClassFixture<FinanceApp>
{
    private readonly FinanceApp app;

    public ExpectedApiTests(FinanceApp app)
    {
        this.app = app;
        Today = app.Stand(2026, 12, 15);
    }

    private static readonly CancellationToken None = CancellationToken.None;
    private DateOnly Today;

    private static string Day(DateOnly d) => d.ToString("yyyy-MM-dd");
    private string Ahead(int days) => Day(Today.AddDays(days));
    private DateOnly MonthEnd => new(Today.Year, Today.Month, DateTime.DaysInMonth(Today.Year, Today.Month));

    private async Task<Person> PersonAsync() => await app.NewPersonAsync("e" + Guid.NewGuid().ToString("N")[..8]);

    private static Task<JsonElement> ContractAsync(Person p, string name, decimal amount, string anchor, string cycle = "monthly", Guid? category = null, Guid? account = null, string direction = "expense") =>
        p.OkAsync(p.Post("/api/contracts", new { name, amount, currency = "EUR", cycle, anchorOn = anchor, categoryId = category, accountId = account, direction }));

    private static async Task<JsonElement[]> RowsAsync(Person p, string query = "") =>
        [.. (await p.OkAsync(p.Get("/api/bookings/ahead" + query))).GetProperty("items").EnumerateArray()];

    private static (string Source, string Label, string Day, string Amount) Short(JsonElement r) =>
        (r.GetProperty("source").GetString()!, r.GetProperty("label").GetString()!, r.GetProperty("day").GetString()!, r.GetProperty("amount").GetString()!);

    // the budget of the year holds back every payment of the contract still to come in it: one in December, all twelve on 1 January, eleven on 31 January, none when the next is in the next year
    [Theory]
    [InlineData(2026, 12, 15, "-490.01")]
    [InlineData(2026, 12, 31, "-500")]
    [InlineData(2027, 1, 1, "-380.12")]
    [InlineData(2027, 1, 31, "-390.11")]
    public async Task A_contract_and_a_budget_are_rows_of_the_future_and_a_booking_takes_the_place_of_its_row(int year, int month, int day, string rest)
    {
        FinanceApp.SkipIfMissing();
        Today = app.Stand(year, month, day);
        var p = await PersonAsync();
        var account = await p.AccountAsync();
        var contract = await ContractAsync(p, "Streaming Beispiel GmbH", 9.99m, Ahead(2));
        var budget = await p.OkAsync(p.Post("/api/budgets", new { name = "Alles", amount = 500m, currency = "EUR", period = "yearly" }));

        var before = await RowsAsync(p);

        Assert.Equal(("contract", "Streaming Beispiel GmbH", Ahead(2), "-9.99"), Short(before.First(r => r.GetProperty("source").GetString() == "contract")));
        var budgetRow = before.First(r => r.GetProperty("source").GetString() == "budget");
        Assert.Equal(("Alles", Day(new DateOnly(Today.Year, 12, 31)), rest), (budgetRow.GetProperty("label").GetString(), budgetRow.GetProperty("day").GetString(), budgetRow.GetProperty("amount").GetString()));
        Assert.True(before.Select(r => r.GetProperty("day").GetString()).SequenceEqual(before.Select(r => r.GetProperty("day").GetString()).Order()));      // ascending

        // the booking arrives, by hand today: it is linked, it meets the occurrence two days away, and the row is gone, with nothing to clean up
        var booking = await p.BookingAsync(account, Day(Today), -9.99m, "Streaming Beispiel");
        var after = await RowsAsync(p);

        Assert.Equal(contract.GetProperty("id").GetGuid(), (await app.Db.ScalarAsync<Guid?>("select contract_id from bookings where id = $1", None, booking))!.Value);
        Assert.DoesNotContain(after, r => r.GetProperty("source").GetString() == "contract" && r.GetProperty("day").GetString() == Ahead(2));
        Assert.Contains(after, r => r.GetProperty("source").GetString() == "contract" && r.GetProperty("day").GetString() == Day(Today.AddDays(2).AddMonths(1)));      // the next month's is still there
        // the budget of the year held the contract's payment as a row of its own and counted it out of its rest. The booking arrives and counts as spent, the contract's row is gone: the rest stays what it was
        Assert.Equal(rest == "-500" ? "-490.01" : rest, after.First(r => r.GetProperty("source").GetString() == "budget").GetProperty("amount").GetString());
        _ = budget;
    }

[Fact]
    public async Task A_budget_and_the_contract_it_covers_in_one_period_are_not_counted_twice()
    {
        FinanceApp.SkipIfMissing();
        var p = await PersonAsync();
        var food = (await p.OkAsync(p.Get("/api/categories"))).GetProperty("items").EnumerateArray().First(c => c.GetProperty("key").GetString() == "food").GetProperty("id").GetGuid();
        await ContractAsync(p, "Kochbox Beispiel", 40m, Day(MonthEnd), category: food);
        await p.OkAsync(p.Post("/api/budgets", new { name = "Essen", amount = 100m, currency = "EUR", period = "monthly", categories = new[] { new { id = food, includeChildren = true } } }));

        var rows = (await RowsAsync(p)).Where(r => r.GetProperty("day").GetString() == Day(MonthEnd)).Select(Short).ToArray();

        Assert.Equal([("contract", "Kochbox Beispiel", Day(MonthEnd), "-40"), ("budget", "Essen", Day(MonthEnd), "-60")], rows);      // the contract first, the budget's rest after it
        // the next month: again the contract and 60
        var next = (await RowsAsync(p)).Where(r => r.GetProperty("day").GetString()!.CompareTo(Day(MonthEnd)) > 0 && r.GetProperty("source").GetString() == "budget").First();
        Assert.Equal("-60", next.GetProperty("amount").GetString());
    }

    [Fact]
    public async Task A_contract_in_another_currency_is_converted_before_it_is_taken_off_the_budgets_rest()
    {
        FinanceApp.SkipIfMissing();
        var p = await PersonAsync();
        var food = (await p.OkAsync(p.Get("/api/categories"))).GetProperty("items").EnumerateArray().First(c => c.GetProperty("key").GetString() == "food").GetProperty("id").GetGuid();
        await app.Db.ExecAsync("insert into fx_rates (day, currency, rate, fetched_at) values ($1, 'USD', 2, now()) on conflict (day, currency) do update set rate = 2", None, Today.AddDays(-1));
        await p.OkAsync(p.Post("/api/contracts", new { name = "Kochbox Beispiel", amount = 40m, currency = "USD", cycle = "monthly", anchorOn = Day(MonthEnd), categoryId = food, direction = "expense" }));
        // no rate for this one: nothing is taken off for it (its row stays, and a sum names the currency it left out)
        await p.OkAsync(p.Post("/api/contracts", new { name = "Ohne Kurs Beispiel", amount = 30m, currency = "ISK", cycle = "monthly", anchorOn = Day(MonthEnd), categoryId = food, direction = "expense" }));
        await p.OkAsync(p.Post("/api/budgets", new { name = "Essen", amount = 100m, currency = "EUR", period = "monthly", categories = new[] { new { id = food, includeChildren = true } } }));

        var rows = (await RowsAsync(p)).Where(r => r.GetProperty("day").GetString() == Day(MonthEnd)).Select(Short).ToArray();

        Assert.Contains(("contract", "Kochbox Beispiel", Day(MonthEnd), "-40"), rows);
        Assert.Contains(("budget", "Essen", Day(MonthEnd), "-80"), rows);      // 80 and the 20 EUR of the contract are the 100, never 120
    }

    [Fact]
    public async Task A_late_payment_stays_dated_its_own_day_marked_late_until_its_window_has_passed()
    {
        FinanceApp.SkipIfMissing();
        var p = await PersonAsync();
        var late = await ContractAsync(p, "Spaet Beispiel", 20m, Ahead(-3));
        var gone = await ContractAsync(p, "Vorbei Beispiel", 20m, Ahead(-10));
        await app.Db.ExecAsync("update contracts set created_at = created_at - interval '60 days' where user_id = $1", None, p.Id);        // they have been there a while
        var account = await p.AccountAsync();
        await p.BookingAsync(account, Ago(40), -20m, "Vorbei Beispiel");                                  // paid once before
        await p.BookingAsync(account, Ahead(0), -3m, "Bäckerei Beispiel");                                // and the account is read up to today

        var rows = await RowsAsync(p);

        var row = Assert.Single(rows, r => r.GetProperty("label").GetString() == "Spaet Beispiel" && r.GetProperty("day").GetString() == Ahead(-3));
        Assert.True(row.GetProperty("late").GetBoolean());
        Assert.DoesNotContain(rows, r => r.GetProperty("label").GetString() == "Vorbei Beispiel" && r.GetProperty("day").GetString() == Ahead(-10));
        // and the contract that is past its window says so on its own page
        Assert.True((await p.OkAsync(p.Get($"/api/contracts/{gone.GetProperty("id").GetGuid()}"))).TryGetProperty("missingSince", out _));
        _ = late;
    }

    [Fact]
    public async Task Pending_and_future_dated_bookings_are_real_rows_that_come_first_in_their_day_and_leave_the_past_list()
    {
        FinanceApp.SkipIfMissing();
        var p = await PersonAsync();
        var account = await p.AccountAsync();
        var (future, pendingToday, olderPending, booked) = (await p.BookingAsync(account, Day(Today), -5m, "Zukunft Beispiel"), await p.BookingAsync(account, Day(Today), -6m, "Vorgemerkt Beispiel"),
            await p.BookingAsync(account, Ago(3), -7m, "Alt Beispiel"), await p.BookingAsync(account, Day(Today), -8m, "Gebucht Beispiel"));
        await app.Db.ExecAsync("update bookings set booking_day = $2 where id = $1", None, future, Today.AddDays(1));
        await app.Db.ExecAsync("update bookings set status = 'pending' where id = any($1)", None, new[] { pendingToday, olderPending });
        await ContractAsync(p, "Vertrag Beispiel", 9m, Ahead(1));

        var rows = await RowsAsync(p);
        var past = (await p.OkAsync(p.Get("/api/bookings?past=true"))).GetProperty("items").EnumerateArray().Select(b => b.GetProperty("id").GetGuid()).ToArray();

        // tomorrow: the booking dated tomorrow before the contract's row; today: the pending one; the pending one of three days ago is not of the future
        Assert.Equal(new[] { "pending:Vorgemerkt Beispiel", "pending:Zukunft Beispiel", "contract:Vertrag Beispiel" }.Order(), rows.Take(3).Select(r => $"{r.GetProperty("source").GetString()}:{r.GetProperty("label").GetString()}").Order());
        Assert.Equal(Day(Today), rows[0].GetProperty("day").GetString());
        Assert.Equal(["pending", "contract"], rows.Where(r => r.GetProperty("day").GetString() == Ahead(1)).Select(r => r.GetProperty("source").GetString()));
        Assert.Equal(pendingToday, rows[0].GetProperty("booking").GetProperty("id").GetGuid());                 // the booking itself comes with it, for its dialog
        Assert.Equal(new[] { booked, olderPending }.Order(), past.Order());                                        // the past list is without the future: the older pending row stays at its day
    }

    private string Ago(int days) => Day(Today.AddDays(-days));

    [Fact]
    public async Task The_future_is_read_in_pages_a_year_at_a_time_up_to_ten_years_and_never_beyond()
    {
        FinanceApp.SkipIfMissing();
        var p = await PersonAsync();
        await ContractAsync(p, "Woche Beispiel", 3m, Ahead(1), "weekly");

        var first = await p.OkAsync(p.Get("/api/bookings/ahead?limit=20"));
        var pages = new List<JsonElement> { first };
        while (pages[^1].TryGetProperty("next", out var next) && next.ValueKind == JsonValueKind.String) pages.Add(await p.OkAsync(p.Get("/api/bookings/ahead?limit=20&cursor=" + Uri.EscapeDataString(next.GetString()!))));
        var days = pages.SelectMany(g => g.GetProperty("items").EnumerateArray()).Select(r => r.GetProperty("day").GetString()!).ToArray();

        Assert.Equal(52, days.Length);                                                                             // one a week for the 364 days of the first year: the 1st, the 8th ... the 358th
        Assert.Equal(days.Order(), days);
        Assert.Equal(days.Distinct().Count(), days.Length);                                                        // no row on two pages
        Assert.Equal(3, pages.Count);
        Assert.Equal((Ahead(364), true), (first.GetProperty("horizonEnd").GetString(), first.GetProperty("more").GetBoolean()));
        // the next year is a request of its own, beginning the day after
        var second = await p.OkAsync(p.Get($"/api/bookings/ahead?from={Ahead(365)}&limit=200"));
        Assert.Equal(Ahead(365 + 364), second.GetProperty("horizonEnd").GetString());
        Assert.Equal(Ahead(365), second.GetProperty("items")[0].GetProperty("day").GetString());                       // the weekly step that falls on the first day of the second year
        // the cap: the tenth year is the last, and beyond it there is nothing
        var last = await p.OkAsync(p.Get($"/api/bookings/ahead?from={Ahead(9 * 365 + 1)}&limit=200"));
        Assert.Equal((Ahead(3650), false), (last.GetProperty("horizonEnd").GetString(), last.GetProperty("more").GetBoolean()));
        var beyond = await p.OkAsync(p.Get($"/api/bookings/ahead?from={Ahead(3651)}"));
        Assert.Equal(0, beyond.GetProperty("items").GetArrayLength());
        Assert.False(beyond.GetProperty("more").GetBoolean());
    }

    [Fact]
    public async Task The_filters_keep_the_rows_of_their_account_category_contract_words_and_direction_and_a_budget_over_no_account_belongs_to_every_account()
    {
        FinanceApp.SkipIfMissing();
        var p = await PersonAsync();
        var (a, b) = (await p.AccountAsync("A"), await p.AccountAsync("B"));
        var tree = (await p.OkAsync(p.Get("/api/categories"))).GetProperty("items").EnumerateArray().ToDictionary(c => c.GetProperty("key").GetString()!, c => c.GetProperty("id").GetGuid());
        var onA = await ContractAsync(p, "Auf A Beispiel", 10m, Ahead(3), account: a, category: tree["food"]);
        await ContractAsync(p, "Auf B Beispiel", 20m, Ahead(4), account: b, category: tree["leisure"]);
        await ContractAsync(p, "Lohn Beispiel", 1000m, Ahead(5), direction: "income");
        await p.OkAsync(p.Post("/api/budgets", new { name = "Alles", amount = 100m, currency = "EUR", period = "yearly" }));
        await p.OkAsync(p.Post("/api/budgets", new { name = "Nur B", amount = 100m, currency = "EUR", period = "yearly", accounts = new[] { b } }));
        async Task<string[]> Labels(string q) => [.. (await RowsAsync(p, q)).Select(r => r.GetProperty("label").GetString()!).Distinct().Order()];

        Assert.Equal(["Alles", "Auf A Beispiel"], await Labels($"?accountId={a}"));
        Assert.Equal(["Alles", "Auf B Beispiel", "Nur B"], await Labels($"?accountId={b}"));
        Assert.Equal(["Auf A Beispiel"], await Labels($"?categoryIds={tree["food"]}"));
        Assert.Equal(["Auf A Beispiel"], await Labels($"?contractId={onA.GetProperty("id").GetGuid()}"));
        Assert.Equal(["Lohn Beispiel"], await Labels("?direction=in"));
        Assert.Equal(["Auf B Beispiel"], await Labels("?q=auf%20b"));
        Assert.Equal(["Alles", "Auf A Beispiel", "Auf B Beispiel", "Nur B"], await Labels("?direction=out"));
        Assert.Equal(HttpStatusCode.BadRequest, (await p.Get("/api/bookings/ahead?direction=sideways")).Status);
    }

    [Fact]
    public async Task A_page_carries_the_sums_of_its_rows_per_day_account_and_currency_for_the_balance_the_page_adds_them_to()
    {
        FinanceApp.SkipIfMissing();
        var p = await PersonAsync();
        var account = await p.AccountAsync();
        await ContractAsync(p, "Eins Beispiel", 10m, Ahead(3), account: account);
        await ContractAsync(p, "Zwei Beispiel", 5m, Ahead(3), account: account);
        await ContractAsync(p, "Lohn Beispiel", 100m, Ahead(3), account: account, direction: "income");

        var page = await p.OkAsync(p.Get("/api/bookings/ahead?limit=3"));
        var sums = page.GetProperty("sums").EnumerateArray().ToArray();

        var sum = Assert.Single(sums);
        Assert.Equal((Ahead(3), account, "EUR", "85"), (sum.GetProperty("day").GetString(), sum.GetProperty("accountId").GetGuid(), sum.GetProperty("currency").GetString(), sum.GetProperty("amount").GetString()));      // 100 - 10 - 5
    }

    [Fact]
    public async Task A_contract_that_does_not_count_as_a_fixed_cost_and_one_that_has_ended_make_no_rows()
    {
        FinanceApp.SkipIfMissing();
        var p = await PersonAsync();
        var quiet = await ContractAsync(p, "Nicht fest Beispiel", 10m, Ahead(3));
        var ended = await ContractAsync(p, "Beendet Beispiel", 10m, Ahead(3));
        await ContractAsync(p, "Laeuft Beispiel", 10m, Ahead(3));
        await p.OkAsync(p.Put($"/api/contracts/{quiet.GetProperty("id").GetGuid()}", new { name = "Nicht fest Beispiel", amount = 10m, currency = "EUR", cycle = "monthly", anchorOn = Ahead(3), countsAsFixedCost = false }));
        await p.OkAsync(p.Put($"/api/contracts/{ended.GetProperty("id").GetGuid()}", new { name = "Beendet Beispiel", amount = 10m, currency = "EUR", cycle = "monthly", anchorOn = Ahead(3), isActive = false }));

        Assert.Equal(["Laeuft Beispiel"], (await RowsAsync(p)).Select(r => r.GetProperty("label").GetString()!).Distinct());
        Assert.Equal(2, (await p.OkAsync(p.Get("/api/contracts"))).GetProperty("items").GetArrayLength() - 1);          // both are still listed
    }
}
