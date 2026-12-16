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

    // ---- a transfer between own accounts, by the counterparty's IBAN token

    private static readonly string SecondIban = string.Concat("DE", "00", new string('1', 18)), ThirdIban = string.Concat("DE", "00", new string('2', 18)), StrangerIban = string.Concat("DE", "00", new string('3', 18));

    private static byte[] Token(string iban) => Convert.FromHexString(Rows.Tokens.Of(iban));

    [Fact]
    public async Task A_booking_to_another_account_of_the_person_is_an_Umbuchung_by_the_IBAN_token_and_a_stranger_is_not()
    {
        FinanceApp.SkipIfMissing();
        var p = await PersonAsync();
        var (giro, savings, kept) = (await p.AccountAsync("Giro"), await p.AccountAsync("Sparen"), await p.AccountAsync("Partner"));
        await p.OkAsync(p.Put($"/api/accounts/{giro}", new { name = "Giro", kind = "current", iban = FinanzguruWorkbook.SampleIban }));
        await p.OkAsync(p.Put($"/api/accounts/{savings}", new { name = "Sparen", kind = "savings", iban = SecondIban }));
        // an account kept for somebody else is the person's too; it is known by an id of account_ids
        await app.Db.ExecAsync("insert into account_ids (user_id, account_id, kind, token, last4, created_at) values ($1, $2, 'iban', $3, 'xxxx', now())", None, p.Id, kept, Token(ThirdIban));

        var toSavings = await p.BookingAsync(giro, "2026-11-03", -100m, "Max Beispiel");
        var toKept = await p.BookingAsync(giro, "2026-11-04", -40m, "Erika Beispiel");
        var toStranger = await p.BookingAsync(giro, "2026-11-05", -30m, "Kiosk Beispiel");
        var toItself = await p.BookingAsync(giro, "2026-11-06", -20m, "Eigenes Konto");
        var noToken = await p.BookingAsync(giro, "2026-11-07", -10m, "Ohne Angabe");
        foreach (var (id, iban) in new[] { (toSavings, SecondIban), (toKept, ThirdIban), (toStranger, StrangerIban), (toItself, FinanzguruWorkbook.SampleIban) })
            await app.Db.ExecAsync("update bookings set counter_iban_token = $2, counter_iban_last4 = $3 where id = $1", None, id, Token(iban), iban[^4..]);

        await p.OkAsync(p.Post("/api/rules/reapply", new { dryRun = false }));

        Assert.True((await StateAsync(toSavings)).Transfer);
        Assert.True((await StateAsync(toKept)).Transfer);
        Assert.Equal("rule", await app.Db.ScalarAsync<string>("select transfer_source from bookings where id = $1", None, toSavings));
        Assert.False((await StateAsync(toStranger)).Transfer);
        Assert.False((await StateAsync(toItself)).Transfer);                    // its own account is no other account
        Assert.False((await StateAsync(noToken)).Transfer);

        // another person's account with the same IBAN is not the person's own
        var q = await PersonAsync();
        var account = await q.AccountAsync("Giro");
        var lone = await q.BookingAsync(account, "2026-11-03", -5m, "Max Beispiel");
        await app.Db.ExecAsync("update bookings set counter_iban_token = $2 where id = $1", None, lone, Token(SecondIban));
        await q.OkAsync(q.Post("/api/rules/reapply", new { dryRun = false }));
        Assert.False((await StateAsync(lone)).Transfer);
    }
}
