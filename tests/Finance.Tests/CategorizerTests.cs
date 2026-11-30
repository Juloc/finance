using Finance.Categories;
using Finance.Merchants;

namespace Finance.Tests;

/// <summary>
/// The pure parts of ARCHITECTURE 13.2, without a database: <see cref="CategoryRule.Matches"/> and <see cref="Categorizer"/> (FullWorth's rule engine, with its
/// tests), the catalogue (FullWorth's, with its tests) and the longest-match merchant index. Invented words only (SEC-06).
/// </summary>
public class CategorizerTests
{
    private static CategoryRule Rule(string field = "counterparty", string mode = "contains", string pattern = "ACME", string direction = "any", decimal? min = null, decimal? max = null,
        string? mcc = null, Guid? category = null, bool mark = false, bool stop = true, Guid? merchant = null, string origin = "own", byte[]? iban = null) =>
        new(Guid.NewGuid(), origin, 100, field, mode, pattern, merchant, iban, direction, min, max, mcc, category ?? Guid.NewGuid(), mark, stop);

    private static Facts Tx(decimal amount = -10m, string counterparty = "ACME MARKET", string purpose = "", string? mcc = null, Guid? merchant = null, byte[]? iban = null) =>
        new(amount, counterparty, Finance.Bookings.Counterparty.Normalise(counterparty), purpose, mcc, iban, merchant);

    private static Categorizer With(IEnumerable<CategoryRule>? rules = null, params (string Key, Guid Id)[] categories) =>
        new(rules ?? [], categories.ToDictionary(c => c.Key, c => c.Id));

    // ---- a rule matches (ported from FullWorth's TransactionRuleEngine, 9 tests)

    [Fact]
    public void Text_modes_match_case_insensitively()
    {
        Assert.True(Rule(mode: "contains", pattern: "acme").Matches(Tx()));
        Assert.True(Rule(mode: "starts_with", pattern: "acme").Matches(Tx()));
        Assert.True(Rule(mode: "ends_with", pattern: "acme").Matches(Tx(counterparty: "SHOP ACME")));
        Assert.True(Rule(mode: "equals", pattern: "acme").Matches(Tx(counterparty: "ACME")));
        Assert.False(Rule(mode: "equals", pattern: "acme").Matches(Tx(counterparty: "ACME MARKET")));
    }

    [Fact]
    public void Direction_filters_by_the_sign_and_zero_is_neither()
    {
        Assert.False(Rule(direction: "in").Matches(Tx(-10m)));
        Assert.True(Rule(direction: "in").Matches(Tx(10m)));
        Assert.True(Rule(direction: "out").Matches(Tx(-10m)));
        Assert.False(Rule(direction: "out").Matches(Tx(10m)));
        Assert.False(Rule(direction: "in").Matches(Tx(0m)));
        Assert.False(Rule(direction: "out").Matches(Tx(0m)));
    }

    [Fact]
    public void The_amount_range_reads_the_absolute_amount()
    {
        Assert.True(Rule(min: 10m, max: 50m).Matches(Tx(-25m)));
        Assert.False(Rule(min: 10m, max: 50m).Matches(Tx(-5m)));
        Assert.False(Rule(min: 10m, max: 50m).Matches(Tx(-75m)));
        Assert.True(Rule(min: 10m, max: 50m).Matches(Tx(50m)));
    }

    [Fact]
    public void The_merchant_category_code_must_match_exactly_when_given()
    {
        Assert.True(Rule(pattern: "", mcc: "5411").Matches(Tx(mcc: "5411")));
        Assert.False(Rule(pattern: "", mcc: "5411").Matches(Tx(mcc: "5412")));
        Assert.False(Rule(pattern: "", mcc: "5411").Matches(Tx(mcc: null)));
    }

    [Fact]
    public void An_empty_pattern_matches_every_booking_and_a_missing_text_never_matches_a_pattern()
    {
        Assert.True(Rule(pattern: "", min: 500m, direction: "out").Matches(Tx(-600m, counterparty: "")));
        Assert.False(Rule(field: "purpose", pattern: "x").Matches(Tx(purpose: "")));
        Assert.False(Rule(field: "mcc", pattern: "54").Matches(Tx(mcc: null)));
    }

    [Fact]
    public void The_any_field_joins_the_counterparty_its_normal_form_the_purpose_and_the_code()
    {
        Assert.True(Rule(field: "any", pattern: "brötchen").Matches(Tx(purpose: "Brötchen")));
        Assert.True(Rule(field: "any", pattern: "5411").Matches(Tx(mcc: "5411")));
        Assert.True(Rule(field: "counterparty_norm", mode: "equals", pattern: "ACME MARKT").Matches(Tx(counterparty: "Acme-Markt")));
    }

