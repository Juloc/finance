using System.Net;
using System.Text.Json;
using Base.Data;

namespace Finance.Tests;

/// <summary>Groups, manual accounts and their balances over the API, on a real PostgreSQL. Every amount is invented (SEC-06).</summary>
public class AccountApiTests(FinanceApp app) : IClassFixture<FinanceApp>
{
    private static JsonElement Find(JsonElement page, Guid id) => page.GetProperty("items").EnumerateArray().Single(e => e.GetProperty("id").GetGuid() == id);

    [Fact]
    public async Task A_manual_account_with_a_balance_and_bookings_is_made_and_listed()
    {
        FinanceApp.SkipIfMissing();
        var anna = app.Anna;
        var account = await anna.AccountAsync("Haushaltskonto");
        await anna.BookingAsync(account, "2026-11-02", -54.23m);
        await anna.BookingAsync(account, "2026-11-03", 1500m, "Arbeitgeber Beispiel");
        var balance = await anna.OkAsync(anna.Post($"/api/accounts/{account}/balances", new { amount = 1234.56m, currency = "EUR", asOf = "2026-11-03" }));
        Assert.Equal("entered", balance.GetProperty("meaning").GetString());

        var listed = Find(await anna.OkAsync(anna.Get("/api/accounts")), account);
        Assert.Equal("manual", listed.GetProperty("source").GetString());
        Assert.Equal("Haushaltskonto", listed.GetProperty("name").GetString());
        // amounts travel as strings, exactly as stored
        Assert.Equal(JsonValueKind.String, listed.GetProperty("balance").GetProperty("amount").ValueKind);
        Assert.Equal("1234.56", listed.GetProperty("balance").GetProperty("amount").GetString());
        Assert.Equal("entered", listed.GetProperty("balance").GetProperty("meaning").GetString());
        Assert.Equal("2026-11-03", listed.GetProperty("balance").GetProperty("asOf").GetString());

        var bookings = (await anna.OkAsync(anna.Get($"/api/bookings?accountId={account}"))).GetProperty("items");
        Assert.Equal(["1500", "-54.23"], bookings.EnumerateArray().Select(b => b.GetProperty("amount").GetString()));
        Assert.All(bookings.EnumerateArray(), b => Assert.True(b.GetProperty("isManual").GetBoolean()));
        Assert.Equal("ARBEITGEBER BEISPIEL", await app.Db.ScalarAsync<string>("select counterparty_norm from bookings where account_id = $1 and amount = 1500", CancellationToken.None, account));
    }

    [Fact]
    public async Task The_newest_entered_balance_is_the_current_one()
    {
        FinanceApp.SkipIfMissing();
        var anna = app.Anna;
        var account = await anna.AccountAsync("Sparbuch");
        await anna.OkAsync(anna.Post($"/api/accounts/{account}/balances", new { amount = 200m, currency = "EUR", asOf = "2026-11-10" }));
        await anna.OkAsync(anna.Post($"/api/accounts/{account}/balances", new { amount = 100m, currency = "EUR", asOf = "2026-10-01" }));
        await anna.OkAsync(anna.Post($"/api/accounts/{account}/balances", new { amount = 50.5m, currency = "USD", asOf = "2026-10-01" }));

        var listed = Find(await anna.OkAsync(anna.Get("/api/accounts")), account);

        Assert.Equal("200", listed.GetProperty("balance").GetProperty("amount").GetString());
        Assert.Equal(["EUR", "USD"], listed.GetProperty("balances").EnumerateArray().Select(b => b.GetProperty("currency").GetString()));
    }

    [Fact]
    public async Task An_amount_with_more_digits_than_its_currency_or_an_unknown_currency_is_refused_at_its_field()
    {
        FinanceApp.SkipIfMissing();
        var anna = app.Anna;
        var account = await anna.AccountAsync();

        var digits = await anna.Post($"/api/accounts/{account}/balances", new { amount = 12.345m, currency = "EUR", asOf = "2026-11-01" });
        var unknown = await anna.Post($"/api/accounts/{account}/balances", new { amount = 12m, currency = "ABC", asOf = "2026-11-01" });
        var missing = await anna.Post($"/api/accounts/{account}/balances", new { currency = "EUR" });

        Assert.Equal(HttpStatusCode.BadRequest, digits.Status);
        Assert.Equal("money.too_many_digits", digits.Body.GetProperty("fields").GetProperty("amount").GetString());
        Assert.Equal("money.currency_unknown", unknown.Body.GetProperty("fields").GetProperty("currency").GetString());
        Assert.Equal("required", missing.Body.GetProperty("fields").GetProperty("amount").GetString());
        Assert.Equal("required", missing.Body.GetProperty("fields").GetProperty("asOf").GetString());
        Assert.Equal(0L, await app.Db.ScalarAsync<long>("select count(*) from balances where account_id = $1", CancellationToken.None, account));
    }

