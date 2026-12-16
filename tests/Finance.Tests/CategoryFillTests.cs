using Finance.Categories;

namespace Finance.Tests;

/// <summary>
/// The order that fills a category from the person's own data (ARCHITECTURE 13.2): own rules, the contract's category, learned rules, the person's history, the catalogue. Pure, without a
/// database. Invented words only (SEC-06).
/// </summary>
public class CategoryFillTests
{
    private static Facts Tx(decimal amount = -10m, string counterparty = "KIOSK ECKE", Guid? merchant = null, Guid? contract = null) =>
        new(amount, counterparty, Finance.Bookings.Counterparty.Normalise(counterparty), "", null, null, merchant, contract);

    private static Categorizer With(LearnedHistory? history, IEnumerable<CategoryRule>? rules = null, params (string Key, Guid Id)[] categories) =>
        new(rules ?? [], categories.ToDictionary(c => c.Key, c => c.Id), history);

    private static LearnedHistory.Group Group(string norm, long bookings, long categories, Guid category, bool income = false, Guid? merchant = null, Guid? contract = null) => new(merchant, merchant is null ? norm : "", income, bookings, categories, category);

    private static CategoryRule OwnRule(string pattern, Guid category) => new(Guid.NewGuid(), "own", 100, "counterparty", "contains", pattern, null, null, "any", null, null, null, category, false, true);

    // ---- learned from the person's history

    [Fact]
    public void History_needs_three_decided_bookings_and_one_category()
    {
        var (shop, other) = (Guid.NewGuid(), Guid.NewGuid());
        var groceries = Guid.NewGuid();
        Decision Of(params LearnedHistory.Group[] g) => With(LearnedHistory.From(g), null, ("shop", shop), ("other", other), ("food.groceries", groceries)).Decide(Tx());

        var three = Of(Group("KIOSK ECKE", 3, 1, shop));
        Assert.Equal((shop, "learned"), (three.CategoryId!.Value, three.Source));
        Assert.Null(Of(Group("KIOSK ECKE", 2, 1, shop)).CategoryId);                       // two are not enough
        Assert.Null(Of(Group("KIOSK ECKE", 9, 2, shop)).CategoryId);                       // two categories: no unanimity, so nothing is guessed
        Assert.Null(Of(Group("KIOSK ECKE", 3, 1, shop, income: true)).CategoryId);        // the other direction does not count
    }

    [Fact]
    public void History_uses_the_merchant_and_only_else_the_counterparty()
    {
        var (byMerchant, byText) = (Guid.NewGuid(), Guid.NewGuid());
        var merchant = Guid.NewGuid();
        var history = LearnedHistory.From([Group("KIOSK ECKE", 3, 1, byMerchant, merchant: merchant), Group("KIOSK ECKE", 5, 1, byText)]);
        var categorizer = With(history, null, ("a", byMerchant), ("b", byText));

        Assert.Equal(byMerchant, categorizer.Decide(Tx(merchant: merchant)).CategoryId);
        Assert.Equal(byText, categorizer.Decide(Tx()).CategoryId);
        Assert.Null(categorizer.Decide(Tx(merchant: Guid.NewGuid())).CategoryId);          // a merchant that has no history: the counterparty is not asked
    }

    [Fact]
    public void History_comes_after_the_persons_rules_and_learned_rules_and_before_the_catalogue()
    {
        var (own, learnedRule, history, groceries) = (Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());
        var merchant = Guid.NewGuid();
        var learned = new CategoryRule(Guid.NewGuid(), "learned", 100, "merchant", "equals", "", merchant, null, "out", null, null, null, learnedRule, false, true);
        var facts = Tx(-5m, "REWE MARKT 1", merchant);
        var h = LearnedHistory.From([Group("", 4, 1, history, merchant: merchant)]);

        Assert.Equal((groceries, "catalog"), Pair(With(null, null, ("food.groceries", groceries)).Decide(facts)));
        Assert.Equal((history, "learned"), Pair(With(h, null, ("food.groceries", groceries), ("x", history)).Decide(facts)));
        Assert.Equal((learnedRule, "learned"), Pair(With(h, [learned], ("food.groceries", groceries), ("x", history)).Decide(facts)));
        Assert.Equal((own, "rule"), Pair(With(h, [learned, OwnRule("REWE", own)], ("food.groceries", groceries), ("x", history)).Decide(facts)));
    }

    [Fact]
    public void History_never_names_a_category_that_is_archived()
    {
        var gone = Guid.NewGuid();
        var categorizer = With(LearnedHistory.From([Group("KIOSK ECKE", 4, 1, gone)]), null, ("other", Guid.NewGuid()));
        Assert.Null(categorizer.Decide(Tx()).CategoryId);
    }

