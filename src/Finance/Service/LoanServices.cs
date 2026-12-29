using Base.Core;
using Base.Service;
using Finance.Loans;
using Finance.Logic;

namespace Finance.Services;

// The loans (M6a): one concept for a debt with or without a plan. Reads are Op.Execute over LoanStore (the debt of a loan account is its balance, read on its own connection until Start moves); writes are Op.Write over LoanStore in the
// call's transaction. A loan always has a figure (the first one is made with it) unless it is linked to a loan account, whose balance is the debt.

public sealed record LoanChange(Guid Id, LoanRequest Fields);
public sealed record FigureChange(Guid Id, LoanFigureRequest Fields);

/// <summary>The person's loans with the remaining debt (from the loan account, from the plan or as entered), the payoff day, the interest still to come and the next payment. At most 100, never paged.</summary>
// stopgap (move to base 1.0): the balance of a linked loan account is read on its own connection; M7 (Start) makes this an Op.Read
[Tool]
public sealed class ReadLoans(LoanStore loans) : StoreRead<None, List<LoanRow>>
{
    protected override async ValueTask<Result<List<LoanRow>>> Run(Call<None> c) => await loans.ListAsync(c.UserId, c.Ct);
}

/// <summary>One loan with its figures of the remaining debt (the newest 50). Another person's loan is "not found".</summary>
// stopgap (move to base 1.0): see ReadLoans
[Tool]
public sealed class ReadLoan(LoanStore loans) : StoreRead<ById, LoanRow>
{
    protected override async ValueTask<Result<LoanRow>> Run(Call<ById> c) => await loans.GetAsync(c.UserId, c.In.Id, c.Ct) is { } row ? row : Error.NotFound();
}

/// <summary>The repayment plan of a loan from its newest figure: every payment with interest and principal, the payoff day, the interest in all and the sums per year. A loan without a plan or without a figure says so.</summary>
// stopgap (move to base 1.0): see ReadLoans
[Tool]
public sealed class ReadLoanSchedule(LoanStore loans) : StoreRead<ById, ScheduleAnswer>
{
    protected override async ValueTask<Result<ScheduleAnswer>> Run(Call<ById> c)
    {
        if (await loans.ScheduleAsync(c.UserId, c.In.Id, c.Ct) is not { } schedule) return Error.NotFound();
        return schedule.Ok ? ScheduleAnswer.Of(schedule.Value) : schedule.Error!;
    }
}

/// <summary>Writes down a loan with the remaining debt on a day (or the loan account whose balance is the debt).</summary>
[Tool]
public sealed class CreateLoan(LoanStore loans, TimeProvider time) : Service<LoanRequest, Guid>
{
    public override ServiceInfo Info => new(Op.Write, FinanzenHost.Perm.Write) { GoesOut = false };

    protected override Error? Validate(LoanRequest input)
    {
        LoanInput.Create(input, DateOnly.FromDateTime(time.GetLocalNow().DateTime), out var error);
        return error;
    }

    protected override async ValueTask<Result<Guid>> Run(Call<LoanRequest> c)
    {
        var (fields, first) = LoanInput.Create(c.In, DateOnly.FromDateTime(time.GetLocalNow().DateTime), out _);
        return await loans.CreateAsync(new TxDb(c.Tx), c.UserId, fields!, first, c.Ct);
    }
}

[Tool]
public sealed class UpdateLoan(LoanStore loans, TimeProvider time) : Service<LoanChange, None>
{
    public override ServiceInfo Info => new(Op.Write, FinanzenHost.Perm.Write) { GoesOut = false };

    protected override Error? Validate(LoanChange input)
    {
        LoanInput.Update(input.Fields, DateOnly.FromDateTime(time.GetLocalNow().DateTime), out var error);
        return error;
    }

