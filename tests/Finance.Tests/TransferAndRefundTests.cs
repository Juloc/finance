using Finance.Bookings;
using Finance.Transfers;

namespace Finance.Tests;

/// <summary>
/// The pure parts of transfers and refunds (ARCHITECTURE 13.2): FullWorth's detection and scoring, ported with their tests, and what is new (the confirmed pair
/// may be seven days apart, the last four characters, the same merchant by id). Invented data only (SEC-06).
/// </summary>
public class TransferAndRefundTests
{
    private static readonly DateOnly Day = new(2026, 8, 1);
    private static readonly IReadOnlyDictionary<(Guid, string, bool), Guid?> NoRules = new Dictionary<(Guid, string, bool), Guid?>();

    private static IReadOnlyList<TransferPair> Find(params TransferCandidate[] candidates) => TransferDetection.Find(candidates, NoRules);

    private static TransferCandidate Leg(Guid account, decimal amount, DateOnly? day = null, string currency = "EUR", string norm = "", byte[]? counter = null, byte[]? own = null, string? counter4 = null, string? own4 = null) =>
        new(Guid.NewGuid(), account, amount, currency, day ?? Day, norm, counter, own, counter4, own4);

    // ---- transfers (ported from FullWorth's TransferDetectionTests)

    [Fact]
    public void Equal_and_opposite_amounts_on_two_accounts_within_the_window_are_offered_but_not_linked_by_themselves()
    {
        var (a, b) = (Leg(Guid.NewGuid(), -50m), Leg(Guid.NewGuid(), 50m, Day.AddDays(1)));

        var pair = Assert.Single(Find(a, b));

        Assert.Equal(TransferPair.Suggested, pair.Confidence);
        Assert.Equal(new HashSet<Guid> { a.Id, b.Id }, new HashSet<Guid> { pair.First, pair.Second });
    }

    [Fact]
    public void A_pair_links_by_itself_only_with_the_evidence_of_the_account_reference()
    {
        byte[] ibanA = [1], ibanB = [2];
        var (accountA, accountB) = (Guid.NewGuid(), Guid.NewGuid());
        var a = Leg(accountA, -50m, counter: ibanB, own: ibanA);
        var b = Leg(accountB, 50m, Day.AddDays(1), counter: ibanA, own: ibanB);

        Assert.Equal(TransferPair.Auto, Assert.Single(Find(a, b)).Confidence);
        // one way is evidence too (a bank that names the counterparty of one leg only)
        Assert.Equal(TransferPair.Auto, Assert.Single(Find(a with { CounterToken = ibanB }, b with { CounterToken = null })).Confidence);
        // none: only offered
        Assert.Equal(TransferPair.Suggested, Assert.Single(Find(a with { CounterToken = null }, b with { CounterToken = null })).Confidence);
        // a reference that names another account is no evidence
        Assert.Equal(TransferPair.Suggested, Assert.Single(Find(a with { CounterToken = [9] }, b with { CounterToken = [9] })).Confidence);
    }

    [Fact]
    public void An_ambiguous_candidate_and_the_ones_that_do_not_fit_are_left_unpaired()
    {
        var (a, b, c) = (Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());

        // one +50 with two possible -50: ambiguous, so a question and never a link
        Assert.Equal(TransferPair.Suggested, Assert.Single(Find(Leg(a, 50m), Leg(b, -50m), Leg(c, -50m))).Confidence);
        // the same account, out of the window, another currency: each fails to pair
        Assert.Empty(Find(Leg(a, 50m), Leg(a, -50m), Leg(b, -50m, Day.AddDays(10)), Leg(b, -50m, currency: "USD")));
        Assert.Empty(Find(Leg(a, 50m), Leg(b, -50.01m)));
        Assert.Empty(Find(Leg(a, 50m), Leg(b, 50m)));                                  // the same sign
    }

    [Fact]
    public void Evidence_breaks_a_tie_that_amount_and_days_cannot()
    {
        byte[] ibanA = [1], ibanB = [2];
        var (accountA, accountB, accountC) = (Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());
        var a = Leg(accountA, -50m, counter: ibanB, own: ibanA);
        var b = Leg(accountB, 50m, own: ibanB);
        var c = Leg(accountC, 50m);                                                    // the same amount from an account nobody named

        var pairs = Find(a, b, c);

        var pair = Assert.Single(pairs);
        Assert.Equal(TransferPair.Auto, pair.Confidence);
        Assert.Equal(new HashSet<Guid> { a.Id, b.Id }, new HashSet<Guid> { pair.First, pair.Second });
    }

    [Fact]
    public void The_last_four_characters_make_a_pair_likely_when_there_is_no_evidence()
    {
        var a = Leg(Guid.NewGuid(), -50m, counter4: "3000", own4: "1111");
        var b = Leg(Guid.NewGuid(), 50m, own4: "3000");

        Assert.Equal(TransferPair.Medium, Assert.Single(Find(a, b)).Confidence);
        Assert.Equal(TransferPair.Suggested, Assert.Single(Find(a with { CounterLast4 = "9999" }, b)).Confidence);
    }

