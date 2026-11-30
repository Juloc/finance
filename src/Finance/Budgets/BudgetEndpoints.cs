using Base.Core;
using Base.Web;
using Base.Web.Auth;
using Finance.Bookings;
using Finance.Shares;

namespace Finance.Budgets;

public sealed record ScopeCategoryRequest(Guid? Id, bool? IncludeChildren);
public sealed record BudgetRequest(string? Name, decimal? Amount, string? Currency, string? Period, DateOnly? AnchorOn, int? LengthDays, DateOnly? StartsOn, DateOnly? EndsOn, string? Carry, string? CarryStart,
    DateOnly? CarryFrom, bool? IsActive, ScopeCategoryRequest[]? Categories, Guid[]? Accounts, Guid[]? Merchants, Guid[]? Collections);
public sealed record SuggestRequest(string? Currency, string? Period, DateOnly? AnchorOn, int? LengthDays, ScopeCategoryRequest[]? Categories, Guid[]? Accounts, Guid[]? Merchants, Guid[]? Collections);

/// <summary>The budgets (ARCHITECTURE 14.6). The bookings a budget counts are a page of the bookings list restricted to them.</summary>
internal static class BudgetEndpoints
{
    private const int MaxScope = 50;

    public static void MapBudgets(this IEndpointRouteBuilder app)
    {
        // a person's budgets are a short list (at most 200) the page keeps whole, so it is not paged
        // and, beside them, "geteilt mit mir": the budgets of other people that count only accounts shared with the person (ARCHITECTURE 17.4); never part of the person's own figures
        app.MapGet("/api/budgets", async (DateOnly? at, HttpContext ctx, BudgetStore budgets, SharedPlanning shared, TimeProvider time) =>
            At(at, time) is { } bad ? bad.ToHttp() : Results.Ok(new { items = await budgets.ListAsync(ctx.Person().UserId, at, ctx.RequestAborted), shared = await shared.BudgetsAsync(ctx.Person().UserId, at, ctx.RequestAborted) }))
            .SharedAction(SharedAction.Read);

        app.MapGet("/api/budgets/{id:guid}", async (Guid id, DateOnly? at, HttpContext ctx, BudgetStore budgets, TimeProvider time) =>
            At(at, time) is { } bad ? bad.ToHttp() : await budgets.GetAsync(ctx.Person().UserId, id, at, ctx.RequestAborted) is { } b ? Results.Ok(b) : Error.NotFound().ToHttp());

        app.MapPost("/api/budgets", async (BudgetRequest body, HttpContext ctx, BudgetStore budgets, TimeProvider time) =>
        {
            if (Fields(body, Day(time), out var error) is not { } fields) return error!.ToHttp();
            if (!await budgets.ScopeOwnedAsync(ctx.Person().UserId, fields.Scope, ctx.RequestAborted)) return Error.NotFound().ToHttp();
            return (await budgets.CreateAsync(ctx.Person().UserId, fields, ctx.RequestAborted)).ToHttp(b => Results.Ok(b));
        });

        app.MapPut("/api/budgets/{id:guid}", async (Guid id, BudgetRequest body, HttpContext ctx, BudgetStore budgets, TimeProvider time) =>
        {
            if (Fields(body, Day(time), out var error) is not { } fields) return error!.ToHttp();
            if (!await budgets.ScopeOwnedAsync(ctx.Person().UserId, fields.Scope, ctx.RequestAborted)) return Error.NotFound().ToHttp();
            return (await budgets.UpdateAsync(ctx.Person().UserId, id, fields, ctx.RequestAborted)).ToHttp(b => Results.Ok(b));
        });

        app.MapDelete("/api/budgets/{id:guid}", async (Guid id, HttpContext ctx, BudgetStore budgets) =>
            await budgets.DeleteAsync(ctx.Person().UserId, id, ctx.RequestAborted) ? Results.NoContent() : Error.NotFound().ToHttp());

        app.MapPost("/api/budgets/suggest", async (SuggestRequest body, HttpContext ctx, BudgetStore budgets, TimeProvider time) =>
        {
            var v = new Validator();
            PlanDates.Check(v, "anchorOn", body.AnchorOn, Day(time));
            var currency = MoneyJson.Currency(v, body.Currency);
            var period = v.OneOf("period", body.Period ?? "monthly", BudgetCycle.Periods);
            if (period is "pay_cycle" or "custom" && body.AnchorOn is null) v.Fail("anchorOn", Validator.Required);
            if (period == "custom") v.Int("lengthDays", body.LengthDays, 1, 3660);
            var scope = Scope(v, body.Categories, body.Accounts, body.Merchants, body.Collections);
            if (v.Error is { } error) return error.ToHttp();
            if (!await budgets.ScopeOwnedAsync(ctx.Person().UserId, scope, ctx.RequestAborted)) return Error.NotFound().ToHttp();
            return Results.Ok(await budgets.SuggestAsync(ctx.Person().UserId, currency, period, body.AnchorOn, period == "custom" ? body.LengthDays : null, scope, ctx.RequestAborted));
        });

        app.MapGet("/api/budgets/{id:guid}/bookings", async (Guid id, DateOnly? at, int? limit, string? cursor, HttpContext ctx, BudgetStore budgets, BookingStore bookings, TimeProvider time) =>
        {
            if (At(at, time) is { } bad) return bad.ToHttp();
            var userId = ctx.Person().UserId;
            if (await budgets.BookingIdsAsync(userId, id, at, ctx.RequestAborted) is not { } ids) return Error.NotFound().ToHttp();
            var page = await bookings.ListAsync(userId, null, new BookingFilter(Ids: ids), PageRequest.From(limit, cursor), ctx.RequestAborted);
            return Results.Ok(new Page<BookingDto>([.. page.Items.Select(BookingEndpoints.ToDto)], page.Next));
        });
    }

