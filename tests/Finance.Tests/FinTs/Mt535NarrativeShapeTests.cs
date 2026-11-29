using Finance.Banks.FinTs;

namespace Finance.Tests.FinTs;

/// <summary>
/// Der Fliesstext eines Bestands (<c>:70E:</c>), lesbar gemacht ohne ihn preiszugeben.
///
/// Ziffern UND Buchstaben werden maskiert (Pruefung der Phase B: auch ein Wort kann ein Name sein); es bleiben
/// Laenge, Umbrueche und Zeichenarten. Ein Depotbestand gehoert seinem Eigentuemer und steht in keinem Log.
/// </summary>
public sealed class Mt535NarrativeShapeTests
{
    /// <summary>Weder die Beschriftung noch der Betrag bleiben, nur ihre Form.</summary>
    [Fact]
    public void EveryLetterAndEveryDigitIsMasked()
    {
        var shape = Mt535NarrativeShapeTests.Narrative(":70E::HOLD//Einstandskurs EUR 123,45");

        Assert.Equal(":XXXX//Xxxxxxxxxxxxx XXX ###,##", Assert.Single(shape));
    }

    /// <summary>Auch mehrzeilig - der Umbruch wird sichtbar, statt die Zeile zu zerreissen.</summary>
    [Fact]
    public void AMultiLineNarrativeKeepsItsShapeOnOneLine()
    {
        var shape = Narrative(":70E::HOLD//Einstandswert", "EUR 1.234,56");

        Assert.Equal(":XXXX//Xxxxxxxxxxxxx·XXX #.###,##", Assert.Single(shape));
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
