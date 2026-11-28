using System.Text;
using Finance.Banks.FinTs;

namespace Finance.Tests.FinTs;

/// <summary>
/// Das Feld :86: so, wie die Bank es liefert - harte Umbrueche nach 65 Zeichen mitten im Wort.
/// Die Beispiele sind erfunden, der Aufbau ist der echte.
/// </summary>
public sealed class Mt940InformationTests
{
    private const string Gutschrift =
        "166?00Gutschrift?100062?20SVWZ+Brille Anteil Sept?21ember?30COBADEFFXXX?31DE89 3704 0044 05\n" +
        "32 0130 00?32Erika Musterfr?33au";

    [Fact]
    public void Der_Zweck_steht_ohne_die_Kennungen_da_und_die_Stuecke_ohne_Trenner()
    {
        var info = Mt940Information.Parse(Gutschrift);

        Assert.Equal("Gutschrift", info.PostingText);
        Assert.Equal("Brille Anteil September", info.Purpose);
    }

    [Fact]
    public void Ein_Zeilenumbruch_ist_kein_Leerzeichen()
    {
        var info = Mt940Information.Parse(Gutschrift);

        Assert.Equal("Erika Musterfrau", info.CounterpartyName);
        Assert.Equal("DE89370400440532013000", info.CounterpartyAccount);
        Assert.Equal("COBADEFFXXX", info.CounterpartyBankCode);
    }

    [Fact]
    public void Die_SEPA_Kennungen_werden_getrennt_und_NOTPROVIDED_ist_keine_Referenz()
    {
        var info = Mt940Information.Parse(
            "105?00Lastschrifteinzug?20EREF+NOTPROVIDED?21MREF+M-4711?22CRED+DE98ZZZ0999?23SVWZ+Strom August");

        Assert.Equal("Strom August", info.Purpose);
        Assert.Null(info.EndToEndReference);
        Assert.Equal("M-4711", info.MandateReference);
        Assert.Equal("DE98ZZZ0999", info.CreditorId);
    }

    [Fact]
    public void Ohne_Zweck_bleibt_der_Buchungstext_und_ohne_Unterfelder_ist_alles_Zweck()
    {
        Assert.Null(Mt940Information.Parse("005?00Abschluss?10000").Purpose);
        Assert.Equal("Abschluss", Mt940Information.Parse("005?00Abschluss?10000").PostingText);
        Assert.Equal("Miete Oktober", Mt940Information.Parse("Miete   Oktober").Purpose);
        Assert.Null(Mt940Information.Parse("  ").Purpose);
    }

    [Fact]
    public void Der_Abruf_liefert_lesbaren_Text_Gegenseite_und_Gegenkonto()
    {
        var tx = Assert.Single(Parse(Mt940($":86:{Gutschrift}")));

        Assert.Equal("Brille Anteil September", tx.Description);
        Assert.Equal("Erika Musterfrau", tx.Counterparty);
        Assert.Equal("DE89370400440532013000", tx.CounterpartyAccount);
    }

    /// <summary>
    /// ARCHITECTURE 6.9: the key is <c>fints:</c> and the lower-case SHA-256 of
    /// <c>booking day|value day|amount|currency|rest of :61:|:86: on one line</c>. The expected value was computed outside .NET
    /// (<c>printf %s 'material' | sha256sum</c>, the material being the line named below), so a change of the material, the
    /// culture of the amount or the case of the hex turns this red. <b>Changing the key after the first real read makes the whole
    /// history appear twice.</b>
    /// </summary>
    [Fact]
    public void The_key_of_a_booking_is_pinned_by_a_value_computed_outside_dotnet()
    {
        var tx = Assert.Single(Parse(Mt940($":86:{Gutschrift}")));

        // 20260905|20260905|200|EUR|NTRFNONREF|166?00Gutschrift?100062?20SVWZ+Brille Anteil Sept?21ember?30COBADEFFXXX?31DE89 3704 0044 05 32 0130 00?32Erika Musterfr?33au
        Assert.Equal("fints:f4ffafd227a07e10cf776200515f71478afd0efacf43f5e3a05dd618a8ce3cc8", tx.ExternalKey);
    }

    /// <summary>A debit is signed, a missing value day and a missing :86: leave their places empty, and an amount has no trailing zeros.</summary>
    [Fact]
    public void The_material_of_a_debit_without_value_day_and_text()
    {
        Assert.Equal("20260905||-12.5|EUR|NTRFNONREF|", FinTsKeys.Material(new DateOnly(2026, 9, 5), null, -12.50m, "EUR", "NTRFNONREF", ""));
        Assert.Equal("fints:65bfdbaf9c4aebc20987c2f825187f2e77ea9573b510c83b9b29cbabe6ef1929", FinTsKeys.Key(new DateOnly(2026, 9, 5), null, -12.50m, "EUR", "NTRFNONREF", ""));
    }

    /// <summary>The key does not depend on the culture of the process: the amount is written with the invariant mark.</summary>
    [Theory]
    [InlineData("de-DE")]
    [InlineData("en-US")]
    [InlineData("fr-FR")]
    public void The_key_ignores_the_culture(string culture)
    {
        var (before, after) = (System.Globalization.CultureInfo.CurrentCulture, System.Globalization.CultureInfo.GetCultureInfo(culture));
        try
        {
            System.Globalization.CultureInfo.CurrentCulture = after;
            Assert.Equal("20260905|20260905|1234.5|EUR|X|text", FinTsKeys.Material(new DateOnly(2026, 9, 5), new DateOnly(2026, 9, 5), 1234.50m, "EUR", "X", "text"));
        }
        finally { System.Globalization.CultureInfo.CurrentCulture = before; }
    }

    private static string Mt940(string field86)
        => ":20:STARTUMS\r\n:25:10020030/1234567890\r\n:60F:C260901EUR0,00\r\n" +
           ":61:2609050905C200,00NTRFNONREF\r\n" + field86.Replace("\n", "\r\n") + "\r\n:62F:C260905EUR200,00";

    private static IReadOnlyList<FinTsTransaction> Parse(string mt940)
    {
        var inner = FinTsWire.Serialize([
            new FinTsSegment([
                FinTsGroup.Of(FinTsValue.T("HIKAZ"), FinTsValue.T("3"), FinTsValue.T("7")),
                FinTsGroup.Of(FinTsValue.B(Encoding.Latin1.GetBytes(mt940)))
            ])
        ]);
        var response = FinTsWire.Serialize([
            new FinTsSegment([FinTsGroup.Of(FinTsValue.T("HNVSD"), FinTsValue.T("999"), FinTsValue.T("1")), FinTsGroup.Of(FinTsValue.B(inner))])
        ]);
        return FinTsResponseParser.Transactions(FinTsResponseParser.Parse(response));
    }
}
