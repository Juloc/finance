using System.Globalization;
using System.Text;

namespace Finance.Export;

/// <summary>
/// <b>The one writer of a cell of a CSV made for people</b> (ARCHITECTURE 18.5, also the tax export's): a counterparty is written by somebody else, and a spreadsheet takes a text that starts with <c>=</c>, <c>+</c>,
/// <c>-</c>, <c>@</c>, a tab or a carriage return for a formula. Such a text gets a leading <c>'</c> (OWASP's advice); a cell that holds the separator, a quote or a line break is quoted and its quotes are doubled; an amount
/// is written only from a <see cref="decimal"/> by the invariant formatter, never from text, so its leading minus is a number and not a formula.
/// </summary>
public static class CsvCell
{
    public const char Separator = ';';

    private static readonly char[] Formula = ['=', '+', '-', '@', '\t', '\r'];

    public static string Safe(string? text)
    {
        if (string.IsNullOrEmpty(text)) return "";
        if (text.IndexOfAny(Formula, 0, 1) == 0) text = "'" + text;
        return text.IndexOfAny([Separator, '"', '\n', '\r']) >= 0 ? '"' + text.Replace("\"", "\"\"") + '"' : text;
    }

    /// <summary>A number cell: the amount as the invariant formatter writes it. It is never prefixed, and never read from text that is not a number.</summary>
    public static string Number(decimal? value) => value?.ToString(CultureInfo.InvariantCulture) ?? "";

    public static string Number(string? numeric) =>
        ExportRows.Number(numeric) is { } value ? Number(value) : "";

    /// <summary>A line of cells, ended by a line break; the cells are written already (<see cref="Safe"/>, <see cref="Number(decimal?)"/>).</summary>
    public static string Line(IEnumerable<string> cells) => string.Join(Separator, cells) + "\r\n";

    /// <summary>The bytes of a file: UTF-8 with the mark, so a spreadsheet reads the umlauts right.</summary>
    public static readonly byte[] Mark = Encoding.UTF8.GetPreamble();
}
