using Base.Core;
using Base.Data;
using Base.Service;
using Finance.Accounts;
using Finance.Audit;
using Finance.Contracts;
using Finance.Expected;
using Finance.Services;
using Microsoft.Extensions.DependencyInjection;

namespace Finance.Tests;

/// <summary>"Geändert ab" for a day to come (ARCHITECTURE 14.14): kept apart, counted from its day on, made by the daily job once, edited and taken out before, and only its owner's.</summary>
public partial class ContractPlanTests
{
    private async Task<string?> ChangeAsync(Person p, Guid contract, decimal? amount, DateOnly from, Guid? account = null, Guid? replaces = null) =>
        (await RunAsync<ChangeContractFrom, ContractChangeFrom, None>(p, new(contract, amount, account, from, replaces))).Error is { } e ? e.Fields?.Values.FirstOrDefault() ?? e.Code : null;

    private async Task<ContractDetail> OneAsync(Person p, Guid contract) => (await RunAsync<ReadContract, ById, ContractDetail>(p, new(contract))).Value;

    private async Task<(DateOnly, string?, Guid?)[]> ComingAsync(Person p, Guid contract) => [.. (await OneAsync(p, contract)).Contract.Ahead.Select(a => (a.Day, a.Amount, a.AccountId))];

    /// <summary>The days pass: every change ahead of the contract comes so many days nearer.</summary>
    private Task DaysPassAsync(Guid contract, int days) => app.Db.ExecAsync("update contract_changes_ahead set day = day - $2::int where contract_id = $1", None, contract, days);

    private async Task JobAsync()
    {
        var store = new ContractStore(app.Services.GetRequiredService<Base.Data.DataSources>(), new AppAuditStore(TimeProvider.System), TimeProvider.System, Microsoft.Extensions.Logging.Abstractions.NullLogger<ContractStore>.Instance, app.Days(TimeProvider.System));
        await store.DetectPriceChangesAsync(None);
    }

    [Fact]
    public void The_amount_and_the_account_of_a_day_are_those_of_the_last_change_up_to_it()
    {
        var (old, other) = (Guid.NewGuid(), Guid.NewGuid());
        ChangeAhead[] ahead = [new(Guid.NewGuid(), Guid.Empty, D("2027-06-01"), 700m, null), new(Guid.NewGuid(), Guid.Empty, D("2027-03-01"), 650m, null), new(Guid.NewGuid(), Guid.Empty, D("2027-04-01"), null, other)];
        (decimal, Guid?) On(string day) => ChangesAhead.On(600m, old, ahead, D(day));

        Assert.Equal((600m, old), On("2027-02-28"));        // the day before
        Assert.Equal((650m, old), On("2027-03-01"));        // on the day
        Assert.Equal((650m, other), On("2027-04-01"));      // the account changes, the amount stays
        Assert.Equal((650m, other), On("2027-05-31"));
        Assert.Equal((700m, other), On("2027-06-01"));
        Assert.Equal((600m, (Guid?)null), ChangesAhead.On(600m, null, [], D("2030-01-01")));
    }

    [Fact]
    public async Task A_change_ahead_counts_from_its_day_in_the_list_of_what_is_coming_and_the_fixed_costs_and_the_year_stays_the_one_of_today()
    {
        FinanceApp.SkipIfMissing();
        var p = await PersonAsync();
        var (account, next) = (await p.AccountAsync(), await p.AccountAsync("Haushaltskonto"));
        var rent = await ContractAsync(p, "Miete Beispiel", 600m, First, account: account);
        await p.BookingAsync(account, First.ToString("yyyy-MM-dd"), -600m, "Miete Beispiel");

        Assert.Null(await ChangeAsync(p, rent, 650m, First.AddMonths(2)));
        Assert.Null(await ChangeAsync(p, rent, null, First.AddMonths(3), next));

        var row = (await OneAsync(p, rent)).Contract;
        Assert.Equal(("600", "7200"), (row.Amount, row.PerYear));
        Assert.Equal([(First.AddMonths(2), "650", (Guid?)null), (First.AddMonths(3), null, next)], await ComingAsync(p, rent));
        var coming = (await RunAsync<ReadAhead, AheadQuery, AheadPage>(p, new(Limit: 200))).Value.Items.Where(i => i.RefId == rent && i.Day > First && i.Day <= First.AddMonths(3)).Select(i => (i.Day, i.Amount, i.AccountId)).ToArray();
        Assert.Equal([(First.AddMonths(1), "-600", account), (First.AddMonths(2), "-650", account), (First.AddMonths(3), "-650", next)], coming);
        var costs = Assert.Single((await ViewAsync(p)).FixedCosts);
        Assert.Equal(["600", "650", "650"], costs.Ahead.Take(3).Select(m => m.Amount));
        Assert.Equal("7200", costs.PerYear);
    }

