using Base.Core;
using Finance.Contracts;
using Finance.Logic;

namespace Finance.Loans;

/// <summary>
/// "Vertrag aus der Rate anlegen" (ARCHITECTURE 15.5): the one flow of the loans that needs another store. A loan does not read bookings by itself; its payments are the bookings of a contract, so a
/// loan with a plan can make the contract that expects them (the name of the loan, the rate as the amount, the cycle and the day of the first payment) and links to it. One transaction: the call's.
/// </summary>
public sealed class LoanService(LoanStore loans, ContractStore contracts)
{
    public async Task<Result<Guid>> MakeContractAsync(IWriteDb db, Guid userId, Guid id, CancellationToken ct)
    {
        if (await loans.RawAsync(db, userId, id, ct) is not { } raw) return Error.NotFound();
        if (raw.Plan is not { } plan) return Error.Invalid("loan.no_plan", "The loan has no repayment plan.");
        if (raw.Fields.ContractId is not null) return Error.Conflict("loan.has_contract", "The loan has a contract already.");
        var fields = new ContractFields("expense", raw.Fields.Name, plan.Payment, raw.Fields.Currency, plan.Cycle, plan.Interval, plan.FirstPaymentOn, raw.Fields.EndsOn, null, null, true, true, null, null, null, false, "none", null, null, "", "", "");
        var made = await contracts.CreateAsync(db, userId, fields, ct);
        if (!made.Ok) return made.Error!;
        await loans.SetContractAsync(db, userId, id, made.Value, ct);
        return made.Value;
    }
}
