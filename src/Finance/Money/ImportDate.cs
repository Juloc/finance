using System.Globalization;

namespace Finance;

/// <summary>
/// The one date parser for imported and provider values, ported from FullWorth's <c>Validation/ImportDate.cs</c> with its behaviour unchanged
/// (ARCHITECTURE 2). It is the date half of <see cref="ImportNumber"/>, for the same reason: FullWorth fell back to <c>DateOnly.TryParse(text)</c>,
/// which uses the host's culture, and "03.04.2026" (3 April, as every German export writes it) became 4 March under en-US and the invariant culture.
/// The same file imported on two hosts gave bookings a month apart.
///
/// The slash form "04/03/2026" cannot be resolved by any parser. It is read day-first, always: a file that writes month-first dates is refused where the day
/// is above 12 ("04/13/2026"), never read as month-first for that row only (IMP-7: the two readings in one file gave bookings on wrong days with no hint).
/// </summary>
public static class ImportDate
{
    /// <summary>Day-first, and no month-first form at all: a European product, and the order FullWorth's imports were read with.</summary>
    private static readonly string[] Formats =
    [
        "yyyy-MM-dd",
        "yyyy/MM/dd",
        "dd.MM.yyyy",
        "d.M.yyyy",
        "dd/MM/yyyy",
        "d/M/yyyy",
        "dd-MM-yyyy",
        "yyyyMMdd"
    ];

    /// <summary>Excel writes a date as a day count from 1899-12-30. Bounded so that an amount is not read as one.</summary>
    private const double EarliestSerial = 20000;  // 1954-10-03
    private const double LatestSerial = 100000;   // far enough out to be unmistakable

    /// <summary>Null for blank or unreadable text. Never guesses, never falls back to today (FullWorth O-1).</summary>
    public static DateOnly? TryParse(string? value, bool allowExcelSerial = false)
    {
        if (string.IsNullOrWhiteSpace(value)) return null;
        var text = value.Trim();

        // An ISO timestamp is an ISO date with a time attached; take the date rather than fail.
        // A date alone may carry a zone (xs:date: "2026-01-02Z", "2026-01-02+01:00", CAMT writes it); the zone does not move the day (IMP-9).
        if (text.Length > 10 && DateOnly.TryParseExact(text[..10], "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var isoPrefix) && (text[10] is 'T' or ' ' || IsZone(text[10..])))
            return isoPrefix;

        foreach (var format in Formats)
            if (DateOnly.TryParseExact(text, format, CultureInfo.InvariantCulture, DateTimeStyles.None, out var parsed))
                return parsed;

        if (allowExcelSerial &&
            double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var serial) &&
            serial is > EarliestSerial and < LatestSerial)
            return DateOnly.FromDateTime(new DateTime(1899, 12, 30).AddDays(serial));

        return null;
    }

    /// <summary>The date, or a <see cref="FormatException"/> that names the text as the row showed it.</summary>
    public static DateOnly Parse(string? value, bool allowExcelSerial = false)
    {
        if (string.IsNullOrWhiteSpace(value)) throw new FormatException("Date is missing.");
        return TryParse(value, allowExcelSerial) ?? throw new FormatException($"Invalid date '{value}'.");
    }

    /// <summary>A zone as <c>xs:date</c> writes it: <c>Z</c>, or a sign and <c>hh:mm</c>.</summary>
    private static bool IsZone(string text) =>
        text == "Z" || text.Length == 6 && text[0] is '+' or '-' && char.IsAsciiDigit(text[1]) && char.IsAsciiDigit(text[2]) && text[3] == ':' && char.IsAsciiDigit(text[4]) && char.IsAsciiDigit(text[5]);
}
