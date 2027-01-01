using Base.Web;
using Finance.Contracts;
using Finance.Hints;
using Finance.Imports;
using Finance.Depot;
using Finance.Rates;
using Finance.Shares;
using Finance.Tax;
using Finance.Wealth;

namespace Finance.Banks;

/// <summary>The jobs of the runner (ARCHITECTURE 6.3), in the order a tick runs them.</summary>
public static class RunnerJobs
{
    /// <summary>
    /// First in the order (ARCHITECTURE 15.6): the ECB table. Due at every tick, because the service itself says when it has nothing to do (the table reaches back far enough and is
    /// not older than 12 hours), so a fill of many years goes on tick by tick. No person's id is anywhere in it.
    /// </summary>
    public static RunnerJob Rates(RateService rates) => new("rates", TimeSpan.Zero, rates.RunAsync);

    /// <summary>
    /// Clears the dry-run plans older than 24 hours, for every person who has one. The plans hold whole files; they are kept only as long as a dry run
    /// needs them. The store method is the one every plan and apply already calls for its person, so a plan can never be applied after it expired
    /// whether this job has run or not: this job only makes the file go away when nobody comes back.
    /// </summary>
    public static RunnerJob ImportPlans(ImportStore imports) => new("import_plans", TimeSpan.FromHours(1), async ct =>
    {
        foreach (var person in await imports.PeopleWithExpiredPlansAsync(ct)) await imports.ExpireAsync(person, ct);
    });

    /// <summary>Hourly: a connect attempt left at the bank goes once its sign-in has run out, the states a day after they ended, and the connections that were only being made and were never finished.</summary>
    public static RunnerJob BankCallbacks(BankStore banks) => new("bank_callbacks", TimeSpan.FromHours(1), banks.PurgeCallbacksAsync);

    /// <summary>At every tick: the sessions of removed connections are closed at the bank and the rows go.</summary>
    public static RunnerJob BankRemovals(BankService banks) => new("bank_removals", TimeSpan.Zero, banks.CloseRemovedAsync);

    /// <summary>
    /// At every tick: a consent whose end has passed ends without a call, then the due connections are read, oldest first, at most 20 a tick, one after
    /// another (the pace is per person and the app is small). A run that throws fails only its own connection, which backs off like any failed run
    /// (<see cref="BankSyncStore.RecordCrashAsync"/>): the job does not fail as a whole, so one broken connection cannot delay everybody else's read by a
    /// back-off of up to a day. A person who switched <c>bank.auto_sync</c> off is not read, and a connection that rests is left alone.
    /// </summary>
    public static RunnerJob BankSync(BankSyncService sync, BankSyncStore store, BankConfig config, TimeProvider time, ILogger<BankSyncService> log) => new("bank_sync", TimeSpan.Zero, async ct =>
    {
        await store.EndExpiredConsentsAsync(time.GetUtcNow(), ct);
        foreach (var (userId, id, first) in await store.DueAsync(time.GetUtcNow(), 20, ct))
        {
            var (trigger, started) = (first ? "connect" : "auto", time.GetUtcNow());
            try { await sync.SyncAsync(userId, id, trigger, null, null, ct); }
            catch (Exception e) when (e is not OperationCanceledException)
            {
                // the type (and a database exception's message and SqlState), see FailureLog
                log.LogWarning("A read of a bank connection threw {Failure}; the connection backs off", FailureLog.Describe(e));
                await store.RecordCrashAsync(userId, id, trigger, started, await config.MinIntervalAsync(ct), ct);
            }
        }
    });

    /// <summary>
    /// Daily, the first tick after a new version (ARCHITECTURE 13.2, "A payment provider"): the debits of PayPal "pay later" among what is there already are judged once; later runs only find what a write that does not look has changed.
    /// </summary>
    public static RunnerJob PayLater(Finance.Transfers.TransferService transfers) => new("pay_later", TimeSpan.FromDays(1), transfers.PayLaterForAllAsync);

    /// <summary>At every tick, and with nothing to do after it: the one look through each person's whole history for transfers (ARCHITECTURE 13.2).</summary>
    public static RunnerJob TransferHistory(Finance.Transfers.TransferService transfers) => new("transfer_history", TimeSpan.Zero, transfers.HistoryForAllAsync);

    /// <summary>At every tick: tells the health whether some connection keeps failing on its own (<see cref="FailingSignal"/>). A consent that ended or a TAN that is wanted is the person's to deal with, not a fault of the installation.</summary>
    public static RunnerJob BankHealth(BankStore banks, HealthState health) => new("bank_health", TimeSpan.Zero, async ct => health.Set(FailingSignal, await banks.AnyFailingAsync(ct)));

    /// <summary>Daily, after <c>bank_sync</c> (ARCHITECTURE 14.5): the price changes of the contracts, which need the history and no click. The expected future, the budgets and the proposals are computed when asked.</summary>
    public static RunnerJob Contracts(ContractStore contracts) => new("contracts", TimeSpan.FromDays(1), contracts.DetectPriceChangesAsync);

    /// <summary>At every tick, after <c>bank_sync</c> (ARCHITECTURE 15.6): the unread depot reports, oldest first, at most 20, into snapshots. Cheap when nothing is unread.</summary>
    public static RunnerJob DepotSnapshots(DepotService depot) => new("depot_snapshots", TimeSpan.Zero, depot.ReadReportsAsync);

    /// <summary>Every 12 hours, after the snapshots: the prices of the open positions from the free source, at most 50 securities a tick.</summary>
    public static RunnerJob Prices(PriceService prices) => new("prices", TimeSpan.FromHours(12), prices.RunAsync);

