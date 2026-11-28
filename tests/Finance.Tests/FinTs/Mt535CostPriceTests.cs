using Finance.Banks.FinTs;

namespace Finance.Tests.FinTs;

/// <summary>
/// Der Einstandskurs steht in der Aufstellung - er muss nur gelesen werden. Alle Positionen sind erfunden.
///
/// HKWPD ist eine Momentaufnahme: der heutige Wert steht in <c>:19A:</c>, der Einstand im Fliesstext jedes Blocks:
///
/// <code>
/// :70E::HOLD//1STK
/// 250,204081+EUR
/// </code>
///
/// Jede Zeile dieses Feldes beginnt mit ihrer ZEILENNUMMER: <c>1STK</c> ist Zeile 1 mit der Art STK,
/// <c>250,204081+EUR</c> ist Zeile 2 mit dem Kurs 50,204081. Die fuehrende 2 gehoert nicht zum Betrag.
///
/// Dass es der Kurs JE STUECK ist und nicht der Einstandswert, sagt die Spezifikation und zeigen die
/// Daten: drei von vier Positionen tragen sechs Nachkommastellen, die mit glatt zehn Stueck zwei. Das ist
/// eine Division durch die Stueckzahl.
/// </summary>
public sealed class Mt535CostPriceTests
{
    [Fact]
    public void EveryHoldingCarriesItsCostPricePerUnit()
    {
        var holdings = Mt535Parser.Parse(ExampleDepot());

        Assert.Equal(4, holdings.Count);
        Assert.Equal(50.204081m, holdings[0].CostPrice);
        Assert.Equal(18.50m, holdings[1].CostPrice);
        Assert.Equal(25.432099m, holdings[2].CostPrice);
        Assert.Equal(90.125m, holdings[3].CostPrice);
        Assert.All(holdings, holding => Assert.Equal("EUR", holding.CostCurrency));
    }

    /// <summary>Die Probe aufs Exempel: Stueckzahl mal Kurs ergibt den Einstand der Position. Mit der Zeilennummer im Betrag waeren es Tausende.</summary>
    [Fact]
    public void QuantityTimesCostPriceAddsUpToTheCostOfThePosition()
    {
        var holdings = Mt535Parser.Parse(ExampleDepot());

        Assert.Equal(25.10m, Math.Round(holdings[0].Quantity * holdings[0].CostPrice!.Value, 2));
        Assert.Equal(1085.60m, Math.Round(holdings.Sum(holding => holding.Quantity * holding.CostPrice!.Value), 2));
    }

    /// <summary>Nur Zeile 2 ist der Einstandskurs - die Nummer faellt weg, jede andere Zeile zaehlt nicht.</summary>
    [Theory]
    [InlineData("2150,25+EUR", 150.25)]
    [InlineData("2300,5+EUR", 300.5)]
    [InlineData("1141,7+EUR", null)]
    [InlineData("3141,7+EUR", null)]
    public void OnlyLineTwoIsTheCostPrice(string line, double? expected)
    {
        var holdings = Mt535Parser.Parse(Block("DE000EXMPL04", "2,5", line));

        Assert.Equal(expected is null ? null : (decimal)expected, Assert.Single(holdings).CostPrice);
    }

    /// <summary>Zehn glatte Stueck, und der Betrag hat zwei Nachkommastellen statt sechs: der Beleg, dass es ein Preis je Stueck ist.</summary>
    [Fact]
    public void TheRoundPositionIsTheOneThatProvesItIsAPricePerUnit()
    {
        var round = Mt535Parser.Parse(ExampleDepot())[1];

        Assert.Equal(10m, round.Quantity);
        Assert.Equal(18.50m, round.CostPrice);
        // Der Einstandswert entsteht erst aus beidem - der Parser bildet ihn NICHT.
        Assert.Equal(185.00m, round.Quantity * round.CostPrice!.Value);
    }

    /// <summary>Ein negativer Einstand ist moeglich; das Vorzeichen steht hinter dem Betrag.</summary>
    [Fact]
    public void TheSignBelongsToTheAmountAndIsRead()
    {
        var holdings = Mt535Parser.Parse(Block("DE000EXMPL04", "2,5", "212,50-EUR"));

        Assert.Equal(-12.50m, Assert.Single(holdings).CostPrice);
    }

    /// <summary>Ohne Fliesstext bleibt der Einstand leer - kein Ersatzwert, keine Null.</summary>
    [Fact]
    public void AHoldingWithoutANarrativeHasNoCostPriceAtAll()
    {
        var holdings = Mt535Parser.Parse(Block("DE000EXMPL04", "2,5", null));

        Assert.Null(Assert.Single(holdings).CostPrice);
    }

    /// <summary>Und ein Fliesstext, der keinen Betrag traegt, erfindet auch keinen.</summary>
    [Fact]
    public void ANarrativeWithoutAnAmountYieldsNothing()
    {
        var holdings = Mt535Parser.Parse(Block("DE000EXMPL04", "2,5", "keine Angabe"));

        Assert.Null(Assert.Single(holdings).CostPrice);
    }

    private static string Block(string isin, string quantity, string? cost) => string.Join("\n",
    [
        ":16R:GENL",
        ":28E:1/ONLY",
        ":16S:GENL",
        ":16R:FIN",
        ":35B:ISIN " + isin,
        "/DE/EXM004",
        "BEISPIEL-ETF VIER",
        ":90B::MRKT//ACTU/EUR300,",
        ":93B::AGGR//UNIT/" + quantity,
        ":19A::HOLD//EUR750,",
        .. cost is null ? (string[])[] : [":70E::HOLD//1STK", cost],
        ":16S:FIN",
    ]);

    /// <summary>Der Aufbau, den eine Bank schickt - samt SUBBAL, ADDINFO und dem Kursdatum in 98C statt 98A.</summary>
    private static string ExampleDepot() => string.Join("\n",
    [
        ":16R:GENL",
        ":28E:1/ONLY",
        ":20C::SEME//NONREF",
        ":23G:NEWM",
        ":98C::STAT//20260917091555",
        ":22F::STTY//CUST",
        ":17B::ACTI//Y",
        ":16S:GENL",
        .. Position("DE000EXMPL01", "/DE/EXM001", "BEISPIEL-ETF EINS", "60,", "0,5", "30,", "250,204081"),
        .. Position("DE000EXMPL02", "/DE/EXM002", "BEISPIEL-ETF ZWEI", "20,", "10,", "200,", "218,50"),
        .. Position("DE000EXMPL03", "/DE/EXM003", "BEISPIEL-ETF DREI", "30,", "20,25", "607,5", "225,432099"),
        .. Position("DE000EXMPL04", "/DE/EXM004", "BEISPIEL-ETF VIER", "100,", "4,", "400,", "290,125"),
        ":16R:ADDINFO",
        ":19A::HOLP//EUR1237,5",
        ":16S:ADDINFO",
        "-",
    ]);

    private static string[] Position(
        string isin, string wkn, string name, string price, string quantity, string value, string cost) =>
    [
        ":16R:FIN",
        ":35B:ISIN " + isin,
        wkn,
        name,
        ":90B::MRKT//ACTU/EUR" + price,
        ":94B::PRIC//LMAR/XGAT",
        ":98C::PRIC//20260917091552",
        ":93B::AGGR//UNIT/" + quantity,
        ":16R:SUBBAL",
        ":93C::TAVI//UNIT/AVAI/" + quantity,
        ":16S:SUBBAL",
        ":19A::HOLD//EUR" + value,
        ":70E::HOLD//1STK",
        cost + "+EUR",
        ":16S:FIN",
    ];
}
