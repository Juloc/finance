namespace Finance.Tax;

/// <summary>
/// The tax catalogue of Germany (ARCHITECTURE 20.2), ported from FullWorth's <c>GermanyTaxCatalog</c> (14 entries, two levels). It is <b>code, versioned by tax year</b>: a change of the law is a new version and a new
/// list for the new year, and an old year keeps the list it was analysed with. The texts (a name, a description that is guidance and says "Einzelfallprüfung erforderlich") are the page's, under <c>tax.code.&lt;code&gt;</c>.
/// </summary>
public static class GermanyTax
{
    /// <param name="Code">The stable code, a dotted path: the parent is the part before the last dot of a child, and the roots stand alone.</param>
    /// <param name="Parent">The code of the group it belongs to, null for a root.</param>
    /// <param name="NeedsShare">Whether the code usually needs a share the person decides (work equipment and software are rarely used for work alone): the year's checklist asks about it while it is still 100 %.</param>
    public sealed record Entry(string Code, string? Parent, bool NeedsShare = false);

    /// <summary>The years the rules are written for (ARCHITECTURE 20.1); another year answers <c>tax.year_unsupported</c>.</summary>
    public static readonly IReadOnlyList<int> Years = [2025, 2026];

    public static bool Supports(int year) => Years.Contains(year);

    public static string RuleVersion(int year) => $"DE-{year}-v1";

    /// <summary>The 14 entries of the catalogue of every supported year (both years are <c>v1</c> of the same list).</summary>
    public static readonly IReadOnlyList<Entry> Catalogue =
    [
        new("werbungskosten", null),
        new("werbungskosten.arbeitsmittel", "werbungskosten", NeedsShare: true),
        new("werbungskosten.software", "werbungskosten", NeedsShare: true),
        new("werbungskosten.fortbildung", "werbungskosten"),
        new("werbungskosten.fachliteratur", "werbungskosten"),
        new("werbungskosten.fahrtkosten", "werbungskosten"),
        new("werbungskosten.bewerbung", "werbungskosten"),
        new("sonderausgaben", null),
        new("sonderausgaben.versicherungen", "sonderausgaben"),
        new("haushalt.nahe_dienstleistungen", null),
        new("haushalt.handwerker", null),
        new("spenden", null),
        new("aussergewoehnliche_belastungen", null),
        new("sonstige", null),
    ];

    public static bool Knows(string? code) => code is not null && Catalogue.Any(e => e.Code == code);

    public static Entry? Find(string code) => Catalogue.FirstOrDefault(e => e.Code == code);

    /// <summary>The group a code is listed under: itself for a root.</summary>
    public static string RootOf(string code) => Find(code)?.Parent ?? code;
}
