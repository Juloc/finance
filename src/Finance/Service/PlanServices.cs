using Finance.Accounts;
using Base.Core;
using Base.Service;
using Finance.Bookings;
using Finance.Budgets;
using Finance.Contracts;
using Finance.Expected;
using Finance.Forecast;
using Finance.Logic;
using Finance.Shares;

namespace Finance.Services;

// Planung (M5): budgets, contracts, the expected future and the forecast. Every read is one call on the request's connection and costs as few trips as the work allows (a trip is a batch); every write is
// one call in one transaction. The stores underneath (Budgets/, Contracts/, Expected/, Forecast/) are logic: they take the call's connection or transaction and own no connection.

public sealed record BudgetsQuery(DateOnly? At = null)
{
    /// <summary>The page asks for the signs and the last periods too; a tool's answer has none of it.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public bool ForPage { get; init; }
}
public sealed record BudgetQuery(Guid Id, DateOnly? At = null)
{
    [System.Text.Json.Serialization.JsonIgnore]
    public bool ForPage { get; init; }
}
public sealed record BudgetRowsQuery(Guid Id, DateOnly? At = null, int? Limit = null, string? Cursor = null);
public sealed record BudgetChange(Guid Id, BudgetRequest Fields);
/// <summary>
/// What Verträge shows. <see cref="State"/>: active, ended, income or cancelled. Several accounts, categories (a main one with those under it) or rhythms are divided by commas; a rhythm is <c>monthly</c> or, with its interval,
/// <c>monthly:3</c>. <see cref="Group"/>: due, category, account, cycle, amount or year.
/// </summary>
public sealed record ContractsQuery(string? State = null, string? Q = null, string? AccountIds = null, string? CategoryIds = null, string? Cycles = null, string? Group = null);
/// <summary>"Gekündigt": the last day of the contract, in the past too (none is the day the contract's page proposes), the day it was cancelled when it is known, and the contract's note (none leaves it as it is).</summary>
public sealed record ContractCancel(Guid Id, DateOnly? EndsOn = null, DateOnly? CancelledOn = null, string? Note = null);
public sealed record ContractChange(Guid Id, ContractRequest Fields);
public sealed record PriceChangeAnswer(Guid Id, bool Confirm);
public sealed record BookingContractChange(Guid Id, BookingContractRequest Fields);
public sealed record AheadQuery(DateOnly? From = null, Guid? AccountId = null, string? Q = null, string? Direction = null, string? CategoryIds = null, Guid? ContractId = null, int? Limit = null, string? Cursor = null);

/// <summary>The budgets of the person with the status of the period that holds the asked day, and the budgets other people shared with them. Two trips.</summary>
[GuestMay(SharedAction.Read)]
[Tool(Main = true)]
public sealed class ReadBudgets(BudgetStore budgets, SharedPlanning shared, ToolReach reach, TimeProvider time) : Service<BudgetsQuery, BudgetsView>
{
    public override ServiceInfo Info => new(Op.Read, FinanzenHost.Perm.Read) { ForeignText = true };

    protected override Error? Validate(BudgetsQuery input) => BudgetInput.At(input.At, DateOnly.FromDateTime(time.GetLocalNow().DateTime));

    protected override async ValueTask<Result<BudgetsView>> Run(Call<BudgetsQuery> c) => await budgets.ViewAsync(c.Sql, shared, c.UserId, c.In.At, c.Ct, await reach.HiddenOwnersAsync(c.Caller, c.Ct), c.In.ForPage);
}

/// <summary>One budget with its figures and the spends of its last periods. Two trips; another person's budget is "not found".</summary>
[Tool]
public sealed class ReadBudget(BudgetStore budgets, TimeProvider time) : Service<BudgetQuery, BudgetRow>
{
    public override ServiceInfo Info => new(Op.Read, FinanzenHost.Perm.Read);

    protected override Error? Validate(BudgetQuery input) => BudgetInput.At(input.At, DateOnly.FromDateTime(time.GetLocalNow().DateTime));

    protected override async ValueTask<Result<BudgetRow>> Run(Call<BudgetQuery> c) =>
        await budgets.GetAsync(c.Sql, c.UserId, c.In.Id, c.In.At, c.Ct) is { } row ? row : Error.NotFound();
}

/// <summary>One budget for its page: the figures, the spends of the last periods and the names of what it counts. Two trips; another person's budget is "not found".</summary>
[Tool]
public sealed class ReadBudgetDetail(BudgetStore budgets, TimeProvider time) : Service<BudgetQuery, BudgetDetail>
{
    public override ServiceInfo Info => new(Op.Read, FinanzenHost.Perm.Read) { ForeignText = true };

    protected override Error? Validate(BudgetQuery input) => BudgetInput.At(input.At, DateOnly.FromDateTime(time.GetLocalNow().DateTime));

    protected override async ValueTask<Result<BudgetDetail>> Run(Call<BudgetQuery> c) =>
        await budgets.DetailAsync(c.Sql, c.UserId, c.In.Id, c.In.At, true, c.Ct, c.In.ForPage) is { } detail ? detail : Error.NotFound();
}

public sealed record BudgetScopeQuery(Guid Id, string Kind);

