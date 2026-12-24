using Base.Core;
using Base.Data;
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
        // the third answer opens the choice with this contract as the one that stays; a missing payment keeps two
        var page = await PageAsync(p, "/contracts");
        Assert.Contains("Läuft jetzt woanders", page);
        Assert.Contains($"/contracts/merge?survivor={contract}", page);
    }

    // ---- merging -------------------------------------------------------------------------------------------------------

    /// <summary>A subscription that moved: 13,99 € under its own name up to six months ago, then 2,99 € through a phone provider that has another contract of 39,99 €.</summary>
    private async Task<(Guid Account, Guid Old, Guid Moved, Guid Phone)> MovedAsync(Person p)
    {
        var account = await p.AccountAsync();
        var old = await PaidAsync(p, account, "Kinowelt Beispiel", 13.99m, 8, 7, 6);
        async Task<Guid> ByPhoneAsync(string name, decimal amount)
        {
            var id = (await p.OkAsync(p.Post("/api/contracts", new { name, amount, currency = "EUR", cycle = "monthly", anchorOn = MonthsAgo(3, 1).ToString("yyyy-MM-dd"), accountId = account, matchText = "Funknetz Beispiel" }))).GetProperty("id").GetGuid();
            foreach (var ago in new[] { 3, 2, 1 }) await p.BookingAsync(account, MonthsAgo(ago, 1).ToString("yyyy-MM-dd"), -amount, "Funknetz Beispiel");
            return id;
        }
        var moved = await ByPhoneAsync("Filmabo Beispiel", 2.99m);
        var phone = await ByPhoneAsync("Handy Beispiel", 39.99m);
        return (account, old, moved, phone);
    }

    private Task<Guid?> ContractOfAsync(Guid booking) => app.Db.ScalarAsync<Guid?>("select contract_id from bookings where id = $1", None, booking);

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_contract_that_moved_to_another_provider_is_merged_from_either_side(bool keepOld)
    {
        FinanceApp.SkipIfMissing();
        var p = await PersonAsync();
        var (account, old, moved, phone) = await MovedAsync(p);
        var (keep, other) = keepOld ? (old, moved) : (moved, old);

        var preview = await RunAsync<MergeContracts, MergeRequest, MergePreview>(p, new(keep, [other], true));
        Assert.Equal(("2.99", "13.99", 6L), (preview.Value.Amount, preview.Value.OldAmount, preview.Value.Total));
        Assert.Equal(3, (await ViewAsync(p)).Items.Count);                                        // a preview writes nothing
        Assert.True((await RunAsync<MergeContracts, MergeRequest, MergePreview>(p, new(keep, [other], false, Name: "Kinowelt Beispiel"))).Ok);

        var row = (await ViewAsync(p)).Items.Single(c => c.Id == keep);
        Assert.Equal(("Kinowelt Beispiel", "2.99", MonthsAgo(3, 1), 6L, "Funknetz Beispiel"), (row.Name, row.Amount, row.AnchorOn, row.Payments, row.MatchText));
        var course = (await RunAsync<ReadContract, ById, ContractDetail>(p, new(keep))).Value.Course;
        Assert.Equal([-13.99m, -13.99m, -13.99m, -2.99m, -2.99m, -2.99m], course.Select(c => c.Amount));

        var next = await p.BookingAsync(account, Today.ToString("yyyy-MM-dd"), -2.99m, "Funknetz Beispiel");
        var bill = await p.BookingAsync(account, Today.ToString("yyyy-MM-dd"), -39.99m, "Funknetz Beispiel");
        var bought = await p.BookingAsync(account, Today.ToString("yyyy-MM-dd"), -12m, "Funknetz Beispiel");
        Assert.Equal((keep, phone, (Guid?)null), (await ContractOfAsync(next), await ContractOfAsync(bill), await ContractOfAsync(bought)));
    }

    [Fact]
    public async Task A_contract_takes_what_was_newly_found_chosen_in_the_list()
    {
        FinanceApp.SkipIfMissing();
        var (p, stranger) = (await PersonAsync(), await PersonAsync());
        var account = await p.AccountAsync();
        var keep = await PaidAsync(p, account, "Kinowelt Beispiel", 13.99m, 8, 7, 6);
        foreach (var ago in new[] { 3, 2, 1 }) await p.BookingAsync(account, MonthsAgo(ago, 1).ToString("yyyy-MM-dd"), -2.99m, "Funknetz Beispiel");
        var key = ContractHints.Of(Assert.Single((await ViewAsync(p)).Proposals)).Key;

        var page = await PageAsync(p, $"/contracts/merge?survivor={keep}");
        Assert.Contains("neu gefunden", page);
        var preview = await PostAsync(p, "/contracts/merge", ("do", "preview"), ("survivorId", keep.ToString()), ("absorbedIds", key));
        Assert.Contains("über Funknetz Beispiel", preview.Html);
        Assert.Contains("6 Zahlungen", preview.Html);
        Assert.Equal(ErrorKind.NotFound, (await RunAsync<MergeContracts, MergeRequest, MergePreview>(stranger, new(keep, [], false, [ContractHints.Proposal(key)!]))).Error!.Kind);

        Assert.Equal(System.Net.HttpStatusCode.SeeOther, (await PostAsync(p, "/contracts/merge", ("do", "merge"), ("survivorId", keep.ToString()), ("absorbedIds", key))).Status);
        var view = await ViewAsync(p);
        var row = Assert.Single(view.Items);
        Assert.Equal((keep, "2.99", 6L), (row.Id, row.Amount, row.Payments));
        Assert.Empty(view.Proposals);
    }
}
