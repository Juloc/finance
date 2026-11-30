using Base.Core;
using Base.Web;
using Base.Web.Auth;
using Finance.Categories;

namespace Finance.Collections;

public sealed record CollectionRequest(string? Name, string? Note, int? Color, string? Icon, DateOnly? StartsOn, DateOnly? EndsOn, string? Status);
public sealed record MembersRequest(Guid[]? Ids);

/// <summary>The collections (ARCHITECTURE 13.5). The bookings of a collection are the list of bookings with its <c>collectionId</c> filter.</summary>
internal static class CollectionEndpoints
{
    private const int MaxName = 100, MaxNote = 2000;

    public static void MapCollections(this IEndpointRouteBuilder app)
    {
        // a person's collections are a short list the page keeps whole, so it is not paged
        app.MapGet("/api/collections", async (HttpContext ctx, CollectionStore collections) => Results.Ok(new { items = await collections.ListAsync(ctx.Person().UserId, ctx.RequestAborted) }));

        app.MapPost("/api/collections", async (CollectionRequest body, HttpContext ctx, CollectionStore collections) =>
        {
            if (Fields(body, out var error) is not { } fields) return error!.ToHttp();
            return (await collections.CreateAsync(ctx.Person().UserId, fields, ctx.RequestAborted)).ToHttp(c => Results.Ok(c));
        });

        app.MapGet("/api/collections/{id:guid}", async (Guid id, HttpContext ctx, CollectionStore collections) =>
            await collections.GetAsync(ctx.Person().UserId, id, ctx.RequestAborted) is { } c ? Results.Ok(c) : Error.NotFound().ToHttp());

        app.MapPut("/api/collections/{id:guid}", async (Guid id, CollectionRequest body, HttpContext ctx, CollectionStore collections) =>
        {
            if (Fields(body, out var error) is not { } fields) return error!.ToHttp();
            return (await collections.UpdateAsync(ctx.Person().UserId, id, fields, ctx.RequestAborted)).ToHttp(c => Results.Ok(c));
        });

        app.MapDelete("/api/collections/{id:guid}", async (Guid id, HttpContext ctx, CollectionStore collections) =>
            await collections.DeleteAsync(ctx.Person().UserId, id, ctx.RequestAborted) ? Results.NoContent() : Error.NotFound().ToHttp());

        // adding and taking out are two routes: a DELETE has no body to carry up to 500 ids
        app.MapPost("/api/collections/{id:guid}/bookings", async (Guid id, MembersRequest body, HttpContext ctx, CollectionStore collections) =>
            Members(body, out var ids) is { } error ? error.ToHttp() : (await collections.ChangeMembersAsync(ctx.Person().UserId, id, ids, false, ctx.RequestAborted)).ToHttp(o => Results.Ok(o)));

        app.MapPost("/api/collections/{id:guid}/bookings/remove", async (Guid id, MembersRequest body, HttpContext ctx, CollectionStore collections) =>
            Members(body, out var ids) is { } error ? error.ToHttp() : (await collections.ChangeMembersAsync(ctx.Person().UserId, id, ids, true, ctx.RequestAborted)).ToHttp(o => Results.Ok(o)));
    }

    private static Error? Members(MembersRequest body, out Guid[] ids)
    {
        ids = [.. (body.Ids ?? []).Distinct()];
        if (ids.Length is > 0 and <= CollectionStore.MaxMembers) return null;
        var v = new Validator();
        v.Fail("ids", ids.Length == 0 ? Validator.Required : Validator.OutOfRange);
        return v.Error;
    }

    private static CollectionFields? Fields(CollectionRequest b, out Error? error)
    {
        var v = new Validator();
        var name = v.Text("name", b.Name, MaxName);
        var note = v.OptionalText("note", b.Note, MaxNote, multiline: true);
        var status = v.OneOf("status", b.Status ?? "active", CollectionStore.States);
        if (b.Color is { } c && c is < 0 or > 9) v.Fail("color", Validator.OutOfRange);
        if (!string.IsNullOrEmpty(b.Icon) && !CategoryDefaults.Symbols.Contains(b.Icon)) v.Fail("icon", Validator.NotValid);
        if (b.StartsOn is { } from && b.EndsOn is { } to && to < from) v.Fail("endsOn", "collection.dates");
        error = v.Error;
        return v.Ok ? new CollectionFields(name, note, b.Color, string.IsNullOrEmpty(b.Icon) ? null : b.Icon, b.StartsOn, b.EndsOn, status) : null;
    }
}