/// <summary>The rows of one kind a budget could count, with what it counts now (the page of its scope). One trip. A kind that is none of the four is "not found": it is an address, not a field of a form.</summary>
[Tool]
public sealed class ReadBudgetScope(BudgetStore budgets) : Service<BudgetScopeQuery, BudgetScopeChoices>
{
    public override ServiceInfo Info => new(Op.Read, FinanzenHost.Perm.Read) { ForeignText = true };

    protected override async ValueTask<Result<BudgetScopeChoices>> Run(Call<BudgetScopeQuery> c) =>
        await budgets.ScopeChoicesAsync(c.Sql, c.UserId, c.In.Id, c.In.Kind, c.Ct) is { } choices ? choices : Error.NotFound();
}

/// <summary>The bookings a budget counts in the period that holds the asked day, newest first, a page of them by cursor (LIST-01).</summary>
[Tool]
public sealed class ReadBudgetBookings(BudgetStore budgets, TimeProvider time) : Service<BudgetRowsQuery, Page<BookingDto>>
{
    public override ServiceInfo Info => new(Op.Read, FinanzenHost.Perm.Read) { ForeignText = true };

    protected override Error? Validate(BudgetRowsQuery input) => BudgetInput.At(input.At, DateOnly.FromDateTime(time.GetLocalNow().DateTime));

    protected override async ValueTask<Result<Page<BookingDto>>> Run(Call<BudgetRowsQuery> c)
    {
        if (await budgets.BookingIdsAsync(c.Sql, c.UserId, c.In.Id, c.In.At, c.Ct) is not { } ids) return Error.NotFound();
        return await BookingsRead.ByIdsAsync(c.Sql, c.UserId, ids, PageRequest.From(c.In.Limit, c.In.Cursor), c.Ct);
    }
}

/// <summary>How much less than usual the offered budgets are, in percent; without it the usual tenth.</summary>
public sealed record BudgetOffersQuery(int? Less = null);

/// <summary>The budgets the app offers: one for every category something was spent on lately, no budget yet, not only contracts. One trip. Only the pages ask, and only a person who may write.</summary>
[Tool]
public sealed class ReadBudgetProposals(BudgetStore budgets) : Service<BudgetOffersQuery, IReadOnlyList<BudgetOffer>>
{
    public override ServiceInfo Info => new(Op.Read, FinanzenHost.Perm.Write);

    protected override Error? Validate(BudgetOffersQuery input)
    {
        var v = new Validator();
        if (input.Less is < 0 or > 50) v.Fail("less", Validator.OutOfRange);
        return v.Error;
    }

    protected override async ValueTask<Result<IReadOnlyList<BudgetOffer>>> Run(Call<BudgetOffersQuery> c) => await budgets.ProposalsAsync(c.Sql, c.UserId, c.In.Less ?? BudgetProposals.Less, c.Ct);
}

public sealed record BudgetsRequest(IReadOnlyList<BudgetRequest> Budgets);

/// <summary>Several budgets at once, all or none. Gives what <see cref="UndoBudgets"/> takes them back with.</summary>
[NoTool("the page's way to make several at once; a tool makes them one by one with create_budget")]
public sealed class CreateBudgets(BudgetStore budgets, TimeProvider time) : Service<BudgetsRequest, long>
{
    private const int Most = 100;

    public override ServiceInfo Info => new(Op.Write, FinanzenHost.Perm.Write) { GoesOut = false };

    protected override Error? Validate(BudgetsRequest input)
    {
        if (input.Budgets.Count is 0 or > Most) return Error.Invalid("invalid", "The request is not valid.");
        foreach (var b in input.Budgets)
        {
            BudgetInput.Fields(b, Today, out var error);
            if (error is not null) return error;
        }
        return null;
    }

    protected override async ValueTask<Result<long>> Run(Call<BudgetsRequest> c) =>
        await budgets.CreateManyAsync(new TxDb(c.Tx), c.UserId, [.. c.In.Budgets.Select(b => BudgetInput.Fields(b, Today, out _)!)], c.Ct);

    private DateOnly Today => DateOnly.FromDateTime(time.GetLocalNow().DateTime);
}

public sealed record BudgetsMade(long Made);

/// <summary>Takes back the budgets one press made; one that was changed since stays. "Not found" when none is left.</summary>
[NoTool("the undo key of the page's message")]
public sealed class UndoBudgets(BudgetStore budgets) : Service<BudgetsMade, int>
{
    public override ServiceInfo Info => new(Op.Write, FinanzenHost.Perm.Write) { GoesOut = false };

    protected override async ValueTask<Result<int>> Run(Call<BudgetsMade> c) => await budgets.UndoManyAsync(new TxDb(c.Tx), c.UserId, c.In.Made, c.Ct) is > 0 and var n ? n : Error.NotFound();
}

/// <summary>Several budgets and the accounts they are all to count from (none: all accounts).</summary>
public sealed record BudgetAccountsRequest(Guid[] Budgets, Guid[] Accounts);

