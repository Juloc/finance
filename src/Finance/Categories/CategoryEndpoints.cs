using Base.Core;
using Base.Web;
using Base.Web.Auth;
using Finance.Bookings;
using Finance.Jobs;
using Finance.Shares;

namespace Finance.Categories;

public sealed record CategoryRequest(string? Name, Guid? ParentId, int? Color, string? Icon, bool? Archived);
public sealed record MergeRequest(Guid? TargetId, bool? Archive);
public sealed record MoveRequest(string? Direction);
public sealed record RuleRequest(
    bool? IsEnabled, string? MatchField, string? MatchMode, string? Pattern, Guid? MerchantId, string? Iban, string? Direction, decimal? MinAmount, decimal? MaxAmount, string? Mcc,
    Guid? CategoryId, bool? MarkTransfer, bool? Stop);
public sealed record ReapplyRequest(bool? DryRun);
public sealed record SetCategoryRequest(Guid? CategoryId, bool? Learn, DateTimeOffset? UpdatedAt = null);
public sealed record BulkRequest(Guid[]? Ids, string? Action, Guid? CategoryId, Guid? CollectionId);

/// <summary>The categories, the rules and a person's own act on a booking's category (ARCHITECTURE 13.5). Every handler takes the person from the session and checks its input with a <see cref="Validator"/>.</summary>
internal static class CategoryEndpoints
{
    private const int MaxName = 100, MaxPattern = 200;

