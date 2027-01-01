using Base.Data;
using Finance.Accounts;
using Finance.Analysis;
using Finance.Balances;
using Finance.Banks;
using Finance.Bookings;
using Finance.Budgets;
using Finance.Categories;
using Finance.Contracts;
using Finance.Goals;
using Finance.Hints;
using Finance.Loans;
using Finance.Tax;
using Finance.Transfers;
using Finance.Wealth;
using Npgsql;

using Finance.Planned;

namespace Finance.Start;

/// <summary>A category as the start page needs it: its place in the tree, its name and mark.</summary>
internal sealed record StartCategory(Guid Id, string Key, Guid? ParentId, string Name, int? Color, string? Icon);

/// <summary>
/// Everything the start page reads that does not depend on anything else it reads, as statements of <b>one batch</b> (one trip). Every statement names the person (DATA-03): the ids come from the person's own rows only.
/// <b>One part that fails does not take the page with it</b> (16.10): then, and only then, each part is read on its own, the one that fails stays empty and its name is in <see cref="Broken"/>.
/// </summary>
internal sealed class StartData
{
    public SqlBatch.Rows<(string Key, string Json)> Settings { get; private set; } = null!;
    public SqlBatch.Rows<Account> Accounts { get; private set; } = null!;
    public SqlBatch.Rows<StartCategory> Categories { get; private set; } = null!;
    public SqlBatch.Rows<FillNotice> Fill { get; private set; } = null!;
    public SqlBatch.Rows<Balance> Latest { get; private set; } = null!;
    public SqlBatch.Rows<Balance> Booked { get; private set; } = null!;
    public SqlBatch.Rows<(Guid AccountId, string Currency, DateOnly Day, decimal Sum)> Sums { get; private set; } = null!;
    public Func<List<AssetData>> Assets { get; private set; } = null!;
    public (SqlBatch.Rows<LoanStore.Raw> Raws, SqlBatch.Rows<(Guid LoanId, LoanFigure Figure, Guid Id, string Note)> Figures) Loans { get; private set; }
    public SqlBatch.Rows<MeasuredPart> Parts { get; private set; } = null!;
    public BudgetStore.Basics Basics { get; private set; } = null!;
    public SqlBatch.Rows<(Guid Id, BudgetSign Sign)> Signs { get; private set; } = null!;
    public ContractStore.Standing Contracts { get; private set; } = null!;
    public SqlBatch.Rows<PriceChangeRow> Changes { get; private set; } = null!;
    public HintStore.Answered Answered { get; private set; } = null!;
    public SqlBatch.Rows<BankConnection> Banks { get; private set; } = null!;
    public SqlBatch.Rows<TidyRow> Tidy { get; private set; } = null!;
    public SqlBatch.Rows<long> Waiting { get; private set; } = null!;
    public SqlBatch.Rows<string> Covered { get; private set; } = null!;
    public SqlBatch.Rows<string> Held { get; private set; } = null!;
    public Func<(bool Enabled, long Open)>? Tax { get; private set; }
    public SqlBatch.Rows<BookingStore.Coming> Coming { get; private set; } = null!;
    public SqlBatch.Rows<AnalysisStore.DayCell> Cells { get; private set; } = null!;
    public Func<int> Offers { get; private set; } = null!;
    public SqlBatch.Rows<PaymentRow> Payments { get; private set; } = null!;
    public SqlBatch.Rows<Finance.Merges.DoubleRow> DoubleRows { get; private set; } = null!;
    public SqlBatch.Rows<Finance.Merges.DoubleAccount> DoubleAccounts { get; private set; } = null!;
    public SqlBatch.Rows<Finance.Planned.PlannedPayment> Planned { get; private set; } = null!;
    public Finance.Cards.CardStore.OutlookRead Cards { get; private set; } = null!;
    public SqlBatch.Rows<Finance.Planned.PlannedCandidate> PlannedBookings { get; private set; } = null!;
    /// <summary>Read only for a board that has the card, or for the store of all cards: none else has rows.</summary>
    public SqlBatch.Rows<NotedSum> Noted { get; private set; } = null!;
    public SqlBatch.Rows<SavingsGoals.Raw> Goals { get; private set; } = null!;
    /// <summary>What "Frei" takes off for the savings goals.</summary>
    public Finance.Free.FreeGoals FreeGoals { get; private set; } = null!;

    // the cards the person has are in the settings the same batch reads, so the statement asks them itself; a kind that no default and no old layout has can only be in a stored board
    private static string OnBoard(string kind, bool every) => every ? " true" : $" exists (select 1 from user_settings s where s.user_id = $1 and s.key = '{BoardLayout.Key}' and s.value @? '$.*[*] ? (@.kind == \"{kind}\")')";

