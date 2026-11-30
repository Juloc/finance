using Base.Core;
using Base.Web;
using Base.Web.Auth;
using Finance.Accounts;
using Finance.Budgets;
using Finance.Categories;
using Finance.Collections;
using Finance.Contracts;
using Finance.Merchants;
using Finance.Shares;
using Finance.Transfers;

namespace Finance.Bookings;

public sealed record BookingRequest(Guid? AccountId, DateOnly? Day, decimal? Amount, string? Currency, string? Counterparty, string? Purpose, string? Note);
public sealed record BookingUpdateRequest(string? Note, bool? IsIgnored);

public sealed record BookingDto(
    Guid Id, Guid AccountId, string Status, DateOnly? Day, DateOnly? BookingDay, DateOnly? ValueDay, string Amount, string Currency,
    string Counterparty, string Purpose, string Note, bool IsIgnored, Guid? TransferId, Guid? RefundOfId, bool IsManual, DateTimeOffset? EndedAt,
    Guid? CategoryId, string? CategorySource, Guid? MerchantId, bool IsTransfer, string? TransferSource, IReadOnlyList<Guid> CollectionIds, bool HasLines, Guid? ContractId, string? ContractSource, DateTimeOffset? UpdatedAt = null, bool MadeByMe = false);

public sealed record LineRequest(decimal? Amount, Guid? CategoryId, string? Note);
public sealed record LinesRequest(LineRequest[]? Lines, DateTimeOffset? UpdatedAt = null);
public sealed record NoteRequest(string? Note, DateTimeOffset? UpdatedAt = null);
public sealed record CollectionsRequest(Guid[]? Ids);
public sealed record TransferMarkRequest(bool? Mark, Guid? TargetAccountId);
public sealed record RefundOfRequest(Guid? Id);
public sealed record DismissRequest(Guid? OriginalId);