/// <summary>Gives several budgets the same accounts at once. Gives what <see cref="UndoBudgetAccounts"/> takes it back with.</summary>
[NoTool("the page's way to change several at once; a tool changes them one by one with update_budget")]
public sealed class SetBudgetAccounts(BudgetStore budgets) : Service<BudgetAccountsRequest, long>
{
    public override ServiceInfo Info => new(Op.Write, FinanzenHost.Perm.Write) { GoesOut = false };

    protected override Error? Validate(BudgetAccountsRequest input) =>
        input.Budgets is null or { Length: 0 } || input.Budgets.Length > BudgetStore.MaxBudgets || input.Accounts is null || input.Accounts.Length > 50 ? Error.Invalid("invalid", "The request is not valid.") : null;

    protected override async ValueTask<Result<long>> Run(Call<BudgetAccountsRequest> c) => await budgets.SetAccountsAsync(new TxDb(c.Tx), c.UserId, c.In.Budgets, c.In.Accounts, c.Ct);
}

/// <summary>Takes back the accounts one press gave; a budget that was changed since stays. "Not found" when none is left.</summary>
[NoTool("the undo key of the page's message")]
public sealed class UndoBudgetAccounts(BudgetStore budgets) : Service<BudgetsMade, int>
{
    public override ServiceInfo Info => new(Op.Write, FinanzenHost.Perm.Write) { GoesOut = false };

    protected override async ValueTask<Result<int>> Run(Call<BudgetsMade> c) => await budgets.UndoAccountsAsync(new TxDb(c.Tx), c.UserId, c.In.Made, c.Ct) is > 0 and var n ? n : Error.NotFound();
}

public sealed record BudgetProposalAnswer(Guid CategoryId);

/// <summary>"Nein" to the proposal of a category: remembered per person, so it is not offered again.</summary>
[Tool]
public sealed class DismissBudgetProposal(BudgetStore budgets) : Service<BudgetProposalAnswer, None>
{
    public override ServiceInfo Info => new(Op.Write, FinanzenHost.Perm.Write) { GoesOut = false };

    protected override async ValueTask<Result<None>> Run(Call<BudgetProposalAnswer> c)
    {
        var done = await budgets.DismissProposalAsync(new TxDb(c.Tx), c.UserId, c.In.CategoryId, c.Ct);
        return done.Ok ? new None() : done.Error!;
    }
}

[Tool]
public sealed class CreateBudget(BudgetStore budgets, TimeProvider time) : Service<BudgetRequest, Guid>
{
    public override ServiceInfo Info => new(Op.Write, FinanzenHost.Perm.Write) { GoesOut = false };

    protected override Error? Validate(BudgetRequest input)
    {
        BudgetInput.Fields(input, DateOnly.FromDateTime(time.GetLocalNow().DateTime), out var error);
        return error;
    }

    protected override async ValueTask<Result<Guid>> Run(Call<BudgetRequest> c) =>
        await budgets.CreateAsync(new TxDb(c.Tx), c.UserId, BudgetInput.Fields(c.In, DateOnly.FromDateTime(time.GetLocalNow().DateTime), out _)!, c.Ct);
}

[Tool]
public sealed class UpdateBudget(BudgetStore budgets, TimeProvider time) : Service<BudgetChange, None>
{
    public override ServiceInfo Info => new(Op.Write, FinanzenHost.Perm.Write) { GoesOut = false };

    protected override Error? Validate(BudgetChange input)
    {
        BudgetInput.Fields(input.Fields, DateOnly.FromDateTime(time.GetLocalNow().DateTime), out var error);
        return error;
    }

    protected override async ValueTask<Result<None>> Run(Call<BudgetChange> c)
    {
        var done = await budgets.UpdateAsync(new TxDb(c.Tx), c.UserId, c.In.Id, BudgetInput.Fields(c.In.Fields, DateOnly.FromDateTime(time.GetLocalNow().DateTime), out _)!, c.Ct);
        return done.Ok ? new None() : done.Error!;
    }
}

[Tool]
public sealed class DeleteBudget(BudgetStore budgets) : Service<ById, None>
{
    public override ServiceInfo Info => new(Op.Write, FinanzenHost.Perm.Write) { Danger = Danger.Dangerous, GoesOut = false };

    protected override async ValueTask<Result<None>> Run(Call<ById> c)
    {
        var done = await budgets.DeleteAsync(new TxDb(c.Tx), c.UserId, c.In.Id, c.Ct);
        return done.Ok ? new None() : done.Error!;
    }
}

/// <summary>"Vorschlag aus meinen Ausgaben": the amount a budget could have, from the closed periods. A scope that names a row of somebody else is "not found".</summary>
[Tool]
public sealed class SuggestBudget(BudgetStore budgets, TimeProvider time) : Service<SuggestRequest, SuggestionRow>
{
    public override ServiceInfo Info => new(Op.Read, FinanzenHost.Perm.Read);