    /// <summary>The payments of contracts by day, and the course of the savings goals: read only for an own card of those, else no rows.</summary>
    public SqlBatch.Rows<OwnFigures.Paid> Paid { get; private set; } = null!;
    /// <summary>The purchases that are paid later and not paid yet.</summary>
    public OpenPurchases.Read Later { get; private set; } = null!;
    public SqlBatch.Rows<GoalStep> Steps { get; private set; } = null!;

    // the same for a card a person put together, by what it shows; a choice that is only being looked at (a window's preview) counts as one
    private static string Own(string what, IReadOnlySet<string>? asked) => asked?.Contains(what) == true ? " true"
        : $" exists (select 1 from user_settings s where s.user_id = $1 and s.key = '{BoardLayout.Key}' and s.value @? '$.*[*] ? (@.kind == \"{OwnCard.Kind}\" && @.settings.what == \"{what}\")')";

    /// <summary>The parts that could not be read.</summary>
    public HashSet<string> Broken { get; } = [];

    /// <param name="from">The first day of the months the page shows (the first of the month eleven before this one).</param>
    public static async Task<StartData> ReadAsync(SqlScope sql, Guid userId, DateOnly today, DateOnly from, TimeZoneInfo zone, TransferService transfers, ILogger log, CancellationToken ct, IReadOnlySet<string>? asked = null, bool preview = false, bool every = false)
    {
        var d = new StartData();
        var parts = d.Statements(userId, today, from, zone, transfers, asked, every);
        if (preview && asked is not null)
        {
            // a preview reads only what its sources need: the other statements go into a batch that is never run, so their rows stay empty
            var needs = asked.SelectMany<string, string>(what => what switch
            {
                OwnCard.Accounts or OwnCard.Worth or OwnCard.Depot => ["base", "latest", "loans", "wealth"],
                OwnCard.InOut or OwnCard.Spending or OwnCard.Income => ["base", "latest", "loans", "month"],
                OwnCard.Budgets => ["base", "latest", "loans", "budgets", "month"],
                OwnCard.Contracts => ["base", "latest", "contracts", "paid", "month"],
                _ => ["base", "latest", "goals"],
            }).ToHashSet();
            var unread = sql.Batch();
            foreach (var part in parts.Where(p => !needs.Contains(p.Tag))) part.Add(unread);
            parts = [.. parts.Where(p => needs.Contains(p.Tag))];
        }
        var all = sql.Batch();
        foreach (var part in parts) part.Add(all);
        try { await all.RunAsync(ct); return d; }
        catch (PostgresException e) { log.LogWarning("The batch of the start page failed: {Code}", e.SqlState); }
        foreach (var (_, name, add) in parts)
        {
            var one = sql.Batch();
            add(one);
            // without the person's settings, accounts and categories there is no page: that failure is the page's
            if (name == "base") { await one.RunAsync(ct); continue; }
            try { await one.RunAsync(ct); }
            catch (PostgresException e)
            {
                d.Broken.Add(name);
                log.LogWarning("The part {Part} of the start page could not be read: {Code}", name, e.SqlState);
            }
        }
        return d;
    }

