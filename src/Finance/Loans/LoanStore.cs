using Base.Core;
using Base.Data;
using Finance.Accounts;
using Finance.Audit;
using Finance.Balances;
using Finance.Logic;
using Npgsql;

namespace Finance.Loans;

public sealed record LoanFields(string Name, string Kind, string Currency, Guid? AccountId, Guid? ContractId, bool InNetWorth, decimal? Rate, decimal? Payment, string? Cycle, int Interval,
    DateOnly? FirstPaymentOn, DateOnly? EndsOn, decimal Fees, bool IsActive, string Note, DateOnly? StartedOn = null, decimal? OriginalAmount = null);

/// <summary>The remaining debt of a loan as the page shows it: the amount (positive: what is owed), where it comes from (<c>account</c>, <c>plan</c>, <c>entered</c>) and the day of the figure it rests on.</summary>
public sealed record LoanDebt(string Amount, string Source, DateOnly? AsOf);

public sealed record LoanFigureDto(Guid Id, string Amount, DateOnly AsOf, string Note);

public sealed record LoanRow(Guid Id, string Name, string Kind, string Currency, Guid? AccountId, Guid? ContractId, bool InNetWorth, string? Rate, string? Payment, string? Cycle, int Interval,
    DateOnly? FirstPaymentOn, DateOnly? EndsOn, string Fees, bool IsActive, string Note, LoanDebt? Debt, DateOnly? PayoffOn, string? InterestLeft, DateOnly? NextPaymentOn, IReadOnlyList<LoanFigureDto>? Figures,
    [property: System.Text.Json.Serialization.JsonIgnore] decimal? DebtValue = null)
{
    public DateOnly? StartedOn { get; init; }
    public string? OriginalAmount { get; init; }
    /// <summary>The day the loan counts from (<see cref="LoanBegan"/>) and where it comes from; both null: unknown, the first figure then counts for all the time before.</summary>
    public DateOnly? BeganOn { get; init; }
    public string? BeganFrom { get; init; }
}

/// <summary>
/// The loans of a person (ARCHITECTURE 15.5): one concept for a debt with or without a plan. Every statement names the owner (DATA-03). A loan always has a figure (the first one is made in the
/// same transaction as the loan) unless it is linked to a loan account, whose balance is the debt. The currency is fixed (a figure carries none, so changing it would relabel every debt).
/// </summary>
public sealed class LoanStore(NpgsqlDataSource db, AppAuditStore audit, BalanceStore balances, TimeProvider time)
{
    public const int MaxLoans = 100;
    public static readonly string[] Kinds = ["installment", "mortgage", "private", "other", "overdraft", "zero"], Cycles = ["weekly", "monthly", "quarterly", "yearly"];

    // the last one is the purchase days of the things the loan is a debt of: one of the ways its beginning is known
    // a loan on a loan account counts as that account: its word on the wealth is the account's (one place to decide)
    private const string Columns = "id, name, kind, currency, account_id, contract_id, "
        + "coalesce((select a.in_net_worth from accounts a where a.id = loans.account_id and a.user_id = loans.user_id), in_net_worth), interest_rate, payment, cycle, interval, first_payment_on, ends_on, fees, is_active, note, started_on, original_amount, "
        + "array(select a.acquired_on from asset_debts d join assets a on a.id = d.asset_id and a.user_id = d.user_id where d.loan_id = loans.id and d.user_id = loans.user_id and a.acquired_on is not null)";

    private DateOnly Today => DateOnly.FromDateTime(time.GetLocalNow().DateTime);

    /// <summary>The loan's fields as stored (the plan as the pure type) before anything derived is added.</summary>
    public sealed record Raw(Guid Id, LoanFields Fields, IReadOnlyList<DateOnly>? Bought = null)
    {
        public LoanBegan Began(IEnumerable<LoanFigure> figures) => LoanBegan.Of(Fields.StartedOn, Bought ?? [], figures.Min(f => (DateOnly?)f.AsOf), Plan?.FirstPaymentOn);

        /// <summary>The loan's debt on any day, from its beginning on.</summary>
        public LoanTimeline Timeline(IReadOnlyCollection<LoanFigure> figures) => new(figures, Plan, Money.Digits(Fields.Currency), new(Began(figures).Day, Fields.OriginalAmount));

        public LoanPlan? Plan => Fields.Rate is { } r && Fields.Payment is { } p && Fields.Cycle is { } c && Fields.FirstPaymentOn is { } d ? new(r, p, c, Fields.Interval, d) : null;
    }

