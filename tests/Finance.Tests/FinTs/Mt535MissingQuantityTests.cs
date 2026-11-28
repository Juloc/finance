using Finance.Banks.FinTs;

namespace Finance.Tests.FinTs;

/// <summary>
/// Ein Bestand ohne lesbare Menge ist ein Bestand - und muss als solcher sichtbar bleiben.
///
/// Fehlt das Mengenfeld, wird die Menge zu <c>0</c>, nicht zu "unbekannt", und ein Aufrufer, der Bestaende
/// mit Menge 0 weglaesst, verliert die Position ohne ein Wort. Der Parser darf den Bestand deshalb NICHT
/// verwerfen: nur wenn er in der Liste steht, kann die Zahl dahinter ("4 geliefert, 3 gelesen") den
/// Verlust ueberhaupt benennen.
/// </summary>
public sealed class Mt535MissingQuantityTests
{
    /// <summary>Vier Bloecke, einer ohne Mengenfeld - es kommen vier Bestaende zurueck, nicht drei.</summary>
    [Fact]
    public void AHoldingWhoseQuantityFieldIsMissingIsStillReturned()
    {
        var holdings = Mt535Parser.Parse(FourBlocksOneWithoutQuantity());

        Assert.Equal(4, holdings.Count);
        Assert.Equal("DE000EXMPL04", holdings[3].Isin);
    }

    /// <summary>Und seine Menge ist 0 - der Wert, ueber den ihn die Uebernahme stumm verliert.</summary>
    [Fact]
    public void ItsQuantityIsZeroWhichIsExactlyWhatTheImportDropsSilently()
    {
        var holdings = Mt535Parser.Parse(FourBlocksOneWithoutQuantity());

        Assert.Equal(0m, holdings[3].Quantity);
        Assert.Equal(3, holdings.Count(holding => holding.Quantity > 0));
    }

    /// <summary>
    /// Die Feldkennungen benennen den Unterschied, ohne einen Namen oder Betrag zu verraten: drei
    /// Bloecke tragen 93B, der vierte nicht. Das ist die Zeile, die im Log die Frage entscheidet.
    /// </summary>
    [Fact]
    public void TheFieldShapeNamesWhichBlockIsMissingTheQuantityTag()
    {
        var shape = Mt535Parser.FieldShape(FourBlocksOneWithoutQuantity());

        Assert.Equal(4, shape.Count);
        Assert.All(shape.Take(3), tags => Assert.Contains("93B", tags));
        Assert.DoesNotContain("93B", shape[3]);
    }

    /// <summary>Der Aufbau der Bank: GENL, dann FIN-Bloecke, kein SUBSAFE.</summary>
    private static string FourBlocksOneWithoutQuantity() => string.Join("\n",
    [
        ":16R:GENL",
        ":28E:1/ONLY",
        ":13A::STAT//001",
        ":20C::SEME//DEPOT",
        ":16S:GENL",
        Block("DE000EXMPL01", "/DE/EXM001", "BEISPIEL-ETF EINS", "0,5", "50,", "25,"),
        Block("DE000EXMPL02", "/DE/EXM002", "BEISPIEL-ETF ZWEI", "11,25", "150,5", "1693,125"),
        Block("DE000EXMPL03", "/DE/EXM003", "BEISPIEL-ETF DREI", "2,5", "300,", "750,"),
        // Der vierte: alles da ausser der Menge.
        ":16R:FIN",
        ":35B:ISIN DE000EXMPL04",
        "/DE/EXM004",
        "BEISPIEL-ETF VIER",
        ":90B::MRKT//ACTU/EUR300,",
        ":98A::PRIC//20260916",
        ":19A::HOLD//EUR750,",
        ":16S:FIN",
    ]);

    private static string Block(string isin, string wkn, string name, string quantity, string price, string value) =>
        string.Join("\n",
        [
            ":16R:FIN",
            ":35B:ISIN " + isin,
            wkn,
            name,
            ":93B::AGGR//UNIT/" + quantity,
            ":90B::MRKT//ACTU/EUR" + price,
            ":98A::PRIC//20260916",
            ":19A::HOLD//EUR" + value,
            ":16S:FIN",
        ]);
}