    [Fact]
    public void A_merchant_rule_compares_the_bookings_merchant_and_an_iban_rule_its_token()
    {
        var merchant = Guid.NewGuid();
        var token = new byte[] { 1, 2, 3 };
        Assert.True(Rule(field: "merchant", pattern: "", merchant: merchant).Matches(Tx(merchant: merchant)));
        Assert.False(Rule(field: "merchant", pattern: "", merchant: merchant).Matches(Tx(merchant: Guid.NewGuid())));
        Assert.False(Rule(field: "merchant", pattern: "", merchant: merchant).Matches(Tx()));
        Assert.True(Rule(field: "iban", pattern: "", iban: token).Matches(Tx(iban: [1, 2, 3])));
        Assert.False(Rule(field: "iban", pattern: "", iban: token).Matches(Tx(iban: [1, 2, 4])));
        Assert.False(Rule(field: "iban", pattern: "", iban: token).Matches(Tx()));
    }

    // ---- the order (ARCHITECTURE 13.2)

    [Fact]
    public void The_first_matching_rule_with_stop_ends_the_evaluation_and_a_later_one_without_stop_overrides()
    {
        var (a, b, c) = (Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());
        var stopping = With([Rule(category: a), Rule(category: b)]).Decide(Tx());
        var passing = With([Rule(category: a, stop: false), Rule(category: b, stop: false), Rule(category: c)]).Decide(Tx());

        Assert.Equal((a, "rule"), (stopping.CategoryId!.Value, stopping.Source));
        Assert.Equal(c, passing.CategoryId);
    }

    [Fact]
    public void A_rule_that_only_marks_a_transfer_leaves_the_category_to_the_automatic_steps()
    {
        var groceries = Guid.NewGuid();
        var rule = new CategoryRule(Guid.NewGuid(), "own", 100, "counterparty", "contains", "REWE", null, null, "any", null, null, null, null, true, true);

        var decision = With([rule], ("food.groceries", groceries)).Decide(Tx(counterparty: "REWE MARKT 1234"));

        Assert.True(decision.MarkTransfer);
        Assert.Equal((groceries, "catalog"), (decision.CategoryId!.Value, decision.Source));
    }

    [Fact]
    public void A_persons_rule_beats_a_learned_rule_which_beats_the_catalogue()
    {
        var (own, learned, groceries, merchant) = (Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());
        var learnedRule = new CategoryRule(Guid.NewGuid(), "learned", 100, "merchant", "equals", "", merchant, null, "out", null, null, null, learned, false, true);
        var facts = Tx(-5m, "REWE MARKT 1234", merchant: merchant);

        var catalogOnly = With([], ("food.groceries", groceries)).Decide(facts);
        var withLearned = With([learnedRule], ("food.groceries", groceries)).Decide(facts);
        var withOwn = With([learnedRule, Rule(pattern: "REWE", category: own)], ("food.groceries", groceries)).Decide(facts);

        Assert.Equal((groceries, "catalog"), (catalogOnly.CategoryId!.Value, catalogOnly.Source));
        Assert.Equal((learned, "learned"), (withLearned.CategoryId!.Value, withLearned.Source));
        Assert.Equal((own, "rule"), (withOwn.CategoryId!.Value, withOwn.Source));
    }

    [Fact]
    public void A_learned_rule_is_for_its_direction_and_the_merchant_comes_before_the_counterparty()
    {
        var (byMerchant, byText, merchant) = (Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());
        var rules = new[]
        {
            new CategoryRule(Guid.NewGuid(), "learned", 100, "counterparty_norm", "equals", "ACME MARKET", null, null, "out", null, null, null, byText, false, true),
            new CategoryRule(Guid.NewGuid(), "learned", 100, "merchant", "equals", "", merchant, null, "out", null, null, null, byMerchant, false, true),
        };
        var categorizer = With(rules);

        Assert.Equal(byMerchant, categorizer.Decide(Tx(-5m, merchant: merchant)).CategoryId);
        Assert.Equal(byText, categorizer.Decide(Tx(-5m)).CategoryId);
        Assert.Null(categorizer.Decide(Tx(+5m)).CategoryId);                       // the rule was learned from an expense
    }