    private static Raw ReadRaw(NpgsqlDataReader r) => new(r.GetGuid(0), new(r.GetString(1), r.GetString(2), r.GetString(3), r.IsDBNull(4) ? null : r.GetGuid(4), r.IsDBNull(5) ? null : r.GetGuid(5), r.GetBoolean(6),
        r.IsDBNull(7) ? null : r.GetDecimal(7), r.IsDBNull(8) ? null : r.GetDecimal(8), r.TextOrNull(9), r.GetInt32(10), r.IsDBNull(11) ? null : r.GetFieldValue<DateOnly>(11), r.IsDBNull(12) ? null : r.GetFieldValue<DateOnly>(12),
        r.GetDecimal(13), r.GetBoolean(14), r.GetString(15), r.IsDBNull(16) ? null : r.GetFieldValue<DateOnly>(16), r.IsDBNull(17) ? null : r.GetDecimal(17)), r.GetFieldValue<DateOnly[]>(18));

    public async Task<List<Raw>> RawsAsync(Guid userId, CancellationToken ct, Guid? only = null) =>
        await db.QueryAsync($"select {Columns} from loans where user_id = $1 and ($2::uuid is null or id = $2) order by is_active desc, name, id", ReadRaw, ct, userId, only);

    public async Task<List<(Guid LoanId, LoanFigure Figure, Guid Id, string Note)>> FiguresAsync(Guid userId, Guid[] loanIds, CancellationToken ct) =>
        await db.QueryAsync("select loan_id, as_of, amount, id, note from loan_balances where user_id = $1 and loan_id = any($2) order by as_of",
            r => (r.GetGuid(0), new LoanFigure(r.GetFieldValue<DateOnly>(1), r.GetDecimal(2)), r.GetGuid(3), r.GetString(4)), ct, userId, loanIds);

    /// <summary>The loans of a person and their figures as statements of a batch of the caller's.</summary>
    public static (SqlBatch.Rows<Raw> Raws, SqlBatch.Rows<(Guid LoanId, LoanFigure Figure, Guid Id, string Note)> Figures) Add(SqlBatch batch, Guid userId) => (
        batch.Add($"select {Columns} from loans where user_id = $1 order by is_active desc, name, id", ReadRaw, userId),
        batch.Add("select loan_id, as_of, amount, id, note from loan_balances where user_id = $1 order by as_of",
            r => (r.GetGuid(0), new LoanFigure(r.GetFieldValue<DateOnly>(1), r.GetDecimal(2)), r.GetGuid(3), r.GetString(4)), userId));

    /// <summary>What <see cref="SplitBookAsync"/> gives, from loans and figures the caller has read.</summary>
    public static LoanSplitBook SplitBookOf(IEnumerable<Raw> loans, IEnumerable<(Guid LoanId, LoanFigure Figure, Guid Id, string Note)> figures)
    {
        var raws = loans.Where(r => r.Fields.ContractId is not null && r.Plan is not null).ToList();
        if (raws.Count == 0) return LoanSplitBook.Empty;
        var by = figures.ToLookup(x => x.LoanId, x => x.Figure);
        return new(raws.ToDictionary(r => r.Fields.ContractId!.Value, r => new LoanSplit(by[r.Id], r.Plan, Money.Digits(r.Fields.Currency))));
    }

    /// <summary>The splits of the person's loans that have a plan and a contract (the analysis and Start read it once when the switch is on); empty when there is none.</summary>
    public async Task<LoanSplitBook> SplitBookAsync(Guid userId, CancellationToken ct)
    {
        var raws = (await RawsAsync(userId, ct)).Where(r => r.Fields.ContractId is not null && r.Plan is not null).ToList();
        if (raws.Count == 0) return LoanSplitBook.Empty;
        var figures = (await FiguresAsync(userId, [.. raws.Select(r => r.Id)], ct)).ToLookup(x => x.LoanId, x => x.Figure);
        return new(raws.ToDictionary(r => r.Fields.ContractId!.Value, r => new LoanSplit(figures[r.Id], r.Plan, Money.Digits(r.Fields.Currency))));
    }

    /// <summary>The magnitude of a linked loan account's current balance in the loan's currency; null when it has none in that currency.</summary>
    private async Task<(decimal Amount, DateOnly AsOf)?> AccountDebtAsync(Guid userId, Guid accountId, string currency, CancellationToken ct)
    {
        var current = CurrentBalance.Choose(await balances.LatestDayAsync(userId, [accountId], ct), currency).PerCurrency.FirstOrDefault(b => b.Currency == currency);
        return current is null ? null : (Math.Abs(current.Amount), current.AsOf);
    }