    private (string Tag, string Name, Action<SqlBatch> Add)[] Statements(Guid userId, DateOnly today, DateOnly from, TimeZoneInfo zone, TransferService transfers, IReadOnlySet<string>? asked, bool every) =>
    [
        ("base", "base", batch =>
        {
            Settings = batch.Add("select key, value::text from user_settings where user_id = $1", r => (r.GetString(0), r.GetString(1)), userId);
            Accounts = batch.Add($"select {AccountStore.Columns} from accounts where user_id = $1 order by id", AccountStore.Read, userId);
            Categories = batch.Add("select id, key, parent_id, name, color, icon from categories where user_id = $1 order by sort, name, id",
                r => new StartCategory(r.GetGuid(0), r.GetString(1), r.IsDBNull(2) ? null : r.GetGuid(2), r.GetString(3), r.IsDBNull(4) ? null : r.GetInt16(4), r.IsDBNull(5) ? null : r.GetString(5)), userId);
        }),
        ("fill", "fill", batch => Fill = batch.Add("select r.id, (select count(*) from category_fill_effects e where e.user_id = r.user_id and e.run_id = r.id) from category_fills r where r.user_id = $1 and r.closed_at is null",
            r => new FillNotice(r.GetGuid(0), r.GetInt64(1)), userId)),
        ("latest", "wealth", batch => Latest = batch.Add($"select {BalanceStore.Columns} from balances b where b.user_id = $1 and (b.account_id, b.currency, b.as_of) in (select account_id, currency, max(as_of) from balances where user_id = $1 group by account_id, currency)", BalanceStore.Read, userId)),
        ("loans", "wealth", batch => Loans = LoanStore.Add(batch, userId)),
        ("wealth", "wealth", batch =>
        {
            Booked = batch.Add($"select {BalanceStore.Columns} from balances where user_id = $1 and type = any($2)", BalanceStore.Read, userId, BalanceStore.BookedTypes);
            Sums = BookingStore.AddDailySums(batch, userId);
            Assets = AssetStore.Add(batch, userId);
            Parts = batch.Add(WealthStore.PartsSql, WealthStore.ReadPart, userId, from, today);
        }),
        ("budgets", "budgets", batch =>
        {
            Basics = BudgetStore.AddSnapshot(batch, userId, zone);
            Signs = BudgetStore.AddSigns(batch, userId);
        }),
        ("contracts", "contracts", batch =>
        {
            Contracts = ContractStore.AddStanding(batch, userId, today, zone);
            Planned = PlannedStore.AddOpen(batch, userId);
            Cards = Finance.Cards.CardStore.AddOutlook(batch, userId, today);
            Changes = batch.Add(ContractStore.PriceChangesSql, ContractStore.ReadPriceChange, userId);
        }),
        ("answers", "answers", batch => Answered = HintStore.AddAnswers(batch, userId, today)),
        ("banks", "banks", batch => Banks = batch.Add(BankStore.ListSql, BankStore.ReadConnection, userId)),
        ("data", "data", batch =>
        {
            Tidy = batch.Add(CategoryStore.TidySql, CategoryStore.ReadTidy, userId);
            Waiting = batch.Add(CategoryStore.WaitingSql, static r => r.GetInt64(0), userId);
            Covered = batch.Add(Rates.RateStore.CoveredSql, r => r.GetString(0), today.AddDays(-Rates.RateBook.LookbackDays), today);
            Held = batch.Add(Rates.RateStore.HeldSql, r => r.GetString(0), userId);
        }),
        ("tax", "tax", batch => Tax = HintRules.TaxYearToReview(today) is { } year && GermanyTax.Supports(year) ? TaxStore.AddOpen(batch, userId, year) : null),
        ("expected", "expected", batch => Coming = BookingStore.AddComing(batch, userId, today)),
        ("month", "month", batch => Cells = AnalysisStore.AddDayCells(batch, userId, from, today)),
        ("transfers", "transfers", batch => Offers = transfers.AddOffers(batch, userId)),
        ("payments", "payments", batch =>
        {
            Payments = SamePaymentStore.Add(batch, userId, today);
            DoubleRows = batch.Add(Finance.Merges.DoubleStore.RowsSql, Finance.Merges.DoubleStore.ReadRow, userId);
            DoubleAccounts = batch.Add(Finance.Merges.DoubleStore.AccountsSql, Finance.Merges.DoubleStore.ReadAccount, userId);
            PlannedBookings = PlannedStore.AddCandidates(batch, userId);
        }),
        ("balance", "balance", batch => Noted = batch.Add(Standing.NotedSql.Replace("where user_id = $1 and", "where user_id = $1 and" + OnBoard("balance", every) + " and", StringComparison.Ordinal), Standing.ReadNoted, userId)),
        ("free", "free", batch => FreeGoals = Finance.Free.FreeGoals.Add(batch, userId, today, zone)),
        ("owed", "owed", batch => Later = OpenPurchases.Add(batch, userId, today)),
        ("goals", "goals", batch =>
        {
            Goals = SavingsGoals.AddWhere(batch, userId, zone, "(" + OnBoard("goals", every) + " or" + Own(OwnCard.Goals, asked) + ")");
            Steps = GoalSteps.AddWhere(batch, userId, zone, Own(OwnCard.Goals, asked));
        }),
        ("paid", "paid", batch => Paid = batch.Add(
            """
            select b.contract_id, b.day, b.currency, b.amount from bookings b join contracts c on c.user_id = b.user_id and c.id = b.contract_id
            where b.user_id = $1 and c.direction = 'expense' and b.status = 'booked' and not b.is_ignored and b.day between $2 and $3 and
            """ + " " + ContractStore.Paid("b") + " and" + Own(OwnCard.Contracts, asked),
            r => new OwnFigures.Paid(r.GetGuid(0), r.GetFieldValue<DateOnly>(1), r.GetString(2), r.GetDecimal(3)), userId, from, today)),
    ];
}