    [Fact]
    public async Task A_change_ahead_can_be_edited_and_taken_out_and_what_changes_nothing_is_not_kept()
    {
        FinanceApp.SkipIfMissing();
        var p = await PersonAsync();
        var rent = await ContractAsync(p, "Miete Beispiel", 600m, First);

        Assert.Null(await ChangeAsync(p, rent, 650m, First.AddMonths(2)));
        Assert.Null(await ChangeAsync(p, rent, 660m, First.AddMonths(2)));                      // the same day again takes the place of the first
        Assert.Equal([(First.AddMonths(2), "660", (Guid?)null)], await ComingAsync(p, rent));
        var id = (await OneAsync(p, rent)).Contract.Ahead[0].Id;
        Assert.Null(await ChangeAsync(p, rent, 670m, First.AddMonths(4), replaces: id));        // another day and another amount: still one
        Assert.Equal([(First.AddMonths(4), "670", (Guid?)null)], await ComingAsync(p, rent));
        Assert.Equal(id, (await OneAsync(p, rent)).Contract.Ahead[0].Id);
        Assert.True((await RunAsync<RemoveContractChange, ById, None>(p, new(id))).Ok);
        Assert.Empty(await ComingAsync(p, rent));
        Assert.Equal(ErrorKind.NotFound, (await RunAsync<RemoveContractChange, ById, None>(p, new(id))).Error!.Kind);
        Assert.Null(await ChangeAsync(p, rent, 600m, First.AddMonths(2)));                      // the amount it has anyway
        Assert.Empty(await ComingAsync(p, rent));

        // up to ten years ahead and not a day more, and not after the end of the contract
        Assert.Null(await ChangeAsync(p, rent, 900m, Today.AddYears(10)));
        Assert.Equal("plan.date_range", await ChangeAsync(p, rent, 900m, Today.AddYears(10).AddDays(1)));
        var ending = await ContractAsync(p, "Garage Beispiel", 40m, First, ends: Today.AddDays(60));
        Assert.Null(await ChangeAsync(p, ending, 45m, Today.AddDays(60)));
        Assert.Equal("contract.change_after_end", await ChangeAsync(p, ending, 45m, Today.AddDays(61)));
        Assert.Contains("Da ist der Vertrag schon zu Ende.", (await PostAsync(p, $"/contracts/{ending}/change", ("amount", "45"), ("from", Today.AddDays(61).ToString("yyyy-MM-dd")))).Html);
    }

    [Fact]
    public async Task The_daily_job_makes_the_change_on_its_day_once_and_it_can_be_taken_back()
    {
        FinanceApp.SkipIfMissing();
        var p = await PersonAsync();
        var next = await p.AccountAsync("Haushaltskonto");
        var rent = await ContractAsync(p, "Miete Beispiel", 600m, First);
        Assert.Null(await ChangeAsync(p, rent, 650m, Today.AddDays(9), next));

        await DaysPassAsync(rent, 8);                                                            // the day before
        await JobAsync();
        Assert.Equal("600", (await OneAsync(p, rent)).Contract.Amount);
        await DaysPassAsync(rent, 1);
        await JobAsync();
        await JobAsync();

        var now = await OneAsync(p, rent);
        Assert.Equal(("650", next, "7800"), (now.Contract.Amount, now.Contract.AccountId, now.Contract.PerYear));
        Assert.Empty(now.Contract.Ahead);
        var line = Assert.Single(now.Changes);
        Assert.Equal(("change", Today, "600", "650", true), (line.Kind, line.Day, line.OldAmount, line.NewAmount, line.CanUndo));
        Assert.Equal(("600", "650"), (Assert.Single(now.History).OldAmount, now.History[0].NewAmount));

        Assert.True((await RunAsync<UndoContractChange, ById, None>(p, new(line.Id))).Ok);
        await JobAsync();
        Assert.Equal("600", (await OneAsync(p, rent)).Contract.Amount);                      // taken back stays taken back
    }

