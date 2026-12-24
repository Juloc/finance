using System.Globalization;
using Base.Core;
using Base.Data;
using Base.Service;
using Finance.Contracts;
using Finance.Services;
using Microsoft.Extensions.DependencyInjection;

namespace Finance.Tests;

/// <summary>
/// A proposal is gone once a contract covers its provider (whatever the amount, also through an alias from "Gehört zu"), "Anlegen" links the payments, "Gehört zu" adds the provider and can be taken back, and a monthly income
/// that moves its day or its amount is still found. Invented names and amounts only (SEC-06).
/// </summary>
public class ContractProposalFixTests(FinanceApp app) : IClassFixture<FinanceApp>
{
    private static readonly CancellationToken None = CancellationToken.None;
    private static readonly DateOnly Today = DateOnly.FromDateTime(DateTime.Now);
    private static readonly IReadOnlyCollection<(string, string, decimal)> NoDismissals = [];

    // ---- detection (pure)

    private static List<DetectionRow> Expense(string name, decimal amount, params int[] daysAgo) =>
        [.. daysAgo.Select(d => new DetectionRow(Guid.NewGuid(), Today.AddDays(-d), -amount, "EUR", name, null, Guid.Empty))];

    [Fact]
    public void A_provider_that_a_contract_covers_is_not_proposed_whatever_the_amount_but_another_provider_is()
    {
        var rows = Expense("Alpha Dienst", 4.99m, 95, 65, 34, 4);
        Assert.Single(ContractDetection.Find(rows, Today, NoDismissals, []));
        Assert.Empty(ContractDetection.Find(rows, Today, NoDismissals, [("ALPHA DIENST", "EUR", "expense", 2.99m)]));       // the contract's amount is another one
        Assert.Empty(ContractDetection.Find(rows, Today, NoDismissals, [("ALPHA DIENST", "EUR", "expense", 49m)]));
        Assert.Single(ContractDetection.Find(rows, Today, NoDismissals, [("BETA DIENST", "EUR", "expense", 4.99m)]));
        Assert.Single(ContractDetection.Find(rows, Today, NoDismissals, [("ALPHA DIENST", "USD", "expense", 4.99m)]));      // another currency does not cover it
    }

    [Fact]
    public void A_contract_that_has_ended_covers_its_provider_up_to_its_end_and_what_is_paid_after_it_is_found_again()
    {
        var rows = Expense("Alpha Dienst", 4.99m, 186, 155, 125, 95, 65, 34, 4);
        List<ContractProposal> Found(int endedDaysAgo) => ContractDetection.Find(rows, Today, NoDismissals, [], [("ALPHA DIENST", "EUR", "expense", 4.99m, Today.AddDays(-endedDaysAgo))]);

        var again = Assert.Single(Found(100));
        Assert.Equal((4, Today.AddDays(-95)), (again.Payments, again.FirstDay));      // only what came after the end
        Assert.Empty(Found(4));                                                       // nothing came after it
        Assert.Empty(Found(50));                                                      // two payments are no rhythm yet
    }

    private static DateOnly Pay(int monthsBack, int day)
    {
        var first = new DateOnly(Today.Year, Today.Month, 1).AddMonths(-monthsBack);
        return new DateOnly(first.Year, first.Month, Math.Min(day, DateTime.DaysInMonth(first.Year, first.Month)));
    }

    private static List<DetectionRow> Salary(params (int MonthsBack, int Day, decimal Amount)[] pays) =>
        [.. pays.Select(p => new DetectionRow(Guid.NewGuid(), Pay(p.MonthsBack, p.Day), p.Amount, "EUR", "Arbeitgeber Beispiel GmbH", null, Guid.Empty))];

    private static List<ContractProposal> Incomes(List<DetectionRow> rows) => [.. ContractDetection.Find(rows, Today, NoDismissals, []).Where(p => p.Direction == "income")];

