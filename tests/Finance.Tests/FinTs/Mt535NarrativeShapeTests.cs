using Finance.Banks.FinTs;

namespace Finance.Tests.FinTs;

/// <summary>
/// Der Fliesstext eines Bestands (<c>:70E:</c>), lesbar gemacht ohne ihn preiszugeben.
///
/// Um den Aufbau zu erfahren, braucht es die BESCHRIFTUNGEN, nicht die Zahlen. Also bleiben die Woerter
/// und jede Ziffer wird '#'. Ein Depotbestand gehoert seinem Eigentuemer und steht in keinem Log.
/// </summary>
public sealed class Mt535NarrativeShapeTests
{
    /// <summary>Die Beschriftung bleibt, der Betrag verschwindet.</summary>
    [Fact]
    public void TheLabelSurvivesAndEveryDigitIsMasked()
    {
        var shape = Mt535NarrativeShapeTests.Narrative(":70E::HOLD//Einstandskurs EUR 123,45");

        Assert.Equal(":HOLD//Einstandskurs EUR ###,##", Assert.Single(shape));
    }

    /// <summary>Auch mehrzeilig - der Umbruch wird sichtbar, statt die Zeile zu zerreissen.</summary>
    [Fact]
    public void AMultiLineNarrativeKeepsItsShapeOnOneLine()
    {
        var shape = Narrative(":70E::HOLD//Einstandswert", "EUR 1.234,56");

        Assert.Equal(":HOLD//Einstandswert·EUR #.###,##", Assert.Single(shape));
    }

    /// <summary>Kein Fliesstext ist eine Antwort - und muss als solche dastehen, nicht als Luecke.</summary>
    [Fact]
    public void ABlockWithoutANarrativeSaysSo()
    {
        var shape = Mt535Parser.NarrativeShape(string.Join("\n",
        [
            ":16R:FIN",
            ":35B:ISIN DE000EXMPL04",
            ":93B::AGGR//UNIT/10,",
            ":16S:FIN",
        ]));

        Assert.Equal("-", Assert.Single(shape));
    }

    private static IReadOnlyList<string> Narrative(params string[] narrativeLines) =>
        Mt535Parser.NarrativeShape(string.Join("\n",
        [
            ":16R:FIN",
            ":35B:ISIN DE000EXMPL04",
            ":93B::AGGR//UNIT/10,",
            .. narrativeLines,
            ":16S:FIN",
        ]));
}
