using Finance.Bookings;

namespace Finance.Tests;

public class CounterpartyNameTests
{
    [Theory]
    [InlineData("ANTHROPIC..CLAUDE.SUB/DUBLIN.4", "Anthropic")]
    [InlineData("VISA PENNY FREUDENTAL", "Penny Freudental")]
    [InlineData("Penny Freudental Freudental", "Penny Freudental")]
    [InlineData("Penny Freudental Freudental - pending", "Penny Freudental")]
    [InlineData("VISA Debitkartenumsatz MUSTERLADEN BERLIN DE", "Musterladen Berlin")]
    [InlineData("PAYPAL *BEISPIELFILM", "Beispielfilm")]
    [InlineData("BEISPIEL GMBH 123456789", "Beispiel GmbH")]
    [InlineData("Muster Markt (pending)", "Muster Markt")]
    [InlineData("  Erika   Beispiel ", "Erika Beispiel")]
    [InlineData("Max Muster", "Max Muster")]
    [InlineData("BAECKEREI AM ECK", "Baeckerei am Eck")]
    [InlineData("MUSTER AG", "Muster AG")]
    [InlineData("", "")]
    public void Display_reads_like_a_name(string raw, string expected) => Assert.Equal(expected, CounterpartyName.Display(raw));

    [Fact]
    public void A_merchant_name_wins_and_a_lone_prefix_stays()
    {
        Assert.Equal("Penny", CounterpartyName.Shown("Penny", "VISA PENNY FREUDENTAL"));
        Assert.Equal("Penny Freudental", CounterpartyName.Shown(null, "VISA PENNY FREUDENTAL"));
        Assert.Equal("Visa", CounterpartyName.Display("VISA"));
    }
}