    [Fact]
    public void Protected_sources_are_the_gate_before_any_of_it()
    {
        Assert.True(Categorizer.IsProtected("manual"));
        Assert.True(Categorizer.IsProtected("import"));
        Assert.False(Categorizer.IsProtected("learned"));
    }

    // ---- the contract's category

    [Fact]
    public void A_contract_category_comes_after_the_persons_rules_and_before_learned_rules_history_and_the_catalogue()
    {
        var (own, paid, history, groceries, learnedCategory) = (Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());
        var merchant = Guid.NewGuid();
        var learned = new CategoryRule(Guid.NewGuid(), "learned", 100, "merchant", "equals", "", merchant, null, "out", null, null, null, learnedCategory, false, true);
        var h = LearnedHistory.From([Group("", 4, 1, history, merchant: merchant)]);
        var cats = new (string, Guid)[] { ("food.groceries", groceries), ("paid", paid), ("h", history), ("l", learnedCategory), ("o", own) };
        var facts = Tx(-5m, "REWE MARKT 1", merchant, contract: paid);

        Assert.Equal((paid, "contract"), Pair(With(h, [learned], cats).Decide(facts)));
        Assert.Equal((own, "rule"), Pair(With(h, [learned, OwnRule("REWE", own)], cats).Decide(facts)));
        Assert.Equal((learnedCategory, "learned"), Pair(With(h, [learned], cats).Decide(facts with { ContractCategoryId = null })));
    }

    [Fact]
    public void A_contract_category_is_no_answer_when_it_is_archived_or_a_rule_marks_the_booking_a_transfer()
    {
        var (paid, groceries) = (Guid.NewGuid(), Guid.NewGuid());
        var facts = Tx(-5m, "REWE MARKT 1", contract: paid);
        Assert.Equal((groceries, "catalog"), Pair(With(null, null, ("food.groceries", groceries)).Decide(facts)));           // the category is not among the active ones
        var mark = new CategoryRule(Guid.NewGuid(), "own", 100, "counterparty", "contains", "REWE", null, null, "any", null, null, null, null, true, false);
        var marked = With(null, [mark], ("food.groceries", groceries), ("paid", paid)).Decide(facts);
        Assert.True(marked.MarkTransfer);
        Assert.Equal((groceries, "catalog"), Pair(marked));
    }

    // ---- the catalogue's new keys

    [Theory]
    [InlineData("LOTTO24 GMBH", "leisure.gambling")]
    [InlineData("Lottoland Ltd", "leisure.gambling")]
    [InlineData("Anthropic, PBC", "subscriptions.software")]
    [InlineData("OpenAI Ireland", "subscriptions.software")]
    [InlineData("netcup GmbH", "subscriptions.software")]
    [InlineData("Hetzner Online GmbH", "subscriptions.software")]
    [InlineData("STRATO AG", "subscriptions.software")]
    [InlineData("IONOS SE", "subscriptions.software")]
    [InlineData("Ikano Bank AB", "debt")]
    [InlineData("Santander Consumer Bank AG", "debt")]
    [InlineData("TARGOBANK Kredit", "debt")]
    public void The_catalogue_knows_lotteries_cloud_providers_and_consumer_credit_banks(string counterparty, string key) =>
        Assert.Equal(key, Catalog.Classify(-10m, Finance.Bookings.Counterparty.Normalise(counterparty), "", null));

    [Theory]
    [InlineData("Santander Bank")]          // a bank is not a consumer credit by its name alone
    [InlineData("Hetzner Erika")]           // a surname is no hosting provider
    [InlineData("Targobank Girokonto")]
    public void The_catalogue_does_not_guess_the_ambiguous_ones(string counterparty) =>
        Assert.Null(Catalog.Classify(-10m, Finance.Bookings.Counterparty.Normalise(counterparty), "", null));

    [Fact]
    public void Gambling_is_a_default_under_Freizeit_and_a_person_without_it_falls_up_to_Freizeit()
    {
        var entry = CategoryDefaults.All.Single(e => e.Key == "leisure.gambling");
        Assert.Equal(("leisure", "Glücksspiel"), (entry.ParentKey, entry.De));
        var leisure = Guid.NewGuid();
        Assert.Equal(leisure, With(null, null, ("leisure", leisure)).Decide(Tx(-9m, "Lotto24")).CategoryId);
    }

    private static (Guid?, string?) Pair(Decision d) => (d.CategoryId, d.Source);
}