    private Error? Read(SuggestRequest b, out string currency, out string period, out BudgetScope scope)
    {
        var v = new Validator();
        PlanDates.Check(v, "anchorOn", b.AnchorOn, DateOnly.FromDateTime(time.GetLocalNow().DateTime));
        currency = MoneyJson.Currency(v, b.Currency);
        // a project happens once: there is nothing before it to suggest from
        period = v.OneOf("period", b.Period ?? "monthly", [.. BudgetCycle.Periods.Where(p => p != "project")]);
        if (period is "pay_cycle" or "custom" && b.AnchorOn is null) v.Fail("anchorOn", Validator.Required);
        if (period == "custom") v.Int("lengthDays", b.LengthDays, 1, 3660);
        scope = BudgetInput.Scope(v, b.Categories, b.Accounts, b.Merchants, b.Collections);
        return v.Error;
    }

    protected override Error? Validate(SuggestRequest input) => Read(input, out _, out _, out _);

    protected override async ValueTask<Result<SuggestionRow>> Run(Call<SuggestRequest> c)
    {
        Read(c.In, out var currency, out var period, out var scope);
        return await budgets.SuggestAsync(c.Sql, c.UserId, currency, period, c.In.AnchorOn, period == "custom" ? c.In.LengthDays : null, scope, c.Ct) is { } row ? row : Error.NotFound();
    }
}

/// <summary>The budgets a booking of the person's own counts toward ("Zählt zu: Lebensmittel, Dezember 2026"): a computation of the plan over the counted rows, two trips.</summary>
[Tool]
public sealed class ReadBookingBudgets(BudgetStore budgets) : Service<ById, IReadOnlyList<BudgetHit>>
{
    public override ServiceInfo Info => new(Op.Read, FinanzenHost.Perm.Read);

    protected override async ValueTask<Result<IReadOnlyList<BudgetHit>>> Run(Call<ById> c) => await budgets.CountsTowardAsync(c.Sql, c.UserId, c.In.Id, c.Ct);
}

/// <summary>Everything Verträge shows (the contracts, the fixed costs per currency, the proposals, the price changes, the contracts shared with the person), from one read. One trip.</summary>
[GuestMay(SharedAction.Read)]
[Tool(Main = true)]
public sealed class ReadContracts(ContractStore contracts, SharedPlanning shared, ToolReach reach) : Service<ContractsQuery, ContractsView>
{
    public override ServiceInfo Info => new(Op.Read, FinanzenHost.Perm.Read) { ForeignText = true };

    protected override Error? Validate(ContractsQuery input)
    {
        var v = new Validator();
        if (input.State is not null) v.OneOf("state", input.State, ContractStore.States);
        ContractInput.Filter(input, v);
        return v.Error;
    }

    protected override async ValueTask<Result<ContractsView>> Run(Call<ContractsQuery> c) => await contracts.ViewAsync(c.Sql, shared, c.UserId, ContractInput.Filter(c.In, new Validator()), c.Ct, await reach.HiddenOwnersAsync(c.Caller, c.Ct));
}

/// <summary>One contract with its latest payments, the price change waiting and the contracts it could be merged with. One trip; another person's contract is "not found".</summary>
[Tool]
public sealed class ReadContract(ContractStore contracts) : Service<ById, ContractDetail>
{
    public override ServiceInfo Info => new(Op.Read, FinanzenHost.Perm.Read) { ForeignText = true };

    protected override async ValueTask<Result<ContractDetail>> Run(Call<ById> c) => await contracts.DetailAsync(c.Sql, c.UserId, c.In.Id, c.Ct) is { } detail ? detail : Error.NotFound();
}

[Tool]
public sealed class CreateContract(ContractStore contracts, TimeProvider time) : Service<ContractRequest, Guid>
{
    public override ServiceInfo Info => new(Op.Write, FinanzenHost.Perm.Write) { GoesOut = false };

    protected override Error? Validate(ContractRequest input)
    {
        ContractInput.Fields(input, DateOnly.FromDateTime(time.GetLocalNow().DateTime), out var error);
        return error;
    }

    protected override async ValueTask<Result<Guid>> Run(Call<ContractRequest> c) =>
        await contracts.CreateAsync(new TxDb(c.Tx), c.UserId, ContractInput.Fields(c.In, DateOnly.FromDateTime(time.GetLocalNow().DateTime), out _)!, c.Ct);
}

[Tool]
public sealed class UpdateContract(ContractStore contracts, TimeProvider time) : Service<ContractChange, None>
{
    public override ServiceInfo Info => new(Op.Write, FinanzenHost.Perm.Write) { GoesOut = false };

    protected override Error? Validate(ContractChange input)
    {
        ContractInput.Fields(input.Fields, DateOnly.FromDateTime(time.GetLocalNow().DateTime), out var error);
        return error;
    }

    protected override async ValueTask<Result<None>> Run(Call<ContractChange> c)
    {
        var done = await contracts.UpdateAsync(new TxDb(c.Tx), c.UserId, c.In.Id, ContractInput.Fields(c.In.Fields, DateOnly.FromDateTime(time.GetLocalNow().DateTime), out _)!, c.Ct);
        return done.Ok ? new None() : done.Error!;
    }
}

/// <summary>"Gekündigt": the contract gets its last day and the state "confirmed"; it runs and counts as a fixed cost until then, and stands under "Beendet" after it. The last day.</summary>
[Tool]
public sealed class CancelContract(ContractStore contracts, TimeProvider time) : Service<ContractCancel, DateOnly>
{
    public override ServiceInfo Info => new(Op.Write, FinanzenHost.Perm.Write) { GoesOut = false };