    [Fact]
    public void The_catalogue_falls_up_the_dotted_path_and_never_invents_a_category()
    {
        var food = Guid.NewGuid();

        var parent = With([], ("food", food)).Decide(Tx(counterparty: "REWE MARKT 1234"));
        var none = With([]).Decide(Tx(counterparty: "REWE MARKT 1234"));

        Assert.Equal((food, "catalog"), (parent.CategoryId!.Value, parent.Source));
        Assert.Equal(Decision.None, none);
    }

    [Fact]
    public void Only_a_category_a_person_set_or_a_file_brought_is_protected()
    {
        Assert.True(Categorizer.IsProtected("manual"));
        Assert.True(Categorizer.IsProtected("import"));
        Assert.False(Categorizer.IsProtected("rule"));
        Assert.False(Categorizer.IsProtected("learned"));
        Assert.False(Categorizer.IsProtected("catalog"));
        Assert.False(Categorizer.IsProtected(null));
    }

    // ---- the catalogue (ported from FullWorth with its tests)

    [Theory]
    [InlineData("REWE MARKT 1234 BERLIN", "food.groceries")]
    [InlineData("LIDL DIENSTLEISTUNG GMBH", "food.groceries")]
    [InlineData("DM DROGERIE MARKT", "shopping.drugstore")]
    [InlineData("SHELL STATION 1234", "vehicle.fuel")]
    [InlineData("DEUTSCHE BAHN AG", "transport.public")]
    [InlineData("NETFLIX.COM", "subscriptions.streaming")]
    [InlineData("FRESSNAPF 4711", "pets.food")]
    [InlineData("ARAL PULSE BERLIN", "vehicle.charging")]              // the more specific brand comes first
    public void Known_merchants_match_their_category_key(string counterparty, string key) =>
        Assert.Equal(key, Catalog.Classify(-10m, Finance.Bookings.Counterparty.Normalise(counterparty), "", null));

    [Fact]
    public void A_refund_is_not_an_expense_merchant_and_the_salary_word_needs_the_direction()
    {
        Assert.Equal("income.refunds", Catalog.Classify(42m, "AMAZON EU SARL", "RUECKERSTATTUNG BESTELLUNG", null));
        Assert.Equal("income.salary", Catalog.Classify(2500m, "MUSTER GMBH", "GEHALT AUGUST 2026", null));
        Assert.Null(Catalog.Classify(-2500m, "MUSTER GMBH", "GEHALT AUGUST 2026", null));
    }

    [Fact]
    public void The_merchant_category_code_is_the_last_resort_and_an_intermediary_is_never_guessed()
    {
        Assert.Equal("food.groceries", Catalog.Classify(-10m, "UNBEKANNTER SUPERMARKT 4711", "", "5411"));
        Assert.Null(Catalog.Classify(-10m, "PAYPAL EUROPE", "", null));
        Assert.Null(Catalog.Classify(-10m, "KLARNA BANK AB", "", null));
    }

    [Fact]
    public void A_brand_is_a_whole_word_not_a_piece_of_one()
    {
        Assert.Null(Catalog.Classify(-10m, "ALDIANA CLUB", "", null));
        Assert.Equal("food.groceries", Catalog.Classify(-10m, "ALDI SUED 123", "", null));
        Assert.True(Catalog.MerchantAliasCount > 400);
    }

    // ---- merchants: whole words, the longest match

    [Fact]
    public void A_spelling_matches_whole_words_and_ALDI_does_not_match_ALDIANA()
    {
        var aldi = Guid.NewGuid();
        var index = new MerchantIndex([("ALDI", aldi, DateTimeOffset.UnixEpoch)]);

        Assert.Equal(aldi, index.Find("ALDI SUED 1234 BERLIN"));
        Assert.Equal(aldi, index.Find("KARTE ALDI"));
        Assert.Null(index.Find("ALDIANA CLUB"));
        Assert.Null(index.Find(""));
    }

    [Fact]
    public void The_longest_spelling_wins_then_the_older_one()
    {
        var (short1, long1, older, newer) = (Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());
        var index = new MerchantIndex([("NORD", short1, DateTimeOffset.UnixEpoch), ("SUPERMARKT NORD", long1, DateTimeOffset.UnixEpoch.AddDays(1))]);
        var tied = new MerchantIndex([("KIOSK ECKE", newer, DateTimeOffset.UnixEpoch.AddDays(2)), ("ECKE KIOSK", older, DateTimeOffset.UnixEpoch)]);

        Assert.Equal(long1, index.Find("SUPERMARKT NORD SAGT DANKE"));
        Assert.Equal(short1, index.Find("NORD BAHNHOF"));
        Assert.Equal(older, tied.Find("ECKE KIOSK KIOSK ECKE"));
    }
}
