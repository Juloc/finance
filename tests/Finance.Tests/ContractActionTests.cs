using System.Text.Json;
using Base.Core;
using Base.Data;
using Base.Service;
using Finance.Contracts;
using Finance.Services;
using Microsoft.Extensions.DependencyInjection;

namespace Finance.Tests;

/// <summary>
/// The extra answers to a proposal and the change of a contract: "ended" (not in the forecast, under Ended), "same as" an existing contract (new amount and account, a price change in its history, the payments linked, the proposal gone),
/// the names read cleanly, and the order of the contracts to choose from. Invented data only (SEC-06).
/// </summary>
public class ContractActionTests(FinanceApp app) : IClassFixture<FinanceApp>
{
    private static readonly CancellationToken None = CancellationToken.None;
    private static readonly DateOnly Today = DateOnly.FromDateTime(DateTime.Now);

    private static string Ago(int days) => Today.AddDays(-days).ToString("yyyy-MM-dd");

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

    private async Task<ProposalDto[]> ProposalsAsync(Person p) =>
        [.. (await RunAsync<ReadContracts, ContractsQuery, ContractsView>(p, new ContractsQuery())).Value.Proposals];

    private async Task<ContractsView> ViewAsync(Person p) => (await RunAsync<ReadContracts, ContractsQuery, ContractsView>(p, new ContractsQuery())).Value;

    private static ProposalRequest Request(ProposalDto d) => new(d.ProviderKey, d.Currency, d.Direction, d.Cycle, d.Interval, decimal.Parse(d.Amount, System.Globalization.CultureInfo.InvariantCulture));

    private async Task<(Person Person, Guid Account)> StreamingAsync(string counterparty, decimal amount, Guid? account = null)
    {
        var p = await PersonAsync();
        var a = account ?? await p.AccountAsync();
        foreach (var ago in new[] { 95, 65, 34, 4 }) await p.BookingAsync(a, Ago(ago), -amount, counterparty);
        return (p, a);
    }

    [Fact]
    public async Task A_proposal_added_as_ended_is_a_contract_under_Ended_that_ends_on_its_last_payment_and_the_proposal_is_gone()
    {
        FinanceApp.SkipIfMissing();
        var (p, _) = await StreamingAsync("STREAMING BEISPIEL", 9.99m);
        var proposal = (await ProposalsAsync(p)).Single();
        Assert.Equal("Streaming Beispiel", proposal.Name);                                  // read cleanly, not ALL CAPS

        var made = await RunAsync<AcceptProposalEnded, ProposalEnded, Guid>(p, new ProposalEnded(Request(proposal), null));
        Assert.True(made.Ok, made.Error?.Code);

        var view = await ViewAsync(p);
        var row = Assert.Single(view.Items);
        Assert.Equal((true, Today.AddDays(-4), "Streaming Beispiel", 4L), (row.Ended, row.EndsOn, row.Name, row.Payments));
        Assert.Null(row.NextDay);
        Assert.Empty(view.Proposals);
        Assert.Equal([made.Value], (await RunAsync<ReadContracts, ContractsQuery, ContractsView>(p, new ContractsQuery("ended"))).Value.Items.Select(i => i.Id));
        Assert.Empty((await RunAsync<ReadContracts, ContractsQuery, ContractsView>(p, new ContractsQuery("active"))).Value.Items);
        // not in the forecast: an ended contract expects nothing
        Assert.Equal(0L, (await app.Db.QueryAsync("select count(*) from contracts where user_id = $1 and is_active and (ends_on is null or ends_on >= $2)", r => r.GetInt64(0), None, p.Id, Today)).Single());
    }