    protected override Error? Validate(ContractCancel input)
    {
        var v = new Validator();
        var today = DateOnly.FromDateTime(time.GetLocalNow().DateTime);
        PlanDates.Check(v, "endsOn", input.EndsOn, today);
        if (input.CancelledOn > today) v.Fail("cancelledOn", "contract.cancelled_ahead");
        else PlanDates.Check(v, "cancelledOn", input.CancelledOn, today);
        v.OptionalText("note", input.Note, ContractInput.MaxNote, multiline: true);
        return v.Error;
    }

    protected override async ValueTask<Result<DateOnly>> Run(Call<ContractCancel> c) => await contracts.CancelAsync(new TxDb(c.Tx), c.UserId, c.In.Id, c.In.EndsOn, c.In.CancelledOn, c.In.Note?.Trim(), c.Ct);
}

[Tool]
public sealed class DeleteContract(ContractStore contracts) : Service<ById, None>
{
    public override ServiceInfo Info => new(Op.Write, FinanzenHost.Perm.Write) { Danger = Danger.Dangerous, GoesOut = false };

    protected override async ValueTask<Result<None>> Run(Call<ById> c)
    {
        var done = await contracts.DeleteAsync(new TxDb(c.Tx), c.UserId, c.In.Id, c.Ct);
        return done.Ok ? new None() : done.Error!;
    }
}

/// <summary>"Anlegen": the person's yes to one proposal, found again by what identifies it. The id of the contract.</summary>
[Tool]
public sealed class AcceptProposal(ContractStore contracts) : Service<ProposalRequest, Guid>
{
    public override ServiceInfo Info => new(Op.Write, FinanzenHost.Perm.Write) { GoesOut = false };

    protected override Error? Validate(ProposalRequest input)
    {
        ContractInput.Proposal(input, true, out var error);
        return error;
    }

    protected override async ValueTask<Result<Guid>> Run(Call<ProposalRequest> c) =>
        await contracts.AcceptProposalAsync(new TxDb(c.Tx), c.UserId, c.In.ProviderKey!, c.In.Currency!, c.In.Direction!, c.In.Cycle!, c.In.Interval!.Value, c.In.Amount!.Value, c.Ct);
}

/// <summary>"Nein" to a proposal: remembered per size, so it is not offered again; one provider's other plan still is.</summary>
[Tool]
public sealed class DismissProposal(ContractStore contracts) : Service<ProposalRequest, None>
{
    public override ServiceInfo Info => new(Op.Write, FinanzenHost.Perm.Write) { GoesOut = false };

    protected override Error? Validate(ProposalRequest input)
    {
        ContractInput.Proposal(input, false, out var error);
        return error;
    }

    protected override async ValueTask<Result<None>> Run(Call<ProposalRequest> c)
    {
        var done = await contracts.DismissProposalAsync(new TxDb(c.Tx), c.UserId, c.In.ProviderKey!, c.In.Currency!, c.In.Amount, c.Ct);
        return done.Ok ? new None() : done.Error!;
    }
}

/// <summary>"Gekündigt": the proposal is added as a contract that has already ended, on the given day or the day of its last payment.</summary>
[Tool]
public sealed class AcceptProposalEnded(ContractStore contracts, TimeProvider time) : Service<ProposalEnded, Guid>
{
    public override ServiceInfo Info => new(Op.Write, FinanzenHost.Perm.Write) { GoesOut = false };

    protected override Error? Validate(ProposalEnded input)
    {
        if (ContractInput.Proposal(input.Proposal, true, out var error) is null) return error;
        var v = new Validator();
        PlanDates.CheckPast(v, "endsOn", input.EndsOn, DateOnly.FromDateTime(time.GetLocalNow().DateTime));
        return v.Error;
    }

    protected override async ValueTask<Result<Guid>> Run(Call<ProposalEnded> c) =>
        await contracts.AcceptEndedAsync(new TxDb(c.Tx), c.UserId, c.In.Proposal.ProviderKey!, c.In.Proposal.Currency!, c.In.Proposal.Direction!, c.In.Proposal.Cycle!, c.In.Proposal.Interval!.Value, c.In.Proposal.Amount!.Value, c.In.EndsOn, c.Ct);
}

/// <summary>"Gehört zu": the proposal is the same contract as an existing one with a new amount and/or account. The id of that contract.</summary>
[Tool]
public sealed class AttachProposal(ContractStore contracts) : Service<ProposalAttach, Guid>
{
    public override ServiceInfo Info => new(Op.Write, FinanzenHost.Perm.Write) { GoesOut = false };

    protected override Error? Validate(ProposalAttach input)
    {
        if (ContractInput.Proposal(input.Proposal, true, out var error) is null) return error;
        var v = new Validator();
        if (input.ContractId is null) v.Fail("contractId", Validator.Required);
        return v.Error;
    }

    protected override async ValueTask<Result<Guid>> Run(Call<ProposalAttach> c) =>
        await contracts.AttachProposalAsync(new TxDb(c.Tx), c.UserId, c.In.Proposal.ProviderKey!, c.In.Proposal.Currency!, c.In.Proposal.Direction!, c.In.Proposal.Cycle!, c.In.Proposal.Interval!.Value, c.In.Proposal.Amount!.Value, c.In.ContractId!.Value, c.Ct);
}