    protected override async ValueTask<Result<None>> Run(Call<LoanChange> c)
    {
        var db = new TxDb(c.Tx);
        var fields = LoanInput.Update(c.In.Fields, DateOnly.FromDateTime(time.GetLocalNow().DateTime), out _)!;
        // a change that does not say whether the loan counts keeps what was decided (the form has no switch)
        if (c.In.Fields.InNetWorth is null && await loans.RawAsync(db, c.UserId, c.In.Id, c.Ct) is { } before) fields = fields with { InNetWorth = before.Fields.InNetWorth };
        var done = await loans.UpdateAsync(db, c.UserId, c.In.Id, fields, c.Ct);
        return done.Ok ? new None() : done.Error!;
    }
}

[Tool]
public sealed class DeleteLoan(LoanStore loans) : Service<ById, None>
{
    public override ServiceInfo Info => new(Op.Write, FinanzenHost.Perm.Write) { Danger = Danger.Dangerous, GoesOut = false };

    protected override async ValueTask<Result<None>> Run(Call<ById> c)
    {
        var done = await loans.DeleteAsync(new TxDb(c.Tx), c.UserId, c.In.Id, c.Ct);
        return done.Ok ? new None() : done.Error!;
    }
}

/// <summary>A new remaining debt on a day (after a special repayment, a rate change): it re-bases the plan. A second figure for the same day replaces the first. The loan is read first (its currency), so another person's loan is "not found" before any field is judged.</summary>
[Tool]
public sealed class AddLoanFigure(LoanStore loans, TimeProvider time) : Service<FigureChange, None>
{
    public override ServiceInfo Info => new(Op.Write, FinanzenHost.Perm.Write) { GoesOut = false };

    protected override async ValueTask<Result<None>> Run(Call<FigureChange> c)
    {
        var db = new TxDb(c.Tx);
        if (await loans.RawAsync(db, c.UserId, c.In.Id, c.Ct) is not { } raw) return Error.NotFound();
        var (figure, note) = LoanInput.Figure(c.In.Fields, raw.Fields.Currency, DateOnly.FromDateTime(time.GetLocalNow().DateTime), out var error);
        if (figure is null) return error!;
        var done = await loans.AddFigureAsync(db, c.UserId, c.In.Id, figure, note, c.Ct);
        return done.Ok ? new None() : done.Error!;
    }
}

/// <summary>"Vertrag aus der Rate anlegen": the contract that expects the payments of the loan's plan, linked to the loan; the id of the contract.</summary>
[Tool]
public sealed class MakeLoanContract(LoanService loans) : Service<ById, Guid>
{
    public override ServiceInfo Info => new(Op.Write, FinanzenHost.Perm.Write) { GoesOut = false };

    protected override async ValueTask<Result<Guid>> Run(Call<ById> c) => await loans.MakeContractAsync(new TxDb(c.Tx), c.UserId, c.In.Id, c.Ct);
}

/// <summary>The person's loan accounts, to choose the one whose balance is a loan's debt.</summary>
[NoTool("only feeds the form of a page")]
public sealed class ReadLoanAccounts : Service<None, List<ChoiceName>>
{
    public override ServiceInfo Info => new(Op.Read, FinanzenHost.Perm.Read);

    protected override async ValueTask<Result<List<ChoiceName>>> Run(Call<None> c)
    {
        var batch = c.Sql.Batch();
        var accounts = AccountChoices.Add(batch, c.UserId, 100, "kind = 'loan'");
        await batch.RunAsync(c.Ct);
        return accounts.Items;
    }
}

/// <summary>The loan a contract pays (the contract's page says "Kredit: Restschuld ..."); no loan is an answer, not a failure.</summary>
public sealed record ContractLoan(LoanRow? Loan);

[NoTool("shown on the contract's page")]
// stopgap (move to base 1.0): see ReadLoans
public sealed class ReadContractLoan(LoanStore loans) : StoreRead<ById, ContractLoan>
{
    protected override async ValueTask<Result<ContractLoan>> Run(Call<ById> c) =>
        new ContractLoan(await loans.OfContractAsync(c.UserId, c.In.Id, c.Ct) is { } id ? await loans.GetAsync(c.UserId, id, c.Ct) : null);
}