    [Fact]
    public void A_steady_salary_is_a_monthly_income()
    {
        var found = Assert.Single(Incomes(Salary((6, 28, 3000m), (5, 28, 3000m), (4, 28, 3000m), (3, 28, 3000m), (2, 28, 3000m), (1, 28, 3000m))));
        Assert.Equal(("monthly", 1, 3000m, "ARBEITGEBER BEISPIEL"), (found.Cycle, found.Interval, found.Amount, found.ProviderKey));
    }

    [Fact]
    public void Income_spread_over_the_month_is_no_proposal_and_breaks_nothing()
    {
        // equal amounts on days far apart: no usual day keeps any of them near (the page broke on such a person's payments)
        Assert.Empty(Incomes(Salary((6, 1, 50m), (5, 9, 50m), (4, 17, 50m), (3, 25, 50m), (2, 5, 50m), (1, 13, 50m), (6, 21, 50m), (5, 29, 50m))));
        Assert.Empty(Incomes(Salary((6, 1, 0m), (5, 1, 0m), (4, 1, 0m))));                    // zero amounts have no median to compare with
    }

    [Fact]
    public void Two_salaries_in_months_that_follow_each_other_are_a_likely_income_never_a_sure_one()
    {
        var found = Assert.Single(Incomes(Salary((2, 28, 3000m), (1, 28, 3000m))));
        Assert.Equal(("monthly", 3000m, 2), (found.Cycle, found.Amount, found.Payments));
        Assert.True(found.Confidence < ContractDetection.Sure && found.Confidence >= ContractDetection.MinConfidence);
        Assert.Empty(Incomes(Salary((4, 28, 3000m), (2, 28, 3000m))));                        // a month between them: not yet a rhythm
        Assert.Empty(Incomes(Salary((4, 28, 3000m), (3, 28, 3000m))));                        // the second is long ago: a pay that stopped
        Assert.Empty(Incomes(Salary((2, 28, 3000m), (1, 28, 1500m))));                        // half the amount is no salary of the same size
        Assert.Empty(Incomes(Salary((1, 28, 3000m))));                                        // one payment is nothing
    }

    [Fact]
    public void A_salary_that_varies_by_ten_percent_is_found_with_the_median_amount()
    {
        var found = Assert.Single(Incomes(Salary((6, 28, 2700m), (5, 28, 3300m), (4, 28, 3000m), (3, 28, 3100m), (2, 28, 2900m), (1, 28, 3000m))));
        Assert.Equal(3000m, found.Amount);
        Assert.Equal(6, found.Payments);
    }

    [Fact]
    public void A_salary_whose_day_moves_between_the_25th_and_the_3rd_is_found()
    {
        // this month's pay is there once its day has come (a day to come is not read)
        var found = Assert.Single(Incomes(Salary((7, 25, 2800m), (6, 25, 2800m), (5, 25, 2800m), (3, 3, 2850m), (2, 3, 2800m), (1, 3, 2800m), (0, 3, 2800m))));
        Assert.Equal("monthly", found.Cycle);
        Assert.Equal(2800m, found.Amount);
    }

    [Fact]
    public void A_salary_paid_on_the_last_day_of_every_month_is_found_across_the_month_end()
    {
        Assert.Single(Incomes(Salary((6, 31, 3100m), (5, 30, 3100m), (4, 31, 3100m), (3, 28, 3100m), (2, 31, 3100m), (1, 30, 3100m))));
    }