/// <summary>"Geändert ab": a contract takes a new amount and/or another account from a day (default today); a new amount is kept as a price change in its history. For a day to come it is kept apart until then (14.14).</summary>
[Tool]
public sealed class ChangeContractFrom(ContractStore contracts, TimeProvider time) : Service<ContractChangeFrom, None>
{
    public override ServiceInfo Info => new(Op.Write, FinanzenHost.Perm.Write) { GoesOut = false };

    protected override Error? Validate(ContractChangeFrom input)
    {
        var v = new Validator();
        if (input.Amount is null && input.AccountId is null) v.Fail("amount", Validator.Required);
        if (input.Amount is <= 0) v.Fail("amount", "contract.amount");
        PlanDates.Check(v, "from", input.From, DateOnly.FromDateTime(time.GetLocalNow().DateTime));
        return v.Error;
    }

    protected override async ValueTask<Result<None>> Run(Call<ContractChangeFrom> c)
    {
        var done = await contracts.ChangeFromAsync(new TxDb(c.Tx), c.UserId, c.In.Id, c.In.Amount, c.In.AccountId, c.In.From ?? DateOnly.FromDateTime(time.GetLocalNow().DateTime), c.In.Replaces, c.Ct);
        return done.Ok ? new None() : done.Error!;
    }
}

/// <summary>Takes a change of a contract that is still to come out again, before its day (14.14).</summary>
[Tool]
public sealed class RemoveContractChange(ContractStore contracts) : Service<ById, None>
{
    public override ServiceInfo Info => new(Op.Write, FinanzenHost.Perm.Write) { GoesOut = false };

    protected override async ValueTask<Result<None>> Run(Call<ById> c)
    {
        var done = await contracts.RemoveChangeAheadAsync(new TxDb(c.Tx), c.UserId, c.In.Id, c.Ct);
        return done.Ok ? new None() : done.Error!;
    }
}

/// <summary>Contracts that are one become one: the survivor stays with all payments; amount and provider come from the newest payment. With <c>Preview</c> nothing is written.</summary>
[Tool]
public sealed class MergeContracts(ContractStore contracts) : Service<MergeRequest, MergePreview>
{
    public override ServiceInfo Info => new(Op.Write, FinanzenHost.Perm.Write) { Danger = Danger.Dangerous, GoesOut = false, ForeignText = true };

    protected override Error? Validate(MergeRequest input)
    {
        var v = new Validator();
        if (input.SurvivorId is null) v.Fail("survivorId", Validator.Required);
        var chosen = (input.AbsorbedIds?.Length ?? 0) + (input.Proposals?.Length ?? 0);
        if (chosen is 0 or > 20) v.Fail("absorbedIds", chosen == 0 ? Validator.Required : Validator.OutOfRange);
        v.OptionalText("name", input.Name, 100);
        foreach (var proposal in chosen > 20 ? [] : input.Proposals ?? [])
        {
            ContractInput.Proposal(proposal, true, out var wrong);
            if (wrong is not null) return wrong;
        }
        return v.Error;
    }

    protected override async ValueTask<Result<MergePreview>> Run(Call<MergeRequest> c) =>
        await contracts.MergeAsync(new TxDb(c.Tx), c.UserId, c.In.SurvivorId!.Value, c.In.AbsorbedIds ?? [], c.In.Preview ?? true, c.Ct, c.In.Proposals, c.In.Name?.Trim(), c.In.CategoryId);
}

/// <summary>"Übernehmen" or "Ignorieren" for a price change; another person's change is "not found".</summary>
[Tool]
public sealed class ResolvePriceChange(ContractStore contracts) : Service<PriceChangeAnswer, None>
{
    public override ServiceInfo Info => new(Op.Write, FinanzenHost.Perm.Write) { GoesOut = false };

    protected override async ValueTask<Result<None>> Run(Call<PriceChangeAnswer> c)
    {
        var done = await contracts.ResolvePriceChangeAsync(new TxDb(c.Tx), c.UserId, c.In.Id, c.In.Confirm, c.Ct);
        return done.Ok ? new None() : done.Error!;
    }
}

/// <summary>"Zurück" of an answer to a price: the amount comes back and the question too, as long as nothing newer changed the contract.</summary>
[Tool]
public sealed class UndoPriceAnswer(ContractStore contracts) : Service<ById, None>
{
    public override ServiceInfo Info => new(Op.Write, FinanzenHost.Perm.Write) { GoesOut = false };

    protected override async ValueTask<Result<None>> Run(Call<ById> c)
    {
        var done = await contracts.UndoPriceAnswerAsync(new TxDb(c.Tx), c.UserId, c.In.Id, c.Ct);
        return done.Ok ? new None() : done.Error!;
    }
}

/// <summary>By hand: the contract a booking pays (manual), "not a payment of any contract" (none), or back to what the app judges (neither).</summary>
[Tool]
public sealed class SetBookingContract(ContractStore contracts) : Service<BookingContractChange, None>
{
    public override ServiceInfo Info => new(Op.Write, FinanzenHost.Perm.Write) { GoesOut = false };

