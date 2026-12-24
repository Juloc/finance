using Base.Data;
using Finance.Contracts;
using Finance.Services;

namespace Finance.Tests;

/// <summary>What real payments do to a contract (ARCHITECTURE 14.2, 14.12): the usual day, payments that stopped, the same contract under a new name. Invented data only (SEC-06).</summary>
public partial class ContractPlanTests
{
    /// <summary>The day of a month some months before this one.</summary>
    private static DateOnly MonthsAgo(int months, int day) => First.AddMonths(-months).AddDays(day - 1);

    // ---- the usual day -------------------------------------------------------------------------------------------------

    [Theory]
    // stored on the 14th, paid on the 24th and 25th: the middle day
    [InlineData("2026-01-14", "monthly", 1, "2026-03-25 2026-04-24 2026-05-25 2026-06-24 2026-07-24 2026-08-25", "2026-01-25")]
    [InlineData("2026-01-14", "monthly", 1, "2026-06-25 2026-07-25 2026-08-25", "2026-01-25")]
    // two payments tell nothing, and an anchor after the newest payment was set by the person
    [InlineData("2026-01-14", "monthly", 1, "2026-07-25 2026-08-25", "2026-01-14")]
    [InlineData("2026-09-14", "monthly", 1, "2026-06-25 2026-07-25 2026-08-25", "2026-09-14")]
    // days all over the month are no usual day; one that is far from the others does not hide it
    [InlineData("2026-01-14", "monthly", 1, "2026-05-02 2026-06-19 2026-07-09 2026-08-27", "2026-01-14")]
    [InlineData("2026-01-14", "monthly", 1, "2026-04-25 2026-05-25 2026-06-05 2026-07-25 2026-08-25", "2026-01-25")]
    // a weekend does not move the day: the 1st of August 2026 is a Saturday, the 1st of November a Sunday
    [InlineData("2026-01-01", "monthly", 1, "2026-08-03 2026-11-02 2026-12-01", "2026-01-01")]
    [InlineData("2026-01-25", "monthly", 1, "2026-07-27 2026-09-25 2026-10-26", "2026-01-25")]
    // a month end stays the month end, in a month long enough to carry it
    [InlineData("2026-02-14", "monthly", 1, "2026-05-31 2026-06-30 2026-07-31", "2026-01-31")]
    // quarterly and yearly keep their month
    [InlineData("2026-03-02", "quarterly", 1, "2026-03-19 2026-06-18 2026-09-18", "2026-03-18")]
    [InlineData("2023-05-02", "yearly", 1, "2024-05-20 2025-05-20 2026-05-20", "2023-05-20")]
    // a weekday: stored on a Monday, paid on Thursdays
    [InlineData("2026-01-05", "weekly", 1, "2026-08-13 2026-08-20 2026-08-27", "2026-08-27")]
    public void The_days_of_a_contract_are_counted_from_its_usual_day(string anchor, string cycle, int interval, string paid, string expected) =>
        Assert.Equal(D(expected), ContractSchedule.DueAnchor(D(anchor), cycle, interval, paid.Split(' ').Select(D)));

    [Fact]
    public async Task A_contract_stored_on_another_day_is_due_on_the_day_it_is_paid_and_the_stored_day_stays()
    {
        FinanceApp.SkipIfMissing();
        var p = await PersonAsync();
        var account = await p.AccountAsync();
        var stored = MonthsAgo(8, 4);
        var contract = await ContractAsync(p, "Strom Beispiel", 40m, stored, account: account);
        await OldAsync(contract);
        foreach (var ago in new[] { 3, 2, 1 }) await p.DoneAsync(p.Put($"/api/bookings/{await p.BookingAsync(account, MonthsAgo(ago, 18).ToString("yyyy-MM-dd"), -40m, "Strom Beispiel")}/contract", new { contractId = contract }));

        var view = await ViewAsync(p);
        var row = Assert.Single(view.Items);
        Assert.Equal(stored, row.AnchorOn);
        Assert.Equal(18, row.DueAnchor.Day);
        Assert.Equal(18, row.NextDay!.Value.Day);
        Assert.All(Assert.Single(view.FixedCosts).Ahead, m => Assert.Equal(18, Assert.Single(m.Items).Day.Day));
        var ahead = (await p.OkAsync(p.Get("/api/bookings/ahead"))).GetProperty("items").EnumerateArray().Where(r => r.GetProperty("source").GetString() == "contract").Select(r => r.GetProperty("day").GetString()![8..]).Distinct();
        Assert.Equal(["18"], ahead);
        // a payment with another amount is linked near the usual day, not near the stored one
        var dearer = await p.BookingAsync(account, row.NextDay!.Value.AddMonths(-1).ToString("yyyy-MM-dd"), -46m, "Strom Beispiel");
        Assert.Equal(contract, await app.Db.ScalarAsync<Guid?>("select contract_id from bookings where id = $1", None, dearer));
    }
}