    private async Task<LoanRow> ToRowAsync(Guid userId, Raw raw, IReadOnlyList<(Guid LoanId, LoanFigure Figure, Guid Id, string Note)> figures, bool withFigures, CancellationToken ct)
    {
        var (f, today) = (raw.Fields, Today);
        var mine = figures.Where(x => x.LoanId == raw.Id).ToList();
        var timeline = raw.Timeline([.. mine.Select(x => x.Figure)]);
        var began = raw.Began(mine.Select(x => x.Figure));
        LoanDebt? debt = null;
        decimal? debtValue = null;
        if (f.AccountId is { } account && await AccountDebtAsync(userId, account, f.Currency, ct) is { } held) (debt, debtValue) = (new(MoneyJson.Text(held.Amount), "account", held.AsOf), held.Amount);
        else if (timeline.At(today) is { } at) (debt, debtValue) = (new(MoneyJson.Text(at.Amount), at.Planned ? "plan" : "entered", timeline.FigureAt(today)!.AsOf), at.Amount);
        // what is still to come, from the newest figure
        Schedule? ahead = timeline.FigureAt(today) is { } newest ? timeline.ScheduleFrom(newest) : null;
        var future = ahead?.Rows.Where(r => r.Day > today).ToList();
        return new(raw.Id, f.Name, f.Kind, f.Currency, f.AccountId, f.ContractId, f.InNetWorth, f.Rate is { } r ? MoneyJson.Text(r) : null, f.Payment is { } p ? MoneyJson.Text(p) : null, f.Cycle, f.Interval, f.FirstPaymentOn, f.EndsOn,
            MoneyJson.Text(f.Fees), f.IsActive, f.Note, debt, ahead?.PayoffOn, future is null ? null : MoneyJson.Text(future.Sum(x => x.Interest)), future?.FirstOrDefault()?.Day,
            withFigures ? [.. mine.OrderByDescending(x => x.Figure.AsOf).Take(50).Select(x => new LoanFigureDto(x.Id, MoneyJson.Text(x.Figure.Amount), x.Figure.AsOf, x.Note))] : null, debtValue)
        {
            StartedOn = f.StartedOn, OriginalAmount = f.OriginalAmount is { } original ? MoneyJson.Text(original) : null, BeganOn = began.Day, BeganFrom = began.From,
        };
    }

    public async Task<List<LoanRow>> ListAsync(Guid userId, CancellationToken ct = default)
    {
        var raws = await RawsAsync(userId, ct);
        var figures = await FiguresAsync(userId, [.. raws.Select(r => r.Id)], ct);
        var rows = new List<LoanRow>();
        foreach (var raw in raws) rows.Add(await ToRowAsync(userId, raw, figures, false, ct));
        return rows;
    }

    public async Task<LoanRow?> GetAsync(Guid userId, Guid id, CancellationToken ct = default)
    {
        if ((await RawsAsync(userId, ct, id)).FirstOrDefault() is not { } raw) return null;
        return await ToRowAsync(userId, raw, await FiguresAsync(userId, [id], ct), true, ct);
    }

    private const string Insert =
        """
        insert into loans (id, user_id, name, kind, currency, account_id, contract_id, in_net_worth, interest_rate, payment, cycle, interval, first_payment_on, ends_on, fees, is_active, note, created_at, updated_at, started_on, original_amount)
        values ($1, $2, $3, $4, $5, $6, $7, $8, $9, $10, $11, $12, $13, $14, $15, $16, $17, $18, $18, $19, $20)
        """;

    private static readonly Error AccountUsed = Error.Conflict("loan.account_used", "That loan account is the debt of another loan.");
    private static readonly Error AccountKind = Error.Invalid("loan.account_kind", "Only a loan account can be the debt of a loan.");

    /// <summary>The loan's fields as stored, read inside the call's transaction (a write checks what is there before it changes it).</summary>
    public async Task<Raw?> RawAsync(IWriteDb db, Guid userId, Guid id, CancellationToken ct) =>
        (await db.QueryAsync($"select {Columns} from loans where user_id = $1 and id = $2", ReadRaw, ct, userId, id)).FirstOrDefault();

    internal static async Task<LoanFigure?> NewestFigureAsync(IWriteDb db, Guid userId, Guid id, CancellationToken ct) =>
        (await db.QueryAsync("select as_of, amount from loan_balances where user_id = $1 and loan_id = $2 order by as_of desc limit 1", r => new LoanFigure(r.GetFieldValue<DateOnly>(0), r.GetDecimal(1)), ct, userId, id)).FirstOrDefault();