    [Fact]
    public async Task A_balance_for_a_day_in_the_future_is_refused()
    {
        FinanceApp.SkipIfMissing();
        var anna = app.Anna;
        var account = await anna.AccountAsync();
        // two days ahead, so the test does not depend on which side of midnight it runs
        var tomorrow = DateOnly.FromDateTime(TimeProvider.System.GetLocalNow().DateTime).AddDays(2).ToString("yyyy-MM-dd");

        var (status, body) = await anna.Post($"/api/accounts/{account}/balances", new { amount = 1m, currency = "EUR", asOf = tomorrow });

        Assert.Equal(HttpStatusCode.BadRequest, status);
        Assert.Equal("balance.future", body.GetProperty("fields").GetProperty("asOf").GetString());
    }

    [Fact]
    public async Task Every_person_has_one_default_group_made_on_first_use_and_it_cannot_be_deleted()
    {
        FinanceApp.SkipIfMissing();
        var anna = app.Anna;
        var account = await anna.AccountAsync();
        var groups = await anna.OkAsync(anna.Get("/api/groups"));
        await anna.OkAsync(anna.Get("/api/groups"));

        var fallback = groups.GetProperty("items").EnumerateArray().Single(g => g.GetProperty("isDefault").GetBoolean());
        Assert.Equal(1L, await app.Db.ScalarAsync<long>("select count(*) from account_groups where user_id = $1 and is_default", CancellationToken.None, anna.Id));
        Assert.Equal(fallback.GetProperty("id").GetGuid(), Find(await anna.OkAsync(anna.Get("/api/accounts")), account).GetProperty("groupId").GetGuid());

        var (status, body) = await anna.Delete($"/api/groups/{fallback.GetProperty("id").GetGuid()}");
        Assert.Equal(HttpStatusCode.Conflict, status);
        Assert.Equal("group.default", body.GetProperty("error").GetString());
    }

    [Fact]
    public async Task Deleting_a_group_moves_its_accounts_to_the_default_group()
    {
        FinanceApp.SkipIfMissing();
        var anna = app.Anna;
        var group = (await anna.OkAsync(anna.Post("/api/groups", new { name = "Sparen" }))).GetProperty("id").GetGuid();
        Assert.Equal("Rücklagen", (await anna.OkAsync(anna.Put($"/api/groups/{group}", new { name = "Rücklagen" }))).GetProperty("name").GetString());
        var account = await anna.AccountAsync("Tagesgeld", groupId: group);

        Assert.Equal(HttpStatusCode.NoContent, (await anna.Delete($"/api/groups/{group}")).Status);

        var fallback = (await anna.OkAsync(anna.Get("/api/groups"))).GetProperty("items").EnumerateArray().Single(g => g.GetProperty("isDefault").GetBoolean()).GetProperty("id").GetGuid();
        Assert.Equal(fallback, Find(await anna.OkAsync(anna.Get("/api/accounts")), account).GetProperty("groupId").GetGuid());
    }

