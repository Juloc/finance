using System.Globalization;

namespace Finance;

/// <summary>
/// The one date parser for imported and provider values, ported from FullWorth's <c>Validation/ImportDate.cs</c> with its behaviour unchanged
/// (ARCHITECTURE 2). It is the date half of <see cref="ImportNumber"/>, for the same reason: FullWorth fell back to <c>DateOnly.TryParse(text)</c>,
/// which uses the host's culture, and "03.04.2026" (3 April, as every German export writes it) became 4 March under en-US and the invariant culture.
/// The same file imported on two hosts gave bookings a month apart.
///
/// The slash form "04/03/2026" cannot be resolved by any parser. It is read day-first, and <see cref="IsAmbiguousSlashDate"/> lets a caller say so.
/// </summary>
public static class ImportDate
{
    /// <summary>Day-first before month-first: a European product, and the order FullWorth's imports were read with.</summary>
    private static readonly string[] Formats =
    [
        "yyyy-MM-dd",
        "yyyy/MM/dd",
        "dd.MM.yyyy",
        "d.M.yyyy",
        "dd/MM/yyyy",
        "d/M/yyyy",
        "MM/dd/yyyy",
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
        var separator = text.IndexOfAny(['T', ' ']);
        if (separator == 10 && DateOnly.TryParseExact(text[..10], "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var isoPrefix))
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

    /// <summary>True for a slash date whose first two fields are both 1 to 12 and differ: day-first and month-first are both readings.</summary>
    public static bool IsAmbiguousSlashDate(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return false;
        var parts = value.Trim().Split('/');
        return parts.Length == 3
               && int.TryParse(parts[0], NumberStyles.None, CultureInfo.InvariantCulture, out var first)
               && int.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out var second)
               && first is >= 1 and <= 12
               && second is >= 1 and <= 12
               && first != second;
    }
}