    [Fact]
    public void Two_payments_a_month_from_the_same_payer_and_one_odd_bonus_do_not_hide_the_salary()
    {
        // the salary on the 25th and a second, similar payment a week later every month: the gaps (7, 23) fit no rhythm, one payment a month is read
        var twice = new List<(int, int, decimal)>();
        foreach (var m in new[] { 6, 5, 4, 3, 2, 1 }) { twice.Add((m, 25, 2500m)); twice.Add((m - 1, 2, 2450m)); }
        var found = Assert.Single(Incomes(Salary([.. twice.Where(t => t.Item1 >= 1)])));
        Assert.Equal("monthly", found.Cycle);
        // a bonus of twice the salary in one month is left out
        var withBonus = Incomes(Salary((6, 28, 3000m), (5, 28, 3000m), (4, 28, 3000m), (3, 28, 6000m), (2, 28, 3000m), (1, 28, 3000m)));
        Assert.Equal(3000m, Assert.Single(withBonus).Amount);
    }

    [Fact]
    public void Income_that_comes_at_any_day_or_with_any_amount_is_no_salary()
    {
        Assert.Empty(Incomes(Salary((6, 3, 3000m), (5, 21, 3000m), (4, 10, 3000m), (3, 27, 3000m), (2, 14, 3000m), (1, 6, 3000m))));      // the day is all over the month
        Assert.Empty(Incomes(Salary((6, 28, 1000m), (5, 28, 3000m), (4, 28, 500m), (3, 28, 7000m), (2, 28, 2000m), (1, 28, 90m))));       // the amount is all over the place
        Assert.Empty(Incomes(Salary((4, 28, 3000m), (2, 28, 3000m))));                                                                      // two payments are no rhythm
    }

    // ---- the sequence of the owner, through the store

    private async Task<Person> PersonAsync() => await app.NewPersonAsync("a" + Guid.NewGuid().ToString("N")[..8]);

    private async Task<Result<TOut>> RunAsync<TService, TIn, TOut>(Person p, TIn input) where TService : Service<TIn, TOut>
    {
        await using var request = app.Services.CreateAsyncScope();
        var sp = request.ServiceProvider;
        var scope = sp.GetRequiredService<RequestScope>();
        var read = await sp.GetRequiredService<ICallerReader>().ReadAsync(scope.Sql, p.Cookie[(p.Cookie.IndexOf('=') + 1)..], false, None);
        scope.UseCaller(read.Caller!);
        return await scope.Run(sp.GetRequiredService<TService>(), input, None);
    }

    private async Task<ContractsView> ViewAsync(Person p) => (await RunAsync<ReadContracts, ContractsQuery, ContractsView>(p, new ContractsQuery())).Value;

    private static ProposalRequest Request(ProposalDto d) => new(d.ProviderKey, d.Currency, d.Direction, d.Cycle, d.Interval, decimal.Parse(d.Amount, CultureInfo.InvariantCulture));

    private static string Ago(int days) => Today.AddDays(-days).ToString("yyyy-MM-dd");

    private async Task<long> CountAsync(Person p, string sql, params object?[] args) => (await app.Db.QueryAsync(sql, r => r.GetInt64(0), None, [p.Id, .. args])).Single();

