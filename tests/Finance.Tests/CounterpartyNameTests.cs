using System.Reflection;
using System.Text.RegularExpressions;
using Finance.Bookings;

namespace Finance.Tests;

public class CounterpartyNameTests
{
    [Theory]
    [InlineData("ANTHROPIC..CLAUDE.SUB/DUBLIN.4", "Anthropic")]
    [InlineData("VISA PENNY MUSTERSTADT", "Penny Musterstadt")]
    [InlineData("Penny Musterstadt Musterstadt", "Penny Musterstadt")]
    [InlineData("Penny Musterstadt Musterstadt - pending", "Penny Musterstadt")]
    [InlineData("VISA Debitkartenumsatz MUSTERLADEN BERLIN DE", "Musterladen Berlin")]
    [InlineData("PAYPAL *BEISPIELFILM", "Beispielfilm")]
    [InlineData("BEISPIEL GMBH 123456789", "Beispiel GmbH")]
    [InlineData("Muster Markt (pending)", "Muster Markt")]
    [InlineData("  Erika   Beispiel ", "Erika Beispiel")]
    [InlineData("Max Muster", "Max Muster")]
    [InlineData("BAECKEREI AM ECK", "Baeckerei am Eck")]
    [InlineData("MUSTER AG", "Muster AG")]
    [InlineData("Beispielgrab* A-1a2b3c4d5e6f", "Beispielgrab")]
    [InlineData("AMZN MKTP DE*2X3Y4Z", "Amzn Mktp")]
    [InlineData("SumUp *Cafe Beispiel", "Cafe Beispiel")]
    [InlineData("PAYPAL *SPOTIFY", "Spotify")]
    [InlineData("MUSTERLADEN *B-9k2m4x7q", "Musterladen")]
    [InlineData("", "")]
    public void Display_reads_like_a_name(string raw, string expected) => Assert.Equal(expected, CounterpartyName.Display(raw));

    [Fact]
    public void A_merchant_name_wins_and_a_lone_prefix_stays()
    {
        Assert.Equal("Penny", CounterpartyName.Shown("Penny", "VISA PENNY MUSTERSTADT"));
        Assert.Equal("Penny Musterstadt", CounterpartyName.Shown(null, "VISA PENNY MUSTERSTADT"));
        Assert.Equal("Visa", CounterpartyName.Display("VISA"));
    }

    [Theory]
    [InlineData("Muster Markt MusterstadtDatum 14.12.2026 Zeit 17.01Kaufumsatz VISA CardEUR 16,50", true, null, "")]
    [InlineData("NR XXXX 1234 MUSTERSTADT DEKAUFUMSATZ10.12 9.30101147ARN12345678901234567890Google Pay", true, "Google Pay", "")]
    [InlineData("VISA Debitkartenumsatz vom 13.12.2026", true, null, "")]
    [InlineData("Karteneinsatz", true, null, "")]
    [InlineData("12/2026 Ihre Rechnung online bei www.example.com", false, null, "12/2026 Ihre Rechnung online bei www.example.com")]
    [InlineData("MUSTER MARKT", false, null, "")]
    public void A_purpose_reads_short(string purpose, bool card, string? wallet, string text) =>
        Assert.Equal((card, wallet, text), CounterpartyName.Purpose(purpose, "Muster Markt"));

    // a match timeout is real time: on a busy machine it ended a harmless match and /bookings answered 500; linear patterns need none
    [Fact]
    public void The_patterns_are_linear_and_have_no_time_limit()
    {
        var patterns = typeof(CounterpartyName).GetMethods(BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public)
            .Where(m => m.ReturnType == typeof(Regex) && m.GetParameters().Length == 0).Select(m => (m.Name, Regex: (Regex)m.Invoke(null, null)!)).ToList();
        Assert.Equal(5, patterns.Count);
        Assert.All(patterns, p =>
        {
            Assert.True(p.Regex.Options.HasFlag(RegexOptions.NonBacktracking), p.Name);
            Assert.Equal(Regex.InfiniteMatchTimeout, p.Regex.MatchTimeout);
        });
    }

    // long odd bank texts: status words, dashes, dotted endings, card words
    public static TheoryData<string> Hostile() => new()
    {
        string.Concat(Enumerable.Repeat("- ( pendin ", 40_000)) + "x",
        "AB" + string.Concat(Enumerable.Repeat(".CO", 60_000)) + "1",
        "NR " + new string('X', 200_000) + " 1",
        string.Concat(Enumerable.Repeat("GOOGLE  ", 30_000)) + "PAYX",
    };

    [Theory]
    [MemberData(nameof(Hostile))]
    public void A_long_hostile_bank_text_is_read_in_time(string raw)
    {
        var watch = System.Diagnostics.Stopwatch.StartNew();
        var shown = CounterpartyName.Display(raw);
        var purpose = CounterpartyName.Purpose(raw, shown);
        var code = CounterpartyName.IsCode(shown);
        watch.Stop();
        Assert.False(string.IsNullOrEmpty(shown));
        Assert.True(watch.ElapsedMilliseconds < 2000, $"took {watch.ElapsedMilliseconds} ms");
        _ = (purpose, code);
    }
}