    /// <summary>
    /// Every 6 hours, last in the order (ARCHITECTURE 15.6): today's net-worth parts of every person who has a source, after the balances, positions, prices and rates of the same tick. A person is one transaction
    /// and a person who fails does not stop the next: only counts are logged, never an amount or a name.
    /// </summary>
    public static RunnerJob NetWorth(WealthService wealth, WealthStore store, ILogger<WealthService> log) => new("net_worth", TimeSpan.FromHours(6), async ct =>
    {
        var failed = 0;
        foreach (var person in await store.PeopleAsync(ct))
        {
            try { await wealth.CaptureAsync(person, ct); }
            catch (Exception e) when (e is not OperationCanceledException) { failed++; log.LogWarning("A net-worth capture threw {Type}", e.GetType().Name); }
        }
        if (failed > 0) throw new InvalidOperationException($"{failed} capture(s) failed");
    });

    public const string FailingSignal = "bank.failing";

    /// <summary>Daily, after the bookings and the contracts of the same tick (ARCHITECTURE 20.3): the tax suggestions of the current and the previous year, for each person who left them on. A failure in it stops no other job, and no booking waits for it.</summary>
    public static RunnerJob TaxCandidates(TaxService tax) => new("tax_candidates", TimeSpan.FromDays(1), tax.RunAsync);

    /// <summary>
    /// Daily, after <c>bank_sync</c> (ARCHITECTURE 13.3): fills the bookings without a category where the person's rules, contracts, history, the catalogue and their own accounts decide with certainty, and records what it did (the notice
    /// "n Buchungen kategorisiert" with its way back). The first tick after a deploy is the one pass over old bookings; later ticks only find what the person's history has taught since. A person who fails does not stop the next.
    /// </summary>
    public static RunnerJob CategoryFill(Finance.Categories.CategoryFillStore fill, ILogger<Finance.Categories.CategoryFillStore> log) => new("category_fill", TimeSpan.FromDays(1), async ct =>
    {
        var failed = 0;
        foreach (var person in await fill.PeopleAsync(ct))
        {
            try { await fill.RunAsync(person, ct); }
            catch (Exception e) when (e is not OperationCanceledException) { failed++; log.LogWarning("Filling categories failed for a person: {Failure}", FailureLog.Describe(e)); }
        }
        if (failed > 0) log.LogWarning("Filling categories failed for {Count} people", failed);
    });

    /// <summary>Daily, after the bookings of the same tick (ARCHITECTURE 14.2): what is left of the closed periods of a budget goes to its savings goal. A person who fails does not stop the next.</summary>
    public static RunnerJob BudgetRests(Finance.Budgets.BudgetStore budgets, ILogger<Finance.Budgets.BudgetStore> log) => new("budget_rests", TimeSpan.FromDays(1), async ct =>
    {
        var failed = 0;
        foreach (var person in await budgets.RestPeopleAsync(ct))
        {
            try { await budgets.SaveRestsAsync(person, ct); }
            catch (Exception e) when (e is not OperationCanceledException) { failed++; log.LogWarning("Saving the rests of budgets failed for a person: {Failure}", FailureLog.Describe(e)); }
        }
        if (failed > 0) throw new InvalidOperationException($"{failed} rest(s) failed");
    });

    /// <summary>Weekly: the AI proposes categories, and which bank texts are one merchant, for the people who asked for it (ARCHITECTURE 13.13, 13.14). It changes no booking; an AI that is off or away is no failure of the job, the person can ask by hand.</summary>
    public static RunnerJob TidyOffers(Finance.Categories.TidyAi ai, Finance.Merchants.MerchantAi names) => new("tidy_offers", TimeSpan.FromDays(7), async ct =>
    {
        foreach (var person in await ai.WeeklyPeopleAsync(ct))
        {
            await ai.RunAsync(person, Finance.Jobs.JobProgress.None, ct);
            await names.RunAsync(person, Finance.Jobs.JobProgress.None, ct);
        }
    });

    /// <summary>Daily, last in the order (ARCHITECTURE 16.5): the dismissals of hints whose day has passed, and nothing else. The hints themselves are computed when asked.</summary>
    public static RunnerJob Hints(HintStore hints) => new("hints", TimeSpan.FromDays(1), async ct => await hints.PurgeAsync(ct));

    /// <summary>Hourly, after everything it speaks of (ARCHITECTURE 19.5): tells each person what is new and needs them. A person who fails does not stop the next.</summary>
    public static RunnerJob Notices(Finance.Notices.NoticeService notices, ILogger<Finance.Notices.NoticeService> log) => new("notices", TimeSpan.FromHours(1), async ct =>
    {
        var failed = 0;
        foreach (var person in await notices.PeopleAsync(ct))
        {
            try { await notices.RunAsync(person, ct); }
            catch (Exception e) when (e is not OperationCanceledException) { failed++; log.LogWarning("Looking for notices failed for a person: {Failure}", FailureLog.Describe(e)); }
        }
        if (failed > 0) throw new InvalidOperationException($"{failed} look(s) failed");
    });

    /// <summary>Daily: an invitation to a shared account that nobody answered in its days (14 by default) ends (ARCHITECTURE 17.2).</summary>
    public static RunnerJob ShareInvites(ShareStore shares) => new("share_invites", TimeSpan.FromDays(1), shares.ExpireInvitesAsync);

    /// <summary>Daily, last in the order: the pictures of the banks people have that are still missing (ARCHITECTURE 13.7). A fetch that fails fails no job.</summary>
    public static RunnerJob BankPictures(BankPictures pictures) => new("bank_pictures", TimeSpan.FromDays(1), pictures.FetchDueAsync);
}
