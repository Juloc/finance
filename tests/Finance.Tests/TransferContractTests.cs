using Base.Data;

namespace Finance.Tests;

/// <summary>A savings plan paid by a transfer: the contract stays paid and the booking is a transfer, not spending. Invented data only (SEC-06).</summary>
public class TransferContractTests(FinanceApp app) : IClassFixture<FinanceApp>
{
    private static readonly CancellationToken None = CancellationToken.None;

    [Fact]
    public async Task A_savings_plan_is_paid_by_its_transfers_old_and_new_and_counts_as_no_spending()
    {
        FinanceApp.SkipIfMissing();
        app.Stand(2026, 12, 20);
        var p = await app.NewPersonAsync("sparplan");
        var giro = await p.AccountAsync("Giro");
        var depot = (await p.OkAsync(p.Post("/api/accounts", new { name = "Depot Nordbroker", kind = "depot", currency = "EUR" }))).GetProperty("id").GetGuid();
        async Task Month(string month)
        {
            await p.BookingAsync(giro, month + "-05", -200m, "Depot Nordbroker Sparplan");
            await p.BookingAsync(depot, month + "-07", 200m, "Sparplan");
        }
        // two months before the contract exists, one after: the old ones are found, the new one pays it
        await Month("2026-10");
        await Month("2026-11");
        var contract = (await p.OkAsync(p.Post("/api/contracts", new { name = "Depot Nordbroker Sparplan", amount = 200m, currency = "EUR", cycle = "monthly", anchorOn = "2026-10-05", autoRenews = true }))).GetProperty("id").GetGuid();
        await Month("2026-12");

        var rows = await app.Db.QueryAsync("select is_transfer, transfer_id is not null, contract_id from bookings where user_id = $1 and amount < 0 order by day",
            r => (Transfer: r.GetBoolean(0), Linked: r.GetBoolean(1), Contract: r.IsDBNull(2) ? (Guid?)null : r.GetGuid(2)), None, p.Id);
        Assert.Equal(Enumerable.Repeat((true, true, (Guid?)contract), 3), rows);
        Assert.Equal(0L, await app.Db.ScalarAsync<long>("select count(*) from bookings where user_id = $1 and amount > 0 and contract_id is not null", None, p.Id));
        Assert.Equal(0L, await app.Db.ScalarAsync<long>("select count(*) from counted_rows where user_id = $1", None, p.Id));
        var paid = await p.OkAsync(p.Get($"/api/contracts/{contract}"));
        Assert.Equal((3, "2026-12-05", "2027-01-05"), (paid.GetProperty("payments").GetInt32(), paid.GetProperty("lastPaid").GetString(), paid.GetProperty("nextDay").GetString()));
    }
}
