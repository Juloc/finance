using Base.Core;
using Finance.Contracts;

namespace Finance.Loans;

/// <summary>
/// "Vertrag aus der Rate anlegen" (ARCHITECTURE 15.5): the one flow of the loans that needs another store. A loan does not read bookings by itself; its payments are the bookings of a contract, so a
/// loan with a plan can make the contract that expects them (the name of the loan, the rate as the amount, the cycle and the day of the first payment) and links to it.
/// </summary>
public sealed class LoanService(LoanStore loans, ContractStore contracts)
{
    public async Task<Result<LoanRow>> MakeContractAsync(Guid userId, Guid id, CancellationToken ct)
    {
        if ((await loans.RawsAsync(userId, ct, id)).FirstOrDefault() is not { } raw) return Error.NotFound();
        if (raw.Plan is not { } plan) return Error.Invalid("loan.no_plan", "The loan has no repayment plan.");
        if (raw.Fields.ContractId is not null) return Error.Conflict("loan.has_contract", "The loan has a contract already.");
        var fields = new ContractFields("expense", raw.Fields.Name, plan.Payment, raw.Fields.Currency, plan.Cycle, plan.Interval, plan.FirstPaymentOn, raw.Fields.EndsOn, null, null, true, true, null, null, null, false, "none", null, null, "", "", "");
        var made = await contracts.CreateAsync(userId, fields, ct);
        if (!made.Ok) return made.Error!;
        await loans.SetContractAsync(userId, id, made.Value.Id, ct);
        return (await loans.GetAsync(userId, id, ct))!;
    }
}
