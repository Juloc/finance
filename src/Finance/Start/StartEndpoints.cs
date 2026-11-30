using Base.Web.Auth;

namespace Finance.Start;

/// <summary>The start page (ARCHITECTURE 16.4, 16.6): the tiles and the first hints in one call, all of the person's own.</summary>
internal static class StartEndpoints
{
    public static void MapStart(this IEndpointRouteBuilder app) =>
        app.MapGet("/api/start", async (HttpContext ctx, StartService start) => Results.Ok(await start.AnswerAsync(ctx.Person().UserId, ctx.RequestAborted)));
}
