using Base.Core;
using Finance.Contracts;
using Finance.Services;

namespace Finance.Tests;

/// <summary>One hint per contract, two contracts that are one, merged from either side and taken back (ARCHITECTURE 14.2, 14.12). Invented data only (SEC-06).</summary>
public partial class ContractPlanTests
{
    [Fact]
    public async Task Two_contracts_of_one_provider_paid_one_after_the_other_ask_one_question_and_say_nothing_else()
    {
        FinanceApp.SkipIfMissing();
        var p = await PersonAsync();
        var account = await p.AccountAsync();
        var old = await PaidAsync(p, account, "Kinowelt Beispiel", 13.99m, 8, 7, 6);
        var fresh = await PaidAsync(p, account, "Kinowelt Beispiel", 2.99m, 3, 2, 1);
        await ReadTodayAsync(p, account);

        var hint = Assert.Single((await ViewAsync(p)).Hints);
        Assert.Equal(("hint.contract.renamed", $"rename:{old:N}:{fresh:N}"), (hint.Code, hint.Key));
        var page = await PageAsync(p, "/contracts");
        Assert.Contains("Kinowelt Beispiel: zwei Verträge, vermutlich derselbe", page);
        Assert.DoesNotContain("Keine Zahlung mehr für", page);

        Assert.True((await AnswerAsync(p, hint.Key, "ignored")).Ok);
        Assert.Equal("hint.contract.stopped", Assert.Single((await ViewAsync(p)).Hints).Code);
    }

    [Fact]
    public async Task Two_contracts_of_one_provider_paid_side_by_side_are_no_question()
    {
        FinanceApp.SkipIfMissing();
        var p = await PersonAsync();
        var account = await p.AccountAsync();
        await PaidAsync(p, account, "Funknetz Beispiel", 39.99m, 3, 2, 1, 0);
        await PaidAsync(p, account, "Funknetz Beispiel", 9.99m, 3, 2, 1, 0);

        Assert.DoesNotContain((await ViewAsync(p)).Hints, h => h.Code == "hint.contract.renamed");
    }

    [Fact]
    public async Task A_stopped_contract_has_only_Keine_Zahlung_mehr()
    {
        FinanceApp.SkipIfMissing();
        var p = await PersonAsync();
        var account = await p.AccountAsync();
        var contract = await ContractAsync(p, "Sportpark Beispiel", 25m, MonthsAgo(6, 1), account: account, term: Today.AddDays(40), notice: 30, renews: true);
        foreach (var ago in new[] { 6, 5, 4 }) await p.DoneAsync(p.Put($"/api/bookings/{await p.BookingAsync(account, MonthsAgo(ago, 1).ToString("yyyy-MM-dd"), -25m, "Sportpark Beispiel")}/contract", new { contractId = contract }));
        await ReadTodayAsync(p, account);

        Assert.Equal("hint.contract.stopped", Assert.Single((await ViewAsync(p)).Hints).Code);
    }
}
