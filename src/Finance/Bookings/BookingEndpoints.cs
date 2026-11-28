using Base.Core;
using Base.Web;
using Base.Web.Auth;
using Finance.Accounts;

namespace Finance.Bookings;

public sealed record BookingRequest(Guid? AccountId, DateOnly? Day, decimal? Amount, string? Currency, string? Counterparty, string? Purpose, string? Note, Guid? RefundOfId);
public sealed record BookingUpdateRequest(string? Note, bool? IsIgnored, Guid? RefundOfId);

public sealed record BookingDto(
    Guid Id, Guid AccountId, string Status, DateOnly? Day, DateOnly? BookingDay, DateOnly? ValueDay, string Amount, string Currency,
    string Counterparty, string Purpose, string Note, bool IsIgnored, Guid? TransferId, Guid? RefundOfId, bool IsManual, DateTimeOffset? EndedAt);

/// <summary>The bookings: the timeline in pages, bookings by hand, and the owner fields of every booking. Same pattern as <see cref="AccountEndpoints"/>.</summary>
internal static class BookingEndpoints
{
    public static void MapBookings(this IEndpointRouteBuilder app)
    {
        // the account filter names an account of the person or nothing: another person's account is "not found", not an empty list
        app.MapGet("/api/bookings", async (Guid? accountId, string? q, string? direction, DateOnly? from, DateOnly? to, int? limit, string? cursor, HttpContext ctx, BookingStore bookings, AccountStore accounts) =>
        {
            var userId = ctx.Person().UserId;
            var v = new Validator();
            var text = v.OptionalText("q", q, BookingLimits.Counterparty);
            if (direction is not null) v.OneOf("direction", direction, BookingFilter.Directions);
            if (v.Error is { } error) return error.ToHttp();
            if (accountId is { } account && await accounts.FindAsync(userId, account, ctx.RequestAborted) is null) return Error.NotFound().ToHttp();
            var filter = new BookingFilter(text.Length == 0 ? null : text, direction, from, to);
            var page = await bookings.ListAsync(userId, accountId, filter, PageRequest.From(limit, cursor), ctx.RequestAborted);
            return Results.Ok(new Page<BookingDto>([.. page.Items.Select(ToDto)], page.Next));
        });

        app.MapPost("/api/bookings", async (BookingRequest body, HttpContext ctx, BookingStore bookings, TimeProvider time) =>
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
            return (await bookings.AddManualAsync(ctx.Person().UserId, body.AccountId!.Value, body.Day!.Value, money!, counterparty, purpose, note, body.RefundOfId, ctx.RequestAborted))
                .ToHttp(b => Results.Ok(ToDto(b)));
        });

        app.MapPut("/api/bookings/{id:guid}", async (Guid id, BookingUpdateRequest body, HttpContext ctx, BookingStore bookings) =>
        {
            var v = new Validator();
            var note = v.OptionalText("note", body.Note, BookingLimits.Note, multiline: true);
            if (body.RefundOfId == id) v.Fail("refundOfId", Validator.NotValid);
            if (v.Error is { } error) return error.ToHttp();
            return (await bookings.UpdateAsync(ctx.Person().UserId, id, note, body.IsIgnored ?? false, body.RefundOfId, ctx.RequestAborted)).ToHttp(b => Results.Ok(ToDto(b)));
        });

        app.MapDelete("/api/bookings/{id:guid}", async (Guid id, HttpContext ctx, BookingStore bookings) =>
            (await bookings.DeleteAsync(ctx.Person().UserId, id, ctx.RequestAborted)).ToHttp());
    }

    private static BookingDto ToDto(Booking b) => new(
        b.Id, b.AccountId, b.Status, b.Day, b.BookingDay, b.ValueDay, MoneyJson.Text(b.Amount), b.Currency,
        b.Counterparty, b.Purpose, b.Note, b.IsIgnored, b.TransferId, b.RefundOfId, b.IsManual, b.EndedAt);
}
