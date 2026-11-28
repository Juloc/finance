using Base.Web;
using Finance.Imports;

namespace Finance.Banks;

/// <summary>The jobs of the runner (ARCHITECTURE 6.3), in the order a tick runs them. The sync is one more row of the same list (B4).</summary>
public static class RunnerJobs
{
    /// <summary>
    /// Clears the dry-run plans older than 24 hours, for every person who has one. The plans hold whole files; they are kept only as long as a dry run
    /// needs them. The store method is the one every plan and apply already calls for its person, so a plan can never be applied after it expired
    /// whether this job has run or not: this job only makes the file go away when nobody comes back.
    /// </summary>
    public static RunnerJob ImportPlans(ImportStore imports) => new("import_plans", TimeSpan.FromHours(1), async ct =>
    {
        foreach (var person in await imports.PeopleWithExpiredPlansAsync(ct)) await imports.ExpireAsync(person, ct);
    });

    /// <summary>Daily: the states of connect attempts a day after they ended, and the connections that were only being made and were never finished.</summary>
    public static RunnerJob BankCallbacks(BankStore banks) => new("bank_callbacks", TimeSpan.FromDays(1), banks.PurgeCallbacksAsync);

    /// <summary>At every tick: the sessions of removed connections are closed at the bank and the rows go.</summary>
    public static RunnerJob BankRemovals(BankService banks) => new("bank_removals", TimeSpan.Zero, banks.CloseRemovedAsync);

    /// <summary>At every tick: tells the health whether some connection keeps failing on its own (<see cref="FailingSignal"/>). A consent that ended or a TAN that is wanted is the person's to deal with, not a fault of the installation.</summary>
    public static RunnerJob BankHealth(BankStore banks, HealthState health) => new("bank_health", TimeSpan.Zero, async ct => health.Set(FailingSignal, await banks.AnyFailingAsync(ct)));

    public const string FailingSignal = "bank.failing";
}
