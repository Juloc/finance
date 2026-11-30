using System.Net;
using System.Text.Json;
using Base.Data;
using Finance.Contracts;
using Microsoft.Extensions.DependencyInjection;

namespace Finance.Tests;

/// <summary>ARCHITECTURE 17.10: the findings of the independent review of sharing (G6), each with a test that fails without its fix.</summary>
public class ShareReviewTests(FinanceApp app) : IClassFixture<FinanceApp>
{
    private static readonly CancellationToken None = CancellationToken.None;

    private static string Today(int months = 0) => DateOnly.FromDateTime(DateTime.UtcNow).AddMonths(-months).ToString("yyyy-MM-dd");

    [Fact]
    public async Task A_guests_booking_is_assigned_nothing_by_the_owners_matchers_so_he_cannot_probe_them_and_it_is_no_evidence_for_the_contract_jobs()
    {
        FinanceApp.SkipIfMissing();
        var w = await ShareWorld.MakeAsync(app);
        var (anna, ben) = (w.Owner, w.Editor);
        var tag = w.CanaryAccount;
        // the owner's matchers: a contract, a merchant with a picture and a spelling, a rule, and a transfer partner on an account that is not shared
        var provider = "Netflix";
        var contract = (await anna.OkAsync(anna.Post("/api/contracts", new { name = provider, amount = 10m, currency = "EUR", cycle = "monthly", anchorOn = Today(1) }))).GetProperty("id").GetGuid();
        var merchant = (await anna.OkAsync(anna.Post("/api/merchants", new { name = provider }))).GetProperty("merchant").GetProperty("id").GetGuid();
        await anna.OkAsync(anna.Post("/api/rules", new { matchField = "counterparty", pattern = provider, categoryId = w.Housing }));
        var partner = await anna.BookingAsync(w.Private, Today(), 10m, "Gegenkonto " + tag);
        // the control: the owner's own booking of the same words is assigned by every one of them
        var control = (await anna.OkAsync(anna.Get($"/api/bookings/{await anna.BookingAsync(w.Private, Today(1), -10m, provider)}"))).GetProperty("booking");
        Assert.Equal(w.Housing, control.GetProperty("categoryId").GetGuid());
        Assert.Equal(merchant, control.GetProperty("merchantId").GetGuid());
        Assert.Equal(contract, control.GetProperty("contractId").GetGuid());

        var made = await ben.OkAsync(ben.Post("/api/bookings", new { accountId = w.Shared, day = Today(), amount = -10m, currency = "EUR", counterparty = provider }));
        var id = made.GetProperty("id").GetGuid();
        // what the guest sees: nothing of the owner's
        Assert.False(made.TryGetProperty("categoryId", out var c) && c.ValueKind != JsonValueKind.Null);
        Assert.False(made.TryGetProperty("merchantId", out var mer) && mer.ValueKind != JsonValueKind.Null);
        Assert.False(made.GetProperty("isTransfer").GetBoolean());
        // and what the owner has on it
        Assert.Equal(0, await app.Db.ScalarAsync<long>("select count(*) from bookings where id = $1 and (category_id is not null or merchant_id is not null or contract_id is not null or transfer_id is not null or is_transfer)", None, id));
        Assert.Equal("none", await app.Db.ScalarAsync<string>("select contract_source from bookings where id = $1", None, id));
        Assert.Equal(0, await app.Db.ScalarAsync<long>("select count(*) from bookings where id = $1 and transfer_id is not null", None, partner));
        // three payments of another price by the guest are no evidence for a price change
        foreach (var m in new[] { 1, 2, 3 }) await ben.OkAsync(ben.Post("/api/bookings", new { accountId = w.Shared, day = Today(m), amount = -15m, currency = "EUR", counterparty = provider }));
        await app.Services.GetRequiredService<ContractStore>().DetectPriceChangesAsync(None);
        Assert.Equal(0, await app.Db.ScalarAsync<long>("select count(*) from contract_price_changes where contract_id = $1", None, contract));
        // the owner sees the pair as an offer, links it by hand, and links the booking to the contract by hand
        Assert.Contains(id.ToString(), (await anna.OkAsync(anna.Get("/api/transfers/candidates"))).GetRawText());
        await anna.DoneAsync(anna.Post("/api/transfers/link", new { firstId = id, secondId = partner }));
        await anna.DoneAsync(anna.Put($"/api/bookings/{id}/contract", new { contractId = contract }));
        Assert.Equal("manual", await app.Db.ScalarAsync<string>("select contract_source from bookings where id = $1", None, id));
        // "Regeln anwenden" is the owner's own act and picks the others up
        var other = (await ben.OkAsync(ben.Post("/api/bookings", new { accountId = w.Shared, day = Today(), amount = -11m, currency = "EUR", counterparty = provider }))).GetProperty("id").GetGuid();
        await anna.OkAsync(anna.Post("/api/rules/reapply", new { dryRun = false }));
        Assert.Equal((w.Housing, merchant), (await app.Db.ScalarAsync<Guid>("select category_id from bookings where id = $1", None, other), await app.Db.ScalarAsync<Guid>("select merchant_id from bookings where id = $1", None, other)));
        Assert.Equal("none", await app.Db.ScalarAsync<string>("select contract_source from bookings where id = $1", None, other));
    }

