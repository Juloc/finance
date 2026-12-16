using Finance.Transfers;

namespace Finance.Tests;

/// <summary>A bank debit to PayPal and the person's PayPal account (ARCHITECTURE 13.2, "A payment provider"): the evidence, and what the debit paid for. Pure, invented data only (SEC-06).</summary>
public class TransferProviderTests
{
    private static readonly DateOnly Day = new(2026, 8, 1);
    private static readonly IReadOnlyDictionary<(Guid, string, bool), Guid?> NoRules = new Dictionary<(Guid, string, bool), Guid?>();
    private static readonly Guid Bank = Guid.NewGuid(), PayPal = Guid.NewGuid();

    private static TransferCandidate Debit(decimal amount, int days = 0) => new(Guid.NewGuid(), Bank, -amount, "EUR", Day.AddDays(days), "PAYPAL EUROPE S A R L ET CIE S C A");
    private static TransferCandidate Funding(decimal amount, int days = 0, bool provider = true) => new(Guid.NewGuid(), PayPal, amount, "EUR", Day.AddDays(days), "", ProviderAccount: provider);

    [Fact]
    public void A_debit_to_paypal_and_the_funding_in_the_paypal_account_link_by_themselves()
    {
        var (debit, funding) = (Debit(19m), Funding(19m, 1));

        var pair = Assert.Single(TransferDetection.Find([debit, funding], NoRules));

        Assert.Equal(TransferPair.Auto, pair.Confidence);
        Assert.Equal(new HashSet<Guid> { debit.Id, funding.Id }, new HashSet<Guid> { pair.First, pair.Second });
    }

    [Fact]
    public void Without_a_paypal_account_nothing_is_evidence_and_the_pair_is_only_offered()
    {
        var pair = Assert.Single(TransferDetection.Find([Debit(19m), Funding(19m, 1, provider: false)], NoRules));

        Assert.Equal(TransferPair.Suggested, pair.Confidence);
    }

    [Fact]
    public void A_counterparty_that_does_not_name_the_provider_is_no_evidence()
    {
        var other = Debit(19m) with { CounterpartyNorm = "SPOTIFY AB" };

        Assert.Equal(TransferPair.Suggested, Assert.Single(TransferDetection.Find([other, Funding(19m)], NoRules)).Confidence);
    }

    [Fact]
    public void Two_equal_debits_on_one_day_and_two_fundings_are_never_crossed_by_themselves()
    {
        var (d1, d2) = (Debit(19m), Debit(19m));
        var (f1, f2) = (Funding(19m), Funding(19m, 1));

        var pairs = TransferDetection.Find([d1, d2, f1, f2], NoRules);

        // the two debits cannot be told apart, so nothing is linked by itself
        Assert.DoesNotContain(pairs, p => p.Confidence == TransferPair.Auto);
        // and two fundings of one day are the same
        Assert.DoesNotContain(TransferDetection.Find([d1, d2, f1, f1 with { Id = Guid.NewGuid() }], NoRules), p => p.Confidence == TransferPair.Auto);
    }

    [Fact]
    public void Two_equal_debits_on_two_days_pair_one_to_one_with_the_fundings_of_their_own_day()
    {
        var (d1, d2) = (Debit(19m), Debit(19m, 10));
        var (f1, f2) = (Funding(19m, 1), Funding(19m, 11));

        var pairs = TransferDetection.Find([d1, d2, f1, f2], NoRules);

        Assert.Equal(2, pairs.Count);
        Assert.All(pairs, p => Assert.Equal(TransferPair.Auto, p.Confidence));
        Assert.Contains(pairs, p => new HashSet<Guid> { p.First, p.Second }.SetEquals([d1.Id, f1.Id]));
        Assert.Contains(pairs, p => new HashSet<Guid> { p.First, p.Second }.SetEquals([d2.Id, f2.Id]));
    }

