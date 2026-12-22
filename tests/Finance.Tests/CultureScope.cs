using System.Globalization;

namespace Finance.Tests;

/// <summary>
/// Runs a test under another culture of the host ("" is the invariant one) and puts the old one back. The tests run without culture data, like the server, so a culture is built from the invariant one with the
/// separators and the date order that make a parser go wrong; <c>new CultureInfo("de-DE")</c> throws here as it does there.
/// </summary>
internal sealed class CultureScope : IDisposable
{
    private readonly CultureInfo previous = CultureInfo.CurrentCulture;

    public CultureScope(string name) => CultureInfo.CurrentCulture = Named(name);

    /// <summary>The culture a test formats with, by the name of the real one.</summary>
    public static CultureInfo Named(string name) => name switch
    {
        "" => CultureInfo.InvariantCulture,
        "de-DE" => Of(",", ".", "dd.MM.yyyy"),
        "en-US" => Of(".", ",", "M/d/yyyy"),
        "fr-CH" => Of(",", "\u202f", "dd.MM.yyyy"),
        "fr-FR" => Of(",", "\u202f", "dd/MM/yyyy"),
        _ => throw new ArgumentOutOfRangeException(nameof(name), name, "add the culture's separators here"),
    };

    private static CultureInfo Of(string point, string group, string day)
    {
        var c = (CultureInfo)CultureInfo.InvariantCulture.Clone();
        (c.NumberFormat.NumberDecimalSeparator, c.NumberFormat.NumberGroupSeparator) = (point, group);
        (c.NumberFormat.CurrencyDecimalSeparator, c.NumberFormat.CurrencyGroupSeparator) = (point, group);
        c.NumberFormat.NumberDecimalDigits = 2;
        c.DateTimeFormat.ShortDatePattern = day;
        return c;
    }

    public void Dispose() => CultureInfo.CurrentCulture = previous;
}