/// <summary>The bookings: the timeline in pages, bookings by hand, and the owner fields of every booking. Same pattern as <see cref="AccountEndpoints"/>.</summary>
internal static class BookingEndpoints
{
    public static void MapBookings(this IEndpointRouteBuilder app)
    {
        // the account filter names an account of the person or nothing: another person's account is "not found", not an empty list
        app.MapGet("/api/bookings", async (Guid? accountId, string? q, string? direction, DateOnly? from, DateOnly? to, string? categoryIds, Guid? merchantId, Guid? collectionId, Guid? contractId, bool? unconfirmed, bool? transfers, bool? past, string? counted, string? uncategorised, string? accountIds, string? notSavings,
            int? limit, string? cursor, HttpContext ctx, BookingStore bookings, AccountStore accounts, CategoryStore categories, MerchantStore merchants, CollectionStore collections, ContractStore contracts, SharedReadStore shared, TimeProvider time) =>
        {
            var userId = ctx.Person().UserId;
            var v = new Validator();
            var text = v.OptionalText("q", q, BookingLimits.Counterparty);
            if (direction is not null) v.OneOf("direction", direction, BookingFilter.Directions);
            if (counted is not (null or "0" or "1" or "true" or "false")) v.Fail("counted", Validator.NotValid);
            if (uncategorised is not (null or "0" or "1" or "true" or "false")) v.Fail("uncategorised", Validator.NotValid);
            if (notSavings is not (null or "0" or "1" or "true" or "false")) v.Fail("notSavings", Validator.NotValid);
            if (v.Error is { } error) return error.ToHttp();
            if (accountId is { } account && await accounts.FindAsync(userId, account, ctx.RequestAborted) is null)
            {
                // an account somebody shared with the person: its own rows through the shared view, and none of the filters that name the person's own rows (ARCHITECTURE 17.6)
                if (await shared.ModeOnAsync(userId, account, ctx.RequestAborted) is null) return Error.NotFound().ToHttp();
                if (categoryIds is not null || merchantId is not null || collectionId is not null || contractId is not null || accountIds is not null || unconfirmed == true || transfers == true || past == true || Truthy(counted) || Truthy(uncategorised) || Truthy(notSavings))
                    return Error.NotFound().ToHttp();
                return Results.Ok(await shared.BookingsAsync(userId, account, text.Length == 0 ? null : text, direction, from, to, PageRequest.From(limit, cursor), ctx.RequestAborted));
            }
            // the categories (several, comma-separated, with their subcategories) and the merchant are the person's own or "not found", like the account
            Guid[]? categoryIdList = null;
            if (!string.IsNullOrEmpty(categoryIds))
            {
                var parsed = categoryIds.Split(',', 50).Select(x => Guid.TryParse(x, out var g) ? g : Guid.Empty).Distinct().ToArray();
                if (parsed.Contains(Guid.Empty)) { v.Fail("categoryIds", Validator.NotValid); return v.Error!.ToHttp(); }
                if (await categories.CountOwnedAsync(userId, parsed, ctx.RequestAborted) != parsed.Length) return Error.NotFound().ToHttp();
                categoryIdList = parsed;
            }
            // several accounts (an analysis' filter): each the person's own or "not found"
            Guid[]? accountIdList = null;
            if (!string.IsNullOrEmpty(accountIds))
            {
                var parsed = accountIds.Split(',', 50).Select(x => Guid.TryParse(x, out var g) ? g : Guid.Empty).Distinct().ToArray();
                if (parsed.Contains(Guid.Empty)) { v.Fail("accountIds", Validator.NotValid); return v.Error!.ToHttp(); }
                if ((await accounts.AllAsync(userId, ctx.RequestAborted)).Count(a => parsed.Contains(a.Id)) != parsed.Length) return Error.NotFound().ToHttp();
                accountIdList = parsed;
            }
            if (merchantId is { } merchant && !await merchants.ExistsAsync(userId, merchant, ctx.RequestAborted)) return Error.NotFound().ToHttp();
            if (collectionId is { } collection && !await collections.ExistsAsync(userId, collection, ctx.RequestAborted)) return Error.NotFound().ToHttp();
            if (contractId is { } contract && !await contracts.ExistsAsync(userId, contract, ctx.RequestAborted)) return Error.NotFound().ToHttp();
            var filter = new BookingFilter(text.Length == 0 ? null : text, direction, from, to, categoryIdList, merchantId, unconfirmed ?? false, transfers ?? false, collectionId, contractId, null, past == true ? "past" : null, past == true ? DateOnly.FromDateTime(time.GetLocalNow().DateTime) : null, counted is "1" or "true", uncategorised is "1" or "true", accountIdList, notSavings is "1" or "true");
            var page = await bookings.ListAsync(userId, accountId, filter, PageRequest.From(limit, cursor), ctx.RequestAborted);
            return Results.Ok(new Page<BookingDto>([.. page.Items.Select(ToDto)], page.Next));
        }).SharedAction(SharedAction.Read);

        // a booking by hand: on an account of the person's own, or on a manual account shared with them for change (ARCHITECTURE 17.2)
        app.MapPost("/api/bookings", async (BookingRequest body, HttpContext ctx, SharedWrites writes, SharedAnswers answers, TimeProvider time) =>
        {
            var v = new Validator();
            if (body.AccountId is null) v.Fail("accountId", Validator.Required);
            // what is still to come is expected by contracts and budgets (milestone 4), not booked by hand; a booking of nothing moves no money
            if (body.Day is not { } day) v.Fail("day", Validator.Required);
            else if (day > DateOnly.FromDateTime(time.GetLocalNow().DateTime)) v.Fail("day", "booking.future");
            if (body.Amount == 0) v.Fail("amount", "booking.zero");
            var money = MoneyJson.Read(v, body.Amount, body.Currency);
            var counterparty = v.OptionalText("counterparty", body.Counterparty, BookingLimits.Counterparty);
            var purpose = v.OptionalText("purpose", body.Purpose, BookingLimits.Purpose, multiline: true);
            var note = v.OptionalText("note", body.Note, BookingLimits.Note, multiline: true);
            if (v.Error is { } error) return error.ToHttp();
            var me = ctx.Person().UserId;
            var made = await writes.BookAsync(me, body.AccountId!.Value, body.Day!.Value, money!, counterparty, purpose, note, ctx.RequestAborted);
            return made.Ok ? Results.Ok(await answers.BookingAsync(me, made.Value.Value.Id, ctx.RequestAborted)) : made.Error!.ToHttp();
        }).SharedAction(SharedAction.Book);

        app.MapPut("/api/bookings/{id:guid}", async (Guid id, BookingUpdateRequest body, HttpContext ctx, BookingStore bookings) =>
        {
            var v = new Validator();
            var note = v.OptionalText("note", body.Note, BookingLimits.Note, multiline: true);
            if (v.Error is { } error) return error.ToHttp();
            return (await bookings.UpdateAsync(ctx.Person().UserId, id, note, body.IsIgnored ?? false, ctx.RequestAborted)).ToHttp(b => Results.Ok(ToDto(b)));
        });

        app.MapDelete("/api/bookings/{id:guid}", async (Guid id, HttpContext ctx, BookingStore bookings) =>
            (await bookings.DeleteAsync(ctx.Person().UserId, id, ctx.RequestAborted)).ToHttp());

        // what the booking's dialog needs beyond the list: split lines, the other leg of its transfer, the booking it refunds, the refunds of it
        app.MapGet("/api/bookings/{id:guid}", async (Guid id, HttpContext ctx, BookingStore bookings, SplitStore splits, ContractStore contracts, BudgetStore budgets, SharedReadStore shared) =>
        {
            var userId = ctx.Person().UserId;
            if (await bookings.FindAsync(userId, id, ctx.RequestAborted) is not { } booking)
            {
                // a booking of a shared account: the row and its lines as the shared views carry them, and nothing that points into the owner's other rows
                if (await shared.BookingAsync(userId, id, ctx.RequestAborted) is not { } seen) return Error.NotFound().ToHttp();
                return Results.Ok(new { booking = seen.Booking, lines = seen.Lines, transferPartner = (object?)null, refundOf = (object?)null, refunds = Array.Empty<object>(), contract = (object?)null, budgets = Array.Empty<object>(), shared = seen.Mode });
            }
            var (partner, refundOf, refunds) = await bookings.RelatedAsync(userId, booking, ctx.RequestAborted);
            // the contract it pays and the budgets it counts toward (ARCHITECTURE 14.7): both are answers of the moment, nothing is stored for the page
            var contract = await contracts.LinkOfAsync(userId, booking.ContractId, ctx.RequestAborted);
            return Results.Ok(new
            {
                booking = ToDto(booking), lines = await splits.LinesAsync(userId, id, ctx.RequestAborted), transferPartner = partner, refundOf, refunds,
                contract = contract is { } c ? new { id = c.Contract, name = c.Name } : null, budgets = await budgets.CountsTowardAsync(userId, id, ctx.RequestAborted),
            });
        }).SharedAction(SharedAction.Read);

        app.MapPut("/api/bookings/{id:guid}/lines", async (Guid id, LinesRequest body, HttpContext ctx, SharedWrites writes, SharedAnswers answers) =>
        {
            var v = new Validator();
            var lines = (body.Lines ?? []).Select((l, i) =>
            {
                if (l.Amount is null) v.Fail($"lines.{i}.amount", Validator.Required);
                return new SplitLine(l.Amount ?? 0, l.CategoryId, v.OptionalText($"lines.{i}.note", l.Note, SplitStore.MaxNote, multiline: true));
            }).ToArray();
            if (lines.Length > SplitStore.MaxLines) v.Fail("lines", Validator.OutOfRange);
            if (v.Error is { } error) return error.ToHttp();
            var done = await writes.SplitAsync(ctx.Person().UserId, id, lines, body.UpdatedAt, ctx.RequestAborted);
            return done.Ok ? Results.NoContent() : await answers.ErrorAsync(ctx.Person().UserId, id, done.Error!, ctx.RequestAborted);
        }).SharedAction(SharedAction.Split);

        // the note alone: the one thing of PUT /api/bookings/{id} that a person who may change a shared account may set
        app.MapPut("/api/bookings/{id:guid}/note", async (Guid id, NoteRequest body, HttpContext ctx, SharedWrites writes, SharedAnswers answers) =>
        {
            var v = new Validator();
            var note = v.OptionalText("note", body.Note, BookingLimits.Note, multiline: true);
            if (v.Error is { } error) return error.ToHttp();
            var me = ctx.Person().UserId;
            var done = await writes.NoteAsync(me, id, note, body.UpdatedAt, ctx.RequestAborted);
            return done.Ok ? Results.Ok(await answers.BookingAsync(me, id, ctx.RequestAborted)) : await answers.ErrorAsync(me, id, done.Error!, ctx.RequestAborted);
        }).SharedAction(SharedAction.Note);

        app.MapPut("/api/bookings/{id:guid}/collections", async (Guid id, CollectionsRequest body, HttpContext ctx, CollectionStore collections) =>
        {
            var v = new Validator();
            if (body.Ids is not { } ids || ids.Length > 100) v.Fail("ids", body.Ids is null ? Validator.Required : Validator.OutOfRange);
            if (v.Error is { } error) return error.ToHttp();
            return (await collections.SetForBookingAsync(ctx.Person().UserId, id, [.. body.Ids!.Distinct()], ctx.RequestAborted)).ToHttp();
        });

        app.MapPut("/api/bookings/{id:guid}/transfer", async (Guid id, TransferMarkRequest body, HttpContext ctx, TransferService transfers) =>
            (await transfers.MarkAsync(ctx.Person().UserId, id, body.Mark ?? true, body.TargetAccountId, ctx.RequestAborted)).ToHttp());

        app.MapPut("/api/bookings/{id:guid}/refund-of", async (Guid id, RefundOfRequest body, HttpContext ctx, RefundStore refunds) =>
            (await refunds.LinkAsync(ctx.Person().UserId, id, body.Id, ctx.RequestAborted)).ToHttp());

        app.MapGet("/api/bookings/{id:guid}/refund-candidates", async (Guid id, HttpContext ctx, RefundStore refunds) =>
            await refunds.CandidatesAsync(ctx.Person().UserId, id, ctx.RequestAborted) is { } found ? Results.Ok(new { items = found }) : Error.NotFound().ToHttp());

        app.MapPost("/api/bookings/{id:guid}/refund-candidates/dismiss", async (Guid id, DismissRequest body, HttpContext ctx, RefundStore refunds) =>
        {
            if (body.OriginalId is not { } original) { var v = new Validator(); v.Fail("originalId", Validator.Required); return v.Error!.ToHttp(); }
            return (await refunds.DismissAsync(ctx.Person().UserId, id, original, ctx.RequestAborted)).ToHttp();
        });
    }

    private static bool Truthy(string? flag) => flag is "1" or "true";

    public static BookingDto ToDto(Booking b) => new(
        b.Id, b.AccountId, b.Status, b.Day, b.BookingDay, b.ValueDay, MoneyJson.Text(b.Amount), b.Currency,
        b.Counterparty, b.Purpose, b.Note, b.IsIgnored, b.TransferId, b.RefundOfId, b.IsManual, b.EndedAt,
        b.CategoryId, b.CategorySource, b.MerchantId, b.IsTransfer, b.TransferSource, b.CollectionIds, b.HasLines, b.ContractId, b.ContractSource, b.UpdatedAt);
}
