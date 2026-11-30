using System.Globalization;
using Base.Core;

namespace Finance.Bookings;

/// <summary>The cursor of a list of bookings, newest day first (LIST-01): the (day, id) of the last row. A person's own timeline and the timeline of a shared account page the same way.</summary>
public static class BookingCursor
{
    private const string DayFormat = "yyyy-MM-dd";

    /// <summary>The day and id the next page comes after; a cursor that is not one of ours means "from the start".</summary>
    public static (DateOnly? Day, Guid? Id) Parse(string? cursor)
    {
        if (!Cursor.TryDecode(cursor, 2, out var parts) || !Guid.TryParseExact(parts[1], "N", out var id)) return (null, null);
        if (parts[0] == "") return (null, id);
        return DateOnly.TryParseExact(parts[0], DayFormat, CultureInfo.InvariantCulture, DateTimeStyles.None, out var day) ? (day, id) : (null, null);
    }

    public static string Of(DateOnly? day, Guid id) => Cursor.Encode(day?.ToString(DayFormat, CultureInfo.InvariantCulture) ?? "", id.ToString("N"));
}
