using Finance.Banks.FinTs;

namespace Finance.Tests.FinTs;

/// <summary>
/// Eine runde Menge ist eine Menge. In SWIFT steht sie als <c>10,</c> da.
///
/// Das Dezimalkomma ist vorgeschrieben, die Stellen dahinter sind es nicht. Ein Mengenausdruck, der
/// mindestens eine Ziffer hinter dem Komma verlangt, liest <c>10,</c> als nichts, und eine fehlende Menge
/// wird zu 0: wer runde Stueckzahlen haelt, verliert sie, wer nur Bruchstuecke haelt, merkt nie etwas.
/// </summary>
public sealed class Mt535RoundAmountTests
{
    /// <summary>Zehn Stueck, wie die Bank sie schreibt.</summary>
    [Fact]
    public void AWholeNumberQuantityWrittenWithATrailingCommaIsRead()
    {
        var holdings = Mt535Parser.Parse(Statement("10,", "EUR100,", "EUR1000,"));

        Assert.Equal(10m, Assert.Single(holdings).Quantity);
    }

    /// <summary>Kurs und Marktwert werden auf dieselbe Weise geschrieben.</summary>
    [Fact]
    public void RoundPricesAndMarketValuesAreReadTheSameWay()
    {
        var holding = Assert.Single(Mt535Parser.Parse(Statement("10,", "EUR100,", "EUR1000,")));

        Assert.Equal(100m, holding.Price);
        Assert.Equal(1000m, holding.MarketValue);
        Assert.Equal("EUR", holding.MarketValueCurrency);
    }

    /// <summary>Und Bruchstuecke bleiben auf die Stelle genau.</summary>
    [Fact]
    public void FractionalQuantitiesKeepEveryDigit()
    {
        var holdings = Mt535Parser.Parse(Statement("0,37125", "EUR48,25", "EUR17,91"));

        Assert.Equal(0.37125m, Assert.Single(holdings).Quantity);
    }

    /// <summary>Eine gemeldete Null bleibt eine Null - sie wird nicht zu etwas anderem gemacht.</summary>
    [Fact]
    public void AReportedZeroStaysZero()
    {
        var holdings = Mt535Parser.Parse(Statement("0,", "EUR100,", "EUR0,"));

        Assert.Equal(0m, Assert.Single(holdings).Quantity);
    }

    private static string Statement(string quantity, string price, string value) => string.Join("\n",
    [
        ":16R:GENL",
        ":28E:1/ONLY",
        ":16S:GENL",
        ":16R:FIN",
        ":35B:ISIN DE000EXMPL04",
        "/DE/EXM004",
        "BEISPIEL-ETF VIER",
        ":93B::AGGR//UNIT/" + quantity,
        ":90B::MRKT//ACTU/" + price,
        ":98A::PRIC//20260916",
        ":19A::HOLD//" + value,
        ":16S:FIN",
    ]);
}