    private static BudgetScope Scope(Validator v, ScopeCategoryRequest[]? categories, Guid[]? accounts, Guid[]? merchants, Guid[]? collections)
    {
        if ((categories?.Length ?? 0) > MaxScope) v.Fail("categories", Validator.OutOfRange);
        if ((accounts?.Length ?? 0) > MaxScope) v.Fail("accounts", Validator.OutOfRange);
        if ((merchants?.Length ?? 0) > MaxScope) v.Fail("merchants", Validator.OutOfRange);
        if ((collections?.Length ?? 0) > MaxScope) v.Fail("collections", Validator.OutOfRange);
        if (categories?.Any(c => c.Id is null) == true) v.Fail("categories", Validator.NotValid);
        return v.Ok ? new([.. (categories ?? []).Select(c => new ScopeCategory(c.Id!.Value, c.IncludeChildren ?? true))], [.. accounts ?? []], [.. merchants ?? []], [.. collections ?? []]) : BudgetScope.Everything;
    }

    private static DateOnly Day(TimeProvider time) => DateOnly.FromDateTime(time.GetLocalNow().DateTime);

    /// <summary>The day a status is asked for lies in the same window as the days of a budget: a day at the end of the calendar would overflow its period.</summary>
    private static Error? At(DateOnly? at, TimeProvider time)
    {
        var v = new Validator();
        PlanDates.Check(v, "at", at, Day(time));
        return v.Error;
    }

    private static BudgetFields? Fields(BudgetRequest b, DateOnly today, out Error? error)
    {
        var v = new Validator();
        var name = v.Text("name", b.Name, 100);
        var money = MoneyJson.Read(v, b.Amount, b.Currency);
        if (b.Amount is < 0) v.Fail("amount", Validator.OutOfRange);
        var period = v.OneOf("period", b.Period ?? "monthly", BudgetCycle.Periods);
        if (period is "pay_cycle" or "custom" && b.AnchorOn is null) v.Fail("anchorOn", Validator.Required);
        var length = period == "custom" ? v.Int("lengthDays", b.LengthDays, 1, 3660) : (int?)null;
        var carry = v.OneOf("carry", b.Carry ?? "off", BudgetCarryOver.Modes);
        var start = v.OneOf("carryStart", b.CarryStart ?? "first", BudgetCarryOver.Starts);
        if (start == "from_date" && b.CarryFrom is null) v.Fail("carryFrom", Validator.Required);
        if (b.StartsOn is { } from && b.EndsOn is { } to && to < from) v.Fail("endsOn", "budget.dates");
        foreach (var (field, day) in new[] { ("anchorOn", b.AnchorOn), ("startsOn", b.StartsOn), ("endsOn", b.EndsOn), ("carryFrom", b.CarryFrom) }) PlanDates.Check(v, field, day, today);
        var scope = Scope(v, b.Categories, b.Accounts, b.Merchants, b.Collections);
        error = v.Error;
        return v.Ok ? new BudgetFields(name, money!.Amount, money.Currency, period, b.AnchorOn, length, b.StartsOn, b.EndsOn, carry, start, start == "from_date" ? b.CarryFrom : null, b.IsActive ?? true, scope) : null;
    }
}