    [Fact]
    public async Task A_proposal_added_as_ended_on_a_day_ends_there_and_a_future_day_is_refused()
    {
        FinanceApp.SkipIfMissing();
        var (p, _) = await StreamingAsync("FERNSEHEN BEISPIEL", 12m);
        var proposal = (await ProposalsAsync(p)).Single();
        Assert.False((await RunAsync<AcceptProposalEnded, ProposalEnded, Guid>(p, new ProposalEnded(Request(proposal), Today.AddDays(30)))).Ok);
        var made = await RunAsync<AcceptProposalEnded, ProposalEnded, Guid>(p, new ProposalEnded(Request(proposal), Today.AddDays(-2)));
        Assert.True(made.Ok, made.Error?.Code);
        Assert.Equal(Today.AddDays(-2), (await ViewAsync(p)).Items.Single().EndsOn);
    }

    [Fact]
    public async Task A_proposal_that_belongs_to_a_contract_changes_its_amount_and_account_records_the_price_change_links_the_payments_and_is_gone()
    {
        FinanceApp.SkipIfMissing();
        var p = await PersonAsync();
        var oldAccount = await p.AccountAsync("Altes Konto Beispiel");
        var newAccount = await p.AccountAsync("Neues Konto Beispiel");
        foreach (var ago in new[] { 95, 65, 34, 4 }) await p.BookingAsync(newAccount, Ago(ago), -14.99m, "STREAMING BEISPIEL");
        var old = await RunAsync<CreateContract, ContractRequest, Guid>(p, new ContractRequest("expense", "Streaming Alt", 9.99m, "EUR", "monthly", 1, Today.AddDays(-400), Today.AddDays(-100), oldAccount, null, true, true, null, null, null, null, null, null, null, null, null, null, "STREAMING ALT"));
        Assert.True(old.Ok, old.Error?.Code);
        var proposal = (await ProposalsAsync(p)).Single();
        Assert.Equal("14.99", proposal.Amount);

        var done = await RunAsync<AttachProposal, ProposalAttach, Guid>(p, new ProposalAttach(Request(proposal), old.Value));
        Assert.True(done.Ok, done.Error?.Code);
        Assert.Equal(old.Value, done.Value);

        var detail = (await RunAsync<ReadContract, ById, ContractDetail>(p, new ById(old.Value))).Value;
        Assert.Equal(("14.99", newAccount, 4L), (detail.Contract.Amount, detail.Contract.AccountId ?? Guid.Empty, detail.Contract.Payments));
        Assert.Null(detail.Contract.EndsOn);                                                // it goes on: the payments show it
        var change = Assert.Single(detail.History);
        Assert.Equal(("9.99", "14.99", Today.AddDays(-95)), (change.OldAmount, change.NewAmount, change.DetectedOn));
        Assert.Equal(50.05m, change.Percent);
        Assert.Equal(4L, (await app.Db.QueryAsync("select count(*) from bookings where user_id = $1 and contract_id = $2 and contract_source = 'manual'", r => r.GetInt64(0), None, p.Id, old.Value)).Single());
        Assert.Empty((await ViewAsync(p)).Proposals);
        Assert.Single((await ViewAsync(p)).Items);
        Assert.Equal(1L, (await app.Db.QueryAsync("select count(*) from contract_price_changes where user_id = $1 and status = 'confirmed'", r => r.GetInt64(0), None, p.Id)).Single());
    }

    [Fact]
    public async Task A_proposal_is_refused_by_a_contract_of_another_direction_or_currency_and_by_a_stranger_s_contract()
    {
        FinanceApp.SkipIfMissing();
        var (p, _) = await StreamingAsync("ZEITUNG BEISPIEL", 4.5m);
        var proposal = (await ProposalsAsync(p)).Single();
        var income = await RunAsync<CreateContract, ContractRequest, Guid>(p, new ContractRequest("income", "Lohn Beispiel", 100m, "EUR", "monthly", 1, Today.AddDays(-10), null, null, null, true, true, null, null, null, null, null, null, null, null, null, null));
        var refused = await RunAsync<AttachProposal, ProposalAttach, Guid>(p, new ProposalAttach(Request(proposal), income.Value));
        Assert.Equal("contract.attach_mismatch", refused.Error?.Code);
        var other = await PersonAsync();
        var foreign = await RunAsync<CreateContract, ContractRequest, Guid>(other, new ContractRequest("expense", "Fremd", 5m, "EUR", "monthly", 1, Today.AddDays(-10), null, null, null, true, true, null, null, null, null, null, null, null, null, null, null));
        Assert.Equal(404, (await RunAsync<AttachProposal, ProposalAttach, Guid>(p, new ProposalAttach(Request(proposal), foreign.Value))).Error?.Status);
        Assert.Single(await ProposalsAsync(p));                                              // nothing happened
    }