    [Fact]
    public async Task Anlegen_then_Gehoert_zu_then_Rueckgaengig_leaves_no_stale_proposal_and_brings_the_right_one_back()
    {
        FinanceApp.SkipIfMissing();
        var p = await PersonAsync();
        var account = await p.AccountAsync("Konto Beispiel");
        foreach (var ago in new[] { 95, 65, 34, 4 }) await p.BookingAsync(account, Ago(ago), -2.99m, "ALPHA DIENST");
        foreach (var ago in new[] { 93, 63, 32, 2 }) await p.BookingAsync(account, Ago(ago), -4.99m, "BETA ANBIETER");
        var proposals = (await ViewAsync(p)).Proposals;
        Assert.Equal(["ALPHA DIENST", "BETA ANBIETER"], proposals.Select(x => x.ProviderKey).Order());

        // Anlegen on A: the contract is there, A's payments link to it, A is gone, B stays
        var a = proposals.Single(x => x.ProviderKey == "ALPHA DIENST");
        var made = await RunAsync<AcceptProposal, ProposalRequest, Guid>(p, Request(a));
        Assert.True(made.Ok, made.Error?.Code);
        Assert.Equal(4L, await CountAsync(p, "select count(*) from bookings where user_id = $1 and contract_id = $2", made.Value));
        Assert.Equal(["BETA ANBIETER"], (await ViewAsync(p)).Proposals.Select(x => x.ProviderKey));

        // Gehört zu on B, picking contract A: the amount changes, B's key is an alias, B's payments link, both proposals are gone
        var b = (await ViewAsync(p)).Proposals.Single();
        var attached = await RunAsync<AttachProposal, ProposalAttach, Guid>(p, new ProposalAttach(Request(b), made.Value));
        Assert.True(attached.Ok, attached.Error?.Code);
        Assert.Empty((await ViewAsync(p)).Proposals);
        var detail = (await RunAsync<ReadContract, ById, ContractDetail>(p, new ById(made.Value))).Value;
        Assert.Equal("4.99", detail.Contract.Amount);
        Assert.Equal(4L, await CountAsync(p, "select count(*) from bookings where user_id = $1 and contract_id = $2 and contract_source = 'manual'", made.Value));        // the payments of B; the contract is 4.99 now, A's older 2.99 no longer match it
        Assert.Equal(1L, await CountAsync(p, "select count(*) from contract_aliases where user_id = $1 and provider_key = 'BETA ANBIETER'"));
        var change = Assert.Single(detail.Changes);
        Assert.Equal(("attach", "BETA ANBIETER", 4, true), (change.Kind, change.AliasKey, change.Payments, change.CanUndo));

        // a later payment of B links to the contract through the alias
        await p.BookingAsync(account, Ago(0), -4.99m, "BETA ANBIETER");
        Assert.Equal(5L, await CountAsync(p, "select count(*) from bookings where user_id = $1 and contract_id = $2", made.Value));
        Assert.Empty((await ViewAsync(p)).Proposals);

        // a contract whose amount changed by hand does not bring its own proposal back
        var changed = await RunAsync<ChangeContractFrom, ContractChangeFrom, None>(p, new ContractChangeFrom(made.Value, 19.99m, null, Today.AddDays(-1)));
        Assert.True(changed.Ok, changed.Error?.Code);
        Assert.Empty((await ViewAsync(p)).Proposals);
        var undoChange = (await RunAsync<ReadContract, ById, ContractDetail>(p, new ById(made.Value))).Value.Changes.First();
        Assert.Equal(("change", true), (undoChange.Kind, undoChange.CanUndo));
        Assert.True((await RunAsync<UndoContractChange, ById, None>(p, new ById(undoChange.Id))).Ok);
        Assert.Equal("4.99", (await RunAsync<ReadContract, ById, ContractDetail>(p, new ById(made.Value))).Value.Contract.Amount);

        // Rückgängig on the attach: the old amount is back, only the linked payments are unlinked, the alias is gone, the audit says so, and B's proposal returns by itself
        var attach = (await RunAsync<ReadContract, ById, ContractDetail>(p, new ById(made.Value))).Value.Changes.First(c => c.Kind == "attach");
        Assert.True(attach.CanUndo);
        var undone = await RunAsync<UndoContractChange, ById, None>(p, new ById(attach.Id));
        Assert.True(undone.Ok, undone.Error?.Code);
        Assert.Equal("2.99", (await RunAsync<ReadContract, ById, ContractDetail>(p, new ById(made.Value))).Value.Contract.Amount);
        Assert.Equal(4L, await CountAsync(p, "select count(*) from bookings where user_id = $1 and contract_id = $2", made.Value));
        Assert.Equal(0L, await CountAsync(p, "select count(*) from contract_aliases where user_id = $1"));
        Assert.Equal(2L, await CountAsync(p, "select count(*) from app_audit where user_id = $1 and action = 'contract.change_undone'"));
        Assert.Equal(["BETA ANBIETER"], (await ViewAsync(p)).Proposals.Select(x => x.ProviderKey));
        Assert.Equal(("contract.undo_done"), (await RunAsync<UndoContractChange, ById, None>(p, new ById(attach.Id))).Error?.Code);
    }

