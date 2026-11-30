using Base.Core;
using Base.Web;
using Base.Web.Auth;

namespace Finance.Jobs;

/// <summary>The progress of a long request of the person (see <see cref="JobRegistry"/>). An id that is not theirs is "not found", as one that does not exist.</summary>
internal static class JobEndpoints
{
    public static void MapJobs(this IEndpointRouteBuilder app) =>
        app.MapGet("/api/jobs/{id:guid}", (Guid id, HttpContext ctx, JobRegistry jobs) =>
            jobs.Find(ctx.Person().UserId, id) is { } view ? Results.Ok(view) : Error.NotFound().ToHttp());

    /// <summary>The progress of the request that names a job (<c>?job=</c>), else one that does nothing. Dispose it when the work ends.</summary>
    public static JobProgress Job(this HttpContext ctx) =>
        ctx.RequestServices.GetRequiredService<JobRegistry>().Begin(ctx.Person().UserId, Guid.TryParse(ctx.Request.Query["job"], out var id) ? id : null);
}