    [Fact]
    public async Task A_contract_changed_from_a_day_keeps_the_old_and_the_new_amount_in_its_history()
    {
        FinanceApp.SkipIfMissing();
        var p = await PersonAsync();
        var made = await RunAsync<CreateContract, ContractRequest, Guid>(p, new ContractRequest("expense", "Strom Beispiel", 50m, "EUR", "monthly", 1, Today.AddDays(-100), null, null, null, true, true, null, null, null, null, null, null, null, null, null, null));
        var changed = await RunAsync<ChangeContractFrom, ContractChangeFrom, None>(p, new ContractChangeFrom(made.Value, 60m, null, Today.AddDays(-3)));
        Assert.True(changed.Ok, changed.Error?.Code);
        var detail = (await RunAsync<ReadContract, ById, ContractDetail>(p, new ById(made.Value))).Value;
        Assert.Equal(60m, decimal.Parse(detail.Contract.Amount, System.Globalization.CultureInfo.InvariantCulture));
        Assert.Equal((50m, 60m, Today.AddDays(-3), 20m), (decimal.Parse(detail.History[0].OldAmount, System.Globalization.CultureInfo.InvariantCulture), decimal.Parse(detail.History[0].NewAmount, System.Globalization.CultureInfo.InvariantCulture), detail.History[0].DetectedOn, detail.History[0].Percent));
        Assert.False((await RunAsync<ChangeContractFrom, ContractChangeFrom, None>(p, new ContractChangeFrom(made.Value, null, null, null))).Ok);   // nothing to change
        Assert.False((await RunAsync<ChangeContractFrom, ContractChangeFrom, None>(p, new ContractChangeFrom(made.Value, 70m, null, Today.AddYears(10).AddDays(1)))).Ok);   // too far ahead
    }

    [Theory]
    [InlineData("NETFLIX.COM", "Netflix.com")]
    [InlineData("VISA KAUFLAND STADT XY", "Kaufland Stadt XY")]      // a short word stays upper case (AG, KG), as Display has it
    [InlineData("ZEITUNG BEISPIEL", "Zeitung Beispiel")]
    public void Names_of_proposals_read_cleanly(string bank, string shown) => Assert.Equal(shown, ContractStore.Present(new ContractProposal("KEY", bank, "expense", "EUR", "monthly", 1, 9.99m, 0.9m, 4, Today, Today, Today, null, null)).Name);

    [Fact]
    public void The_contracts_to_choose_from_start_with_the_same_direction_and_the_similar_name_and_leave_out_other_currencies()
    {
        ContractRow Row(string name, string direction, string currency, bool ended = false) => new(Guid.NewGuid(), direction, name, "9.99", currency, "monthly", 1, Today, null, null, null, true, true, false, null, null, null, false, "none", null, null, "", "", "", null, "9.99", "119.88", null, null, 0, null, null, ended, name);
        var rows = new[] { Row("Alpha Beispiel", "expense", "EUR"), Row("Lohn Beispiel", "income", "EUR"), Row("Streaming Beispiel Plus", "expense", "EUR"), Row("Zeitung", "expense", "USD"), Row("Streaming Alt", "expense", "EUR", ended: true) };
        var ranked = ContractChoice.Rank(rows, "STREAMING BEISPIEL", "expense", "EUR").Select(r => r.Name).ToArray();
        Assert.Equal(["Streaming Beispiel Plus", "Alpha Beispiel", "Streaming Alt", "Lohn Beispiel"], ranked);
    }
}
