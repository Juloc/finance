using Base.Core;
using Base.Web;
using Base.Web.Auth;

namespace Finance.Hints;

public sealed record DismissRequest(string? Key);

/// <summary>The hints (ARCHITECTURE 16.4, 16.6): the whole list in pages and the dismissal of one. Nothing here takes an id of a thing: the key is the hint's own.</summary>
internal static class HintEndpoints
{
    public static void MapHints(this IEndpointRouteBuilder app)
    {
        app.MapGet("/api/hints", async (int? limit, string? cursor, HttpContext ctx, HintService hints) =>
        {
            var list = await hints.AllAsync(ctx.Person().UserId, ctx.RequestAborted);
            var all = list.Items;
            var page = PageRequest.From(limit, cursor);
            if (Cursor.TryDecode(page.Cursor, 2, out var parts) && int.TryParse(parts[0], out var rank)) all = [.. all.Where(h => h.Rank > rank || h.Rank == rank && string.CompareOrdinal(h.Key, parts[1]) > 0)];
            var taken = all.Take(page.Limit + 1).ToList();
            var shown = Page<Hint>.From(taken, page.Limit, h => Cursor.Encode(h.Rank.ToString(), h.Key));
            return Results.Ok(new { items = shown.Items, next = shown.Next, incomplete = list.Incomplete });
        });

        app.MapPost("/api/hints/dismiss", async (DismissRequest body, HttpContext ctx, HintStore store, TimeProvider time) =>
        {
            var v = new Validator();
            var key = v.Text("key", body.Key, 200);
            if (v.Error is { } error) return error.ToHttp();
            return (await store.DismissAsync(ctx.Person().UserId, key, DateOnly.FromDateTime(time.GetLocalNow().DateTime), ctx.RequestAborted)).ToHttp();
        });
    }
}