    [Fact]
    public async Task A_payment_with_the_amount_that_is_noted_already_is_no_new_price()
    {
        FinanceApp.SkipIfMissing();
        var p = await PersonAsync();
        var account = await p.AccountAsync();
        var (known, unknown) = (await PaidAsync(p, account, "Miete Beispiel", 600m, 3, 2), await PaidAsync(p, account, "Garage Beispiel", 40m, 3, 2));
        Assert.Null(await ChangeAsync(p, known, 650m, Today.AddDays(5)));
        foreach (var (contract, name, amount) in new[] { (known, "Miete Beispiel", 650m), (unknown, "Garage Beispiel", 45m) })
            await p.DoneAsync(p.Put($"/api/bookings/{await p.BookingAsync(account, Today.AddDays(-1).ToString("yyyy-MM-dd"), -amount, name)}/contract", new { contractId = contract }));

        await JobAsync();

        Assert.Null((await OneAsync(p, known)).PriceChange);
        Assert.Equal("45", (await OneAsync(p, unknown)).PriceChange?.NewAmount);
    }

    [Fact]
    public async Task A_merge_keeps_the_changes_of_the_contract_that_was_paid_last_its_way_back_brings_all_and_a_deleted_contract_takes_its_own_along()
    {
        FinanceApp.SkipIfMissing();
        var p = await PersonAsync();
        var account = await p.AccountAsync();
        var old = await PaidAsync(p, account, "Kinowelt Beispiel", 7.99m, 8, 7, 6);
        var last = await PaidAsync(p, account, "Kinowelt Beispiel", 9.99m, 3, 2, 1);
        Assert.Null(await ChangeAsync(p, old, 8.99m, First.AddMonths(4)));
        Assert.Null(await ChangeAsync(p, last, 11.99m, First.AddMonths(2)));

        var merged = await RunAsync<MergeContracts, MergeRequest, MergePreview>(p, new(old, [last], false));
        Assert.True(merged.Ok, merged.Error?.Code);
        Assert.Equal([(First.AddMonths(2), "11.99", (Guid?)null)], await ComingAsync(p, old));

        Assert.True((await RunAsync<UndoContractChange, ById, None>(p, new(merged.Value.MergeId!.Value))).Ok);
        Assert.Equal([(First.AddMonths(4), "8.99", (Guid?)null)], await ComingAsync(p, old));
        Assert.Equal([(First.AddMonths(2), "11.99", (Guid?)null)], await ComingAsync(p, last));

        await p.DoneAsync(p.Delete($"/api/contracts/{old}"));
        Assert.Equal(1L, await app.Db.ScalarAsync<long>("select count(*) from contract_changes_ahead where user_id = $1", None, p.Id));
    }

    [Fact]
    public async Task A_change_ahead_is_only_its_owner_s()
    {
        FinanceApp.SkipIfMissing();
        var (p, ben) = (await PersonAsync(), await PersonAsync());
        var rent = await ContractAsync(p, "Miete Beispiel", 600m, First);
        Assert.Null(await ChangeAsync(p, rent, 650m, First.AddMonths(2)));
        var (id, own) = ((await OneAsync(p, rent)).Contract.Ahead[0].Id, await ContractAsync(ben, "Miete Beispiel", 500m, First));

        Assert.Equal("not_found", await ChangeAsync(ben, rent, 1m, First.AddMonths(2)));
        Assert.Equal("not_found", await ChangeAsync(ben, own, 510m, First.AddMonths(2), replaces: id));
        Assert.Equal("not_found", await ChangeAsync(ben, own, null, First.AddMonths(2), await p.AccountAsync()));      // an account of somebody else
        Assert.Equal(ErrorKind.NotFound, (await RunAsync<RemoveContractChange, ById, None>(ben, new(id))).Error!.Kind);
        Assert.Equal([(First.AddMonths(2), "650", (Guid?)null)], await ComingAsync(p, rent));
        Assert.Empty(await ComingAsync(ben, own));
    }
}