    [Theory]
    [InlineData("/api/groups")]
    [InlineData("/api/accounts")]
    public async Task The_groups_and_accounts_come_in_pages_that_continue_after_the_cursor(string list)
    {
        FinanceApp.SkipIfMissing();
        var anna = app.Anna;
        await anna.OkAsync(anna.Post("/api/groups", new { name = "Erste" }));
        await anna.OkAsync(anna.Post("/api/groups", new { name = "Zweite" }));
        await anna.AccountAsync("Erstes");
        await anna.AccountAsync("Zweites");
        await anna.AccountAsync("Drittes");               // three of each, whatever other tests of the class made before: the page walk needs more than two

        var whole = (await anna.OkAsync(anna.Get(list))).GetProperty("items").EnumerateArray().Select(e => e.GetProperty("id").GetGuid()).ToArray();
        var walked = new List<Guid>();
        string? cursor = null;
        do
        {
            var page = await anna.OkAsync(anna.Get($"{list}?limit=1" + (cursor is null ? "" : "&cursor=" + Uri.EscapeDataString(cursor))));
            Assert.Single(page.GetProperty("items").EnumerateArray());
            walked.AddRange(page.GetProperty("items").EnumerateArray().Select(e => e.GetProperty("id").GetGuid()));
            cursor = page.TryGetProperty("next", out var next) ? next.GetString() : null;
        }
        while (cursor is not null);

        Assert.True(whole.Length >= 3);
        Assert.Equal(whole, walked);
        // a size beyond what the server allows is clamped, not refused and not obeyed (LIST-01)
        Assert.Equal(whole, (await anna.OkAsync(anna.Get($"{list}?limit=100000"))).GetProperty("items").EnumerateArray().Select(e => e.GetProperty("id").GetGuid()));
    }

    [Fact]
    public async Task Owner_fields_change_and_a_hidden_account_stays_in_the_list()
    {
        FinanceApp.SkipIfMissing();
        var anna = app.Anna;
        var account = await anna.AccountAsync();
        var other = await anna.AccountAsync("Bargeld");

        var updated = await anna.OkAsync(anna.Put($"/api/accounts/{account}", new { name = "Gemeinsames Konto", kind = "savings", institution = "Beispielbank", inNetWorth = false, countsAsId = other }));
        Assert.Equal("savings", updated.GetProperty("kind").GetString());
        Assert.False(updated.GetProperty("inNetWorth").GetBoolean());
        Assert.Equal(other, updated.GetProperty("countsAsId").GetGuid());

        var self = await anna.Put($"/api/accounts/{account}", new { name = "x", kind = "savings", countsAsId = account });
        Assert.Equal("invalid", self.Body.GetProperty("fields").GetProperty("countsAsId").GetString());

        Assert.False((await anna.OkAsync(anna.Post($"/api/accounts/{account}/hide"))).GetProperty("isActive").GetBoolean());
        Assert.False(Find(await anna.OkAsync(anna.Get("/api/accounts")), account).GetProperty("isActive").GetBoolean());
        Assert.True((await anna.OkAsync(anna.Post($"/api/accounts/{account}/show"))).GetProperty("isActive").GetBoolean());
    }

    [Fact]
    public async Task Only_a_manual_account_without_bookings_can_be_deleted_and_the_audit_names_no_amount()
    {
        FinanceApp.SkipIfMissing();
        var anna = app.Anna;
        var empty = await anna.AccountAsync("Leer");
        var used = await anna.AccountAsync("Benutzt");
        await anna.BookingAsync(used, "2026-11-05", -987.65m);
        var fromFile = Guid.CreateVersion7();
        await app.Db.ExecAsync("insert into accounts (id, user_id, kind, name, currency, source, created_at, updated_at) values ($1, $2, 'current', 'Aus Datei', 'EUR', 'file', now(), now())",
            CancellationToken.None, fromFile, anna.Id);

        var withBookings = await anna.Delete($"/api/accounts/{used}");
        var notManual = await anna.Delete($"/api/accounts/{fromFile}");
        Assert.Equal(HttpStatusCode.NoContent, (await anna.Delete($"/api/accounts/{empty}")).Status);

        Assert.Equal("account.has_bookings", withBookings.Body.GetProperty("error").GetString());
        Assert.Equal("account.not_manual", notManual.Body.GetProperty("error").GetString());
        Assert.Equal(HttpStatusCode.Conflict, notManual.Status);
        Assert.False(await app.Db.ScalarAsync<bool>("select true from accounts where id = $1", CancellationToken.None, empty));
        Assert.True(await app.Db.ScalarAsync<bool>("select true from app_audit where user_id = $1 and action = 'account.deleted' and subject = $2", CancellationToken.None, anna.Id, empty));
        Assert.True(await app.Db.ScalarAsync<bool>("select true from app_audit where user_id = $1 and action = 'account.created' and subject = $2", CancellationToken.None, anna.Id, used));
        var details = await app.Db.QueryAsync("select detail::text from app_audit where user_id = $1", r => r.GetString(0), CancellationToken.None, anna.Id);
        Assert.DoesNotContain(details, d => d.Contains("987") || d.Contains("amount"));
    }
}