    [Fact]
    public void A_pair_the_person_confirmed_links_by_itself_and_may_be_seven_days_apart_but_not_eight()
    {
        var (accountA, accountB) = (Guid.NewGuid(), Guid.NewGuid());
        var rules = new Dictionary<(Guid, string, bool), Guid?> { [(accountA, "SPAREN", false)] = accountB, [(accountB, "GIRO", true)] = accountA };
        var a = Leg(accountA, -200m, norm: "SPAREN");
        string[] days = ["+4", "+7", "+8"];

        var four = TransferDetection.Find([a, Leg(accountB, 200m, Day.AddDays(4), norm: "GIRO")], rules);
        var seven = TransferDetection.Find([a, Leg(accountB, 200m, Day.AddDays(7), norm: "GIRO")], rules);
        var eight = TransferDetection.Find([a, Leg(accountB, 200m, Day.AddDays(8), norm: "GIRO")], rules);
        var halfConfirmed = TransferDetection.Find([a, Leg(accountB, 200m, Day.AddDays(4), norm: "ANDERS")], rules);      // one side's rule is not the whole statement
        var unconfirmedFour = Find(a, Leg(accountB, 200m, Day.AddDays(4), norm: "GIRO"));

        Assert.Equal(TransferPair.Auto, Assert.Single(four).Confidence);
        Assert.Equal(TransferPair.Auto, Assert.Single(seven).Confidence);
        Assert.Empty(eight);
        Assert.Equal(TransferPair.High, Assert.Single(halfConfirmed).Confidence);       // one side's rule, and a stranger's text on the other: a question
        Assert.Empty(unconfirmedFour);
        Assert.Equal(3, days.Length);
    }

    [Fact]
    public void Many_unrelated_bookings_do_not_make_many_pairs()
    {
        var accounts = Enumerable.Range(0, 5).Select(_ => Guid.NewGuid()).ToArray();
        var rows = Enumerable.Range(0, 20_000).Select(i => Leg(accounts[i % 5], -(i + 1) * 1.01m, Day.AddDays(i % 400))).ToArray();
        var clock = System.Diagnostics.Stopwatch.StartNew();

        Assert.Empty(Find(rows));
        Assert.True(clock.Elapsed < TimeSpan.FromSeconds(3), $"took {clock.Elapsed}");
    }

    // ---- refunds (ported from FullWorth's RefundCandidateScoringTests)

    private static readonly DateOnly RefundDay = new(2026, 3, 10);

    private static RefundFacts Refund(decimal amount, string counterparty = "", Guid? merchant = null, string purpose = "") =>
        new(Guid.NewGuid(), RefundDay, amount, "EUR", Counterparty.Normalise(counterparty), merchant, purpose);

    private static OriginalFacts Spend(decimal amount, int daysBefore, string counterparty = "", Guid? merchant = null) =>
        new(Guid.NewGuid(), RefundDay.AddDays(-daysBefore), amount, "EUR", counterparty, Counterparty.Normalise(counterparty), merchant, null);

    [Fact]
    public void An_exact_amount_from_the_same_merchant_a_day_earlier_is_a_strong_match()
    {
        var hit = Assert.Single(RefundScoring.Rank(Refund(49.90m, "MediaMarkt"), [Spend(-49.90m, 1, "MediaMarkt")]));

        Assert.Equal((90, "strong"), (hit.Score, hit.Strength));                         // 45 amount + 30 merchant + 15 closeness
        Assert.Contains("exact_amount", hit.Reasons);
        Assert.Contains("same_merchant", hit.Reasons);
        Assert.Contains("days:1", hit.Reasons);
    }

    [Fact]
    public void A_smaller_refund_is_offered_as_a_partial_one_and_a_larger_one_is_not_partial()
    {
        var partial = Assert.Single(RefundScoring.Rank(Refund(10m, "Otto"), [Spend(-80m, 3, "Otto")]));
        var larger = RefundScoring.Rank(Refund(100m, "Otto"), [Spend(-80m, 3, "Otto")]);

        Assert.Contains("partial", partial.Reasons);
        Assert.DoesNotContain("exact_amount", partial.Reasons);
        Assert.DoesNotContain("partial", Assert.Single(larger).Reasons);                // 30 + 15, but not a partial refund
    }

    [Fact]
    public void Noise_below_twenty_is_not_offered_at_all() =>
        Assert.Empty(RefundScoring.Rank(Refund(10m, "Otto"), [Spend(-500m, 120, "Ein ganz anderer Laden")]));       // 15 + 0 + 0

    [Fact]
    public void The_best_match_comes_first_and_the_ceiling_is_a_hundred()
    {
        var weak = Spend(-200m, 25, "MediaMarkt");
        var strong = Spend(-49.90m, 2, "MediaMarkt");

        var ranked = RefundScoring.Rank(Refund(49.90m, "MediaMarkt", purpose: "REFUND für die Bestellung"), [weak, strong]);

        Assert.Equal(strong.Id, ranked[0].Id);
        Assert.True(ranked[0].Score > ranked[1].Score);
        Assert.Equal(95, ranked[0].Score);                                               // 45 + 30 + 15 + 5
    }

    [Fact]
    public void The_same_merchant_is_by_id_or_else_by_the_normalised_counterparty_and_a_refund_word_adds_five()
    {
        var merchant = Guid.NewGuid();
        var byId = Assert.Single(RefundScoring.Rank(Refund(20m, "ganz anders", merchant), [Spend(-20m, 2, "Kiosk Ecke", merchant)]));
        var byText = Assert.Single(RefundScoring.Rank(Refund(20m, "Kiosk-Ecke"), [Spend(-20m, 2, "KIOSK ECKE")]));
        var different = Assert.Single(RefundScoring.Rank(Refund(20m, "ganz anders", Guid.NewGuid()), [Spend(-20m, 2, "Kiosk Ecke", merchant)]));
        var word = Assert.Single(RefundScoring.Rank(Refund(20m, "ganz anders", purpose: "Rückerstattung"), [Spend(-20m, 2, "Kiosk Ecke")]));

        Assert.Contains("same_merchant", byId.Reasons);
        Assert.Contains("same_merchant", byText.Reasons);
        Assert.DoesNotContain("same_merchant", different.Reasons);
        Assert.Contains("refund_text", word.Reasons);
        Assert.Equal(45 + 15 + 5, word.Score);
        Assert.Equal("good", word.Strength);
    }
}