    /// <summary>The account of a loan must be the person's own loan account: another person's account and one that is no loan account are both refused (the first as "not found", before anything is written).</summary>
    private static async Task<Error?> CheckAccountAsync(IWriteDb db, Guid userId, Guid? account, CancellationToken ct)
    {
        if (account is not { } id) return null;
        return (await db.QueryAsync("select kind from accounts where user_id = $1 and id = $2", r => r.GetString(0), ct, userId, id)).FirstOrDefault() switch { null => Error.NotFound(), "loan" => null, _ => AccountKind };
    }

    /// <summary>
    /// A loan with its first figure in the call's transaction (a loan always has a figure, unless its debt is a loan account's balance); the id of it. The plan must run from the figure: a payment below one period's interest is refused.
    /// </summary>
    public async Task<Result<Guid>> CreateAsync(IWriteDb db, Guid userId, LoanFields f, LoanFigure? first, CancellationToken ct = default)
    {
        if (first is null && f.AccountId is null) return Error.Invalid("loan.figure_required", "A loan needs the remaining debt on a day.");
        if (first is { } figure && PlanOf(f) is { } plan && Amortization.Build(figure.Amount, figure.AsOf, plan, Money.Digits(f.Currency)) is { Ok: false } bad) return bad.Error!;
        var id = Ids.New();
        await PersonLock.TakeAsync(db, userId, ct);
        if ((await db.QueryAsync("select count(*) from loans where user_id = $1", r => r.GetInt64(0), ct, userId))[0] >= MaxLoans) return Error.Conflict("loan.too_many", "There are too many loans.");
        if (await CheckAccountAsync(db, userId, f.AccountId, ct) is { } wrong) return wrong;
        if (f.AccountId is { } account && (await db.QueryAsync("select count(*) from loans where user_id = $1 and account_id = $2", r => r.GetInt64(0), ct, userId, account))[0] > 0) return AccountUsed;
        if (f.ContractId is { } contract && (await db.QueryAsync("select count(*) from contracts where user_id = $1 and id = $2", r => r.GetInt64(0), ct, userId, contract))[0] == 0) return Error.NotFound();
        if (f.ContractId is { } linked && (await db.QueryAsync("select count(*) from loans where user_id = $1 and contract_id = $2", r => r.GetInt64(0), ct, userId, linked))[0] > 0) return Error.Conflict("loan.contract_used", "That contract is the payment of another loan.");
        await db.ExecAsync(Insert, ct, id, userId, f.Name, f.Kind, f.Currency, f.AccountId, f.ContractId, f.InNetWorth, f.Rate, f.Payment, f.Cycle, f.Interval, f.FirstPaymentOn, f.EndsOn, f.Fees, f.IsActive, f.Note, time.GetUtcNow(), f.StartedOn, f.OriginalAmount);
        if (first is { } fig) await SetFigureAsync(db, userId, id, fig, "", ct);
        return id;
    }

    private static LoanPlan? PlanOf(LoanFields f) => f.Rate is { } r && f.Payment is { } p && f.Cycle is { } c && f.FirstPaymentOn is { } d ? new(r, p, c, f.Interval, d) : null;

    /// <summary>Saves the loan's form. A form that names no contract keeps the link the loan has ("make contract" set it; the form has no field for it): saving must never unlink it (review 2026-12-13, PW-1).</summary>
    public async Task<Result> UpdateAsync(IWriteDb db, Guid userId, Guid id, LoanFields f, CancellationToken ct = default)
    {
        if (await RawAsync(db, userId, id, ct) is not { } existing) return Error.NotFound();
        if (existing.Fields.Currency != f.Currency) return Error.Conflict("loan.currency_fixed", "The currency of a loan cannot change: its figures carry none.");
        if (PlanOf(f) is { } plan && await NewestFigureAsync(db, userId, id, ct) is { } newest && Amortization.Build(newest.Amount, newest.AsOf, plan, Money.Digits(f.Currency)) is { Ok: false } bad) return bad.Error!;
        if (await CheckAccountAsync(db, userId, f.AccountId, ct) is { } wrong) return wrong;
        if (f.AccountId is { } account && (await db.QueryAsync("select count(*) from loans where user_id = $1 and account_id = $2 and id <> $3", r => r.GetInt64(0), ct, userId, account, id))[0] > 0) return AccountUsed;
        if (f.ContractId is { } contract && (await db.QueryAsync("select count(*) from contracts where user_id = $1 and id = $2", r => r.GetInt64(0), ct, userId, contract))[0] == 0) return Error.NotFound();
        await db.ExecAsync(
            """
            update loans set name = $3, kind = $4, account_id = $5, contract_id = coalesce($6, contract_id), in_net_worth = $7, interest_rate = $8, payment = $9, cycle = $10, interval = $11, first_payment_on = $12, ends_on = $13,
              fees = $14, is_active = $15, note = $16, updated_at = $17, started_on = $18, original_amount = $19 where user_id = $1 and id = $2
            """, ct, userId, id, f.Name, f.Kind, f.AccountId, f.ContractId, f.InNetWorth, f.Rate, f.Payment, f.Cycle, f.Interval, f.FirstPaymentOn, f.EndsOn, f.Fees, f.IsActive, f.Note, time.GetUtcNow(), f.StartedOn, f.OriginalAmount);
        return Result.Success;
    }

