using Finance.Banks.EnableBanking;

namespace Finance.Tests;

/// <summary>
/// The line under a booking (ARCHITECTURE 6.5.2). Ported from FullWorth's tests: it had none, and so a list showed the bank's glued-together text
/// for months. What is technical falls away; what is only labelled loses the label and keeps its content.
/// </summary>
public class TransactionPurposeTests
{
    [Fact]
    public void A_bank_s_transaction_code_is_no_purpose()
    {
        foreach (var code in new[] { "PMNT", "PMNT-CCRD-POSD", "PMNT / ICDT / ESCT", "CAMT" })
        {
            Assert.Null(TransactionPurpose.Normalize(code, "Laden Beispiel"));
            Assert.Equal("", TransactionPurpose.Readable(code));
        }
        Assert.Equal("Miete", TransactionPurpose.Normalize("PMNT | Miete", null));
        foreach (var words in new[] { "PMNT Rechnung 12", "Trad", "Kartenzahlung" }) Assert.Equal(words, TransactionPurpose.Readable(words));
    }

    [Fact]
    public void A_card_payment_keeps_only_what_a_person_can_read()
    {
        var purpose = TransactionPurpose.Normalize("mandatereference:M12345678; creditorid:DE98ZZZ0999; remittanceinformation:Kaufumsatz; Datum 13.09.2026 Zeit 14:22 Kaufumsatz VISA 1234", "VISA");

        Assert.NotNull(purpose);
        Assert.DoesNotContain("mandatereference", purpose, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("creditorid", purpose, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("remittanceinformation", purpose, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("Kaufumsatz", purpose, StringComparison.Ordinal);
    }

    [Fact]
    public void A_labelled_purpose_loses_the_label_and_keeps_its_content()
    {
        Assert.Equal("Rechnung 2026-0815", TransactionPurpose.Normalize("remittanceinformation:Rechnung 2026-0815", null));
        Assert.Equal("Miete September", TransactionPurpose.Normalize("Verwendungszweck: Miete September", null));
    }

    [Theory]
    [InlineData("mandatereference:M1")]
    [InlineData("MANDATEID:M1")]
    [InlineData("creditorid:DE98ZZZ0")]
    [InlineData("debtorid:XYZ")]
    [InlineData("endtoendid:NOTPROVIDED")]
    [InlineData("EREF+ABC123")]
    [InlineData("TXID=99")]
    public void A_purely_technical_reference_disappears(string raw) => Assert.Null(TransactionPurpose.Normalize(raw, null));

    [Fact]
    public void The_sepa_purpose_still_wins_when_the_bank_sends_one() =>
        Assert.Equal("Monatsbeitrag Fitnessstudio", TransactionPurpose.Normalize("EREF+2026091300 SVWZ+Monatsbeitrag Fitnessstudio MREF+M4711", null));

    [Fact]
    public void The_counterparty_is_not_repeated_underneath_itself() => Assert.Null(TransactionPurpose.Normalize("REWE Markt GmbH", "REWE Markt GmbH"));

    [Fact]
    public void Nothing_readable_means_nothing_is_shown()
    {
        Assert.Null(TransactionPurpose.Normalize("mandatereference:M1; creditorid:DE98", null));
        Assert.Null(TransactionPurpose.Normalize("   ", null));
        Assert.Null(TransactionPurpose.Normalize(null, null));
    }

    [Fact]
    public void A_semicolon_inside_a_real_purpose_does_not_lose_it()
    {
        var purpose = TransactionPurpose.Normalize("Rechnung 123; vielen Dank", null);

        Assert.Contains("Rechnung 123", purpose, StringComparison.Ordinal);
        Assert.Contains("vielen Dank", purpose, StringComparison.Ordinal);
    }

    [Fact]
    public void The_cut_is_five_hundred_characters_not_a_list_width() =>
        Assert.Equal(TransactionPurpose.MaxLength, TransactionPurpose.Normalize(new string('x', 900), null)!.Length);
}
