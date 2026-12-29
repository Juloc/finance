using Base.Data;
using Finance.Accounts;
using Finance.Balances;
using Finance.Contracts;
using Finance.Loans;
using Finance.Logic;

namespace Finance.Wealth;

/// <summary>A loan against the property as stored: the loan, its figures, and the balances of its loan account at the end of each year when it has one.</summary>
public sealed record HouseLoanData(LoanStore.Raw Loan, decimal AllocationPercent, IReadOnlyList<LoanFigure> Figures, IReadOnlyList<(DateOnly AsOf, decimal Amount)> AccountYears, DateOnly? FirstBooked, IReadOnlyList<HouseBooking> Payments);

/// <summary>What the page of a property reads besides the asset: the linked contracts (those of a loan are named apart, their payments come from the loan) and the loans against it.</summary>
public sealed record HouseData(IReadOnlyList<HouseContract> Contracts, IReadOnlyList<string> LoanContracts, IReadOnlyList<HouseLoanData> Loans);

/// <summary>A contract the person can link to a property: every one of theirs but those a loan is paid by.</summary>
public sealed record HouseChoice(Guid Id, string Name, string Direction, bool Linked);

/// <summary>The contracts of a property (ARCHITECTURE 15.13) and what its page reads of them, one trip. Every statement names the owner (DATA-03); what counts is every booking of the contract, also on an account that is left out of the spending: rent often goes to an account of its own.</summary>
public static class HouseStore
{
    public const int MaxContracts = 100;

    // the contracts of the property, and those the loans against it are paid by
    private const string Wanted =
        """
        (select contract_id from asset_contracts where user_id = $1 and asset_id = $2
         union select l.contract_id from asset_debts d join loans l on l.id = d.loan_id and l.user_id = d.user_id where d.user_id = $1 and d.asset_id = $2 and l.contract_id is not null)
        """;

    public static async Task<HouseData> ReadAsync(SqlScope sql, Guid userId, Guid assetId, DateOnly from, DateOnly to, CancellationToken ct)
    {
        var batch = sql.Batch();
        var linked = batch.Add(
            """
            select c.id, c.name, c.direction, c.cycle, c.interval, exists (select 1 from loans l where l.user_id = $1 and l.contract_id = c.id)
            from asset_contracts a join contracts c on c.id = a.contract_id and c.user_id = a.user_id where a.user_id = $1 and a.asset_id = $2 order by lower(c.name), c.id
            """, r => (Id: r.GetGuid(0), Name: r.GetString(1), Income: r.GetString(2) == "income", Cycle: r.GetString(3), Interval: r.GetInt32(4), OfLoan: r.GetBoolean(5)), userId, assetId);
        var debts = batch.Add("select loan_id, allocation_percent from asset_debts where user_id = $1 and asset_id = $2", r => (Loan: r.GetGuid(0), Percent: r.GetDecimal(1)), userId, assetId);
        var (raws, figures) = LoanStore.Add(batch, userId);
        var firsts = batch.Add($"select contract_id, min(day) from bookings where user_id = $1 and contract_id in {Wanted} and status = 'booked' and not is_ignored and not is_transfer and day is not null group by contract_id",
            r => (Contract: r.GetGuid(0), Day: r.GetFieldValue<DateOnly>(1)), userId, assetId);
        // one row per booking and currency: the sum of its lines. A refund goes with the payment it gives back, also when it is not linked itself; "paid" leaves a debit that came back out of what a loan was paid
        var rows = batch.Add(
            $"""
             select x.contract_id, x.day, x.currency, x.amount, ({ContractStore.Paid("b")}), b.contract_id is null from (
               select cr.booking_id, cr.day, cr.currency, coalesce(k.contract_id, o.contract_id) as contract_id, sum(cr.amount) as amount
               from all_counted_rows cr join bookings k on k.id = cr.booking_id and k.user_id = cr.user_id left join bookings o on o.id = k.refund_of_id and o.user_id = k.user_id
               where cr.user_id = $1 and cr.status = 'booked' and coalesce(k.contract_id, o.contract_id) in {Wanted} and cr.day between $3 and $4 group by 1, 2, 3, 4) x
             join bookings b on b.id = x.booking_id and b.user_id = $1
             order by x.day, b.id
             """, r => (Contract: r.GetGuid(0), Booking: new HouseBooking(r.GetFieldValue<DateOnly>(1), r.GetDecimal(3), r.GetString(2)) { Refund = r.GetBoolean(5) }, Paid: r.GetBoolean(4)), userId, assetId, from, to);
        var balances = batch.Add(
            """
            select distinct on (account_id, currency, extract(year from as_of)) account_id, currency, as_of, amount from balances
            where user_id = $1 and type = any($3) and account_id in (select l.account_id from asset_debts d join loans l on l.id = d.loan_id and l.user_id = d.user_id where d.user_id = $1 and d.asset_id = $2 and l.account_id is not null)
            order by account_id, currency, extract(year from as_of), as_of desc, captured_at desc
            """, r => (Account: r.GetGuid(0), Currency: r.GetString(1), AsOf: r.GetFieldValue<DateOnly>(2), Amount: r.GetDecimal(3)), userId, assetId, BalanceStore.BookedTypes);
        await batch.RunAsync(ct);

        var first = firsts.Items.ToDictionary(x => x.Contract, x => (DateOnly?)x.Day);
        var booked = rows.Items.ToLookup(x => x.Contract);
        List<HouseContract> contracts = [.. linked.Items.Where(c => !c.OfLoan).Select(c => new HouseContract(c.Id, c.Name, c.Income, HouseMath.CycleMonths(c.Cycle, c.Interval), first.GetValueOrDefault(c.Id), [.. booked[c.Id].Select(x => x.Booking)]))];
        List<HouseLoanData> loans = [];
        foreach (var (loan, percent) in debts.Items)
        {
            if (raws.Items.FirstOrDefault(r => r.Id == loan) is not { } raw) continue;
            var contract = raw.Fields.ContractId;
            loans.Add(new(raw, percent, [.. figures.Items.Where(f => f.LoanId == loan).Select(f => f.Figure)],
                [.. balances.Items.Where(b => b.Account == raw.Fields.AccountId && b.Currency == raw.Fields.Currency).Select(b => (b.AsOf, Math.Abs(b.Amount)))],
                contract is { } f1 ? first.GetValueOrDefault(f1) : null,
                contract is { } c1 ? [.. booked[c1].Where(x => x.Paid).Select(x => x.Booking)] : []));
        }
        return new(contracts, [.. linked.Items.Where(c => c.OfLoan).Select(c => c.Name)], [.. loans.OrderBy(l => l.Loan.Fields.Name, StringComparer.OrdinalIgnoreCase)]);
    }