    public async Task<Result> DeleteAsync(IWriteDb db, Guid userId, Guid id, CancellationToken ct = default)
    {
        if ((await db.QueryAsync("delete from loans where user_id = $1 and id = $2 returning kind", r => r.GetString(0), ct, userId, id)).FirstOrDefault() is not { } kind) return Error.NotFound();
        await audit.AddAsync(db, userId, "loan.deleted", id, new Dictionary<string, string> { ["kind"] = kind }, ct);
        return Result.Success;
    }

    /// <summary>A figure of the remaining debt; a second figure for the same day replaces the first. A day in the future is refused by the caller.</summary>
    public async Task<Result> AddFigureAsync(IWriteDb db, Guid userId, Guid id, LoanFigure figure, string note, CancellationToken ct = default)
    {
        if (await RawAsync(db, userId, id, ct) is not { } raw) return Error.NotFound();
        if (raw.Plan is { } plan && Amortization.Build(figure.Amount, figure.AsOf, plan, Money.Digits(raw.Fields.Currency)) is { Ok: false } bad) return bad.Error!;
        await SetFigureAsync(db, userId, id, figure, note, ct);
        return Result.Success;
    }

    private ValueTask<int> SetFigureAsync(IWriteDb db, Guid userId, Guid loanId, LoanFigure f, string note, CancellationToken ct) =>
        db.ExecAsync(
            """
            insert into loan_balances (id, user_id, loan_id, as_of, amount, note, captured_at) values ($1, $2, $3, $4, $5, $6, $7)
            on conflict (loan_id, as_of) do update set amount = excluded.amount, note = excluded.note, captured_at = excluded.captured_at
            """, ct, Ids.New(), userId, loanId, f.AsOf, f.Amount, note, time.GetUtcNow());

    /// <summary>The loan's plan as the contract it made: the one flow of the loans that needs another store, in the call's transaction.</summary>
    public async Task<Result> SetContractAsync(IWriteDb db, Guid userId, Guid id, Guid contractId, CancellationToken ct = default) =>
        await db.ExecAsync("update loans set contract_id = $3, updated_at = $4 where user_id = $1 and id = $2", ct, userId, id, contractId, time.GetUtcNow()) == 0 ? Error.NotFound() : Result.Success;

    /// <summary>The loan whose payments the contract expects, if any (the id).</summary>
    public async Task<Guid?> OfContractAsync(Guid userId, Guid contractId, CancellationToken ct) =>
        (await db.QueryAsync("select id from loans where user_id = $1 and contract_id = $2 order by created_at limit 1", r => r.GetGuid(0), ct, userId, contractId)).Select(x => (Guid?)x).FirstOrDefault();

    /// <summary>The schedule from the newest figure (or from the day asked: the newest figure on or before it); null when the loan has no plan or no figure.</summary>
    public async Task<Result<Schedule>?> ScheduleAsync(Guid userId, Guid id, CancellationToken ct = default)
    {
        if ((await RawsAsync(userId, ct, id)).FirstOrDefault() is not { } raw) return null;
        if (raw.Plan is not { } plan) return Error.Invalid("loan.no_plan", "The loan has no repayment plan.");
        var newest = (await FiguresAsync(userId, [id], ct)).MaxBy(x => x.Figure.AsOf);
        if (newest.Figure is null) return Error.Invalid("loan.no_figure", "The loan has no figure to start from.");
        return Amortization.Build(newest.Figure.Amount, newest.Figure.AsOf, plan, Money.Digits(raw.Fields.Currency));
    }
}
