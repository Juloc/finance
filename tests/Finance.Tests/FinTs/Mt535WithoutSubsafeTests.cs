using Finance.Banks.FinTs;

namespace Finance.Tests.FinTs;

/// <summary>
/// Der Bestand ist der FIN-Block - ein umschliessendes SUBSAFE ist keine Bedingung.
///
/// Ein Parser, der <c>:16R:SUBSAFE</c> verlangt, ignoriert ohne dieses jede Zeile einer Bank, deren
/// FIN-Bloecke direkt hinter GENL stehen: der Text wird erkannt und trotzdem nichts gelesen.
/// SUBSAFE ist eine Klammer, kein Inhalt.
/// </summary>
public sealed class Mt535WithoutSubsafeTests
{
    /// <summary>Genau der Aufbau, den die Bank schickt: GENL, dann FIN-Bloecke, kein SUBSAFE.</summary>
    [Fact]
    public void HoldingsAreReadWithoutASubsafeWrapper()
    {
        var holdings = Mt535Parser.Parse(NoWrapper());

        Assert.Equal(2, holdings.Count);
        Assert.Equal("DE000EXMPL03", holdings[0].Isin);
        Assert.Equal(10.5m, holdings[0].Quantity);
        Assert.Equal(120.5m, holdings[0].Price);
        Assert.Equal("DE000EXMPL05", holdings[1].Isin);
    }

    /// <summary>Und der Aufbau MIT SUBSAFE liest sich weiterhin genauso - beides ist gueltig.</summary>
    [Fact]
    public void AStatementWithASubsafeWrapperStillReadsTheSame()
    {
        var withWrapper = Mt535Parser.Parse(Wrapped(NoWrapper()));
        var without = Mt535Parser.Parse(NoWrapper());

        Assert.Equal(without.Count, withWrapper.Count);
        Assert.Equal(without[0].Isin, withWrapper[0].Isin);
        Assert.Equal(without[0].Quantity, withWrapper[0].Quantity);
    }

    /// <summary>
    /// Was in GENL steht, ist kein Bestand. Dort steht unter anderem die Depotnummer (:97A::SAFE//),
    /// und ein Parser, der jeden Block mitnimmt, machte daraus eine Position ohne Wertpapier.
    /// </summary>
    [Fact]
    public void TheGeneralBlockIsNeverMistakenForAHolding()
    {
        var holdings = Mt535Parser.Parse(NoWrapper());

        Assert.DoesNotContain(holdings, holding => holding.Name.Contains("535", StringComparison.Ordinal));
        Assert.All(holdings, holding => Assert.False(string.IsNullOrWhiteSpace(holding.Isin) && string.IsNullOrWhiteSpace(holding.Name)));
    }

    /// <summary>Die Felder der Unterbloecke gehoeren zum Bestand, nicht zu einem eigenen.</summary>
    [Fact]
    public void FieldsInsideNestedBlocksBelongToTheSurroundingHolding()
    {
        var holding = Assert.Single(Mt535Parser.Parse(string.Join("\r\n",
            ":16R:FIN",
            ":35B:ISIN DE000EXMPL03",
            "ETF EINS",
            ":16R:FINSUB",
            ":93B::AGGR//UNIT/10,5",
            ":16S:FINSUB",
            ":16R:SUBBAL",
            ":19A::HOLD//EUR1265,25",
            ":16S:SUBBAL",
            ":16S:FIN")));

        Assert.Equal(10.5m, holding.Quantity);
        Assert.Equal(1265.25m, holding.MarketValue);
    }

    private static string NoWrapper() => string.Join("\r\n",
        ":16R:GENL",
        ":28E:1/ONLY",
        ":13A::STAT//535",
        ":98A::STAT//20260916",
        ":97A::SAFE//1234567890",
        ":17B::ACTI//Y",
        ":16S:GENL",
        ":16R:FIN",
        ":35B:ISIN DE000EXMPL03",
        "ETF EINS",
        ":93B::AGGR//UNIT/10,5",
        ":90B::MRKT//ACTU/EUR120,5",
        ":98A::PRIC//20260915",
        ":19A::HOLD//EUR1265,25",
        ":16S:FIN",
        ":16R:FIN",
        ":35B:ISIN DE000EXMPL05",
        "ETF ZWEI",
        ":93B::AGGR//UNIT/4,",
        ":90B::MRKT//ACTU/EUR98,75",
        ":19A::HOLD//EUR395,",
        ":16S:FIN");

    private static string Wrapped(string body) => string.Join("\r\n", ":16R:SUBSAFE", body, ":16S:SUBSAFE");
}
