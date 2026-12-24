using Base.Data;
using Finance.Accounts;
using Finance.Analysis;
using Finance.Balances;
using Finance.Banks;
using Finance.Bookings;
using Finance.Budgets;
using Finance.Categories;
using Finance.Contracts;
using Finance.Hints;
using Finance.Loans;
using Finance.Tax;
using Finance.Transfers;
using Finance.Wealth;
using Npgsql;

namespace Finance.Start;

/// <summary>A category as the start page needs it: its place in the tree, its name and mark.</summary>
internal sealed record StartCategory(Guid Id, string Key, Guid? ParentId, string Name, int? Color, string? Icon);

/// <summary>
/// Everything the start page reads that does not depend on anything else it reads, as statements of <b>one batch</b> (one trip). Every statement names the person (DATA-03): the ids come from the person's own rows only.
/// </summary>
internal sealed class StartData
{
    public required SqlBatch.Rows<(string Key, string Json)> Settings { get; init; }
    public required SqlBatch.Rows<Account> Accounts { get; init; }
    public required SqlBatch.Rows<StartCategory> Categories { get; init; }
    public required SqlBatch.Rows<FillNotice> Fill { get; init; }
    public required SqlBatch.Rows<Balance> Latest { get; init; }
    public required SqlBatch.Rows<Balance> Booked { get; init; }
    public required SqlBatch.Rows<(Guid AccountId, string Currency, DateOnly Day, decimal Sum)> Sums { get; init; }
    public required Func<List<AssetData>> Assets { get; init; }
    public required (SqlBatch.Rows<LoanStore.Raw> Raws, SqlBatch.Rows<(Guid LoanId, LoanFigure Figure, Guid Id, string Note)> Figures) Loans { get; init; }
    public required SqlBatch.Rows<MeasuredPart> Parts { get; init; }
    public required BudgetStore.Basics Basics { get; init; }
    public required SqlBatch.Rows<(Guid Id, BudgetSign Sign)> Signs { get; init; }
    public required ContractStore.Standing Contracts { get; init; }
    public required SqlBatch.Rows<PriceChangeRow> Changes { get; init; }
    public required HintStore.Answered Answered { get; init; }
    public required SqlBatch.Rows<BankConnection> Banks { get; init; }
    public required SqlBatch.Rows<TidyRow> Tidy { get; init; }
    public required SqlBatch.Rows<string> Covered { get; init; }
    public required SqlBatch.Rows<string> Held { get; init; }
    public required Func<(bool Enabled, long Open)>? Tax { get; init; }
    public required SqlBatch.Rows<BookingStore.Coming> Coming { get; init; }
    public required SqlBatch.Rows<AnalysisStore.DayCell> Cells { get; init; }
    public required Func<int> Offers { get; init; }

    /// <param name="from">The first day of the months the page shows (the first of the month eleven before this one).</param>
    public static StartData Add(SqlBatch batch, Guid userId, DateOnly today, DateOnly from, TimeZoneInfo zone, TransferService transfers) => new()
    {
        Settings = batch.Add("select key, value::text from user_settings where user_id = $1", r => (r.GetString(0), r.GetString(1)), userId),
        Accounts = batch.Add($"select {AccountStore.Columns} from accounts where user_id = $1 order by id", AccountStore.Read, userId),
        Categories = batch.Add("select id, key, parent_id, name, color, icon from categories where user_id = $1 order by sort, name, id",
            r => new StartCategory(r.GetGuid(0), r.GetString(1), r.IsDBNull(2) ? null : r.GetGuid(2), r.GetString(3), r.IsDBNull(4) ? null : r.GetInt16(4), r.IsDBNull(5) ? null : r.GetString(5)), userId),
        Fill = batch.Add("select r.id, (select count(*) from category_fill_effects e where e.user_id = r.user_id and e.run_id = r.id) from category_fills r where r.user_id = $1 and r.closed_at is null",
            r => new FillNotice(r.GetGuid(0), r.GetInt64(1)), userId),
        Latest = batch.Add($"select {BalanceStore.Columns} from balances b where b.user_id = $1 and (b.account_id, b.currency, b.as_of) in (select account_id, currency, max(as_of) from balances where user_id = $1 group by account_id, currency)", BalanceStore.Read, userId),
        Booked = batch.Add($"select {BalanceStore.Columns} from balances where user_id = $1 and type = any($2)", BalanceStore.Read, userId, BalanceStore.BookedTypes),
        Sums = batch.Add("select account_id, currency, day, sum(amount) from bookings where user_id = $1 and status = 'booked' and day is not null group by account_id, currency, day",
            r => (r.GetGuid(0), r.GetString(1), r.GetFieldValue<DateOnly>(2), r.GetDecimal(3)), userId),
        Assets = AssetStore.Add(batch, userId),
        Loans = LoanStore.Add(batch, userId),
        Parts = batch.Add(WealthStore.PartsSql, WealthStore.ReadPart, userId, from, today),
        Basics = BudgetStore.AddSnapshot(batch, userId),
        Signs = BudgetStore.AddSigns(batch, userId),
        Contracts = ContractStore.AddStanding(batch, userId, today, zone),
        Changes = batch.Add(ContractStore.PriceChangesSql, ContractStore.ReadPriceChange, userId),
        Answered = HintStore.AddAnswers(batch, userId, today),
        Banks = batch.Add(BankStore.ListSql, BankStore.ReadConnection, userId),
        Tidy = batch.Add(CategoryStore.TidySql, CategoryStore.ReadTidy, userId),
        Covered = batch.Add(Rates.RateStore.CoveredSql, r => r.GetString(0), today.AddDays(-Rates.RateBook.LookbackDays), today),
        Held = batch.Add(Rates.RateStore.HeldSql, r => r.GetString(0), userId),
        Tax = HintRules.TaxYearToReview(today) is { } year && GermanyTax.Supports(year) ? TaxStore.AddOpen(batch, userId, year) : null,
        Coming = BookingStore.AddComing(batch, userId, today),
        Cells = AnalysisStore.AddDayCells(batch, userId, from, today),
        Offers = transfers.AddOffers(batch, userId),
    };
}