    private static ProviderPayment Payment(decimal amount, int days = 0, Guid? merchant = null, bool transfer = false) => new(Guid.NewGuid(), amount, Day.AddDays(days), merchant, transfer);

    [Fact]
    public void The_payment_the_funding_covers_gives_the_bank_booking_its_merchant()
    {
        var spotify = Guid.NewGuid();

        var merchant = PaymentProviders.MerchantFor(null, 19m, Day.AddDays(1), [Payment(-19m, 0, spotify), Payment(-5m, 0, Guid.NewGuid())]);

        Assert.Equal(spotify, merchant);
    }

    [Fact]
    public void A_merchant_the_bank_booking_has_already_is_never_replaced()
    {
        Assert.Null(PaymentProviders.MerchantFor(Guid.NewGuid(), 19m, Day, [Payment(-19m, 0, Guid.NewGuid())]));
    }

    [Fact]
    public void A_payment_from_five_days_before_to_one_day_after_the_funding_is_covered()
    {
        var m = Guid.NewGuid();

        Assert.Equal(m, PaymentProviders.MerchantFor(null, 19m, Day, [Payment(-19m, -2, m)]));
        Assert.Equal(m, PaymentProviders.MerchantFor(null, 19m, Day, [Payment(-19m, -5, m)]));
        Assert.Equal(m, PaymentProviders.MerchantFor(null, 19m, Day, [Payment(-19m, 1, m)]));
    }

    [Fact]
    public void The_funding_names_the_shop_unless_it_is_a_provider_an_address_or_an_own_account()
    {
        Assert.Equal("Skinport", PaymentProviders.FundingName(" Skinport ", false));
        Assert.Null(PaymentProviders.FundingName("PayPal Europe S.a.r.l.", false));
        Assert.Null(PaymentProviders.FundingName("Girokonto", true));
        Assert.Null(PaymentProviders.FundingName("max@example.com", false));
        Assert.Null(PaymentProviders.FundingName("  ", false));
        Assert.Null(PaymentProviders.FundingName(null, false));
    }

    [Fact]
    public void A_payment_that_is_not_unique_or_too_far_or_a_transfer_covers_nothing()
    {
        var m = Guid.NewGuid();

        Assert.Null(PaymentProviders.MerchantFor(null, 19m, Day, [Payment(-19m, 0, m), Payment(-19m, 1, m)]));
        Assert.Null(PaymentProviders.MerchantFor(null, 19m, Day, [Payment(-19m, 2, m)]));
        Assert.Null(PaymentProviders.MerchantFor(null, 19m, Day, [Payment(-19m, -6, m)]));
        Assert.Null(PaymentProviders.MerchantFor(null, 19m, Day, [Payment(-19m, 0, m, transfer: true)]));
        Assert.Null(PaymentProviders.MerchantFor(null, 19m, Day, [Payment(19m, 0, m)]));
        Assert.Null(PaymentProviders.MerchantFor(null, 19m, Day, []));
    }

    [Fact]
    public void An_account_is_the_providers_by_its_name_or_institution()
    {
        Assert.True(PaymentProviders.IsProviderAccount("PayPal", ""));
        Assert.True(PaymentProviders.IsProviderAccount("Konto", "PayPal (Europe)"));
        Assert.False(PaymentProviders.IsProviderAccount("Girokonto", "Musterbank"));
        Assert.True(PaymentProviders.IsProviderAccount("max@example.com", ""));
        Assert.False(PaymentProviders.IsProviderAccount("Konto von max@example.com", ""));
        Assert.False(PaymentProviders.IsProviderAccount("max@example", ""));
        Assert.False(PaymentProviders.IsProviderAccount("a@@example.com", ""));
        Assert.Contains("[:space:]", PaymentProviders.AccountSql("a"));
        Assert.True(PaymentProviders.NamesProvider("PAYPAL EUROPE S A R L"));
        Assert.False(PaymentProviders.NamesProvider("PAYPALISH SHOP"));
    }
}