    public static async Task<List<HouseChoice>> ChoicesAsync(SqlScope sql, Guid userId, Guid assetId, CancellationToken ct) => await sql.QueryAsync(
        """
        select c.id, c.name, c.direction, a.contract_id is not null from contracts c left join asset_contracts a on a.user_id = c.user_id and a.contract_id = c.id and a.asset_id = $2
        where c.user_id = $1 and not exists (select 1 from loans l where l.user_id = $1 and l.contract_id = c.id) order by c.direction, lower(c.name), c.id
        """, r => new HouseChoice(r.GetGuid(0), r.GetString(1), r.GetString(2), r.GetBoolean(3)), ct, userId, assetId);

    /// <summary>Replaces the contracts of a property. Another person's asset or contract is "not found"; a contract a loan is paid by is refused; checked before anything is written.</summary>
    public static async Task<Base.Core.Result> SetAsync(IWriteDb db, Guid userId, Guid assetId, Guid[] contracts, DateTimeOffset now, CancellationToken ct)
    {
        await PersonLock.TakeAsync(db, userId, ct);
        if ((await db.QueryAsync("select kind from assets where user_id = $1 and id = $2 for update", r => r.GetString(0), ct, userId, assetId)).FirstOrDefault() is not { } kind) return Base.Core.Error.NotFound();
        if (kind != "real_estate") return Base.Core.Error.Invalid("asset.not_a_property", "Only a property has contracts.");
        var wanted = contracts.Distinct().ToArray();
        if (wanted.Length > 0)
        {
            if ((await db.QueryAsync("select count(*) from contracts where user_id = $1 and id = any($2)", r => r.GetInt64(0), ct, userId, wanted))[0] != wanted.Length) return Base.Core.Error.NotFound();
            if ((await db.QueryAsync("select count(*) from loans where user_id = $1 and contract_id = any($2)", r => r.GetInt64(0), ct, userId, wanted))[0] > 0)
                return Base.Core.Error.Invalid("asset.loan_contract", "A loan is paid by this contract: its payments come from the loan.");
        }
        await db.ExecAsync("delete from asset_contracts where user_id = $1 and asset_id = $2 and not (contract_id = any($3))", ct, userId, assetId, wanted);
        foreach (var contract in wanted)
            await db.ExecAsync("insert into asset_contracts (user_id, asset_id, contract_id, created_at) values ($1, $2, $3, $4) on conflict do nothing", ct, userId, assetId, contract, now);
        return Base.Core.Result.Success;
    }
}