    [Fact]
    public async Task Only_the_newest_change_can_be_undone_and_a_stranger_s_change_is_not_found()
    {
        FinanceApp.SkipIfMissing();
        var p = await PersonAsync();
        var account = await p.AccountAsync("Konto Beispiel");
        foreach (var ago in new[] { 95, 65, 34, 4 }) await p.BookingAsync(account, Ago(ago), -2.99m, "GAMMA DIENST");
        var made = await RunAsync<AcceptProposal, ProposalRequest, Guid>(p, Request((await ViewAsync(p)).Proposals.Single()));
        Assert.True((await RunAsync<ChangeContractFrom, ContractChangeFrom, None>(p, new ContractChangeFrom(made.Value, 5m, null, Today.AddDays(-2)))).Ok);
        Assert.True((await RunAsync<ChangeContractFrom, ContractChangeFrom, None>(p, new ContractChangeFrom(made.Value, 6m, null, Today.AddDays(-1)))).Ok);
        var changes = (await RunAsync<ReadContract, ById, ContractDetail>(p, new ById(made.Value))).Value.Changes;
        Assert.Equal([true, false], changes.Select(c => c.CanUndo));
        Assert.Equal("contract.undo_not_latest", (await RunAsync<UndoContractChange, ById, None>(p, new ById(changes[1].Id))).Error?.Code);
        var other = await PersonAsync();
        Assert.Equal(404, (await RunAsync<UndoContractChange, ById, None>(other, new ById(changes[0].Id))).Error?.Status);
    }

    [Fact]
    public async Task A_provider_paid_again_after_its_contract_ended_is_proposed_with_the_later_payments_only()
    {
        FinanceApp.SkipIfMissing();
        var p = await PersonAsync();
        var account = await p.AccountAsync("Konto Beispiel");
        foreach (var ago in new[] { 186, 155, 125 }) await p.BookingAsync(account, Ago(ago), -6m, "EPSILON DIENST");
        await p.OkAsync(p.Post("/api/contracts", new { name = "Epsilon Dienst", amount = 6m, currency = "EUR", cycle = "monthly", anchorOn = Ago(186), endsOn = Ago(100) }));
        Assert.Empty((await ViewAsync(p)).Proposals);

        foreach (var ago in new[] { 65, 34, 4 }) await p.BookingAsync(account, Ago(ago), -6m, "EPSILON DIENST");

        var proposal = (await ViewAsync(p)).Proposals.Single();
        Assert.Equal(3, proposal.Payments);
        Assert.Equal(3, (await RunAsync<ReadProposalPayments, ProposalRequest, IReadOnlyList<ProposalPayment>>(p, Request(proposal))).Value.Count);
    }

    [Fact]
    public async Task The_payments_of_a_proposal_are_listed_for_its_page()
    {
        FinanceApp.SkipIfMissing();
        var p = await PersonAsync();
        var account = await p.AccountAsync("Konto Beispiel");
        foreach (var ago in new[] { 95, 65, 34, 4 }) await p.BookingAsync(account, Ago(ago), -7.5m, "DELTA DIENST");
        await p.BookingAsync(account, Ago(10), -7.5m, "ANDERER LADEN");
        var proposal = (await ViewAsync(p)).Proposals.Single();
        var list = await RunAsync<ReadProposalPayments, ProposalRequest, IReadOnlyList<ProposalPayment>>(p, Request(proposal));
        Assert.True(list.Ok, list.Error?.Code);
        Assert.Equal(4, list.Value.Count);
        Assert.Equal(Today.AddDays(-4), list.Value[0].Day);
        Assert.All(list.Value, b => Assert.Equal(("Konto Beispiel", -7.5m), (b.Account, b.Amount)));
    }
}