    protected override Error? Validate(BookingContractChange input)
    {
        if (input.Fields.ContractId is null || input.Fields.None != true) return null;
        var v = new Validator();
        v.Fail("none", Validator.NotValid);
        return v.Error;
    }

    protected override async ValueTask<Result<None>> Run(Call<BookingContractChange> c)
    {
        var done = await contracts.SetBookingContractAsync(new TxDb(c.Tx), c.UserId, c.In.Id, c.In.Fields.ContractId, c.In.Fields.None ?? false, c.Ct);
        return done.Ok ? new None() : done.Error!;
    }
}

/// <summary>
/// What is coming, a year at a time (ARCHITECTURE 14.4): the real rows that are pending or dated after today, and the expected payments of the contracts and the rest of the budgets, one list in order. The account, the contract and the
/// categories the question names must be the person's own. Two trips (three with a foreign currency).
/// </summary>
[Tool]
public sealed class ReadAhead(ExpectedStore expected, TimeProvider time) : Service<AheadQuery, AheadPage>
{
    public override ServiceInfo Info => new(Op.Read, FinanzenHost.Perm.Read) { ForeignText = true };

    private static Error? Read(AheadQuery q, out string text, out Guid[]? categories)
    {
        var v = new Validator();
        text = v.OptionalText("q", q.Q, BookingLimits.Counterparty);
        if (q.Direction is not null) v.OneOf("direction", q.Direction, BookingFilter.Directions);
        categories = null;
        if (!string.IsNullOrEmpty(q.CategoryIds))
        {
            var parsed = q.CategoryIds.Split(',', 50).Select(x => Guid.TryParse(x, out var g) ? g : Guid.Empty).Distinct().ToArray();
            if (parsed.Contains(Guid.Empty)) v.Fail("categoryIds", Validator.NotValid); else categories = parsed;
        }
        return v.Error;
    }

    protected override Error? Validate(AheadQuery input) => Read(input, out _, out _);

    protected override async ValueTask<Result<AheadPage>> Run(Call<AheadQuery> c)
    {
        Read(c.In, out var text, out var ids);
        var today = DateOnly.FromDateTime(time.GetLocalNow().DateTime);
        if (expected.Window(c.In.From) is not { } window) return new AheadPage([], null, today.AddDays(ExpectedStore.Years * 365), false, [], false);
        var (start, to, capDay) = window;
        var filter = new AheadFilter(c.In.AccountId, text.Length == 0 ? null : text, c.In.Direction, ids, c.In.ContractId);

        var first = c.Sql.Batch();
        var account = filter.AccountId is { } a ? first.Add("select 1 from accounts where user_id = $1 and id = $2", r => r.GetInt32(0), c.UserId, a) : null;
        var contract = filter.ContractId is { } k ? first.Add("select 1 from contracts where user_id = $1 and id = $2", r => r.GetInt32(0), c.UserId, k) : null;
        var owned = ids is not null ? first.Add("select count(*) from categories where user_id = $1 and id = any($2)", r => r.GetInt64(0), c.UserId, ids) : null;
        var real = first.Add($"{BookingStore.With} select {BookingStore.Columns} from bookings where {BookingStore.Conditions} and $3::uuid is null and $4::date is null and $5 > 0 order by day, id limit $5", BookingStore.Read,
            BookingStore.Arguments(c.UserId, filter.AccountId, null, null, BookingStore.AheadLimit + 1, new BookingFilter(filter.Text, filter.Direction, To: to, CategoryIds: filter.CategoryIds, ContractId: filter.ContractId, Part: "ahead", Today: today)));
        var contracts = expected.AddContracts(first, c.UserId, today);
        var basics = BudgetStore.AddPlanSnapshot(first, c.UserId, today);
        await first.RunAsync(c.Ct);
        if (account?.Items.Count == 0 || contract?.Items.Count == 0 || (owned is not null && owned.Items[0] != ids!.Length)) return Error.NotFound();

        var second = c.Sql.Batch();
        var asked = BudgetStore.AddSnapshotLedger(second, c.UserId, basics, today, to);
        await second.RunAsync(c.Ct);
        var snapshot = await BudgetStore.FinishSnapshotAsync(c.Sql, asked, today, c.Ct);
        var rows = expected.Compose(contracts, snapshot, null, today);
        var truncated = real.Items.Count > BookingStore.AheadLimit;
        var kept = truncated ? real.Items[..BookingStore.AheadLimit] : real.Items;
        var categories = ids is null ? null : ExpectedStore.WithChildren(ids, snapshot.Tree);
        return expected.Page(start, to, capDay, truncated, kept, rows.Contracts, rows.Budgets, ExpectedStore.Keeps(filter, rows.Scopes, categories), PageRequest.From(c.In.Limit, c.In.Cursor));
    }
}