    public static void MapCategories(this IEndpointRouteBuilder app)
    {
        // the tree is small and the page keeps all of it, so it is not paged (ARCHITECTURE 13.5)
        app.MapGet("/api/categories", async (HttpContext ctx, CategoryStore categories) => Results.Ok(new { items = await categories.ListAsync(ctx.Person().UserId, ctx.RequestAborted) }));

        app.MapPost("/api/categories", async (CategoryRequest body, HttpContext ctx, CategoryStore categories) =>
        {
            if (Fields(body) is not { } fields) return Check(body)!.ToHttp();
            return (await categories.CreateAsync(ctx.Person().UserId, fields, ctx.RequestAborted)).ToHttp(c => Results.Ok(c));
        });

        app.MapPut("/api/categories/{id:guid}", async (Guid id, CategoryRequest body, HttpContext ctx, CategoryStore categories) =>
        {
            if (body.ParentId == id) return Fail("parentId", "category.cycle");
            if (Fields(body) is not { } fields) return Check(body)!.ToHttp();
            return (await categories.UpdateAsync(ctx.Person().UserId, id, fields, body.Archived ?? false, ctx.RequestAborted)).ToHttp(c => Results.Ok(c));
        });

        app.MapDelete("/api/categories/{id:guid}", async (Guid id, HttpContext ctx, CategoryStore categories) =>
            (await categories.DeleteAsync(ctx.Person().UserId, id, ctx.RequestAborted)).ToHttp());

        app.MapPost("/api/categories/{id:guid}/merge", async (Guid id, MergeRequest body, HttpContext ctx, CategoryStore categories) =>
        {
            if (body.TargetId is not { } target) return Fail("targetId", Validator.Required);
            return (await categories.MergeAsync(ctx.Person().UserId, id, target, body.Archive ?? false, ctx.RequestAborted)).ToHttp();
        });

        app.MapPost("/api/categories/{id:guid}/move", async (Guid id, MoveRequest body, HttpContext ctx, CategoryStore categories) =>
        {
            var v = new Validator();
            var direction = v.OneOf("direction", body.Direction, ["up", "down"]);
            if (v.Error is { } error) return error.ToHttp();
            return (await categories.MoveAsync(ctx.Person().UserId, id, direction == "up", ctx.RequestAborted)).ToHttp();
        });

        app.MapGet("/api/rules", async (HttpContext ctx, RuleStore rules) => Results.Ok(new { items = await rules.ListAsync(ctx.Person().UserId, ctx.RequestAborted) }));

        app.MapPost("/api/rules", async (RuleRequest body, HttpContext ctx, RuleStore rules) =>
        {
            if (RuleFieldsOf(body, create: true, out var error) is not { } fields) return error!.ToHttp();
            return (await rules.CreateAsync(ctx.Person().UserId, fields, ctx.RequestAborted)).ToHttp(r => Results.Ok(r));
        });

        app.MapPut("/api/rules/{id:guid}", async (Guid id, RuleRequest body, HttpContext ctx, RuleStore rules) =>
        {
            if (RuleFieldsOf(body, create: false, out var error) is not { } fields) return error!.ToHttp();
            return (await rules.UpdateAsync(ctx.Person().UserId, id, fields, ctx.RequestAborted)).ToHttp(r => Results.Ok(r));
        });

        app.MapDelete("/api/rules/{id:guid}", async (Guid id, HttpContext ctx, RuleStore rules) =>
            await rules.DeleteAsync(ctx.Person().UserId, id, ctx.RequestAborted) ? Results.NoContent() : Error.NotFound().ToHttp());

        app.MapPost("/api/rules/{id:guid}/move", async (Guid id, MoveRequest body, HttpContext ctx, RuleStore rules) =>
        {
            var v = new Validator();
            var direction = v.OneOf("direction", body.Direction, ["up", "down"]);
            if (v.Error is { } error) return error.ToHttp();
            return (await rules.MoveAsync(ctx.Person().UserId, id, direction == "up", ctx.RequestAborted)).ToHttp();
        });

        app.MapPost("/api/rules/preview", async (RuleRequest body, HttpContext ctx, RuleStore rules) =>
        {
            if (RuleFieldsOf(body, create: true, out var error, preview: true) is not { } fields) return error!.ToHttp();
            return (await rules.PreviewAsync(ctx.Person().UserId, fields, ctx.RequestAborted)).ToHttp(v => Results.Ok(v));
        });

        app.MapPost("/api/rules/reapply", async (ReapplyRequest body, HttpContext ctx, RuleStore rules) =>
        {
            using var job = ctx.Job();
            return (await rules.ReapplyAsync(ctx.Person().UserId, body.DryRun ?? true, ctx.RequestAborted, job)).ToHttp(v => Results.Ok(v));
        });

        // the person's own act on a category, and the one a person who may change a shared account has (without "always like this", which makes the owner's rule)
        app.MapPut("/api/bookings/{id:guid}/category", async (Guid id, SetCategoryRequest body, HttpContext ctx, SharedWrites writes, SharedAnswers answers) =>
        {
            var me = ctx.Person().UserId;
            var set = await writes.CategoriseAsync(me, id, body.CategoryId, body.Learn ?? false, body.UpdatedAt, ctx.RequestAborted);
            if (!set.Ok) return await answers.ErrorAsync(me, id, set.Error!, ctx.RequestAborted);
            return await answers.BookingAsync(me, id, ctx.RequestAborted) is { } booking ? Results.Ok(new { booking, learned = set.Value.Value.Learned, changed = set.Value.Value.Changed }) : Error.NotFound().ToHttp();
        }).SharedAction(SharedAction.Categorise);

        app.MapGet("/api/bookings/{id:guid}/learn-preview", async (Guid id, Guid? categoryId, HttpContext ctx, BookingCategories assign) =>
        {
            if (categoryId is not { } category) return Fail("categoryId", Validator.Required);
            return await assign.LearnPreviewAsync(ctx.Person().UserId, id, category, ctx.RequestAborted) is { } count ? Results.Ok(new { count }) : Error.NotFound().ToHttp();
        });

        app.MapPost("/api/bookings/bulk", async (BulkRequest body, HttpContext ctx, BookingCategories assign, Collections.CollectionStore collections) =>
        {
            var v = new Validator();
            var action = v.OneOf("action", body.Action, BookingCategories.BulkActions);
            if (body.Ids is not { Length: > 0 and <= BookingCategories.MaxBulk }) v.Fail("ids", body.Ids is { Length: 0 } or null ? Validator.Required : Validator.OutOfRange);
            if (action is "collection_add" or "collection_remove" && body.CollectionId is null) v.Fail("collectionId", Validator.Required);
            if (v.Error is { } error) return error.ToHttp();
            var ids = body.Ids!.Distinct().ToArray();
            if (action is "collection_add" or "collection_remove")
                return (await collections.ChangeMembersAsync(ctx.Person().UserId, body.CollectionId!.Value, ids, action == "collection_remove", ctx.RequestAborted)).ToHttp(o => Results.Ok(o));
            try { return Results.Ok(await assign.BulkAsync(ctx.Person().UserId, ids, action, body.CategoryId, ctx.RequestAborted)); }
            catch (Npgsql.PostgresException e) when (e.SqlState == Npgsql.PostgresErrorCodes.ForeignKeyViolation) { return Error.NotFound().ToHttp(); }
        });
    }

