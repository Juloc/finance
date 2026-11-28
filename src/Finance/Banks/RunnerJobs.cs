using Finance.Imports;

namespace Finance.Banks;

/// <summary>The jobs of the runner (ARCHITECTURE 6.3). Later jobs (bank callbacks, removals, sync, health) are rows of the same list.</summary>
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
}