/// <summary>The forecast (ARCHITECTURE 16.3): the series, the moves of a day and the names a chip speaks of, from one plan. The scenario (<c>skip</c>, <c>extra</c>) is in the question; nothing is saved.</summary>
[Tool(Main = true)]
public sealed class ReadForecast(ForecastService forecast, TimeProvider time) : Service<ForecastAsk, ForecastView>
{
    public override ServiceInfo Info => new(Op.Read, FinanzenHost.Perm.Read) { ForeignText = true };

    protected override Error? Validate(ForecastAsk input) => input.Read(DateOnly.FromDateTime(time.GetLocalNow().DateTime), forecast.Cap, out _);

    protected override async ValueTask<Result<ForecastView>> Run(Call<ForecastAsk> c)
    {
        c.In.Read(DateOnly.FromDateTime(time.GetLocalNow().DateTime), forecast.Cap, out var query);
        if (query!.Skip is { Length: > 0 } skip
            && (await c.Sql.QueryAsync("select count(*) from contracts where user_id = $1 and id = any($2)", r => r.GetInt64(0), c.Ct, c.UserId, skip))[0] != skip.Length) return Error.NotFound();
        var view = await forecast.ViewAsync(c.Sql, c.UserId, query, c.In.Day, c.Ct);
        return view.Answer is null ? Error.NotFound() : view;
    }
}

/// <summary>The state of the page of the forecast, as its address says it.</summary>
public sealed record ForecastQuestion(string? State);

/// <summary>Everything the page of the forecast shows: the picture with its past, what it is made of and what is played through (<see cref="ForecastSheet"/>). Nothing is saved; an account that is not the person's is "not found".</summary>
[NoTool("the forecast as a page draws it; the figures are the tool of the forecast")]
public sealed class ReadForecastSheet(ForecastService forecast) : Service<ForecastQuestion, ForecastSheet>
{
    public override ServiceInfo Info => new(Op.Read, FinanzenHost.Perm.Read);

    protected override async ValueTask<Result<ForecastSheet>> Run(Call<ForecastQuestion> c) =>
        await forecast.SheetAsync(c.Sql, c.UserId, ForecastAddress.Read(c.In.State), c.Ct) is { } sheet ? sheet : Error.NotFound();
}

/// <summary>What the pages of the forecast offer to choose from: the person's accounts (which of them the forecast counts when none is chosen) and the contracts it knows (what a scenario may leave out). One trip, no forecast.</summary>
public sealed record ForecastChoices(IReadOnlyList<ForecastAccount> Accounts, IReadOnlyList<ChoiceName> Contracts)
{
    /// <summary>The same accounts as the field of the choice draws them.</summary>
    public IReadOnlyList<ChoiceName> Rows { get; init; } = [];
}

[NoTool("only feeds the form of a page")]
public sealed class ReadForecastChoices : Service<None, ForecastChoices>
{
    public override ServiceInfo Info => new(Op.Read, FinanzenHost.Perm.Read);

    protected override async ValueTask<Result<ForecastChoices>> Run(Call<None> c)
    {
        var batch = c.Sql.Batch();
        var accounts = batch.Add($"select {Finance.Accounts.AccountStore.Columns} from accounts where user_id = $1 order by lower(name), id limit 300", Finance.Accounts.AccountStore.Read, c.UserId);
        var rows = AccountChoices.Add(batch, c.UserId);
        var contracts = batch.Add("select id, name from contracts where user_id = $1 and is_active and counts_as_fixed_cost order by lower(name), id limit 300", r => new ChoiceName(r.GetGuid(0), r.GetString(1)), c.UserId);
        await batch.RunAsync(c.Ct);
        return new ForecastChoices([.. accounts.Items.Select(a => new ForecastAccount(a.Id, a.Name, a.Kind, AccountCounting.InForecast(a), a.IsActive))], contracts.Items) { Rows = rows.Items };
    }
}

/// <summary>"Rückgängig" on a line of a contract's changes: the old amount and account come back, the payments that change linked are unlinked, the provider it added is removed; of a merge the merged contracts come back.</summary>
[Tool]
public sealed class UndoContractChange(ContractStore contracts) : Service<ById, None>
{
    public override ServiceInfo Info => new(Op.Write, FinanzenHost.Perm.Write) { GoesOut = false };

    protected override async ValueTask<Result<None>> Run(Call<ById> c)
    {
        var done = await contracts.UndoChangeAsync(new TxDb(c.Tx), c.UserId, c.In.Id, c.Ct);
        return done.Ok ? new None() : done.Error!;
    }
}

/// <summary>The past payments a proposal stands for (newest first), for its page.</summary>
[Tool]
public sealed class ReadProposalPayments(ContractStore contracts) : Service<ProposalRequest, IReadOnlyList<ProposalPayment>>
{
    public override ServiceInfo Info => new(Op.Read, FinanzenHost.Perm.Read) { ForeignText = true };

    protected override Error? Validate(ProposalRequest input)
    {
        ContractInput.Proposal(input, true, out var error);
        return error;
    }

    protected override async ValueTask<Result<IReadOnlyList<ProposalPayment>>> Run(Call<ProposalRequest> c) =>
        await contracts.ProposalPaymentsAsync(c.Sql, c.UserId, c.In.ProviderKey!, c.In.Currency!, c.In.Direction!, c.In.Amount!.Value, c.Ct, c.In.Cycle);
}