    [Fact]
    public async Task The_views_count_only_the_owners_own_rows_as_evidence_of_a_contract_or_a_merchant_and_a_guest_sees_no_merchant_on_his_own_row()
    {
        FinanceApp.SkipIfMissing();
        var w = await ShareWorld.MakeAsync(app);
        var (anna, ben) = (w.Owner, w.Editor);
        var contract = (await anna.OkAsync(anna.Post("/api/contracts", new { name = "Solo " + w.CanaryAccount, amount = 7m, currency = "EUR", cycle = "monthly", anchorOn = Today(1) }))).GetProperty("id").GetGuid();
        var merchant = (await anna.OkAsync(anna.Post("/api/merchants", new { name = "Solo " + w.CanaryAccount }))).GetProperty("merchant").GetProperty("id").GetGuid();
        var made = (await ben.OkAsync(ben.Post("/api/bookings", new { accountId = w.Shared, day = Today(), amount = -7m, currency = "EUR", counterparty = "Solo" }))).GetProperty("id").GetGuid();
        // the owner (or an older build) linked the guest's row: it is still the guest's, and shows nothing of the owner's plans
        await app.Db.ExecAsync("update bookings set contract_id = $2, contract_source = 'manual', merchant_id = $3 where id = $1", None, made, contract, merchant);
        Assert.Equal(0, await app.Db.ScalarAsync<long>("select count(*) from shared_contracts where person_id = $1 and id = $2", None, ben.Id, contract));
        Assert.Equal(0, await app.Db.ScalarAsync<long>("select count(*) from shared_merchants where person_id = $1 and id = $2", None, ben.Id, merchant));
        Assert.Equal(0, await app.Db.ScalarAsync<long>("select count(*) from shared_bookings where person_id = $1 and id = $2 and merchant_id is not null", None, ben.Id, made));
        var seen = (await ben.OkAsync(ben.Get($"/api/bookings/{made}"))).GetRawText();
        Assert.DoesNotContain(merchant.ToString(), seen);
        Assert.DoesNotContain(contract.ToString(), (await ben.OkAsync(ben.Get("/api/contracts"))).GetRawText());
    }

    [Fact]
    public async Task What_a_guest_changes_is_in_his_own_history_too_the_kind_the_account_name_and_the_day_and_no_amount_or_text()
    {
        FinanceApp.SkipIfMissing();
        var w = await ShareWorld.MakeAsync(app);
        var ben = w.Editor;
        var made = (await ben.OkAsync(ben.Post("/api/bookings", new { accountId = w.Shared, day = Today(), amount = -3.5m, currency = "EUR", counterparty = "Geheimer Laden", note = "Geheime Notiz" })));
        var id = made.GetProperty("id").GetGuid();
        var noted = await ben.OkAsync(ben.Put($"/api/bookings/{id}/note", new { note = "Noch geheimer", updatedAt = made.GetProperty("updatedAt").GetString() }));
        await ben.OkAsync(ben.Put($"/api/bookings/{id}/category", new { categoryId = w.Food, updatedAt = noted.GetProperty("updatedAt").GetString() }));
        var rows = await app.Db.QueryAsync("select action, detail::text from app_audit where user_id = $1 and action = 'shared.changed' order by at, id", r => (r.GetString(0), r.GetString(1)), None, ben.Id);
        Assert.Equal(["created", "note", "category"], rows.Select(r => JsonDocument.Parse(r.Item2).RootElement.GetProperty("field").GetString()));
        Assert.All(rows, r =>
        {
            var d = JsonDocument.Parse(r.Item2).RootElement;
            Assert.Equal("Gemeinsam " + w.CanaryAccount, d.GetProperty("account").GetString());
            Assert.Equal(DateOnly.FromDateTime(DateTime.UtcNow).ToString("yyyy-MM-dd"), d.GetProperty("day").GetString());
            Assert.DoesNotContain("Geheim", r.Item2.Replace("Gemeinsam", ""));
            Assert.DoesNotContain("3.5", r.Item2);
        });
        // the owner's own acts leave nothing of this kind in her history
        Assert.Equal(0, await app.Db.ScalarAsync<long>("select count(*) from app_audit where user_id = $1 and action = 'shared.changed'", None, w.Owner.Id));
    }

    [Fact]
    public async Task A_guest_cannot_pick_an_archived_category_of_the_owner_the_owner_still_can()
    {
        FinanceApp.SkipIfMissing();
        var w = await ShareWorld.MakeAsync(app);
        var (anna, ben) = (w.Owner, w.Editor);
        var old = (await anna.OkAsync(anna.Post("/api/categories", new { name = "Alt " + w.CanaryAccount }))).GetProperty("id").GetGuid();
        await anna.OkAsync(anna.Put($"/api/categories/{old}", new { name = "Alt " + w.CanaryAccount, archived = true }));
        var made = await ben.OkAsync(ben.Post("/api/bookings", new { accountId = w.Shared, day = Today(), amount = -2m, currency = "EUR", counterparty = "Laden" }));
        var (id, version) = (made.GetProperty("id").GetGuid(), made.GetProperty("updatedAt").GetString());
        Assert.Equal(HttpStatusCode.NotFound, (await ben.Put($"/api/bookings/{id}/category", new { categoryId = old, updatedAt = version })).Status);
        Assert.Equal(HttpStatusCode.NotFound, (await ben.Put($"/api/bookings/{id}/lines", new { updatedAt = version, lines = new object[] { new { amount = -1m, categoryId = old, note = "" }, new { amount = -1m, note = "" } } })).Status);
        Assert.Equal(0, await app.Db.ScalarAsync<long>("select count(*) from bookings b where b.id = $1 and (b.category_id = $2 or exists (select 1 from booking_lines l where l.booking_id = b.id))", None, id, old));
        await anna.OkAsync(anna.Put($"/api/bookings/{id}/category", new { categoryId = old }));
        Assert.Equal(old, await app.Db.ScalarAsync<Guid>("select category_id from bookings where id = $1", None, id));
    }
}