    private static IResult Fail(string field, string code) { var v = new Validator(); v.Fail(field, code); return v.Error!.ToHttp(); }

    private static Error? Check(CategoryRequest body)
    {
        var v = new Validator();
        _ = Fields(body, v);
        return v.Error;
    }

    private static CategoryFields? Fields(CategoryRequest body) => Fields(body, new Validator());

    private static CategoryFields? Fields(CategoryRequest body, Validator v)
    {
        var name = v.Text("name", body.Name, MaxName);
        if (body.Color is { } c && c is < 0 or > 9) v.Fail("color", Validator.OutOfRange);
        if (!string.IsNullOrEmpty(body.Icon) && !CategoryDefaults.Symbols.Contains(body.Icon)) v.Fail("icon", Validator.NotValid);
        return v.Ok ? new CategoryFields(name, body.ParentId, body.Color, string.IsNullOrEmpty(body.Icon) ? null : body.Icon) : null;
    }

    /// <summary>The rule a request describes, or null with the error. A preview needs no category and no target; an IBAN is typed in clear only here and checked for its shape.</summary>
    private static RuleFields? RuleFieldsOf(RuleRequest b, bool create, out Error? error, bool preview = false)
    {
        var v = new Validator();
        var field = v.OneOf("matchField", b.MatchField, CategoryRule.Fields);
        var mode = v.OneOf("matchMode", b.MatchMode ?? "contains", CategoryRule.Modes);
        var direction = v.OneOf("direction", b.Direction ?? "any", CategoryRule.Directions);
        var pattern = field is "merchant" or "iban" ? "" : v.OptionalText("pattern", b.Pattern, MaxPattern);
        if (field == "merchant" != (b.MerchantId is not null)) v.Fail("merchantId", field == "merchant" ? Validator.Required : Validator.NotValid);
        var iban = b.Iban is { Length: > 0 } typed ? IbanToken.Normalise(typed) : null;
        if (field == "iban" && iban is null && create) v.Fail("iban", Validator.Required);
        if (iban is not null && (field != "iban" || iban.Length is < 15 or > 34 || !iban.All(char.IsAsciiLetterOrDigit))) v.Fail("iban", Validator.NotValid);
        if (b.MinAmount is < 0) v.Fail("minAmount", Validator.OutOfRange);
        if (b.MaxAmount is < 0 || b.MinAmount > b.MaxAmount) v.Fail("maxAmount", Validator.OutOfRange);
        var mcc = v.OptionalText("mcc", b.Mcc, 10);
        if (!preview && b.CategoryId is null && b.MarkTransfer != true) v.Fail("categoryId", Validator.Required);
        error = v.Error;
        return v.Ok ? new RuleFields(b.IsEnabled ?? true, field, mode, pattern, b.MerchantId, iban, direction, b.MinAmount, b.MaxAmount, mcc.Length == 0 ? null : mcc, b.CategoryId, b.MarkTransfer ?? false, b.Stop ?? true) : null;
    }
}
