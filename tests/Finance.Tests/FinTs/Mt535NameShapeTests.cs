using Finance.Banks.FinTs;

namespace Finance.Tests.FinTs;

/// <summary>A bank writes "/DE/&lt;WKN&gt;" before the name, sometimes with a lone "/" above it, and the name in capitals: the WKN is read as the WKN and the name is shown in readable case. Invented fund, invented ISIN.</summary>
public sealed class Mt535NameShapeTests
{
    private static string Report(params string[] identification) => string.Join("\r\n",
        [":16R:GENL", ":13A::STAT//535", ":16S:GENL", ":16R:FIN", ":35B:ISIN XS0000000017", .. identification, ":16R:FINSUB", ":93B::AGGR//UNIT/0,43761", ":16S:FINSUB", ":16S:FIN"]);

    [Fact]
    public void A_name_in_capitals_is_shown_in_readable_case_and_stored_as_sent()
    {
        Assert.Equal("Beispielfonds-MSCI EM USD(ACC)", Finance.Depot.SecurityName.Readable("BEISPIELFONDS-MSCI EM USD(ACC)"));
        Assert.Equal("Apple INC", Finance.Depot.SecurityName.Readable("APPLE INC"));
        Assert.Equal("iShares Beispiel", Finance.Depot.SecurityName.Readable("iShares Beispiel"));
        Assert.Equal("123", Finance.Depot.SecurityName.Readable("123"));
    }

    [Fact]
    public void The_country_and_wkn_prefix_is_the_wkn_and_a_lone_slash_is_no_name()
    {
        var one = Assert.Single(Mt535Parser.Parse(Report("/DE/A1B2C3 BEISPIELFONDS-MSCI EM USD(ACC)")));
        Assert.Equal(("A1B2C3", "BEISPIELFONDS-MSCI EM USD(ACC)", 0.43761m), (one.Wkn, one.Name, one.Quantity));
        var split = Assert.Single(Mt535Parser.Parse(Report("/", "/DE/A1B2C3", "BEISPIELFONDS-MSCI EM USD(ACC)")));
        Assert.Equal(("A1B2C3", "BEISPIELFONDS-MSCI EM USD(ACC)"), (split.Wkn, split.Name));
        // a name with lower case letters is the bank's own and stays as it is
        Assert.Equal("iShares Beispiel", Assert.Single(Mt535Parser.Parse(Report("iShares Beispiel"))).Name);
    }
}
