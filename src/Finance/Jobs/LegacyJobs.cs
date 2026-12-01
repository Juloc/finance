
namespace Finance.Jobs;

/// <summary>
/// STOPGAP of the move to base 1.0 (docs/MOVE-1.0.md): the JSON endpoints of 0.x that have not moved yet (rules, banks, depots, rates, M3 to M6) still report their steps into the registry with <c>?job=</c>. Nothing asks for them any
/// more until their pages come (the progress of a job is <see cref="Services.ReadJob"/> and the live part of the page); the registry keeps them like any other. This goes with the last of those endpoints.
/// </summary>
internal static class LegacyJobs
{
    /// <summary>The progress of the request that names a job (<c>?job=</c>), else one that does nothing. Dispose it when the work ends.</summary>
    public static JobProgress Job(this HttpContext ctx) =>
        ctx.RequestServices.GetRequiredService<JobRegistry>().Begin(ctx.Person().UserId, Guid.TryParse(ctx.Request.Query["job"], out var id) ? id : null);
}
