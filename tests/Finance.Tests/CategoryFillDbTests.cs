using Base.Data;
using Finance.Tests.Fixtures;

namespace Finance.Tests;

/// <summary>
/// The parts of "fewer bookings without a category" that need a PostgreSQL (ARCHITECTURE 13.2, 13.3): the contract's category on insert, the person's history, the transfer
/// between own accounts by the counterparty's IBAN token, the one-time fill of old bookings with its notice and its way back. Invented data only (SEC-06).
/// </summary>
public class CategoryFillDbTests(FinanceApp app) : IClassFixture<FinanceApp>
{
    private static readonly CancellationToken None = CancellationToken.None;

    private async Task<Person> PersonAsync() => await app.NewPersonAsync("k" + Guid.NewGuid().ToString("N")[..8]);

    private static async Task<Guid> IdOfAsync(Person p, string key) =>
        (await p.OkAsync(p.Get("/api/categories"))).GetProperty("items").EnumerateArray().Single(c => c.GetProperty("key").GetString() == key).GetProperty("id").GetGuid();

    private async Task<(Guid? Category, string? Source, bool Transfer)> StateAsync(Guid booking) =>
        (await app.Db.QueryAsync("select category_id, category_source, is_transfer from bookings where id = $1", r => (r.IsDBNull(0) ? (Guid?)null : r.GetGuid(0), r.TextOrNull(1), r.GetBoolean(2)), None, booking)).Single();

    // ---- the contract's category

    [Fact]
    public async Task A_booking_that_pays_a_contract_with_a_category_gets_it_and_a_category_the_person_set_stays()
    {
        FinanceApp.SkipIfMissing();
        var p = await PersonAsync();
        var account = await p.AccountAsync();
        var (utilities, leisure) = (await IdOfAsync(p, "housing.utilities"), await IdOfAsync(p, "leisure"));
        var made = await p.OkAsync(p.Post("/api/contracts", new { direction = "expense", name = "Streaming Beispiel GmbH", amount = 9.99m, currency = "EUR", cycle = "monthly", interval = 1, anchorOn = DateTime.Now.AddDays(-10).ToString("yyyy-MM-dd"), countsAsFixedCost = true }));
        await app.Db.ExecAsync("update contracts set category_id = $2 where user_id = $1", None, p.Id, utilities);

        var paid = await p.BookingAsync(account, "2026-11-03", -9.99m, "Streaming Beispiel");
        var other = await p.BookingAsync(account, "2026-11-03", -9.99m, "Kiosk Beispiel");

        Assert.Equal(((Guid?)utilities, "contract", false), await StateAsync(paid));
        Assert.Equal(((Guid?)null, (string?)null, false), await StateAsync(other));

        await p.OkAsync(p.Put($"/api/bookings/{paid}/category", new { categoryId = leisure }));
        await p.OkAsync(p.Post("/api/rules/reapply", new { dryRun = false }));
        Assert.Equal(((Guid?)leisure, "manual", false), await StateAsync(paid));
    }
}
