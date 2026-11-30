namespace Finance.Tax;

/// <summary>
/// The tax catalogue of Germany (ARCHITECTURE 20.2), ported from FullWorth's <c>GermanyTaxCatalog</c> (14 entries, two levels). It is <b>code, versioned by tax year</b>: a change of the law is a new version and a new
/// list for the new year, and an old year keeps the list it was analysed with. The texts (a name, a description that is guidance and says "Einzelfallprüfung erforderlich") are the page's, under <c>tax.code.&lt;code&gt;</c>.
/// </summary>
public static class GermanyTax
{
    /// <param name="Code">The stable code, a dotted path: the parent is the part before the last dot of a child, and the roots stand alone.</param>
    /// <param name="Name">The German name, for what is written to a file for the tax return (the page has its own, <c>tax.code.&lt;code&gt;</c>, and a test makes sure the two say the same).</param>
    /// <param name="Parent">The code of the group it belongs to, null for a root.</param>
    /// <param name="NeedsShare">Whether the code usually needs a share the person decides (work equipment and software are rarely used for work alone; §35a counts labour and travel only, not the material on the same bill): the year's checklist asks about it while it is still 100 %.</param>
    public sealed record Entry(string Code, string? Parent, string Name, bool NeedsShare = false);

    /// <summary>The years the rules are written for (ARCHITECTURE 20.1); another year answers <c>tax.year_unsupported</c>.</summary>
    public static readonly IReadOnlyList<int> Years = [2025, 2026];

    public static bool Supports(int year) => Years.Contains(year);

    public static string RuleVersion(int year) => $"DE-{year}-v1";

    /// <summary>The 14 entries of the catalogue of every supported year (both years are <c>v1</c> of the same list).</summary>
    public static readonly IReadOnlyList<Entry> Catalogue =
    [
        new("werbungskosten", null, "Werbungskosten"),
        new("werbungskosten.arbeitsmittel", "werbungskosten", "Arbeitsmittel", NeedsShare: true),
        new("werbungskosten.software", "werbungskosten", "Berufliche Software", NeedsShare: true),
        new("werbungskosten.fortbildung", "werbungskosten", "Fortbildung"),
        new("werbungskosten.fachliteratur", "werbungskosten", "Fachliteratur"),
        new("werbungskosten.fahrtkosten", "werbungskosten", "Fahrtkosten"),
        new("werbungskosten.bewerbung", "werbungskosten", "Bewerbungskosten"),
        new("sonderausgaben", null, "Sonderausgaben"),
        new("sonderausgaben.versicherungen", "sonderausgaben", "Versicherungen"),
        new("haushalt.nahe_dienstleistungen", null, "Haushaltsnahe Dienstleistungen", NeedsShare: true),
        new("haushalt.handwerker", null, "Handwerkerleistungen", NeedsShare: true),
        new("spenden", null, "Spenden"),
        new("aussergewoehnliche_belastungen", null, "Außergewöhnliche Belastungen"),
        new("sonstige", null, "Sonstige mögliche Steuerfälle"),
    ];

    public static bool Knows(string? code) => code is not null && Catalogue.Any(e => e.Code == code);

    public static Entry? Find(string code) => Catalogue.FirstOrDefault(e => e.Code == code);

    /// <summary>The group a code is listed under: itself for a root.</summary>
    public static string RootOf(string code) => Find(code)?.Parent ?? code;
}
