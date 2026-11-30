using Base.Core;
using Base.Web;
using Finance.Bookings;

namespace Finance.Shares;

/// <summary>
/// How the four writes through a share answer: the booking as the person may see it (the owner's whole row for the owner, the shared view's columns for a guest), and, for
/// <c>booking.changed</c>, the same 409 with the booking as it is now, so the page can show "Jemand hat das gerade geändert" and the current row (ARCHITECTURE 17.2).
/// </summary>
public sealed class SharedAnswers(BookingStore bookings, SharedReadStore shared)
{
    public async Task<BookingDto?> BookingAsync(Guid me, Guid bookingId, CancellationToken ct) =>
        await bookings.FindAsync(me, bookingId, ct) is { } own ? BookingEndpoints.ToDto(own) : (await shared.BookingAsync(me, bookingId, ct))?.Booking;

    public async Task<IResult> ErrorAsync(Guid me, Guid bookingId, Error error, CancellationToken ct)
    {
        if (error.Code != BookingStore.Changed.Code) return error.ToHttp();
        return Results.Json(new { error = error.Code, message = error.Message, booking = await BookingAsync(me, bookingId, ct) }, statusCode: StatusCodes.Status409Conflict);
    }
}
